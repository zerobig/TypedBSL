using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Types;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// Разворачивает методы Record'ов в helper-функции (или helper-процедуры,
/// если метод объявлен как <c>Процедура</c> — P3-8):
///
///   Record Point(X: Число, Y: Число)
///       Функция IsOrigin(): Булево
///           Возврат this.X = 0 И this.Y = 0;
///       КонецФункции
///   КонецРекорда
///
///   ↓
///
///   Функция __typedbsl_record_Point_IsOrigin(__this)
///       Возврат __this.X = 0 И __this.Y = 0;
///   КонецФункции
///
/// `this` в теле метода заменяется на `__this` (первый параметр helper'а).
/// Helper попадает в module.Declarations, идёт через все обычные проходы
/// (семантика, escape-анализ, дефункционализация, ...).
///
/// Конструктор Record'а генерируется кодогенератором (EmitRecordHelper),
/// этот проход его не трогает.
///
/// Идёт до SemanticAnalyze: helper'ы должны быть видны как обычные
/// функции при проверке тел и регистрации в scope.
/// </summary>
public sealed class RecordDesugarPass : IAstPass
{
    public string Name => "Record Desugar";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        if (module.RecordsOrEmpty.Count == 0)
            return new PassResult(module, Array.Empty<Diagnostic>());

        var newDecls = new List<FuncDeclAst>(module.Declarations);
        foreach (var rec in module.RecordsOrEmpty)
        {
            if (rec.Methods is null) continue;
            foreach (var m in rec.Methods)
            {
                // P2-10: параметр типа метода с тем же именем, что у параметра
                // типа Record'а, в helper'е неразличим — ошибку сообщает
                // семантика, helper не генерируем.
                if (RecordMethodGenerics.HasCollision(rec, m)) continue;
                // P3-6: generic-параметры метода переносятся в helper как есть —
                // helper становится обычной обобщённой функцией модуля.
                // P2-10: к ним добавляются параметры типа Record'а, а `__this`
                // типизируется инстансом схемы (`Схема<T>`) — тогда тип-параметр
                // выводится из фактического аргумента вызова.
                newDecls.Add(BuildMethodHelper(rec, m));
            }
        }

