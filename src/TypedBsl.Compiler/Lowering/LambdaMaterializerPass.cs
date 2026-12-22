using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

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
        return new LambdaMaterializer(module, classification, context.DispatcherModuleName)
            .Run();
    }
}

/// <summary>
/// Материализует escape-лямбды.
///
/// Single-file / модуль формы (dispatcherModuleName == null):
///   __typedbsl_make_lambda_N(...) → Структура("Name, Cap0, ...", ...)
///   __typedbsl_lambda_N(caps, args) → тело
///   диспетчеры генерируются локально, per-context.
///
/// Runtime-режим для общих модулей (dispatcherModuleName != null):
///   __typedbsl_make_lambda_<Module>__N(...) Экспорт → 
///       Структура("Module, Name, Cap0, ...", "<Module>", "__typedbsl_lambda_<Module>__N", ...)
///   __typedbsl_lambda_<Module>__N(caps, args) Экспорт → тело
///   диспетчер НЕ генерируется — его соберёт RuntimeModuleGenerator.
/// </summary>
internal sealed class LambdaMaterializer
{
    private const int MaxLambdaParams = 5;
    private const int DispatcherArgSlots = 5;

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
        string? dispatcherModuleName)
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

        // Диспетчеры генерируются только в single-file / form режиме.
        // В runtime-режиме — собирает RuntimeModuleGenerator.
        if (!_runtimeMode)
        {
            var dispatcherContexts = new HashSet<MethodContext>();
            foreach (var m in _materialized) dispatcherContexts.Add(m.Context);
            foreach (var f in _module.Declarations)
                if (IsHof(f)) dispatcherContexts.Add(f.Context);
            foreach (var (ctx, _) in RuntimeIntrinsicDetector.Find(_module))
                dispatcherContexts.Add(ctx);

            foreach (var ctx in dispatcherContexts)
                newDecls.Add(GenerateDispatcher(ctx));
        }

        var lowered = _module with
        {
            Declarations = newDecls,
            TopLevelStatements = newTopLevel,
        };
        return new PassResult(lowered, _diagnostics.ToArray());
    }

    private static bool IsHof(FuncDeclAst f) => f.Params.Any(p => p.Type is FunctionTypeRef);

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
            if (lam.Params.Count > MaxLambdaParams)
            {
                _diagnostics.Add(new Diagnostic(lam.Span,
                    $"Лямбда с более чем {MaxLambdaParams} параметрами не поддерживается " +
                    "(ограничение диспетчера).", DiagnosticSeverity.Error));
                return lam;
            }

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
        if (_runtimeMode) keyParts.Add("Module");
        keyParts.Add("Name");
        if (syntheticCaptures.Count > 0)
        {
            var capKeys = Enumerable.Range(0, syntheticCaptures.Count).Select(i => $"Cap{i}");
            keyParts.AddRange(capKeys);
        }
        var keyList = string.Join(", ", keyParts);

        var makeArgs = new List<ExprAst?>
        {
            StringLit(lam.Span, keyList),
        };
        if (_runtimeMode)
            makeArgs.Add(StringLit(lam.Span, _module.ModuleName!));
        makeArgs.Add(StringLit(lam.Span, bodyName));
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

    // ───────────── dispatcher (только для non-runtime режима) ─────────────

    private FuncDeclAst GenerateDispatcher(MethodContext ctx)
    {
        var span = _module.Span;
        var lambdaVar = new IdentifierExprAst(span, GeneratedNames.LambdaVariable);
        var stmts = new List<StmtAst>();

        foreach (var m in _materialized.Where(x => x.Context == ctx))
        {
            var nameCheck = new BinaryExprAst(
                span,
                new MemberAccessExprAst(span, lambdaVar, "Name"),
                BinaryOp.Eq,
                StringLit(span, m.BodyName));

            var callArgs = new List<ExprAst?>();
            for (int i = 0; i < m.SyntheticCaptureNames.Count; i++)
                callArgs.Add(new MemberAccessExprAst(span, lambdaVar, $"Cap{i}"));
            for (int i = 0; i < m.SyntheticParamNames.Count; i++)
                callArgs.Add(new IdentifierExprAst(span, m.SyntheticParamNames[i]));

            var call = new CallExprAst(span,
                new IdentifierExprAst(span, m.BodyName), callArgs);

            if (m.IsProcedure)
            {
                // Void-лямбда: вызываем процедуру, возвращаем Неопределено.
                // Иначе в BSL `Возврат __typedbsl_lambda_0(__a_0);` даст ошибку
                // «обращение к процедуре как к функции» на этапе выполнения 1С.
                var callStmt = new CallStmtAst(span, call);
                var retUndef = new ReturnStmtAst(span,
                    new LiteralExprAst(span, null, LiteralKind.Undefined));

                stmts.Add(new IfStmtAst(
                    span, nameCheck,
                    new BlockStmtAst(span, new[] { (StmtAst)callStmt, (StmtAst)retUndef }),
                    Array.Empty<(ExprAst, BlockStmtAst)>(),
                    ElseBody: null));
            }
            else
            {
                var ret = new ReturnStmtAst(span, call);
                stmts.Add(new IfStmtAst(
                    span, nameCheck,
                    new BlockStmtAst(span, new[] { (StmtAst)ret }),
                    Array.Empty<(ExprAst, BlockStmtAst)>(),
                    ElseBody: null));
            }
        }

        var errorMessage = new CallExprAst(
            span,
            new IdentifierExprAst(span, "СтрШаблон"),
            new List<ExprAst?>
            {
                StringLit(span, "Неизвестная лямбда: %1"),
                new MemberAccessExprAst(span, lambdaVar, "Name"),
            });
        stmts.Add(new RaiseStmtAst(span, errorMessage));

        var dispatcherParams = new List<ParamAst>
        {
            new(span, GeneratedNames.LambdaVariable, null, null, ByVal: false),
        };
        for (int i = 0; i < DispatcherArgSlots; i++)
            dispatcherParams.Add(new ParamAst(span, $"{GeneratedNames.ArgParamPrefix}{i}", null,
                new LiteralExprAst(span, null, LiteralKind.Undefined), ByVal: false));

        return new FuncDeclAst(
            span,
            ctx.DispatcherName(),
            dispatcherParams,
            Array.Empty<VarDeclAst>(), ReturnType: null,
            Body: new BlockStmtAst(span, stmts),
            IsFunction: true, IsExport: false, IsAsync: false,
            CompilerDirectives: Array.Empty<string>(), Context: ctx);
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
            foreach (var c in WalkBlock(f.Body, f.Context))
                yield return (f.Context, c);
        foreach (var c in WalkBlock(module.TopLevelStatements, module.DefaultContext))
            yield return (module.DefaultContext, c);
    }

    private static IEnumerable<CallExprAst> WalkBlock(BlockStmtAst block, MethodContext ctx)
    {
        foreach (var s in block.Statements)
            foreach (var c in WalkStmt(s, ctx))
                yield return c;
    }

    private static IEnumerable<CallExprAst> WalkStmt(StmtAst stmt, MethodContext ctx)
    {
        switch (stmt)
        {
            case AssignmentStmtAst a:
                foreach (var c in WalkExpr(a.Target, ctx)) yield return c;
                foreach (var c in WalkExpr(a.Value, ctx)) yield return c;
                break;
            case CallStmtAst cs:
                foreach (var c in WalkExpr(cs.Call, ctx)) yield return c;
                break;
            case ReturnStmtAst r:
                if (r.Value is not null)
                    foreach (var c in WalkExpr(r.Value, ctx)) yield return c;
                break;
            case IfStmtAst i:
                foreach (var c in WalkExpr(i.Condition, ctx)) yield return c;
                foreach (var c in WalkBlock(i.ThenBody, ctx)) yield return c;
                foreach (var (cond, body) in i.ElseIfs)
                {
                    foreach (var c in WalkExpr(cond, ctx)) yield return c;
                    foreach (var c in WalkBlock(body, ctx)) yield return c;
                }
                if (i.ElseBody is not null)
                    foreach (var c in WalkBlock(i.ElseBody, ctx)) yield return c;
                break;
            case WhileStmtAst w:
                foreach (var c in WalkExpr(w.Condition, ctx)) yield return c;
                foreach (var c in WalkBlock(w.Body, ctx)) yield return c;
                break;
            case ForStmtAst fo:
                foreach (var c in WalkExpr(fo.From, ctx)) yield return c;
                foreach (var c in WalkExpr(fo.To, ctx)) yield return c;
                foreach (var c in WalkBlock(fo.Body, ctx)) yield return c;
                break;
            case ForEachStmtAst fe:
                foreach (var c in WalkExpr(fe.In, ctx)) yield return c;
                foreach (var c in WalkBlock(fe.Body, ctx)) yield return c;
                break;
            case TryStmtAst t:
                foreach (var c in WalkBlock(t.TryBody, ctx)) yield return c;
                foreach (var c in WalkBlock(t.ExceptBody, ctx)) yield return c;
                break;
            case RaiseStmtAst ra:
                if (ra.Value is not null)
                    foreach (var c in WalkExpr(ra.Value, ctx)) yield return c;
                break;
            case ExecuteStmtAst ex:
                foreach (var c in WalkExpr(ex.Arg, ctx)) yield return c;
                break;
            case WaitStmtAst ws:
                foreach (var c in WalkExpr(ws.Operand, ctx)) yield return c;
                break;
            case LabelStmtAst lbl:
                if (lbl.Inner is not null)
                    foreach (var c in WalkStmt(lbl.Inner, ctx)) yield return c;
                break;
            case BlockStmtAst b:
                foreach (var c in WalkBlock(b, ctx)) yield return c;
                break;
        }
    }

    private static IEnumerable<CallExprAst> WalkExpr(ExprAst expr, MethodContext ctx)
    {
        switch (expr)
        {
            case CallExprAst c:
                if (IsRuntimeIntrinsicCall(c)) yield return c;
                foreach (var inner in WalkExpr(c.Target, ctx)) yield return inner;
                foreach (var a in c.Arguments)
                    if (a is not null)
                        foreach (var inner in WalkExpr(a, ctx)) yield return inner;
                break;
            case MemberAccessExprAst m:
                foreach (var inner in WalkExpr(m.Target, ctx)) yield return inner;
                break;
            case IndexAccessExprAst ix:
                foreach (var inner in WalkExpr(ix.Target, ctx)) yield return inner;
                foreach (var inner in WalkExpr(ix.Index, ctx)) yield return inner;
                break;
            case BinaryExprAst b:
                foreach (var inner in WalkExpr(b.Left, ctx)) yield return inner;
                foreach (var inner in WalkExpr(b.Right, ctx)) yield return inner;
                break;
            case UnaryExprAst u:
                foreach (var inner in WalkExpr(u.Operand, ctx)) yield return inner;
                break;
            case TernaryExprAst t:
                foreach (var inner in WalkExpr(t.Condition, ctx)) yield return inner;
                foreach (var inner in WalkExpr(t.Then, ctx)) yield return inner;
                foreach (var inner in WalkExpr(t.Else, ctx)) yield return inner;
                break;
            case NewExprAst n:
                if (n.TypeExpr is not null)
                    foreach (var inner in WalkExpr(n.TypeExpr, ctx)) yield return inner;
                foreach (var a in n.Arguments)
                    if (a is not null)
                        foreach (var inner in WalkExpr(a, ctx)) yield return inner;
                break;
            case WaitExprAst w:
                foreach (var inner in WalkExpr(w.Operand, ctx)) yield return inner;
                break;
            case LambdaExprAst lam:
                foreach (var inner in WalkExpr(lam.Body, ctx)) yield return inner;
                break;
        }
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
