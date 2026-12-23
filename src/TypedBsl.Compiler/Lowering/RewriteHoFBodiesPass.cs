using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Lowering;

public sealed class RewriteHoFBodiesPass : ILoweringPass
{
    public string Name => "Rewrite HoF Bodies";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var classification = context.Get<LambdaClassification>()
            ?? throw new InvalidOperationException(
                "RewriteHoFBodiesPass requires LambdaClassification. " +
                "Ensure EscapeAnalysisPass runs before.");

        var rewriter = new HoFBodyRewriter(
            classification, context.DispatcherModuleName, context.Get<SemanticAnalyzer>());
        return rewriter.Run(module);
    }
}

/// <summary>
/// Переписывает вызовы функциональных значений в телах функций и top-level:
///   Ф(X)  →  __typedbsl_invoke(Ф, X)
///
/// «Функциональное значение» — параметр/локальная/модульная переменная
/// функционального типа, ЛИБО локальная переменная, которой в теле была
/// присвоена escape-лямбда (набор таких имён приходит из
/// <see cref="LambdaClassification.EscapeAssignedLocals"/> — снят с исходного AST
/// до того, как <c>LambdaMaterializer</c> заменил лямбду на вызов make-функции).
/// </summary>
internal sealed class HoFBodyRewriter
{
    private const string InvokeMethodName = GeneratedNames.Invoke;
    private const int MaxInvokeArgs = 5;

    private readonly LambdaClassification _classification;
    private readonly string? _dispatcherModuleName;
    private readonly SemanticAnalyzer? _analyzer;
    private readonly List<Diagnostic> _diagnostics = new();
    private string _currentInvokeTarget = InvokeMethodName;

    public HoFBodyRewriter(
        LambdaClassification classification,
        string? dispatcherModuleName,
        SemanticAnalyzer? analyzer = null)
    {
        _classification = classification;
        _dispatcherModuleName = dispatcherModuleName;
        _analyzer = analyzer;
    }

    public PassResult Run(ModuleAst module)
    {
        var moduleFunctional = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in module.Variables)
            if (v.Type is FunctionTypeRef) moduleFunctional.Add(v.Name);

        var newDecls = new List<FuncDeclAst>(module.Declarations.Count);
        foreach (var f in module.Declarations)
            newDecls.Add(RewriteFunction(f, moduleFunctional));

        var topLevelFunctional = new HashSet<string>(moduleFunctional, StringComparer.OrdinalIgnoreCase);
        foreach (var n in _classification.EscapeAssignedLocals(module.Span))
            topLevelFunctional.Add(n);

        var saved = _currentInvokeTarget;
        _currentInvokeTarget = ResolveInvokeTarget(module.DefaultContext);
        var newTopLevel = RewriteBlock(module.TopLevelStatements, topLevelFunctional);
        _currentInvokeTarget = saved;

