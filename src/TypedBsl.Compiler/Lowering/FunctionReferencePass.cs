using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// R1 (first-class functions): ссылка на функцию модуля в позиции значения —
/// <c>Применить(Удвоить, 5)</c>, <c>Обработчик = Удвоить;</c>,
/// <c>Массив = [Удвоить];</c>.
///
/// В BSL функция не является значением: имя функции допустимо только в позиции
/// вызова. Поэтому ссылка заменяется на escape-лямбду-делегат
/// <c>(a0, a1) => Удвоить(a0, a1)</c>, которая дальше проходит штатный конвейер
/// <c>LambdaMaterializer</c> → <c>Структура("Name", "__typedbsl_lambda_N")</c> и
/// ветка в диспетчере <c>__typedbsl_invoke</c>. Классификации у новой лямбды нет
/// (span не зарегистрирован), а <see cref="LambdaClassification.ModeOf"/> для
/// незарегистрированных даёт <see cref="LambdaMode.Escape"/> — значит в
/// HoF-позиции она не инлайнится, а идёт pass-through (runtime-значение).
/// </summary>
public sealed class FunctionReferencePass : ILoweringPass
{
    public string Name => "Function References";

    public PassResult Run(ModuleAst module, PassContext context)
        => new FunctionReferenceRewriter(module).Run();
}

internal sealed class FunctionReferenceRewriter
{
    private const int MaxDispatcherArgs = 5;

    private readonly ModuleAst _module;
    private readonly Dictionary<string, FuncDeclAst> _funcs = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Diagnostic> _diagnostics = new();

    public FunctionReferenceRewriter(ModuleAst module) => _module = module;

    public PassResult Run()
    {
        foreach (var f in _module.Declarations)
            _funcs[f.Name] = f;

        var newDecls = new List<FuncDeclAst>(_module.Declarations.Count);
        foreach (var f in _module.Declarations)
            newDecls.Add(f with { Body = RewriteBlock(f.Body, CollectLocals(f), f.Context) });

        var topLocals = new HashSet<string>(
            _module.Variables.Select(v => v.Name), StringComparer.OrdinalIgnoreCase);
        CollectAssignedNames(_module.TopLevelStatements, topLocals);
        var newTop = RewriteBlock(_module.TopLevelStatements, topLocals, _module.DefaultContext);

        var lowered = _module with
        {
            Declarations = newDecls,
            TopLevelStatements = newTop,
        };
        return new PassResult(lowered, _diagnostics.ToArray());
    }

    // ───────────── shadowing ─────────────

