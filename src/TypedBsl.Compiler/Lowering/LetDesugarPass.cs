using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// Разворачивает <c>X: T = expr;</c> в <c>Перем X: T;</c> на уровне функции
/// (или модуля для top-level) + <c>X = expr;</c> в теле.
///
/// Hoist в <c>FuncDeclAst.LocalVars</c> / <c>ModuleAst.Variables</c> происходит
/// ДО <c>SemanticAnalyzer</c>: иначе семантика увидит <c>X = expr</c> без
/// объявления, авто-выведет тип из expr и не проверит совместимость с <c>T</c>.
///
/// Блоки не создают своей области видимости в BSL — все <c>let</c> из вложенных
/// блоков hoist'ятся на уровень функции. Дубликаты ловит <c>SemanticAnalyzer</c>
/// ("Duplicate local variable").
/// </summary>
public sealed class LetDesugarPass : IAstPass
{
    public string Name => "Let Desugar";

    public PassResult Run(ModuleAst module, PassContext context)
        => new LetDesugarer(module).Run();
}

internal sealed class LetDesugarer
{
    private readonly ModuleAst _module;

    public LetDesugarer(ModuleAst module) => _module = module;

    public PassResult Run()
    {
        // Top-level: hoist в ModuleAst.Variables
        var topLevelLets = new List<VarDeclAst>();
        var newTopLevel = TransformBlock(_module.TopLevelStatements, topLevelLets, hoistInPlace: false);

        var newModuleVars = new List<VarDeclAst>(_module.Variables);
        newModuleVars.AddRange(topLevelLets);

        // Функции: hoist в FuncDeclAst.LocalVars
        var newDecls = new List<FuncDeclAst>(_module.Declarations.Count);
        foreach (var f in _module.Declarations)
        {
            var funcLets = new List<VarDeclAst>();
            var newBody = TransformBlock(f.Body, funcLets, hoistInPlace: false);

            var newLocalVars = new List<VarDeclAst>(f.LocalVars);
            newLocalVars.AddRange(funcLets);

            newDecls.Add(f with { Body = newBody, LocalVars = newLocalVars });
        }

        // методы Records — hoist в FuncDeclAst.LocalVars метода
        var newRecords = new List<RecordDeclAst>(_module.RecordsOrEmpty.Count);
        foreach (var r in _module.RecordsOrEmpty)
        {
            if (r.Methods is null) { newRecords.Add(r); continue; }

            var newMethods = new List<FuncDeclAst>(r.Methods.Count);
            foreach (var m in r.Methods)
            {
                var methodLets = new List<VarDeclAst>();
                var newBody = TransformBlock(m.Body, methodLets, hoistInPlace: false);

                var newLocalVars = new List<VarDeclAst>(m.LocalVars);
                newLocalVars.AddRange(methodLets);

                newMethods.Add(m with { Body = newBody, LocalVars = newLocalVars });
            }
            newRecords.Add(r with { Methods = newMethods });
        }

        return new PassResult(_module with
        {
            Variables = newModuleVars,
            Declarations = newDecls,
            TopLevelStatements = newTopLevel,
            Records = newRecords.Count > 0 ? newRecords : null,
        }, Array.Empty<Diagnostic>());
    }

    // ───────────── statements ─────────────

