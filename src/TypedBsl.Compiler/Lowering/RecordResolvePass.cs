using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// Переписывает AST по подсказкам из <see cref="SemanticAnalyzer"/>:
///   - NewExprAst.TypeName: "Point" → "A.Point" (для cross-module records)
///   - IdentifierExprAst в ЭтоТипЗнч(p, Point): "Point" → литерал "A.Point"
///
/// Идёт сразу после SemanticAnalyze: до других lowering-проходов, чтобы
/// Defunctionalize / LambdaMaterializer / EmitNew увидели уже qualified имена.
///
/// Local records не трогаются — их TypeName короткий, codegen разворачивает
/// через _recordNames (per-context) без квалификации.
/// </summary>
public sealed class RecordResolvePass : IAstPass
{
    public string Name => "Record Resolve";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var usage = context.Get<CrossModuleRecordUsage>();
        if (usage is null || usage.IsEmpty)
            return new PassResult(module, Array.Empty<Diagnostic>());

        var newDecls = new List<FuncDeclAst>(module.Declarations.Count);
        foreach (var f in module.Declarations)
            newDecls.Add(f with { Body = RewriteBlock(f.Body, usage) });

        var newTop = RewriteBlock(module.TopLevelStatements, usage);

        return new PassResult(module with
        {
            Declarations = newDecls,
            TopLevelStatements = newTop,
        }, Array.Empty<Diagnostic>());
    }

    // ───────────── statements ─────────────

    private static BlockStmtAst RewriteBlock(BlockStmtAst block, CrossModuleRecordUsage usage)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements) stmts.Add(RewriteStmt(s, usage));
        return block with { Statements = stmts };
    }

    private static StmtAst RewriteStmt(StmtAst stmt, CrossModuleRecordUsage usage)
    {
        switch (stmt)
        {
            case AssignmentStmtAst a:
                return a with
                {
                    Target = RewriteExpr(a.Target, usage),
                    Value = RewriteExpr(a.Value, usage),
                };
            case CallStmtAst c:
                return c with { Call = (CallExprAst)RewriteExpr(c.Call, usage) };
            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : RewriteExpr(r.Value, usage) };
            case IfStmtAst i:
                {
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (cond, body) in i.ElseIfs)
                        newElseIfs.Add((RewriteExpr(cond, usage), RewriteBlock(body, usage)));
                    return i with
                    {
                        Condition = RewriteExpr(i.Condition, usage),
                        ThenBody = RewriteBlock(i.ThenBody, usage),
                        ElseIfs = newElseIfs,
                        ElseBody = i.ElseBody is null ? null : RewriteBlock(i.ElseBody, usage),
                    };
                }
            case WhileStmtAst w:
                return w with
                {
                    Condition = RewriteExpr(w.Condition, usage),
                    Body = RewriteBlock(w.Body, usage),
                };
            case ForStmtAst f:
                return f with
                {
                    From = RewriteExpr(f.From, usage),
                    To = RewriteExpr(f.To, usage),
                    Body = RewriteBlock(f.Body, usage),
                };
            case ForEachStmtAst fe:
                return fe with
                {
                    In = RewriteExpr(fe.In, usage),
                    Body = RewriteBlock(fe.Body, usage),
                };
            case TryStmtAst t:
                return t with
                {
                    TryBody = RewriteBlock(t.TryBody, usage),
                    ExceptBody = RewriteBlock(t.ExceptBody, usage),
                };
            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : RewriteExpr(ra.Value, usage) };
            case ExecuteStmtAst ex:
                return ex with { Arg = RewriteExpr(ex.Arg, usage) };
            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = RewriteExpr(ah.Event, usage),
                    Handler = RewriteExpr(ah.Handler, usage),
                };
            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = RewriteExpr(rh.Event, usage),
                    Handler = RewriteExpr(rh.Handler, usage),
                };
            case WaitStmtAst ws:
                return ws with { Operand = RewriteExpr(ws.Operand, usage) };
            case LabelStmtAst lbl:
                return lbl.Inner is null ? lbl : lbl with { Inner = RewriteStmt(lbl.Inner, usage) };
            case BlockStmtAst b:
                return RewriteBlock(b, usage);
            default:
                return stmt;
        }
    }

    // ───────────── expressions ─────────────

    private static ExprAst RewriteExpr(ExprAst expr, CrossModuleRecordUsage usage)
    {
        switch (expr)
        {
            case LiteralExprAst:
            case IdentifierExprAst:
                return expr;

            case NewExprAst n when n.TypeName is not null
                && usage.NewExprQualifiedNames.TryGetValue(n.Span, out var qualified):
                {
                    var parts = qualified.Split('.');
                    var newTypeName = new QualifiedName(parts);
                    return n with { TypeName = newTypeName };
                }

            case CallExprAst c when c.Target is IdentifierExprAst id
                && id.Name.Equals("ЭтоТипЗнч", StringComparison.OrdinalIgnoreCase)
                && c.Arguments.Count >= 2
                && c.Arguments[1] is { } nameArg
                && usage.EtoTipZnchIdentifiers.TryGetValue(nameArg.Span, out var etoQual):
                {
                    var newArgs = new List<ExprAst?>(c.Arguments.Count);
                    foreach (var a in c.Arguments)
                    {
                        if (a is not null && a.Span == nameArg.Span)
                            newArgs.Add(new LiteralExprAst(nameArg.Span, "\"" + etoQual + "\"", LiteralKind.String));
                        else
                            newArgs.Add(a is null ? null : RewriteExpr(a, usage));
                    }
                    return c with { Arguments = newArgs };
                }

            case MemberAccessExprAst m:
                return m with { Target = RewriteExpr(m.Target, usage) };
            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = RewriteExpr(ix.Target, usage),
                    Index = RewriteExpr(ix.Index, usage),
                };
            case BinaryExprAst b:
                return b with
                {
                    Left = RewriteExpr(b.Left, usage),
                    Right = RewriteExpr(b.Right, usage),
                };
            case UnaryExprAst u:
                return u with { Operand = RewriteExpr(u.Operand, usage) };
            case TernaryExprAst t:
                return t with
                {
                    Condition = RewriteExpr(t.Condition, usage),
                    Then = RewriteExpr(t.Then, usage),
                    Else = RewriteExpr(t.Else, usage),
                };
            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : RewriteExpr(n.TypeExpr, usage),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : RewriteExpr(a, usage))
                        .ToList(),
                };
            case WaitExprAst w:
                return w with { Operand = RewriteExpr(w.Operand, usage) };
            case LambdaExprAst lam:
                return lam with
                {
                    Body = RewriteExpr(lam.Body, usage),
                    BlockBody = lam.BlockBody is null ? null : RewriteBlock(lam.BlockBody, usage),
                };
            case ArrayLiteralExprAst arr:
                return arr with
                {
                    Elements = arr.Elements
                        .Select(el => el with { Value = RewriteExpr(el.Value, usage) })
                        .ToList(),
                };
            case StructLiteralExprAst s:
                return s with
                {
                    Fields = s.Fields.Select(f => f switch
                    {
                        NamedStructFieldAst nf => nf with { Value = RewriteExpr(nf.Value, usage) },
                        SpreadStructFieldAst sf => sf with { Value = RewriteExpr(sf.Value, usage) },
                        _ => f,
                    }).ToList(),
                };
            case CallExprAst c:
                return c with
                {
                    Target = RewriteExpr(c.Target, usage),
                    Arguments = c.Arguments
                        .Select(a => a is null ? null : RewriteExpr(a, usage))
                        .ToList(),
                };
            default:
                return expr;
        }
    }
}
