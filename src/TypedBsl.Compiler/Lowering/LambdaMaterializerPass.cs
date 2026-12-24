using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.Compiler.Lowering;

public sealed class LambdaMaterializerPass : ILoweringPass
{
    public string Name => "Lambda Materializer";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var classification = context.Get<LambdaClassification>()
            ?? throw new InvalidOperationException(
                "LambdaMaterializerPass requires LambdaClassification. " +
                "Ensure EscapeAnalysisPass runs before.");
        var materializer = new LambdaMaterializer(
            module, classification, context.DispatcherModuleName,
            extraGlobals: context.Project?.KnownModuleNames);
        var result = materializer.Run();
        // Таблица лямбд нужна DispatcherEmitPass (генерирует диспетчеры позже —
        // после RewriteHoFBodies, когда известны все арности вызовов).
        context.Set(new MaterializedLambdaTable(materializer.Entries));
        return result;
    }
}

/// <summary>
/// Материализует escape-лямбды.
///
/// Single-file / модуль формы (dispatcherModuleName == null):
///   __typedbsl_make_lambda_N(...) → Структура("Name, Cap0, ...", ...)
///   __typedbsl_lambda_N(caps, args) → тело
///   диспетчеры генерирует DispatcherEmitPass (после RewriteHoFBodies).
///
/// Runtime-режим для общих модулей (dispatcherModuleName != null):
///   __typedbsl_make_lambda_<Module>__N(...) Экспорт → 
///       Структура("Module, Name, Dispatcher, Cap0, ...",
///                 "<Module>", "__typedbsl_lambda_<Module>__N",
///                 "<runtime-модуль проекта>", ...)
///   __typedbsl_lambda_<Module>__N(caps, args) Экспорт → тело
///   диспетчер НЕ генерируется — его соберёт RuntimeModuleGenerator.
///   Поле Dispatcher — для кросс-проектного вызова: лямбду, созданную в
///   другом проекте, чужой диспетчер передаёт диспетчеру проекта-создателя.
/// </summary>
internal sealed class LambdaMaterializer
{
    private static readonly IReadOnlyDictionary<string, string> EmptyMapping
        = new Dictionary<string, string>();

    private readonly ModuleAst _module;
    private readonly LambdaClassification _classification;
    private readonly string? _dispatcherModuleName;
    private readonly bool _runtimeMode;
    private readonly string _modulePrefix;
    private readonly HashSet<string> _globalNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Diagnostic> _diagnostics = new();
    private readonly Dictionary<SourceSpan, int> _lambdaIds = new();
    private readonly List<MaterializedLambda> _materialized = new();
    private MethodContext _currentContext = MethodContext.Server;

    private sealed record MaterializedLambda(
        int Id,
        MethodContext Context,
        string BodyName,
        string MakeName,
        IReadOnlyList<string> OriginalCaptureNames,
        IReadOnlyList<string> SyntheticCaptureNames,
        IReadOnlyList<string> SyntheticParamNames,
        bool IsProcedure,
        FuncDeclAst BodyFunc,
        FuncDeclAst MakeFunc);

    public LambdaMaterializer(
        ModuleAst module,
        LambdaClassification classification,
        string? dispatcherModuleName,
        IReadOnlyCollection<string>? extraGlobals = null)
    {
        _module = module;
        _classification = classification;
        _dispatcherModuleName = dispatcherModuleName;
        _runtimeMode = dispatcherModuleName is not null;

        // В runtime-режиме имя модуля обязательно
        if (_runtimeMode && string.IsNullOrEmpty(module.ModuleName))
            throw new InvalidOperationException(
                "LambdaMaterializer: runtime mode requires module.ModuleName.");

        _modulePrefix = _runtimeMode ? module.ModuleName + "__" : "";

        foreach (var v in module.Variables) _globalNames.Add(v.Name);
        foreach (var f in module.Declarations) _globalNames.Add(f.Name);
        // Имена модулей проекта: `А.Удвоить` внутри лямбды — не захват, а
        // обращение к чужому модулю (делегат ссылки на функцию).
        if (extraGlobals is not null)
            foreach (var name in extraGlobals) _globalNames.Add(name);
    }