    private BlockStmtAst TransformBlock(
        BlockStmtAst block, List<VarDeclAst> collectedLets, bool hoistInPlace)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements)
        {
            var transformed = TransformStmt(s, collectedLets, hoistInPlace);
            if (transformed is not null) stmts.Add(transformed);
        }
        return block with { Statements = stmts };
    }

    /// <summary>
    /// Span имени в <c>X: Тип = ...;</c>. <c>let.Span</c> покрывает весь оператор
    /// (имя + аннотацию + инициализатор), а синтезированному присваиванию нужен
    /// span самого имени: иначе semantic tokens рисуют «переменную» длиной в
    /// строку, и она перекрывает токены типов в аннотации — подсветка типов
    /// в объявлении пропадала (LSP: клиент отбрасывает перекрытые токены).
    /// </summary>
    private static SourceSpan NameSpanOf(LetStmtAst let)
        => new(let.Span.Line, let.Span.Column, let.Span.Line, let.Span.Column + let.Name.Length);

    private StmtAst? TransformStmt(
        StmtAst stmt, List<VarDeclAst> collectedLets, bool hoistInPlace)
    {
        switch (stmt)
        {
            case LetStmtAst let:
                if (hoistInPlace)
                {
                    // Внутри block-лямбды: var-decl на месте + assignment.
                    // Сам LambdaMaterializer соберёт VarDeclStmtAst в LocalVars
                    // body-функции.
                    return new BlockStmtAst(let.Span, new StmtAst[]
                    {
                        new VarDeclStmtAst(let.Span,
                            new VarDeclAst(let.Span, let.Name, let.Type, IsExport: false)),
                        new AssignmentStmtAst(let.Span,
                            new IdentifierExprAst(NameSpanOf(let), let.Name),
                            TransformExpr(let.Initializer, collectedLets, hoistInPlace)!),
                    });
                }
                collectedLets.Add(new VarDeclAst(let.Span, let.Name, let.Type, IsExport: false));
                return new AssignmentStmtAst(
                    let.Span,
                    new IdentifierExprAst(NameSpanOf(let), let.Name),
                    TransformExpr(let.Initializer, collectedLets, hoistInPlace)!);

            case AssignmentStmtAst a:
                return a with
                {
                    Target = TransformExpr(a.Target, collectedLets, hoistInPlace)!,
                    Value = TransformExpr(a.Value, collectedLets, hoistInPlace)!,
                };

            case CallStmtAst c:
                return c with { Call = (CallExprAst)TransformExpr(c.Call, collectedLets, hoistInPlace)! };

            case IfStmtAst i:
                {
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>(i.ElseIfs.Count);
                    foreach (var (cond, body) in i.ElseIfs)
                        newElseIfs.Add((
                            TransformExpr(cond, collectedLets, hoistInPlace)!,
                            TransformBlock(body, collectedLets, hoistInPlace)));
                    return i with
                    {
                        Condition = TransformExpr(i.Condition, collectedLets, hoistInPlace)!,
                        ThenBody = TransformBlock(i.ThenBody, collectedLets, hoistInPlace),
                        ElseIfs = newElseIfs,
                        ElseBody = i.ElseBody is null
                            ? null
                            : TransformBlock(i.ElseBody, collectedLets, hoistInPlace),
                    };
                }

            case WhileStmtAst w:
                return w with
                {
                    Condition = TransformExpr(w.Condition, collectedLets, hoistInPlace)!,
                    Body = TransformBlock(w.Body, collectedLets, hoistInPlace),
                };

            case ForStmtAst f:
                return f with
                {
                    From = TransformExpr(f.From, collectedLets, hoistInPlace)!,
                    To = TransformExpr(f.To, collectedLets, hoistInPlace)!,
                    Body = TransformBlock(f.Body, collectedLets, hoistInPlace),
                };

            case ForEachStmtAst fe:
                return fe with
                {
                    In = TransformExpr(fe.In, collectedLets, hoistInPlace)!,
                    Body = TransformBlock(fe.Body, collectedLets, hoistInPlace),
                };

            case TryStmtAst t:
                return t with
                {
                    TryBody = TransformBlock(t.TryBody, collectedLets, hoistInPlace),
                    ExceptBody = TransformBlock(t.ExceptBody, collectedLets, hoistInPlace),
                };

            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : TransformExpr(r.Value, collectedLets, hoistInPlace) };

            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : TransformExpr(ra.Value, collectedLets, hoistInPlace) };

            case ExecuteStmtAst ex:
                return ex with { Arg = TransformExpr(ex.Arg, collectedLets, hoistInPlace)! };

            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = TransformExpr(ah.Event, collectedLets, hoistInPlace)!,
                    Handler = TransformExpr(ah.Handler, collectedLets, hoistInPlace)!,
                };

            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = TransformExpr(rh.Event, collectedLets, hoistInPlace)!,
                    Handler = TransformExpr(rh.Handler, collectedLets, hoistInPlace)!,
                };

            case WaitStmtAst ws:
                return ws with { Operand = TransformExpr(ws.Operand, collectedLets, hoistInPlace)! };

            case LabelStmtAst lbl:
                return lbl.Inner is null ? lbl : lbl with { Inner = TransformStmt(lbl.Inner, collectedLets, hoistInPlace) };

            case BlockStmtAst b:
                return TransformBlock(b, collectedLets, hoistInPlace);

            case VarDeclStmtAst vd:
                return vd;

            default:
                return stmt;
        }
    }

    // ───────────── expressions ─────────────

    private ExprAst? TransformExpr(
        ExprAst expr, List<VarDeclAst> collectedLets, bool hoistInPlace)
    {
        switch (expr)
        {
            case LiteralExprAst:
            case IdentifierExprAst:
                return expr;

            case LambdaExprAst lam:
                {
                    // Block-лямбда: sub-transform в её BlockBody, let → local VarDeclStmtAst
                    if (lam.BlockBody is not null)
                    {
                        var innerLets = new List<VarDeclAst>();  // not used, hoistInPlace=true
                        var newBlock = TransformBlock(lam.BlockBody, innerLets, hoistInPlace: true);
                        return lam with { BlockBody = newBlock };
                    }
                    // Expression-лямбда: let не встречается
                    return lam;
                }

            case MemberAccessExprAst m:
                return m with { Target = TransformExpr(m.Target, collectedLets, hoistInPlace)! };
            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = TransformExpr(ix.Target, collectedLets, hoistInPlace)!,
                    Index = TransformExpr(ix.Index, collectedLets, hoistInPlace)!,
                };
            case CallExprAst c:
                return c with
                {
                    Target = TransformExpr(c.Target, collectedLets, hoistInPlace)!,
                    Arguments = c.Arguments
                        .Select(a => a is null ? null : TransformExpr(a, collectedLets, hoistInPlace))
                        .ToList(),
                };
            case BinaryExprAst b:
                return b with
                {
                    Left = TransformExpr(b.Left, collectedLets, hoistInPlace)!,
                    Right = TransformExpr(b.Right, collectedLets, hoistInPlace)!,
                };
            case UnaryExprAst u:
                return u with { Operand = TransformExpr(u.Operand, collectedLets, hoistInPlace)! };
            case TernaryExprAst t:
                return t with
                {
                    Condition = TransformExpr(t.Condition, collectedLets, hoistInPlace)!,
                    Then = TransformExpr(t.Then, collectedLets, hoistInPlace)!,
                    Else = TransformExpr(t.Else, collectedLets, hoistInPlace)!,
                };
            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : TransformExpr(n.TypeExpr, collectedLets, hoistInPlace),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : TransformExpr(a, collectedLets, hoistInPlace))
                        .ToList(),
                };
            case WaitExprAst w:
                return w with { Operand = TransformExpr(w.Operand, collectedLets, hoistInPlace)! };
            default:
                return expr;
        }
    }
}
