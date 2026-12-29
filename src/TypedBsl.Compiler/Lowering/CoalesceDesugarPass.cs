using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// P3-21: разворачивает <c>А ?? Б</c> (значение по умолчанию) в тернарник BSL:
///
///   А ?? Б        →  ?(А &lt;&gt; Неопределено, А, Б)            (А — простая)
///   Ф() ?? Б      →  __typedbsl_coalesce_0 = Ф();
///                    ?(__typedbsl_coalesce_0 &lt;&gt; Неопределено, __typedbsl_coalesce_0, Б)
///
/// «Простая» левая часть — идентификатор, литерал или цепочка свойств
/// (<c>Заказ.Клиент</c>): её можно вычислить дважды, побочных эффектов нет.
/// Вызов и всё остальное — один раз, через пролог (temp-переменная), как в
/// <see cref="InlineArrayDesugarPass"/>.
///
/// Пролог нельзя вставить в условие <c>Если</c>/<c>Пока</c>/<c>Для</c>, ветви
/// тернарника и лямбду-выражение (вычисляются условно или циклично) — там
/// сложная левая часть даёт диагностику «вынесите в переменную».
///
/// Идёт после семантики (типы <c>??</c> уже проверены) и до
/// <c>DefunctionalizePass</c> (тернарник он умеет).
/// </summary>
public sealed class CoalesceDesugarPass : ILoweringPass
{
    public string Name => "Coalesce Desugar";

    public PassResult Run(ModuleAst module, PassContext context)
        => new Coalescer(module).Run();
}

internal sealed class Coalescer
{
    private readonly ModuleAst _module;
    private readonly List<Diagnostic> _diagnostics = new();
    private int _tempCounter;

    public Coalescer(ModuleAst module) => _module = module;

    public PassResult Run()
    {
        var newDecls = new List<FuncDeclAst>(_module.Declarations.Count);
        foreach (var f in _module.Declarations)
            newDecls.Add(f with { Body = RewriteBlock(f.Body) });

        var newTopLevel = RewriteBlock(_module.TopLevelStatements);
        return new PassResult(_module with
        {
            Declarations = newDecls,
            TopLevelStatements = newTopLevel,
        }, _diagnostics.ToArray());
    }

