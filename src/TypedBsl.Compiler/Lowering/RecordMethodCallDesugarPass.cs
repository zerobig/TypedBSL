using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// Переписывает вызовы членов Record'ов:
///
///   p.Method(args)  →  __typedbsl_record_<R>_<M>(p, args)     (метод)
///   p.FieldFn(args) →  __typedbsl_invoke_<N>(p.FieldFn, args)  (поле-функция)
///
/// Методы record'ов в client-контексте (&amp;НаКлиенте, &amp;НаКлиентеНаСервереБезКонтекста)
/// пока не поддерживаются — helper'ы методов эмитятся в server-контексте
/// (moduleDefault), клиент их не видит. Диагностика — error.
///
/// P2-5: вызов диспетчера лямбд адресуется по режиму сборки. В runtime-режиме
/// общих модулей (DispatcherModuleName != null) —
/// <c>__typedbsl_runtime_server_&lt;проект&gt;.__typedbsl_invoke_&lt;N&gt;</c>: своего диспетчера у
/// модуля нет. В single-file / модуле формы — локальный диспетчер контекста
/// (<c>__typedbsl_invoke_1</c>, <c>__typedbsl_invoke_1_client</c>, ...), где N —
/// число аргументов вызова.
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

        var rewriter = new Rewriter(map, module.ModuleName, context.DispatcherModuleName, module.Declarations);
        var newDecls = new List<FuncDeclAst>(module.Declarations.Count);
        foreach (var f in module.Declarations)
            newDecls.Add(rewriter.RewriteFunction(f));

        var newTop = rewriter.RewriteTopLevel(module.TopLevelStatements, module.DefaultContext);

        // R5: клиентские варианты helper'ов методов (создаются по требованию —
        // для каждого метода, вызванного из клиентского контекста). Копии
        // строятся из УЖЕ развёрнутых helper'ов (после переписывания вызовов).
        rewriter.RefreshMethodHelpers(newDecls);
        newDecls.AddRange(rewriter.GenerateClientHelpers());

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

        /// <summary>Серверные helper'ы методов модуля: имя → декларация.</summary>
        private readonly Dictionary<string, FuncDeclAst> _methodHelpers = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Очередь на клонирование: имя клиентской копии → (имя серверного helper'а,
        /// контекст). Декларация серверного helper'а берётся в момент генерации —
        /// уже развёрнутая (после переписывания вызовов).
        /// </summary>
        private readonly Dictionary<string, (string ServerName, MethodContext Ctx)> _pendingClientHelpers
            = new(StringComparer.OrdinalIgnoreCase);

        public Rewriter(
            IReadOnlyDictionary<SourceSpan, RecordMethodCallInfo> map,
            string? currentModuleName,
            string? dispatcherModuleName,
            IReadOnlyList<FuncDeclAst> declarations)
        {
            _map = map;
            _currentModuleName = currentModuleName;
            _dispatcherModuleName = dispatcherModuleName;
            foreach (var d in declarations) _methodHelpers[d.Name] = d;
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
                // R5: метод record'а в клиентском контексте вызывается через
                // клиентский вариант helper'а (как конструктор — `…_client`).
                // Чужой модуль в клиенте не поддержан: его helper'ы эмитятся
                // в модуле-владельце, копию там сделать нечем.
                if (!info.IsFieldFunction && IsClientContext(_currentContext)
                    && IsCrossModule(info.RecordName))
                {
                    _diagnostics.Add(new Diagnostic(c.Span,
                        $"Метод Record чужого модуля в клиентском контексте пока не поддерживается " +
                        $"('{info.RecordName}.{info.MemberName}'). " +
                        "Перенесите вызов в серверную функцию или используйте поле-функцию.",
                        DiagnosticSeverity.Error, DiagnosticCodes.UnsupportedFeature));
                    return c;
                }

                // Поле-функция: H.F(args) → __typedbsl_invoke_<N>(H.F, args)
                if (info.IsFieldFunction)
                {
                    var fnExpr = RewriteExpr(m);
                    var invokeArgs = new List<ExprAst?> { fnExpr };
                    foreach (var a in c.Arguments)
                        invokeArgs.Add(a is null ? null : RewriteExpr(a));
                    return new CallExprAst(c.Span,
                        MakeInvokeTarget(c.Span, _dispatcherModuleName, _currentContext,
                            c.Arguments.Count),
                        invokeArgs);
                }

                // Метод record'а
                var helperTarget = MakeMethodHelperTarget(c.Span, info);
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
            SourceSpan span, string? dispatcherModuleName, MethodContext ctx, int argCount)
            => dispatcherModuleName is not null
                ? new MemberAccessExprAst(span,
                    new IdentifierExprAst(span, dispatcherModuleName),
                    GeneratedNames.InvokeName(argCount))
                : new IdentifierExprAst(span, ctx.DispatcherName(argCount));

        private ExprAst MakeMethodHelperTarget(SourceSpan span, RecordMethodCallInfo info)
        {
            var recordName = info.RecordName;
            var dot = recordName.LastIndexOf('.');
            var shortName = dot > 0 ? recordName[(dot + 1)..] : recordName;
            var targetModule = dot > 0 ? recordName[..dot] : null;

            // R5: клиентский контекст → клиентский вариант helper'а.
            var suffix = IsClientContext(_currentContext) ? _currentContext.Suffix() : "";
            var helperShort = GeneratedNames.RecordMethodHelperName(shortName, info.MemberName, suffix);

            if (targetModule is not null
                && !targetModule.Equals(_currentModuleName, StringComparison.OrdinalIgnoreCase))
            {
                // Cross-module: A.__typedbsl_record_Point_Sum(p)
                return new MemberAccessExprAst(span,
                    new IdentifierExprAst(span, targetModule),
                    helperShort);
            }

            if (suffix.Length > 0)
                RegisterClientHelper(shortName, info.MemberName, helperShort);

            return new IdentifierExprAst(span, helperShort);
        }

        private bool IsCrossModule(string recordName)
        {
            var dot = recordName.LastIndexOf('.');
            if (dot <= 0) return false;
            var targetModule = recordName[..dot];
            return !targetModule.Equals(_currentModuleName, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Регистрирует необходимость клиентской копии helper'а метода. Копия
        /// собирается в <see cref="GenerateClientHelpers"/> из серверной
        /// декларации (тело уже развёрнуто: `this` → `__this`, вызовы методов и
        /// полей-функций переписаны).
        /// </summary>
        private void RegisterClientHelper(string shortRecordName, string memberName, string clientHelperName)
        {
            var serverName = GeneratedNames.RecordMethodHelperName(shortRecordName, memberName);
            if (_pendingClientHelpers.ContainsKey(clientHelperName)) return;
            if (!_methodHelpers.ContainsKey(serverName)) return;
            _pendingClientHelpers[clientHelperName] = (serverName, _currentContext);
        }

        /// <summary>
        /// Создаёт клиентские варианты helper'ов методов. Вложенные вызовы других
        /// методов record'а внутри копии тоже переводятся на клиентские варианты
        /// (транзитивно — до неподвижной точки).
        /// </summary>
        /// <summary>
        /// Обновляет таблицу helper'ов методов развёрнутыми декларациями
        /// (вызовы внутри тел уже переписаны) — из них строятся клиентские копии.
        /// </summary>
        public void RefreshMethodHelpers(IReadOnlyList<FuncDeclAst> declarations)
        {
            _methodHelpers.Clear();
            foreach (var d in declarations) _methodHelpers[d.Name] = d;
        }

        /// <summary>
        /// Создаёт клиентские варианты helper'ов методов. Вложенные вызовы других
        /// методов record'а внутри копии тоже переводятся на клиентские варианты
        /// (транзитивно — до неподвижной точки).
        /// </summary>
        public IReadOnlyList<FuncDeclAst> GenerateClientHelpers()
        {
            var result = new List<FuncDeclAst>();
            var produced = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            while (true)
            {
                var next = _pendingClientHelpers
                    .Where(kv => !produced.Contains(kv.Key))
                    .Select(kv => (ClientName: kv.Key, kv.Value.ServerName, kv.Value.Ctx))
                    .ToList();
                if (next.Count == 0) break;

                foreach (var (clientName, serverName, ctx) in next)
                {
                    produced.Add(clientName);
                    if (!_methodHelpers.TryGetValue(serverName, out var source)) continue;
                    var renamedBody = MethodHelperRenamer.Rename(
                        source.Body, ctx, _methodHelpers, RegisterClientHelperFromClone);

                    result.Add(source with
                    {
                        Name = clientName,
                        Context = ctx,
                        Body = renamedBody,
                        CompilerDirectives = Array.Empty<string>(),
                    });
                }
            }
            return result;
        }

        /// <summary>Регистрация из клона: helper модуля → его клиентская копия.</summary>
        private void RegisterClientHelperFromClone(
            FuncDeclAst serverHelper, MethodContext ctx, string clientName)
        {
            if (_pendingClientHelpers.ContainsKey(clientName)) return;
            _pendingClientHelpers[clientName] = (serverHelper.Name, ctx);
        }

        private static bool IsClientContext(MethodContext ctx)
            => ctx is MethodContext.Client or MethodContext.ClientOnServerNoContext;
    }

    /// <summary>
    /// R5: переименовывает в теле клиентской копии helper'а вызовы helper'ов
    /// методов record'а на клиентские варианты (`…_Sum` → `…_Sum_client`).
    /// Остальные вызовы не трогает.
    /// </summary>
    internal static class MethodHelperRenamer
    {
        public static BlockStmtAst Rename(
            BlockStmtAst body,
            MethodContext ctx,
            IReadOnlyDictionary<string, FuncDeclAst> methodHelpers,
            Action<FuncDeclAst, MethodContext, string> register)
            => (BlockStmtAst)RewriteStmt(body, ctx, methodHelpers, register);

        private static StmtAst RewriteStmt(
            StmtAst stmt,
            MethodContext ctx,
            IReadOnlyDictionary<string, FuncDeclAst> helpers,
            Action<FuncDeclAst, MethodContext, string> register)
        {
            switch (stmt)
            {
                case BlockStmtAst b:
                    return b with
                    {
                        Statements = b.Statements
                            .Select(s => RewriteStmt(s, ctx, helpers, register))
                            .ToList(),
                    };
                case AssignmentStmtAst a:
                    return a with
                    {
                        Target = RewriteExpr(a.Target, ctx, helpers, register),
                        Value = RewriteExpr(a.Value, ctx, helpers, register),
                    };
                case CallStmtAst c:
                    return c with
                    {
                        Call = (CallExprAst)RewriteExpr(c.Call, ctx, helpers, register),
                    };
                case ReturnStmtAst r:
                    return r with
                    {
                        Value = r.Value is null
                            ? null
                            : RewriteExpr(r.Value, ctx, helpers, register),
                    };
                case IfStmtAst i:
                    return i with
                    {
                        Condition = RewriteExpr(i.Condition, ctx, helpers, register),
                        ThenBody = (BlockStmtAst)RewriteStmt(i.ThenBody, ctx, helpers, register),
                        ElseIfs = i.ElseIfs
                            .Select(ei => (
                                RewriteExpr(ei.Condition, ctx, helpers, register),
                                (BlockStmtAst)RewriteStmt(ei.Body, ctx, helpers, register)))
                            .ToList(),
                        ElseBody = i.ElseBody is null
                            ? null
                            : (BlockStmtAst)RewriteStmt(i.ElseBody, ctx, helpers, register),
                    };
                case WhileStmtAst w:
                    return w with
                    {
                        Condition = RewriteExpr(w.Condition, ctx, helpers, register),
                        Body = (BlockStmtAst)RewriteStmt(w.Body, ctx, helpers, register),
                    };
                case ForStmtAst f:
                    return f with
                    {
                        From = RewriteExpr(f.From, ctx, helpers, register),
                        To = RewriteExpr(f.To, ctx, helpers, register),
                        Body = (BlockStmtAst)RewriteStmt(f.Body, ctx, helpers, register),
                    };
                case ForEachStmtAst fe:
                    return fe with
                    {
                        In = RewriteExpr(fe.In, ctx, helpers, register),
                        Body = (BlockStmtAst)RewriteStmt(fe.Body, ctx, helpers, register),
                    };
                case TryStmtAst t:
                    return t with
                    {
                        TryBody = (BlockStmtAst)RewriteStmt(t.TryBody, ctx, helpers, register),
                        ExceptBody = (BlockStmtAst)RewriteStmt(t.ExceptBody, ctx, helpers, register),
                    };
                case RaiseStmtAst ra:
                    return ra with
                    {
                        Value = ra.Value is null
                            ? null
                            : RewriteExpr(ra.Value, ctx, helpers, register),
                    };
                case ExecuteStmtAst ex:
                    return ex with { Arg = RewriteExpr(ex.Arg, ctx, helpers, register) };
                case AddHandlerStmtAst ah:
                    return ah with
                    {
                        Event = RewriteExpr(ah.Event, ctx, helpers, register),
                        Handler = RewriteExpr(ah.Handler, ctx, helpers, register),
                    };
                case RemoveHandlerStmtAst rh:
                    return rh with
                    {
                        Event = RewriteExpr(rh.Event, ctx, helpers, register),
                        Handler = RewriteExpr(rh.Handler, ctx, helpers, register),
                    };
                case WaitStmtAst ws:
                    return ws with { Operand = RewriteExpr(ws.Operand, ctx, helpers, register) };
                case LabelStmtAst lbl:
                    return lbl.Inner is null
                        ? lbl
                        : lbl with { Inner = RewriteStmt(lbl.Inner, ctx, helpers, register) };
                default:
                    return stmt;
            }
        }

        private static ExprAst RewriteExpr(
            ExprAst expr,
            MethodContext ctx,
            IReadOnlyDictionary<string, FuncDeclAst> helpers,
            Action<FuncDeclAst, MethodContext, string> register)
        {
            switch (expr)
            {
                case IdentifierExprAst:
                case LiteralExprAst:
                    return expr;
                case MemberAccessExprAst m:
                    return m with { Target = RewriteExpr(m.Target, ctx, helpers, register) };
                case IndexAccessExprAst ix:
                    return ix with
                    {
                        Target = RewriteExpr(ix.Target, ctx, helpers, register),
                        Index = RewriteExpr(ix.Index, ctx, helpers, register),
                    };
                case BinaryExprAst b:
                    return b with
                    {
                        Left = RewriteExpr(b.Left, ctx, helpers, register),
                        Right = RewriteExpr(b.Right, ctx, helpers, register),
                    };
                case UnaryExprAst u:
                    return u with { Operand = RewriteExpr(u.Operand, ctx, helpers, register) };
                case TernaryExprAst t:
                    return t with
                    {
                        Condition = RewriteExpr(t.Condition, ctx, helpers, register),
                        Then = RewriteExpr(t.Then, ctx, helpers, register),
                        Else = RewriteExpr(t.Else, ctx, helpers, register),
                    };
                case NewExprAst n:
                    return n with
                    {
                        TypeExpr = n.TypeExpr is null
                            ? null
                            : RewriteExpr(n.TypeExpr, ctx, helpers, register),
                        Arguments = n.Arguments
                            .Select(a => a is null ? null : RewriteExpr(a, ctx, helpers, register))
                            .ToList(),
                    };
                case WaitExprAst w:
                    return w with { Operand = RewriteExpr(w.Operand, ctx, helpers, register) };
                case LambdaExprAst lam:
                    return lam with
                    {
                        Body = RewriteExpr(lam.Body, ctx, helpers, register),
                        BlockBody = lam.BlockBody is null
                            ? null
                            : (BlockStmtAst)RewriteStmt(lam.BlockBody, ctx, helpers, register),
                    };
                case ArrayLiteralExprAst arr:
                    return arr with
                    {
                        Elements = arr.Elements
                            .Select(el => el with
                                { Value = RewriteExpr(el.Value, ctx, helpers, register) })
                            .ToList(),
                    };
                case StructLiteralExprAst s:
                    return s with
                    {
                        Fields = s.Fields.Select(f => f switch
                        {
                            NamedStructFieldAst nf => nf with
                                { Value = RewriteExpr(nf.Value, ctx, helpers, register) },
                            SpreadStructFieldAst sf => sf with
                                { Value = RewriteExpr(sf.Value, ctx, helpers, register) },
                            _ => f,
                        }).ToList(),
                    };
                case CallExprAst c:
                    {
                        var newArgs = c.Arguments
                            .Select(a => a is null ? null : RewriteExpr(a, ctx, helpers, register))
                            .ToList();
                        if (c.Target is IdentifierExprAst id
                            && helpers.TryGetValue(id.Name, out var helper))
                        {
                            var clientName = GeneratedNames.WithContextSuffix(id.Name, ctx.Suffix());
                            register(helper, ctx, clientName);
                            return c with
                            {
                                Target = new IdentifierExprAst(id.Span, clientName),
                                Arguments = newArgs,
                            };
                        }
                        return c with
                        {
                            Target = RewriteExpr(c.Target, ctx, helpers, register),
                            Arguments = newArgs,
                        };
                    }
                default:
                    return expr;
            }
        }
    }
}