        return new PassResult(module with { Declarations = newDecls },
            Array.Empty<Diagnostic>());
    }

    // ───────────── build helper ─────────────

    private static FuncDeclAst BuildMethodHelper(RecordDeclAst rec, FuncDeclAst method)
    {
        var thisParam = new ParamAst(
            rec.Span,
            "__this",
            ThisTypeRef(rec),
            DefaultValue: null,
            ByVal: false);

        var newParams = new List<ParamAst>(method.Params.Count + 1) { thisParam };
        newParams.AddRange(method.Params);

        var newBody = ReplaceThisBlock(method.Body);

        return new FuncDeclAst(
            Span: method.Span,
            Name: GeneratedNames.RecordMethodHelperName(rec.Name, method.Name),
            Params: newParams,
            LocalVars: method.LocalVars,
            ReturnType: method.ReturnType,
            Body: newBody,
            IsFunction: method.IsFunction,
            IsExport: rec.IsExport,
            IsAsync: method.IsAsync,
            CompilerDirectives: Array.Empty<string>(),
            Context: method.Context,
            GenericParams: RecordMethodGenerics.Parameters(rec, method),
            GenericParamBounds: RecordMethodGenerics.Bounds(rec, method));
    }

    /// <summary>
    /// Тип <c>__this</c>: имя Record'а, а у generic-Record'а — инстанс с его
    /// параметрами типа (<c>Схема&lt;T&gt;</c>). Именно инстанс делает вывод
    /// типа-параметра возможным: <c>__typedbsl_record_Схема_Метод(С)</c> при
    /// <c>С: Схема&lt;Строка&gt;</c> связывает <c>T = Строка</c>.
    /// </summary>
    private static TypeRef ThisTypeRef(RecordDeclAst rec)
    {
        var bare = new NamedTypeRef(rec.Span, new QualifiedName(new[] { rec.Name }));
        var typeArgs = SelfType.TypeParamRefs(rec.Span, rec.GenericParams);
        return typeArgs is null ? bare : bare with { TypeArgs = typeArgs };
    }

    // ───────────── this → __this ─────────────

    private static BlockStmtAst ReplaceThisBlock(BlockStmtAst block)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements) stmts.Add(ReplaceThisStmt(s));
        return block with { Statements = stmts };
    }

    private static StmtAst ReplaceThisStmt(StmtAst stmt)
    {
        switch (stmt)
        {
            case BlockStmtAst b:
                return ReplaceThisBlock(b);
            case AssignmentStmtAst a:
                return a with
                {
                    Target = ReplaceThisExpr(a.Target),
                    Value = ReplaceThisExpr(a.Value),
                };
            case CallStmtAst c:
                return c with { Call = (CallExprAst)ReplaceThisExpr(c.Call) };
            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : ReplaceThisExpr(r.Value) };
            case IfStmtAst i:
                {
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (cond, body) in i.ElseIfs)
                        newElseIfs.Add((ReplaceThisExpr(cond), ReplaceThisBlock(body)));
                    return i with
                    {
                        Condition = ReplaceThisExpr(i.Condition),
                        ThenBody = ReplaceThisBlock(i.ThenBody),
                        ElseIfs = newElseIfs,
                        ElseBody = i.ElseBody is null ? null : ReplaceThisBlock(i.ElseBody),
                    };
                }
            case WhileStmtAst w:
                return w with
                {
                    Condition = ReplaceThisExpr(w.Condition),
                    Body = ReplaceThisBlock(w.Body),
                };
            case ForStmtAst f:
                return f with
                {
                    From = ReplaceThisExpr(f.From),
                    To = ReplaceThisExpr(f.To),
                    Body = ReplaceThisBlock(f.Body),
                };
            case ForEachStmtAst fe:
                return fe with
                {
                    In = ReplaceThisExpr(fe.In),
                    Body = ReplaceThisBlock(fe.Body),
                };
            case TryStmtAst t:
                return t with
                {
                    TryBody = ReplaceThisBlock(t.TryBody),
                    ExceptBody = ReplaceThisBlock(t.ExceptBody),
                };
            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : ReplaceThisExpr(ra.Value) };
            case ExecuteStmtAst ex:
                return ex with { Arg = ReplaceThisExpr(ex.Arg) };
            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = ReplaceThisExpr(ah.Event),
                    Handler = ReplaceThisExpr(ah.Handler),
                };
            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = ReplaceThisExpr(rh.Event),
                    Handler = ReplaceThisExpr(rh.Handler),
                };
            case WaitStmtAst ws:
                return ws with { Operand = ReplaceThisExpr(ws.Operand) };
            case LabelStmtAst lbl:
                return lbl.Inner is null ? lbl : lbl with { Inner = ReplaceThisStmt(lbl.Inner) };
            default:
                return stmt;
        }
    }

    private static ExprAst ReplaceThisExpr(ExprAst expr)
    {
        switch (expr)
        {
            case IdentifierExprAst id when id.Name.Equals("this", StringComparison.OrdinalIgnoreCase):
                return new IdentifierExprAst(id.Span, "__this");
            case LiteralExprAst:
            case IdentifierExprAst:
                return expr;
            case MemberAccessExprAst m:
                return m with { Target = ReplaceThisExpr(m.Target) };
            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = ReplaceThisExpr(ix.Target),
                    Index = ReplaceThisExpr(ix.Index),
                };
            case CallExprAst c:
                return c with
                {
                    Target = ReplaceThisExpr(c.Target),
                    Arguments = c.Arguments
                        .Select(a => a is null ? null : ReplaceThisExpr(a))
                        .ToList(),
                };
            case BinaryExprAst b:
                return b with
                {
                    Left = ReplaceThisExpr(b.Left),
                    Right = ReplaceThisExpr(b.Right),
                };
            case UnaryExprAst u:
                return u with { Operand = ReplaceThisExpr(u.Operand) };
            case TernaryExprAst t:
                return t with
                {
                    Condition = ReplaceThisExpr(t.Condition),
                    Then = ReplaceThisExpr(t.Then),
                    Else = ReplaceThisExpr(t.Else),
                };
            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : ReplaceThisExpr(n.TypeExpr),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : ReplaceThisExpr(a))
                        .ToList(),
                };
            case WaitExprAst w:
                return w with { Operand = ReplaceThisExpr(w.Operand) };
            case LambdaExprAst lam:
                {
                    // `this` внутри лямбды заменяется так же — захватывается как __this.
                    var newBody = ReplaceThisExpr(lam.Body);
                    var newBlock = lam.BlockBody is null ? null : ReplaceThisBlock(lam.BlockBody);
                    return lam with { Body = newBody, BlockBody = newBlock };
                }
            case ArrayLiteralExprAst arr:
                return arr with
                {
                    Elements = arr.Elements
                        .Select(el => el with { Value = ReplaceThisExpr(el.Value) })
                        .ToList(),
                };
            case StructLiteralExprAst s:
                return s with
                {
                    Fields = s.Fields.Select(ReplaceThisStructField).ToList(),
                };
            default:
                return expr;
        }
    }

    private static StructFieldAst ReplaceThisStructField(StructFieldAst field)
        => field switch
        {
            NamedStructFieldAst nf => nf with { Value = ReplaceThisExpr(nf.Value) },
            SpreadStructFieldAst sf => sf with { Value = ReplaceThisExpr(sf.Value) },
            _ => field,
        };
}