    public PassResult Run()
    {
        var newDecls = new List<FuncDeclAst>();
        foreach (var f in _module.Declarations)
        {
            _currentContext = f.Context;
            newDecls.Add(TransformFunction(f));
        }

        _currentContext = _module.DefaultContext;
        var newTopLevel = TransformBlock(_module.TopLevelStatements);

        foreach (var m in _materialized)
        {
            newDecls.Add(m.BodyFunc);
            newDecls.Add(m.MakeFunc);
        }

        // Диспетчеры здесь не генерируются: их собирает DispatcherEmitPass
        // (single-file / модуль формы) или RuntimeModuleGenerator (проект) —
        // после RewriteHoFBodies, когда известны все арности вызовов.

        var lowered = _module with
        {
            Declarations = newDecls,
            TopLevelStatements = newTopLevel,
        };
        return new PassResult(lowered, _diagnostics.ToArray());
    }

    /// <summary>
    /// Таблица материализованных лямбд для <see cref="DispatcherEmitPass"/>.
    /// </summary>
    public IReadOnlyList<MaterializedLambdaTable.Entry> Entries
        => _materialized
            .Select(m => new MaterializedLambdaTable.Entry(
                m.BodyName,
                m.Context,
                m.SyntheticCaptureNames.Count,
                m.SyntheticParamNames.Count,
                m.IsProcedure))
            .ToList();

    // ───────────── function / block / statement transform ─────────────

    private FuncDeclAst TransformFunction(FuncDeclAst f)
        => f with { Body = TransformBlock(f.Body) };

