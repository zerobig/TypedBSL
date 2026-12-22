using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// Переписывает вызовы членов Record'ов:
///
///   p.Method(args)  →  __typedbsl_record_<R>_<M>(p, args)     (метод)
///   p.FieldFn(args) →  __typedbsl_invoke(p.FieldFn, args)      (поле-функция)
///
/// Методы record'ов в client-контексте (&amp;НаКлиенте, &amp;НаКлиентеНаСервереБезКонтекста)
/// пока не поддерживаются — helper'ы методов эмитятся в server-контексте
/// (moduleDefault), клиент их не видит. Диагностика — error.
///
/// P2-5: вызов диспетчера лямбд адресуется по режиму сборки. В runtime-режиме
/// общих модулей (DispatcherModuleName != null) —
/// <c>__typedbsl_runtime_server.__typedbsl_invoke</c>: своего диспетчера у
/// модуля нет. В single-file / модуле формы — локальный диспетчер контекста
/// (<c>__typedbsl_invoke</c>, <c>__typedbsl_invoke_client</c>, ...).
///
/// Идёт после SemanticAnalyze: типы уже известны, вызовы зарегистрированы
/// в <see cref="SemanticAnalyzer.RecordMethodCalls"/>.
/// </summary>
public sealed class RecordMethodCallDesugarPass : IAstPass
{
    public string Name => "Record Method Call Desugar";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var calls = context.Get<List<RecordMethodCallInfo>>();
        if (calls is null || calls.Count == 0)
            return new PassResult(module, Array.Empty<Diagnostic>());

        var map = new Dictionary<SourceSpan, RecordMethodCallInfo>();
        foreach (var c in calls) map[c.Span] = c;

        var rewriter = new Rewriter(map, module.ModuleName, context.DispatcherModuleName);
        var newDecls = new List<FuncDeclAst>(module.Declarations.Count);
        foreach (var f in module.Declarations)
            newDecls.Add(rewriter.RewriteFunction(f));

        var newTop = rewriter.RewriteTopLevel(module.TopLevelStatements, module.DefaultContext);