    /// <summary>
    /// Имена, затеняющие функции модуля в этой области видимости: параметры,
    /// `Перем`, цели присваиваний и переменные циклов. 1С function-scoped, поэтому
    /// набор собирается по всему телу функции один раз.
    /// </summary>
    private static HashSet<string> CollectLocals(FuncDeclAst f)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in f.Params) names.Add(p.Name);
        foreach (var v in f.LocalVars) names.Add(v.Name);
        CollectAssignedNames(f.Body, names);
        return names;
    }

    private static void CollectAssignedNames(BlockStmtAst body, HashSet<string> names)
    {
        Walk(body);

        void Walk(AstNode node)
        {
            switch (node)
            {
                case AssignmentStmtAst a when a.Target is IdentifierExprAst id:
                    names.Add(id.Name);
                    break;
                case VarDeclStmtAst vd:
                    names.Add(vd.Decl.Name);
                    break;
                case LetStmtAst let:
                    names.Add(let.Name);
                    break;
                case ForStmtAst forStmt:
                    names.Add(forStmt.Variable);
                    break;
                case ForEachStmtAst eachStmt:
                    names.Add(eachStmt.Variable);
                    break;
                // Параметры лямбды добавляются в RewriteExpr (у лямбды своя
                // область видимости); присваивания внутри лямбды попадают сюда
                // тоже — консервативно, лишнего не переписываем.
            }
            foreach (var child in AstQuery.ChildrenOf(node))
                Walk(child);
        }
    }

    // ───────────── statements ─────────────

    private BlockStmtAst RewriteBlock(BlockStmtAst block, HashSet<string> locals, MethodContext ctx)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements)
            stmts.Add(RewriteStmt(s, locals, ctx));
        return block with { Statements = stmts };
    }

    private StmtAst RewriteStmt(StmtAst stmt, HashSet<string> locals, MethodContext ctx)
    {
        switch (stmt)
        {
            case BlockStmtAst b:
                return RewriteBlock(b, locals, ctx);
            case LetStmtAst let:
                return let with { Initializer = RewriteExpr(let.Initializer, locals, ctx) };
            case AssignmentStmtAst a:
                return a with
                {
                    Target = RewriteExpr(a.Target, locals, ctx),
                    Value = RewriteExpr(a.Value, locals, ctx),
                };
            case CallStmtAst c:
                return c with { Call = (CallExprAst)RewriteExpr(c.Call, locals, ctx) };
            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : RewriteExpr(r.Value, locals, ctx) };
            case IfStmtAst i:
                {
                    var elseIfs = new List<(ExprAst, BlockStmtAst)>(i.ElseIfs.Count);
                    foreach (var (cond, body) in i.ElseIfs)
                        elseIfs.Add((RewriteExpr(cond, locals, ctx), RewriteBlock(body, locals, ctx)));
                    return i with
                    {
                        Condition = RewriteExpr(i.Condition, locals, ctx),
                        ThenBody = RewriteBlock(i.ThenBody, locals, ctx),
                        ElseIfs = elseIfs,
                        ElseBody = i.ElseBody is null ? null : RewriteBlock(i.ElseBody, locals, ctx),
                    };
                }
            case WhileStmtAst w:
                return w with
                {
                    Condition = RewriteExpr(w.Condition, locals, ctx),
                    Body = RewriteBlock(w.Body, locals, ctx),
                };
            case ForStmtAst f:
                return f with
                {
                    From = RewriteExpr(f.From, locals, ctx),
                    To = RewriteExpr(f.To, locals, ctx),
                    Body = RewriteBlock(f.Body, locals, ctx),
                };
            case ForEachStmtAst fe:
                return fe with
                {
                    In = RewriteExpr(fe.In, locals, ctx),
                    Body = RewriteBlock(fe.Body, locals, ctx),
                };
            case TryStmtAst t:
                return t with
                {
                    TryBody = RewriteBlock(t.TryBody, locals, ctx),
                    ExceptBody = RewriteBlock(t.ExceptBody, locals, ctx),
                };
            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : RewriteExpr(ra.Value, locals, ctx) };
            case ExecuteStmtAst ex:
                return ex with { Arg = RewriteExpr(ex.Arg, locals, ctx) };
            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = RewriteExpr(ah.Event, locals, ctx),
                    Handler = RewriteExpr(ah.Handler, locals, ctx),
                };
            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = RewriteExpr(rh.Event, locals, ctx),
                    Handler = RewriteExpr(rh.Handler, locals, ctx),
                };
            case WaitStmtAst ws:
                return ws with { Operand = RewriteExpr(ws.Operand, locals, ctx) };
            case LabelStmtAst lbl:
                return lbl.Inner is null ? lbl : lbl with { Inner = RewriteStmt(lbl.Inner, locals, ctx) };
            default:
                return stmt;
        }
    }

    // ───────────── expressions ─────────────

    private ExprAst RewriteExpr(ExprAst expr, HashSet<string> locals, MethodContext ctx)
    {
        switch (expr)
        {
            case LiteralExprAst:
                return expr;

            case IdentifierExprAst id:
                return TryMakeReference(id, locals, ctx);

            case MemberAccessExprAst m:
                // `Модуль.Функция`, `Объект.Поле`, `Точка.Метод` — база не значение.
                return m.Target is IdentifierExprAst
                    ? m
                    : m with { Target = RewriteExpr(m.Target, locals, ctx) };

            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = RewriteExpr(ix.Target, locals, ctx),
                    Index = RewriteExpr(ix.Index, locals, ctx),
                };

            case CallExprAst c:
                {
                    var newArgs = new List<ExprAst?>(c.Arguments.Count);
                    foreach (var a in c.Arguments)
                        newArgs.Add(a is null ? null : RewriteExpr(a, locals, ctx));
                    // Имя функции в позиции цели вызова — обычный вызов, не ссылка.
                    var newTarget = c.Target is IdentifierExprAst
                        ? c.Target
                        : RewriteExpr(c.Target, locals, ctx);
                    return c with { Target = newTarget, Arguments = newArgs };
                }

            case BinaryExprAst b:
                return b with
                {
                    Left = RewriteExpr(b.Left, locals, ctx),
                    Right = RewriteExpr(b.Right, locals, ctx),
                };

            case UnaryExprAst u:
                return u with { Operand = RewriteExpr(u.Operand, locals, ctx) };

            case TernaryExprAst t:
                return t with
                {
                    Condition = RewriteExpr(t.Condition, locals, ctx),
                    Then = RewriteExpr(t.Then, locals, ctx),
                    Else = RewriteExpr(t.Else, locals, ctx),
                };

            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : RewriteExpr(n.TypeExpr, locals, ctx),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : RewriteExpr(a, locals, ctx))
                        .ToList(),
                };

            case WaitExprAst w:
                return w with { Operand = RewriteExpr(w.Operand, locals, ctx) };

            case LambdaExprAst lam:
                {
                    var innerLocals = new HashSet<string>(locals, StringComparer.OrdinalIgnoreCase);
                    foreach (var p in lam.Params) innerLocals.Add(p.Name);
                    if (lam.BlockBody is not null)
                        return lam with { BlockBody = RewriteBlock(lam.BlockBody, innerLocals, ctx) };
                    return lam with { Body = RewriteExpr(lam.Body, innerLocals, ctx) };
                }

            case ArrayLiteralExprAst arr:
                return arr with
                {
                    Elements = arr.Elements
                        .Select(el => el with { Value = RewriteExpr(el.Value, locals, ctx) })
                        .ToList(),
                };

            case StructLiteralExprAst s:
                {
                    var fields = new List<StructFieldAst>(s.Fields.Count);
                    foreach (var f in s.Fields)
                    {
                        fields.Add(f switch
                        {
                            NamedStructFieldAst nf => nf with
                                { Value = RewriteExpr(nf.Value, locals, ctx) },
                            SpreadStructFieldAst sf => sf with
                                { Value = RewriteExpr(sf.Value, locals, ctx) },
                            _ => f,
                        });
                    }
                    return s with { Fields = fields };
                }

            case CaseExprAst ce:
                {
                    var branches = new List<CaseBranchAst>(ce.Branches.Count);
                    foreach (var br in ce.Branches)
                    {
                        // Паттерны — литералы/имена типов: ссылка на функцию там
                        // невозможна, поэтому паттерны не трогаем.
                        branches.Add(br with
                        {
                            Guard = br.Guard is null ? null : RewriteExpr(br.Guard, locals, ctx),
                            Body = RewriteExpr(br.Body, locals, ctx),
                        });
                    }
                    return ce with
                    {
                        Selector = RewriteExpr(ce.Selector, locals, ctx),
                        Branches = branches,
                        Else = ce.Else is null ? null : RewriteExpr(ce.Else, locals, ctx),
                    };
                }

            default:
                return expr;
        }
    }

    // ───────────── reference → lambda delegate ─────────────

    private ExprAst TryMakeReference(IdentifierExprAst id, HashSet<string> locals, MethodContext ctx)
    {
        if (locals.Contains(id.Name)) return id;
        if (!_funcs.TryGetValue(id.Name, out var fn)) return id;

        if (!fn.IsFunction)
        {
            _diagnostics.Add(new Diagnostic(id.Span,
                $"Процедуру '{fn.Name}' нельзя использовать как значение — нужна функция.",
                DiagnosticSeverity.Error));
            return id;
        }

        if (fn.Params.Count > MaxDispatcherArgs)
        {
            _diagnostics.Add(new Diagnostic(id.Span,
                $"Ссылка на функцию '{fn.Name}' с более чем {MaxDispatcherArgs} параметрами " +
                "не поддерживается (ограничение диспетчера).",
                DiagnosticSeverity.Error));
            return id;
        }

        if (fn.Context != MethodContext.Unknown
            && ctx != MethodContext.Unknown
            && fn.Context != ctx)
        {
            _diagnostics.Add(new Diagnostic(id.Span,
                $"Ссылка на функцию '{fn.Name}' ({DirectiveName(fn.Context)}) из контекста " +
                $"{DirectiveName(ctx)} не поддерживается: вызов через диспетчер возможен " +
                "только внутри одного контекста.",
                DiagnosticSeverity.Error));
            return id;
        }

        // Делегат: `(a0, a1) => Удвоить(a0, a1)`. Имена параметров — те же, что
        // подставит LambdaMaterializer (__a_N): промежуточный AST не вводит
        // новых сущностей.
        var parameters = new List<ParamAst>(fn.Params.Count);
        var args = new List<ExprAst?>(fn.Params.Count);
        for (int i = 0; i < fn.Params.Count; i++)
        {
            var name = $"{GeneratedNames.ArgParamPrefix}{i}";
            parameters.Add(new ParamAst(id.Span, name, null, null, ByVal: false));
            args.Add(new IdentifierExprAst(id.Span, name));
        }

        var call = new CallExprAst(id.Span, new IdentifierExprAst(id.Span, fn.Name), args);
        return new LambdaExprAst(id.Span, parameters, call);
    }

    private static string DirectiveName(MethodContext ctx)
        => ctx.Directive() ?? "&НаСервере";
}