    private BlockStmtAst TransformBlock(BlockStmtAst block)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements) stmts.Add(TransformStmt(s));
        return block with { Statements = stmts };
    }

    private StmtAst TransformStmt(StmtAst stmt)
    {
        switch (stmt)
        {
            case AssignmentStmtAst a:
                return a with
                {
                    Target = TransformExpr(a.Target, EmptyMapping),
                    Value = TransformExpr(a.Value, EmptyMapping),
                };
            case CallStmtAst c:
                return c with { Call = (CallExprAst)TransformExpr(c.Call, EmptyMapping) };
            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : TransformExpr(r.Value, EmptyMapping) };
            case IfStmtAst i:
                {
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (cond, body) in i.ElseIfs)
                        newElseIfs.Add((TransformExpr(cond, EmptyMapping), TransformBlock(body)));
                    return i with
                    {
                        Condition = TransformExpr(i.Condition, EmptyMapping),
                        ThenBody = TransformBlock(i.ThenBody),
                        ElseIfs = newElseIfs,
                        ElseBody = i.ElseBody is null ? null : TransformBlock(i.ElseBody),
                    };
                }
            case WhileStmtAst w:
                return w with
                {
                    Condition = TransformExpr(w.Condition, EmptyMapping),
                    Body = TransformBlock(w.Body),
                };
            case ForStmtAst f:
                return f with
                {
                    From = TransformExpr(f.From, EmptyMapping),
                    To = TransformExpr(f.To, EmptyMapping),
                    Body = TransformBlock(f.Body),
                };
            case ForEachStmtAst fe:
                return fe with
                {
                    In = TransformExpr(fe.In, EmptyMapping),
                    Body = TransformBlock(fe.Body),
                };
            case TryStmtAst t:
                return t with
                {
                    TryBody = TransformBlock(t.TryBody),
                    ExceptBody = TransformBlock(t.ExceptBody),
                };
            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : TransformExpr(ra.Value, EmptyMapping) };
            case ExecuteStmtAst ex:
                return ex with { Arg = TransformExpr(ex.Arg, EmptyMapping) };
            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = TransformExpr(ah.Event, EmptyMapping),
                    Handler = TransformExpr(ah.Handler, EmptyMapping),
                };
            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = TransformExpr(rh.Event, EmptyMapping),
                    Handler = TransformExpr(rh.Handler, EmptyMapping),
                };
            case WaitStmtAst ws:
                return ws with { Operand = TransformExpr(ws.Operand, EmptyMapping) };
            case LabelStmtAst lbl:
                return lbl.Inner is null ? lbl : lbl with { Inner = TransformStmt(lbl.Inner) };
            case BlockStmtAst b:
                return TransformBlock(b);
            default:
                return stmt;
        }
    }

    // ───────────── expression transform ─────────────

    private ExprAst TransformExpr(ExprAst expr, IReadOnlyDictionary<string, string> mapping)
    {
        switch (expr)
        {
            case LiteralExprAst:
                return expr;
            case IdentifierExprAst id:
                return mapping.TryGetValue(id.Name, out var replaced)
                    ? new IdentifierExprAst(id.Span, replaced)
                    : id;
            case MemberAccessExprAst m:
                return m with { Target = TransformExpr(m.Target, mapping) };
            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = TransformExpr(ix.Target, mapping),
                    Index = TransformExpr(ix.Index, mapping),
                };
            case CallExprAst c:
                return c with
                {
                    Target = TransformExpr(c.Target, mapping),
                    Arguments = c.Arguments
                        .Select(a => a is null ? null : TransformExpr(a, mapping))
                        .ToList(),
                };
            case BinaryExprAst b:
                return b with
                {
                    Left = TransformExpr(b.Left, mapping),
                    Right = TransformExpr(b.Right, mapping),
                };
            case UnaryExprAst u:
                return u with { Operand = TransformExpr(u.Operand, mapping) };
            case TernaryExprAst t:
                return t with
                {
                    Condition = TransformExpr(t.Condition, mapping),
                    Then = TransformExpr(t.Then, mapping),
                    Else = TransformExpr(t.Else, mapping),
                };
            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : TransformExpr(n.TypeExpr, mapping),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : TransformExpr(a, mapping))
                        .ToList(),
                };
            case WaitExprAst w:
                return w with { Operand = TransformExpr(w.Operand, mapping) };
            case LambdaExprAst lam:
                return TransformLambda(lam, mapping);
            default:
                return expr;
        }
    }

    private ExprAst TransformLambda(LambdaExprAst lam, IReadOnlyDictionary<string, string> outerMapping)
    {
        if (_classification.ModeOf(lam) == LambdaMode.Escape)
        {
            var mat = GetOrMaterialize(lam);
            var args = new List<ExprAst>(mat.OriginalCaptureNames.Count);
            foreach (var origCap in mat.OriginalCaptureNames)
            {
                var mapped = outerMapping.TryGetValue(origCap, out var m) ? m : origCap;
                args.Add(new IdentifierExprAst(lam.Span, mapped));
            }
            return new CallExprAst(lam.Span,
                new IdentifierExprAst(lam.Span, mat.MakeName), args);
        }

        var bodyMapping = new Dictionary<string, string>(outerMapping, StringComparer.OrdinalIgnoreCase);
        foreach (var p in lam.Params)
            bodyMapping[p.Name] = p.Name;
        return lam with { Body = TransformExpr(lam.Body, bodyMapping) };
    }

    // ───────────── materialization ─────────────

    private MaterializedLambda GetOrMaterialize(LambdaExprAst lam)
    {
        if (_lambdaIds.TryGetValue(lam.Span, out var existingId))
            return _materialized.First(m => m.Id == existingId);

        var id = _lambdaIds.Count;
        _lambdaIds[lam.Span] = id;

        var originalCaptures = FreeVarCollector.Collect(lam, _globalNames);
        var syntheticCaptures = Enumerable.Range(0, originalCaptures.Count)
            .Select(i => $"{GeneratedNames.CaptureParamPrefix}{i}").ToList();
        var syntheticParams = Enumerable.Range(0, lam.Params.Count)
            .Select(i => $"{GeneratedNames.ArgParamPrefix}{i}").ToList();

        var bodyName = _runtimeMode
            ? $"{GeneratedNames.LambdaPrefix}{_modulePrefix}{id}"
            : $"{GeneratedNames.LambdaPrefix}{id}";
        var makeName = _runtimeMode
            ? $"{GeneratedNames.MakeLambdaPrefix}{_modulePrefix}{id}"
            : $"{GeneratedNames.MakeLambdaPrefix}{id}";
        var ownerContext = _currentContext;
        var isExport = _runtimeMode;

        // Void-лямбда: block-body без `Возврат <значение>`.
        // AstBuilder.ExtractEffectiveReturn кладёт LiteralExprAst(Undefined)
        // в lam.Body, если последний Возврат не найден.
        // Такая лямбда должна генерироваться как Процедура, не Функция.
        var isProcedure = lam.BlockBody is not null
            && lam.Body is LiteralExprAst { Kind: LiteralKind.Undefined };

        var bodyMapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < lam.Params.Count; i++)
            bodyMapping[lam.Params[i].Name] = syntheticParams[i];
        for (int i = 0; i < originalCaptures.Count; i++)
            bodyMapping[originalCaptures[i]] = syntheticCaptures[i];

        // ─── Генерация тела body-функции ───

        FuncDeclAst bodyFunc;
        if (lam.BlockBody is not null)
        {
            // Block-форма: TransformBlock с mapping + hoist VarDeclStmtAst
            // в LocalVars body-функции.
            var localVars = new List<VarDeclAst>();
            var newBlock = TransformBlockWithMapping(lam.BlockBody, bodyMapping, localVars);

            var allParams = syntheticCaptures
                .Concat(syntheticParams)
                .Select(n => new ParamAst(lam.Span, n, null, null, ByVal: false))
                .ToList();

            bodyFunc = new FuncDeclAst(
                lam.Span, bodyName, allParams,
                localVars, ReturnType: null,
                Body: newBlock,
                IsFunction: !isProcedure, IsExport: isExport, IsAsync: false,
                CompilerDirectives: Array.Empty<string>(), Context: ownerContext);
        }
        else
        {
            // Expression-форма (как было)
            var newBody = TransformExpr(lam.Body, bodyMapping);
            var allParams = syntheticCaptures
                .Concat(syntheticParams)
                .Select(n => new ParamAst(lam.Span, n, null, null, ByVal: false))
                .ToList();

            bodyFunc = new FuncDeclAst(
                lam.Span, bodyName, allParams,
                Array.Empty<VarDeclAst>(), ReturnType: null,
                Body: new BlockStmtAst(lam.Span,
                    new[] { (StmtAst)new ReturnStmtAst(lam.Span, newBody) }),
                IsFunction: true, IsExport: isExport, IsAsync: false,
                CompilerDirectives: Array.Empty<string>(), Context: ownerContext);
        }

        // ─── Make-функция ───

        var keyParts = new List<string>();
        if (_runtimeMode)
        {
            keyParts.Add(GeneratedNames.LambdaModuleField);
            keyParts.Add(GeneratedNames.LambdaNameField);
            keyParts.Add(GeneratedNames.LambdaDispatcherField);
        }
        else
        {
            keyParts.Add(GeneratedNames.LambdaNameField);
        }
        if (syntheticCaptures.Count > 0)
        {
            var capKeys = Enumerable.Range(0, syntheticCaptures.Count)
                .Select(GeneratedNames.LambdaCaptureField);
            keyParts.AddRange(capKeys);
        }
        var keyList = string.Join(", ", keyParts);

        var makeArgs = new List<ExprAst?>
        {
            StringLit(lam.Span, keyList),
        };
        if (_runtimeMode)
        {
            makeArgs.Add(StringLit(lam.Span, _module.ModuleName!));
            makeArgs.Add(StringLit(lam.Span, bodyName));
            // Проект-создатель значения: по этому имени чужой диспетчер
            // передаёт вызов (кросс-проектный вызов, см. DispatcherAstBuilder).
            makeArgs.Add(StringLit(lam.Span, _dispatcherModuleName!));
        }
        else
        {
            makeArgs.Add(StringLit(lam.Span, bodyName));
        }
        foreach (var cap in syntheticCaptures)
            makeArgs.Add(new IdentifierExprAst(lam.Span, cap));

        var structCtor = new NewExprAst(
            lam.Span, new QualifiedName(new[] { "Структура" }), TypeExpr: null, Arguments: makeArgs);

        var makeFunc = new FuncDeclAst(
            lam.Span, makeName,
            syntheticCaptures
                .Select(n => new ParamAst(lam.Span, n, null, null, ByVal: false))
                .ToList(),
            Array.Empty<VarDeclAst>(), ReturnType: null,
            Body: new BlockStmtAst(lam.Span,
                new[] { (StmtAst)new ReturnStmtAst(lam.Span, structCtor) }),
            IsFunction: true, IsExport: isExport, IsAsync: false,
            CompilerDirectives: Array.Empty<string>(), Context: ownerContext);

        var mat = new MaterializedLambda(
            id, ownerContext, bodyName, makeName,
            originalCaptures, syntheticCaptures, syntheticParams,
            isProcedure,
            bodyFunc, makeFunc);
        _materialized.Add(mat);
        return mat;
    }

    private BlockStmtAst TransformBlockWithMapping(
        BlockStmtAst block,
        IReadOnlyDictionary<string, string> mapping,
        List<VarDeclAst> collectedLocalVars)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements)
        {
            var newStmt = TransformStmtWithMapping(s, mapping, collectedLocalVars);
            if (newStmt is not null) stmts.Add(newStmt);
        }
        return block with { Statements = stmts };
    }

    private StmtAst? TransformStmtWithMapping(
        StmtAst stmt,
        IReadOnlyDictionary<string, string> mapping,
        List<VarDeclAst> collectedLocalVars)
    {
        switch (stmt)
        {
            case VarDeclStmtAst vd:
                collectedLocalVars.Add(vd.Decl);
                return null;   // сама декларация не нужна — уйдёт в LocalVars

            case AssignmentStmtAst a:
                return a with
                {
                    Target = TransformExpr(a.Target, mapping),
                    Value = TransformExpr(a.Value, mapping),
                };
            case CallStmtAst c:
                return c with { Call = (CallExprAst)TransformExpr(c.Call, mapping) };
            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : TransformExpr(r.Value, mapping) };
            case IfStmtAst i:
                {
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (cond, body) in i.ElseIfs)
                        newElseIfs.Add((
                            TransformExpr(cond, mapping),
                            TransformBlockWithMapping(body, mapping, collectedLocalVars)));
                    return i with
                    {
                        Condition = TransformExpr(i.Condition, mapping),
                        ThenBody = TransformBlockWithMapping(i.ThenBody, mapping, collectedLocalVars),
                        ElseIfs = newElseIfs,
                        ElseBody = i.ElseBody is null
                            ? null
                            : TransformBlockWithMapping(i.ElseBody, mapping, collectedLocalVars),
                    };
                }
            case WhileStmtAst w:
                return w with
                {
                    Condition = TransformExpr(w.Condition, mapping),
                    Body = TransformBlockWithMapping(w.Body, mapping, collectedLocalVars),
                };
            case ForStmtAst f:
                return f with
                {
                    From = TransformExpr(f.From, mapping),
                    To = TransformExpr(f.To, mapping),
                    Body = TransformBlockWithMapping(f.Body, mapping, collectedLocalVars),
                };
            case ForEachStmtAst fe:
                return fe with
                {
                    In = TransformExpr(fe.In, mapping),
                    Body = TransformBlockWithMapping(fe.Body, mapping, collectedLocalVars),
                };
            case TryStmtAst t:
                return t with
                {
                    TryBody = TransformBlockWithMapping(t.TryBody, mapping, collectedLocalVars),
                    ExceptBody = TransformBlockWithMapping(t.ExceptBody, mapping, collectedLocalVars),
                };
            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : TransformExpr(ra.Value, mapping) };
            case ExecuteStmtAst ex:
                return ex with { Arg = TransformExpr(ex.Arg, mapping) };
            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = TransformExpr(ah.Event, mapping),
                    Handler = TransformExpr(ah.Handler, mapping),
                };
            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = TransformExpr(rh.Event, mapping),
                    Handler = TransformExpr(rh.Handler, mapping),
                };
            case WaitStmtAst ws:
                return ws with { Operand = TransformExpr(ws.Operand, mapping) };
            case LabelStmtAst lbl:
                return lbl.Inner is null
                    ? lbl
                    : lbl with { Inner = TransformStmtWithMapping(lbl.Inner, mapping, collectedLocalVars) };
            case BlockStmtAst b:
                return TransformBlockWithMapping(b, mapping, collectedLocalVars);
            default:
                return stmt;
        }
    }

    // ───────────── helpers ─────────────

    private static LiteralExprAst StringLit(SourceSpan span, string value)
        => new(span, "\"" + value + "\"", LiteralKind.String);
}