        return new PassResult(module with
        {
            Declarations = newDecls,
            TopLevelStatements = newTopLevel,
        }, _diagnostics.ToArray());
    }

    private FuncDeclAst RewriteFunction(FuncDeclAst f, IReadOnlySet<string> moduleFunctional)
    {
        var functional = new HashSet<string>(moduleFunctional, StringComparer.OrdinalIgnoreCase);
        foreach (var p in f.Params)
            if (p.Type is FunctionTypeRef) functional.Add(p.Name);
        foreach (var v in f.LocalVars)
            if (v.Type is FunctionTypeRef) functional.Add(v.Name);

        foreach (var n in _classification.EscapeAssignedLocals(f.Span))
            functional.Add(n);

        // R1: без семантики (analyzer == null) при пустом наборе имён идти некуда;
        // с семантикой обходим тело всегда — вызов значения мог получить тип
        // выведением (`Ф = А[0]; Ф(5)`), а не аннотацией.
        if (functional.Count == 0 && _analyzer is null) return f;

        var saved = _currentInvokeTarget;
        _currentInvokeTarget = ResolveInvokeTarget(f.Context);
        try
        {
            return f with { Body = RewriteBlock(f.Body, functional) };
        }
        finally
        {
            _currentInvokeTarget = saved;
        }
    }

    /// <summary>
    /// В runtime-режиме — <c>{Module}__typedbsl_invoke</c> (без context-суффикса,
    /// runtime-модуль один на контекст). Иначе — per-context диспетчер.
    /// </summary>
    private string ResolveInvokeTarget(MethodContext ctx)
        => _dispatcherModuleName is not null
            ? InvokeMethodName   // реальное использование через MakeInvokeTarget
            : ctx.DispatcherName();

    // ───────────── statements ─────────────

    private BlockStmtAst RewriteBlock(BlockStmtAst block, IReadOnlySet<string> functional)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements)
            stmts.Add(RewriteStmt(s, functional));
        return block with { Statements = stmts };
    }

    private StmtAst RewriteStmt(StmtAst stmt, IReadOnlySet<string> functional)
    {
        switch (stmt)
        {
            case AssignmentStmtAst a:
                return a with
                {
                    Target = RewriteExpr(a.Target, functional),
                    Value = RewriteExpr(a.Value, functional),
                };
            case CallStmtAst c:
                return c with { Call = (CallExprAst)RewriteExpr(c.Call, functional) };
            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : RewriteExpr(r.Value, functional) };
            case IfStmtAst i:
                {
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (cond, body) in i.ElseIfs)
                        newElseIfs.Add((RewriteExpr(cond, functional), RewriteBlock(body, functional)));
                    return i with
                    {
                        Condition = RewriteExpr(i.Condition, functional),
                        ThenBody = RewriteBlock(i.ThenBody, functional),
                        ElseIfs = newElseIfs,
                        ElseBody = i.ElseBody is null ? null : RewriteBlock(i.ElseBody, functional),
                    };
                }
            case WhileStmtAst w:
                return w with
                {
                    Condition = RewriteExpr(w.Condition, functional),
                    Body = RewriteBlock(w.Body, functional),
                };
            case ForStmtAst f:
                return f with
                {
                    From = RewriteExpr(f.From, functional),
                    To = RewriteExpr(f.To, functional),
                    Body = RewriteBlock(f.Body, functional),
                };
            case ForEachStmtAst fe:
                return fe with
                {
                    In = RewriteExpr(fe.In, functional),
                    Body = RewriteBlock(fe.Body, functional),
                };
            case TryStmtAst t:
                return t with
                {
                    TryBody = RewriteBlock(t.TryBody, functional),
                    ExceptBody = RewriteBlock(t.ExceptBody, functional),
                };
            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : RewriteExpr(ra.Value, functional) };
            case ExecuteStmtAst ex:
                return ex with { Arg = RewriteExpr(ex.Arg, functional) };
            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = RewriteExpr(ah.Event, functional),
                    Handler = RewriteExpr(ah.Handler, functional),
                };
            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = RewriteExpr(rh.Event, functional),
                    Handler = RewriteExpr(rh.Handler, functional),
                };
            case WaitStmtAst ws:
                return ws with { Operand = RewriteExpr(ws.Operand, functional) };
            case LabelStmtAst lbl:
                return lbl.Inner is null ? lbl : lbl with { Inner = RewriteStmt(lbl.Inner, functional) };
            case BlockStmtAst b:
                return RewriteBlock(b, functional);
            default:
                return stmt;
        }
    }

    // ───────────── expressions ─────────────

    private ExprAst RewriteExpr(ExprAst expr, IReadOnlySet<string> functional)
    {
        switch (expr)
        {
            case LiteralExprAst:
            case IdentifierExprAst:
                return expr;

            case MemberAccessExprAst m:
                return m with { Target = RewriteExpr(m.Target, functional) };
            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = RewriteExpr(ix.Target, functional),
                    Index = RewriteExpr(ix.Index, functional),
                };
            case BinaryExprAst b:
                return b with
                {
                    Left = RewriteExpr(b.Left, functional),
                    Right = RewriteExpr(b.Right, functional),
                };
            case UnaryExprAst u:
                return u with { Operand = RewriteExpr(u.Operand, functional) };
            case TernaryExprAst t:
                return t with
                {
                    Condition = RewriteExpr(t.Condition, functional),
                    Then = RewriteExpr(t.Then, functional),
                    Else = RewriteExpr(t.Else, functional),
                };
            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : RewriteExpr(n.TypeExpr, functional),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : RewriteExpr(a, functional))
                        .ToList(),
                };
            case WaitExprAst w:
                return w with { Operand = RewriteExpr(w.Operand, functional) };
            case LambdaExprAst lam:
                return lam;
            case CallExprAst c:
                return RewriteCall(c, functional);
            default:
                return expr;
        }
    }

    private ExprAst RewriteCall(CallExprAst c, IReadOnlySet<string> functional)
    {
        // Рекурсивный invoke — не трогаем
        if (c.Target is IdentifierExprAst invokeId
            && invokeId.Name.StartsWith(InvokeMethodName, StringComparison.OrdinalIgnoreCase))
        {
            return c with
            {
                Arguments = c.Arguments
                    .Select(a => a is null ? null : RewriteExpr(a, functional))
                    .ToList(),
            };
        }
        // Также не трогаем module.__typedbsl_invoke, если уже развёрнут
        if (c.Target is MemberAccessExprAst ma
            && ma.Member.StartsWith(InvokeMethodName, StringComparison.OrdinalIgnoreCase))
        {
            return c with
            {
                Arguments = c.Arguments
                    .Select(a => a is null ? null : RewriteExpr(a, functional))
                    .ToList(),
            };
        }

        // R1: цель вызова — либо имя из «функциональных» имён функции (аннотация
        // `FunctionTypeRef`, escape-присваивание, синтетический захват __cap_N),
        // либо идентификатор, который семантика разрешила как значение
        // функционального типа. Второе закрывает выведенные типы:
        // `Ф = А[0]; Ф(5)`, `В = Обернуть(...); В(5)`, `Ф = Фабрика<T>(5); Ф()`.
        if (c.Target is IdentifierExprAst targetId
            && (functional.Contains(targetId.Name)
                || (_analyzer?.IsFunctionalCallTarget(targetId.Span) ?? false)))
        {
            if (c.Arguments.Count > MaxInvokeArgs)
            {
                _diagnostics.Add(new Diagnostic(c.Span,
                    $"Вызов функционального значения '{targetId.Name}' с более чем " +
                    $"{MaxInvokeArgs} аргументами не поддерживается (ограничение диспетчера).",
                    DiagnosticSeverity.Error));
                return c;
            }

            var newArgs = new List<ExprAst?> { targetId };
            foreach (var a in c.Arguments)
                newArgs.Add(a is null ? null : RewriteExpr(a, functional));

            return new CallExprAst(c.Span, MakeInvokeTarget(c.Span), newArgs);
        }

        return c with
        {
            Target = RewriteExpr(c.Target, functional),
            Arguments = c.Arguments
                .Select(a => a is null ? null : RewriteExpr(a, functional))
                .ToList(),
        };
    }

    private ExprAst MakeInvokeTarget(SourceSpan span)
        => _dispatcherModuleName is not null
            ? new MemberAccessExprAst(span,
                new IdentifierExprAst(span, _dispatcherModuleName),
                InvokeMethodName)
            : (ExprAst)new IdentifierExprAst(span, _currentInvokeTarget);
}