    private void Error(SourceSpan span, string message)
        => _diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Error));

    private static string InCondition(string what) =>
        $"Выражение с '??' в условии '{what}' требует временной переменной — " +
        "вынесите левую часть в переменную заранее.";

    // ───────────── statements ─────────────

    private BlockStmtAst RewriteBlock(BlockStmtAst block)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements)
        {
            var prologue = new List<StmtAst>();
            var newStmt = RewriteStmt(s, prologue);
            stmts.AddRange(prologue);
            if (newStmt is not null) stmts.Add(newStmt);
        }
        return block with { Statements = stmts };
    }

    private StmtAst? RewriteStmt(StmtAst stmt, List<StmtAst> prologue)
    {
        switch (stmt)
        {
            case AssignmentStmtAst a:
                return a with
                {
                    Target = RewriteExpr(a.Target, prologue),
                    Value = RewriteExpr(a.Value, prologue),
                };
            case CallStmtAst c:
                return c with { Call = (CallExprAst)RewriteExpr(c.Call, prologue) };
            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : RewriteExpr(r.Value, prologue) };
            case IfStmtAst i:
                {
                    var cp = new List<StmtAst>();
                    var newCond = RewriteExpr(i.Condition, cp);
                    if (cp.Count > 0) Error(i.Condition.Span, InCondition("Если"));
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (cond, body) in i.ElseIfs)
                    {
                        var ep = new List<StmtAst>();
                        var newEic = RewriteExpr(cond, ep);
                        if (ep.Count > 0) Error(cond.Span, InCondition("ИначеЕсли"));
                        newElseIfs.Add((newEic, RewriteBlock(body)));
                    }
                    return i with
                    {
                        Condition = newCond,
                        ThenBody = RewriteBlock(i.ThenBody),
                        ElseIfs = newElseIfs,
                        ElseBody = i.ElseBody is null ? null : RewriteBlock(i.ElseBody),
                    };
                }
            case WhileStmtAst w:
                {
                    var cp = new List<StmtAst>();
                    var newCond = RewriteExpr(w.Condition, cp);
                    if (cp.Count > 0) Error(w.Condition.Span, InCondition("Пока"));
                    return w with { Condition = newCond, Body = RewriteBlock(w.Body) };
                }
            case ForStmtAst f:
                {
                    var fp = new List<StmtAst>();
                    var tp = new List<StmtAst>();
                    var newFrom = RewriteExpr(f.From, fp);
                    var newTo = RewriteExpr(f.To, tp);
                    if (fp.Count > 0) Error(f.From.Span, InCondition("Для"));
                    if (tp.Count > 0) Error(f.To.Span, InCondition("Для"));
                    return f with { From = newFrom, To = newTo, Body = RewriteBlock(f.Body) };
                }
            case ForEachStmtAst fe:
                return fe with
                {
                    In = RewriteExpr(fe.In, prologue),
                    Body = RewriteBlock(fe.Body),
                };
            case TryStmtAst t:
                return t with { TryBody = RewriteBlock(t.TryBody), ExceptBody = RewriteBlock(t.ExceptBody) };
            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : RewriteExpr(ra.Value, prologue) };
            case ExecuteStmtAst ex:
                return ex with { Arg = RewriteExpr(ex.Arg, prologue) };
            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = RewriteExpr(ah.Event, prologue),
                    Handler = RewriteExpr(ah.Handler, prologue),
                };
            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = RewriteExpr(rh.Event, prologue),
                    Handler = RewriteExpr(rh.Handler, prologue),
                };
            case WaitStmtAst ws:
                return ws with { Operand = RewriteExpr(ws.Operand, prologue) };
            case LabelStmtAst lbl:
                {
                    if (lbl.Inner is null) return lbl;
                    var ip = new List<StmtAst>();
                    var inner = RewriteStmt(lbl.Inner, ip);
                    if (ip.Count > 0)
                        Error(lbl.Span, "Выражение с '??' в теле помеченного оператора не поддерживается — " +
                            "вынесите левую часть в переменную заранее.");
                    return lbl with { Inner = inner };
                }
            case BlockStmtAst b:
                return RewriteBlock(b);
            default:
                return stmt;
        }
    }

    // ───────────── expressions ─────────────

    private ExprAst RewriteExpr(ExprAst expr, List<StmtAst> prologue)
    {
        switch (expr)
        {
            case LiteralExprAst:
            case IdentifierExprAst:
                return expr;
            case BinaryExprAst b when b.Op == BinaryOp.Coalesce:
                return DesugarCoalesce(b, prologue);
            case BinaryExprAst b:
                return b with
                {
                    Left = RewriteExpr(b.Left, prologue),
                    Right = RewriteExpr(b.Right, prologue),
                };
            case MemberAccessExprAst m:
                return m with { Target = RewriteExpr(m.Target, prologue) };
            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = RewriteExpr(ix.Target, prologue),
                    Index = RewriteExpr(ix.Index, prologue),
                };
            case CallExprAst c:
                return c with
                {
                    Target = RewriteExpr(c.Target, prologue),
                    Arguments = c.Arguments
                        .Select(a => a is null ? null : RewriteExpr(a, prologue))
                        .ToList(),
                };
            case UnaryExprAst u:
                return u with { Operand = RewriteExpr(u.Operand, prologue) };
            case TernaryExprAst t:
                {
                    var cp = new List<StmtAst>();
                    var newCond = RewriteExpr(t.Condition, cp);
                    var tp = new List<StmtAst>();
                    var newThen = RewriteExpr(t.Then, tp);
                    var ep = new List<StmtAst>();
                    var newElse = RewriteExpr(t.Else, ep);
                    if (tp.Count > 0 || ep.Count > 0)
                    {
                        Error(t.Span, "Выражение с '??' в ветви тернарного оператора не поддерживается — " +
                            "вынесите левую часть в переменную заранее.");
                        return t;
                    }
                    prologue.AddRange(cp);
                    return t with { Condition = newCond, Then = newThen, Else = newElse };
                }
            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : RewriteExpr(n.TypeExpr, prologue),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : RewriteExpr(a, prologue))
                        .ToList(),
                };
            case WaitExprAst w:
                return w with { Operand = RewriteExpr(w.Operand, prologue) };
            case LambdaExprAst lam:
                {
                    if (lam.BlockBody is not null)
                        return lam with { BlockBody = RewriteBlock(lam.BlockBody) };
                    // В лямбду-выражение пролог вставить некуда (`x => x ?? 0` с
                    // вызовом слева): лечится блочным телом.
                    var bodyPrologue = new List<StmtAst>();
                    var newBody = RewriteExpr(lam.Body, bodyPrologue);
                    if (bodyPrologue.Count > 0)
                        Error(lam.Span,
                            "Выражение с '??' в лямбде-выражении не поддерживается. " +
                            "Сделайте тело блочным: '(x) => { Возврат ...; }'.");
                    return lam with { Body = newBody };
                }
            default:
                return expr;
        }
    }

    /// <summary>
    /// <c>А ?? Б</c> → <c>?(А &lt;&gt; Неопределено, А, Б)</c>; если <c>А</c> не
    /// «простая» (вызов и т.п.) — один раз в temp-переменную через пролог.
    /// </summary>
    private ExprAst DesugarCoalesce(BinaryExprAst b, List<StmtAst> prologue)
    {
        var left = RewriteExpr(b.Left, prologue);
        var right = RewriteExpr(b.Right, prologue);

        if (IsRepeatable(left))
        {
            return new TernaryExprAst(b.Span,
                new BinaryExprAst(b.Left.Span, left, BinaryOp.Neq, Undefined(b.Left.Span)),
                left, right);
        }

        var temp = new IdentifierExprAst(b.Left.Span, GeneratedNames.CoalesceTemp(_tempCounter++));
        prologue.Add(new AssignmentStmtAst(b.Left.Span, temp, left));
        return new TernaryExprAst(b.Span,
            new BinaryExprAst(b.Left.Span, temp, BinaryOp.Neq, Undefined(b.Left.Span)),
            temp, right);
    }

    private static LiteralExprAst Undefined(SourceSpan span)
        => new(span, null, LiteralKind.Undefined);

    /// <summary>
    /// Можно ли вычислить выражение дважды без побочных эффектов: идентификатор,
    /// литерал или цепочка свойств от них (<c>Заказ.Клиент</c>).
    /// </summary>
    private static bool IsRepeatable(ExprAst expr) => expr switch
    {
        IdentifierExprAst or LiteralExprAst => true,
        MemberAccessExprAst m => IsRepeatable(m.Target),
        _ => false,
    };
}