/// <summary>
/// Обходит модуль в поисках вызовов интринсиков с non-lambda вторым аргументом:
/// <c>Преобразовать(arr, f)</c> где <c>f</c> — переменная/параметр/вызов.
/// Такие вызовы требуют runtime-версию helper'а и, следовательно, диспетчер.
/// </summary>
internal static class RuntimeIntrinsicDetector
{
    public static IEnumerable<(MethodContext Context, CallExprAst Call)> Find(ModuleAst module)
    {
        foreach (var f in module.Declarations)
            foreach (var call in Walk(f.Body))
                yield return (f.Context, call);
        foreach (var call in Walk(module.TopLevelStatements))
            yield return (module.DefaultContext, call);
    }

    /// <summary>
    /// P4-19: обход дерева — через общий <see cref="AstQuery.ChildrenOf"/>
    /// (тот же, что у LSP), своих WalkStmt/WalkExpr больше нет. Раньше здесь
    /// был свой switch по всем видам операторов и выражений — и он
    /// разошёлся с остальными обходчиками (например, не заходил в `Выбор`).
    /// </summary>
    private static IEnumerable<CallExprAst> Walk(AstNode node)
    {
        if (node is CallExprAst c && IsRuntimeIntrinsicCall(c)) yield return c;
        foreach (var child in AstQuery.ChildrenOf(node))
            foreach (var inner in Walk(child))
                yield return inner;
    }

    private static bool IsRuntimeIntrinsicCall(CallExprAst c)
    {
        if (c.Target is not IdentifierExprAst id) return false;

        // Прямой вызов диспетчера (из RecordMethodCallDesugar для field-function)
        // требует диспетчер так же, как runtime-интринсик. Имя — базовое
        // (`__typedbsl_invoke`) либо контекстное (`__typedbsl_invoke_client`, ...).
        if (id.Name.Equals(GeneratedNames.Invoke, StringComparison.OrdinalIgnoreCase)
            || id.Name.StartsWith(GeneratedNames.Invoke + "_", StringComparison.OrdinalIgnoreCase))
            return true;

        if (!IntrinsicRegistry.TryGet(id.Name, out var kind)) return false;
        if (c.Arguments.Count < 2) return false;
        return c.Arguments[1] is not LambdaExprAst;
    }
}