        return new PassResult(module with
        {
            Declarations = newDecls,
            TopLevelStatements = newTop,
        }, rewriter.Diagnostics);
    }

    // ───────────── rewriter ─────────────

    private sealed class Rewriter
    {
        private readonly IReadOnlyDictionary<SourceSpan, RecordMethodCallInfo> _map;
        private readonly List<Diagnostic> _diagnostics = new();
        private MethodContext _currentContext = MethodContext.Server;

        private readonly string? _currentModuleName;

        /// <summary>Имя runtime-модуля-диспетчера; null — single-file / форма.</summary>
        private readonly string? _dispatcherModuleName;

        public Rewriter(
            IReadOnlyDictionary<SourceSpan, RecordMethodCallInfo> map,
            string? currentModuleName,
            string? dispatcherModuleName)
        {
            _map = map;
            _currentModuleName = currentModuleName;
            _dispatcherModuleName = dispatcherModuleName;
        }

        public IReadOnlyList<Diagnostic> Diagnostics => _diagnostics;

        public FuncDeclAst RewriteFunction(FuncDeclAst f)
        {
            var saved = _currentContext;
            _currentContext = f.Context;
            try
            {
                return f with { Body = RewriteBlock(f.Body) };
            }
            finally
            {
                _currentContext = saved;
            }
        }

        public BlockStmtAst RewriteTopLevel(BlockStmtAst block, MethodContext ctx)
        {
            var saved = _currentContext;
            _currentContext = ctx;
            try
            {
                return RewriteBlock(block);
            }
            finally
            {
                _currentContext = saved;
            }
        }

        // ───────────── statements ─────────────

        private BlockStmtAst RewriteBlock(BlockStmtAst block)
        {
            var stmts = new List<StmtAst>(block.Statements.Count);
            foreach (var s in block.Statements) stmts.Add(RewriteStmt(s));
            return block with { Statements = stmts };
        }

        private StmtAst RewriteStmt(StmtAst stmt)
        {
            switch (stmt)
            {
                case AssignmentStmtAst a:
                    return a with
                    {
                        Target = RewriteExpr(a.Target),
                        Value = RewriteExpr(a.Value),
                    };
                case CallStmtAst c:
                    return c with { Call = (CallExprAst)RewriteExpr(c.Call) };
                case ReturnStmtAst r:
                    return r with { Value = r.Value is null ? null : RewriteExpr(r.Value) };
                case IfStmtAst i:
                    {
                        var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                        foreach (var (cond, body) in i.ElseIfs)
                            newElseIfs.Add((RewriteExpr(cond), RewriteBlock(body)));
                        return i with
                        {
                            Condition = RewriteExpr(i.Condition),
                            ThenBody = RewriteBlock(i.ThenBody),
                            ElseIfs = newElseIfs,
                            ElseBody = i.ElseBody is null ? null : RewriteBlock(i.ElseBody),
                        };
                    }
                case WhileStmtAst w:
                    return w with
                    {
                        Condition = RewriteExpr(w.Condition),
                        Body = RewriteBlock(w.Body),
                    };
                case ForStmtAst f:
                    return f with
                    {
                        From = RewriteExpr(f.From),
                        To = RewriteExpr(f.To),
                        Body = RewriteBlock(f.Body),
                    };
                case ForEachStmtAst fe:
                    return fe with
                    {
                        In = RewriteExpr(fe.In),
                        Body = RewriteBlock(fe.Body),
                    };
                case TryStmtAst t:
                    return t with
                    {
                        TryBody = RewriteBlock(t.TryBody),
                        ExceptBody = RewriteBlock(t.ExceptBody),
                    };
                case RaiseStmtAst ra:
                    return ra with { Value = ra.Value is null ? null : RewriteExpr(ra.Value) };
                case ExecuteStmtAst ex:
                    return ex with { Arg = RewriteExpr(ex.Arg) };
                case AddHandlerStmtAst ah:
                    return ah with
                    {
                        Event = RewriteExpr(ah.Event),
                        Handler = RewriteExpr(ah.Handler),
                    };
                case RemoveHandlerStmtAst rh:
                    return rh with
                    {
                        Event = RewriteExpr(rh.Event),
                        Handler = RewriteExpr(rh.Handler),
                    };
                case WaitStmtAst ws:
                    return ws with { Operand = RewriteExpr(ws.Operand) };
                case LabelStmtAst lbl:
                    return lbl.Inner is null ? lbl : lbl with { Inner = RewriteStmt(lbl.Inner) };
                case BlockStmtAst b:
                    return RewriteBlock(b);
                default:
                    return stmt;
            }
        }

        // ───────────── expressions ─────────────

        private ExprAst RewriteExpr(ExprAst expr)
        {
            switch (expr)
            {
                case LiteralExprAst:
                case IdentifierExprAst:
                    return expr;

                case MemberAccessExprAst m:
                    return m with { Target = RewriteExpr(m.Target) };
                case IndexAccessExprAst ix:
                    return ix with
                    {
                        Target = RewriteExpr(ix.Target),
                        Index = RewriteExpr(ix.Index),
                    };
                case BinaryExprAst b:
                    return b with
                    {
                        Left = RewriteExpr(b.Left),
                        Right = RewriteExpr(b.Right),
                    };
                case UnaryExprAst u:
                    return u with { Operand = RewriteExpr(u.Operand) };
                case TernaryExprAst t:
                    return t with
                    {
                        Condition = RewriteExpr(t.Condition),
                        Then = RewriteExpr(t.Then),
                        Else = RewriteExpr(t.Else),
                    };
                case NewExprAst n:
                    return n with
                    {
                        TypeExpr = n.TypeExpr is null ? null : RewriteExpr(n.TypeExpr),
                        Arguments = n.Arguments
                            .Select(a => a is null ? null : RewriteExpr(a))
                            .ToList(),
                    };
                case WaitExprAst w:
                    return w with { Operand = RewriteExpr(w.Operand) };
                case LambdaExprAst lam:
                    return lam with
                    {
                        Body = RewriteExpr(lam.Body),
                        BlockBody = lam.BlockBody is null ? null : RewriteBlock(lam.BlockBody),
                    };
                case ArrayLiteralExprAst arr:
                    return arr with
                    {
                        Elements = arr.Elements
                            .Select(el => el with { Value = RewriteExpr(el.Value) })
                            .ToList(),
                    };
                case StructLiteralExprAst s:
                    return s with
                    {
                        Fields = s.Fields.Select(RewriteStructField).ToList(),
                    };
                case CallExprAst c:
                    return RewriteCall(c);
                default:
                    return expr;
            }
        }

        private StructFieldAst RewriteStructField(StructFieldAst field)
            => field switch
            {
                NamedStructFieldAst nf => nf with { Value = RewriteExpr(nf.Value) },
                SpreadStructFieldAst sf => sf with { Value = RewriteExpr(sf.Value) },
                _ => field,
            };

        private ExprAst RewriteCall(CallExprAst c)
        {
            if (_map.TryGetValue(c.Span, out var info)
                && c.Target is MemberAccessExprAst m)
            {
                // Методы record'ов в client-контексте пока не поддерживаются
                if (!info.IsFieldFunction && IsClientContext(_currentContext))
                {
                    _diagnostics.Add(new Diagnostic(c.Span,
                        $"Методы Record в клиентском контексте пока не поддерживаются " +
                        $"('{info.RecordName}.{info.MemberName}'). " +
                        "Перенесите вызов в серверную функцию или используйте поле-функцию.",
                        DiagnosticSeverity.Error));
                    return c;
                }

                // Поле-функция: H.F(args) → __typedbsl_invoke(H.F, args)
                if (info.IsFieldFunction)
                {
                    var fnExpr = RewriteExpr(m);
                    var invokeArgs = new List<ExprAst?> { fnExpr };
                    foreach (var a in c.Arguments)
                        invokeArgs.Add(a is null ? null : RewriteExpr(a));
                    return new CallExprAst(c.Span,
                        MakeInvokeTarget(c.Span, _dispatcherModuleName, _currentContext),
                        invokeArgs);
                }

                // Метод record'а
                var helperTarget = MakeMethodHelperTarget(c.Span, info, _currentModuleName);
                var newArgs = new List<ExprAst?> { RewriteExpr(m.Target) };
                foreach (var a in c.Arguments)
                    newArgs.Add(a is null ? null : RewriteExpr(a));
                return new CallExprAst(c.Span, helperTarget, newArgs);
            }

            return c with
            {
                Target = RewriteExpr(c.Target),
                Arguments = c.Arguments
                    .Select(a => a is null ? null : RewriteExpr(a))
                    .ToList(),
            };
        }

        private static ExprAst MakeInvokeTarget(
            SourceSpan span, string? dispatcherModuleName, MethodContext ctx)
            => dispatcherModuleName is not null
                ? new MemberAccessExprAst(span,
                    new IdentifierExprAst(span, dispatcherModuleName),
                    GeneratedNames.Invoke)
                : new IdentifierExprAst(span, ctx.DispatcherName());

        private static ExprAst MakeMethodHelperTarget(
            SourceSpan span, RecordMethodCallInfo info, string? currentModuleName)
        {
            var recordName = info.RecordName;
            var dot = recordName.LastIndexOf('.');
            var shortName = dot > 0 ? recordName[(dot + 1)..] : recordName;
            var targetModule = dot > 0 ? recordName[..dot] : null;
            var helperShort = GeneratedNames.RecordMethodHelperName(shortName, info.MemberName);

            if (targetModule is not null
                && !targetModule.Equals(currentModuleName, StringComparison.OrdinalIgnoreCase))
            {
                // Cross-module: A.__typedbsl_record_Point_Sum(p)
                return new MemberAccessExprAst(span,
                    new IdentifierExprAst(span, targetModule),
                    helperShort);
            }

            return new IdentifierExprAst(span, helperShort);
        }

        private static bool IsClientContext(MethodContext ctx)
            => ctx is MethodContext.Client or MethodContext.ClientOnServerNoContext;
    }
}
