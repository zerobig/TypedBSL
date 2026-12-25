using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// UFCS (Uniform Function Call Syntax) — только для интринсиков:
///   arr.Преобразовать(f)  →  Преобразовать(arr, f)
///
/// НЕ разворачивает:
///   - пользовательские функции (hazard модульного неймспейса 1С);
///   - вызовы через имя модуля проекта: `Коллекции.Преобразовать(...)`
///     остаётся как есть, потому что `Коллекции` — модуль, а не переменная.
///     Такая запись — ошибка пользователя (интринсики не живут в модулях),
///     её поймает `SemanticAnalyzer`;
///   - методы Record'ов этого модуля: `Поле.Преобразовать(f)` при
///     `Рекорд Поле … Функция Преобразовать(f)` — это метод Record'а, а не
///     интринсик. На этом проходе типов ещё нет, поэтому признак —
///     синтаксический: имя объявлено методом хотя бы одного Record'а модуля,
///     а получатель не выглядит заведомо не-Record'ом (литерал коллекции,
///     `Новый Массив`, переменная с аннотацией `Массив`/`Строка`/…, цепочка
///     интринсиков) — тогда UFCS всё же срабатывает, чтобы конвейеры
///     `Исходные.Преобразовать(f)` в таком модуле не ломались.
///     (Record'ы других модулей проходу не видны — `RecordDesugarPass` идёт
///     после; их методы разрешает `SemanticAnalyzer`.)
/// </summary>
public sealed class UfcsDesugarPass : IAstPass
{
    public string Name => "UFCS Desugar";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var moduleScope = new RewriteScope(
            context.Project?.ByName.Keys.ToHashSet(StringComparer.OrdinalIgnoreCase)
                ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            RecordMethodNames(module),
            module.RecordsOrEmpty.Select(r => r.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            module.AliasesOrEmpty.Select(a => a.Name)
                .ToHashSet(StringComparer.OrdinalIgnoreCase),
            new HashSet<string>(StringComparer.OrdinalIgnoreCase));

        foreach (var v in module.Variables) Classify(moduleScope, v.Name, v.Type, null);

        var newDecls = new List<FuncDeclAst>(module.Declarations.Count);
        foreach (var f in module.Declarations)
            newDecls.Add(f with { Body = RewriteBlock(f.Body, ScopeForFunction(f, moduleScope)) });

        var newTopLevel = RewriteBlock(module.TopLevelStatements, moduleScope);

        return new PassResult(module with
        {
            Declarations = newDecls,
            TopLevelStatements = newTopLevel,
        }, Array.Empty<Diagnostic>());
    }

    // ───────────── statements ─────────────

    private BlockStmtAst RewriteBlock(BlockStmtAst block, RewriteScope scope)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements) stmts.Add(RewriteStmt(s, scope));
        return block with { Statements = stmts };
    }

    private StmtAst RewriteStmt(StmtAst stmt, RewriteScope scope)
    {
        switch (stmt)
        {
            case AssignmentStmtAst a:
                return a with
                {
                    Target = RewriteExpr(a.Target, scope),
                    Value = RewriteExpr(a.Value, scope),
                };
            case CallStmtAst c:
                return c with { Call = (CallExprAst)RewriteExpr(c.Call, scope) };
            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : RewriteExpr(r.Value, scope) };
            case IfStmtAst i:
                {
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (cond, body) in i.ElseIfs)
                        newElseIfs.Add((RewriteExpr(cond, scope), RewriteBlock(body, scope)));
                    return i with
                    {
                        Condition = RewriteExpr(i.Condition, scope),
                        ThenBody = RewriteBlock(i.ThenBody, scope),
                        ElseIfs = newElseIfs,
                        ElseBody = i.ElseBody is null ? null : RewriteBlock(i.ElseBody, scope),
                    };
                }
            case WhileStmtAst w:
                return w with
                {
                    Condition = RewriteExpr(w.Condition, scope),
                    Body = RewriteBlock(w.Body, scope),
                };
            case ForStmtAst f:
                return f with
                {
                    From = RewriteExpr(f.From, scope),
                    To = RewriteExpr(f.To, scope),
                    Body = RewriteBlock(f.Body, scope),
                };
            case ForEachStmtAst fe:
                return fe with
                {
                    In = RewriteExpr(fe.In, scope),
                    Body = RewriteBlock(fe.Body, scope),
                };
            case TryStmtAst t:
                return t with
                {
                    TryBody = RewriteBlock(t.TryBody, scope),
                    ExceptBody = RewriteBlock(t.ExceptBody, scope),
                };
            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : RewriteExpr(ra.Value, scope) };
            case ExecuteStmtAst ex:
                return ex with { Arg = RewriteExpr(ex.Arg, scope) };
            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = RewriteExpr(ah.Event, scope),
                    Handler = RewriteExpr(ah.Handler, scope),
                };
            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = RewriteExpr(rh.Event, scope),
                    Handler = RewriteExpr(rh.Handler, scope),
                };
            case WaitStmtAst ws:
                return ws with { Operand = RewriteExpr(ws.Operand, scope) };
            case LabelStmtAst lbl:
                return lbl.Inner is null ? lbl : lbl with { Inner = RewriteStmt(lbl.Inner, scope) };
            case BlockStmtAst b:
                return RewriteBlock(b, scope);
            default:
                return stmt;
        }
    }

    // ───────────── expressions ─────────────

    private ExprAst RewriteExpr(ExprAst expr, RewriteScope scope)
    {
        switch (expr)
        {
            case LiteralExprAst:
            case IdentifierExprAst:
                return expr;
            case MemberAccessExprAst m:
                return m with { Target = RewriteExpr(m.Target, scope) };
            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = RewriteExpr(ix.Target, scope),
                    Index = RewriteExpr(ix.Index, scope),
                };
            case BinaryExprAst b:
                return b with
                {
                    Left = RewriteExpr(b.Left, scope),
                    Right = RewriteExpr(b.Right, scope),
                };
            case UnaryExprAst u:
                return u with { Operand = RewriteExpr(u.Operand, scope) };
            case TernaryExprAst t:
                return t with
                {
                    Condition = RewriteExpr(t.Condition, scope),
                    Then = RewriteExpr(t.Then, scope),
                    Else = RewriteExpr(t.Else, scope),
                };
            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : RewriteExpr(n.TypeExpr, scope),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : RewriteExpr(a, scope))
                        .ToList(),
                };
            case WaitExprAst w:
                return w with { Operand = RewriteExpr(w.Operand, scope) };
            case LambdaExprAst lam:
                if (lam.BlockBody is not null)
                    return lam with { BlockBody = RewriteBlock(lam.BlockBody, scope) };
                return lam with { Body = RewriteExpr(lam.Body, scope) };
            case CallExprAst c:
                return RewriteCall(c, scope);
            default:
                return expr;
        }
    }

    private ExprAst RewriteCall(CallExprAst c, RewriteScope scope)
    {
        var newTarget = RewriteExpr(c.Target, scope);
        var newArgs = c.Arguments.Select(a => a is null ? null : RewriteExpr(a, scope)).ToList();

        // UFCS: X.M(args) → M(X, args), но ТОЛЬКО для интринсиков,
        // и только если X — не имя модуля проекта, а M — не метод Record'а
        // (либо получатель заведомо не Record).
        if (newTarget is MemberAccessExprAst m
            && IntrinsicRegistry.TryGet(m.Member, out _)
            && !IsModuleAccess(m.Target, scope)
            && (!scope.RecordMethods.Contains(m.Member) || IsDefinitelyNotRecord(m.Target, scope)))
        {
            var ufcsArgs = new List<ExprAst?> { m.Target };
            ufcsArgs.AddRange(newArgs);
            return new CallExprAst(c.Span,
                new IdentifierExprAst(c.Span, m.Member),
                ufcsArgs);
        }

        return c with { Target = newTarget, Arguments = newArgs };
    }

    private static bool IsModuleAccess(ExprAst target, RewriteScope scope)
        => target is IdentifierExprAst id && scope.KnownModules.Contains(id.Name);

    /// <summary>
    /// Получатель — заведомо не Record этого модуля: литерал коллекции,
    /// <c>Новый</c> встроенного типа, переменная с аннотацией не-Record'а
    /// (не Record, не алиас, не параметр типа) или цепочка интринсиков.
    /// Нужно только для неоднозначных имён (имя интринсика совпало с методом
    /// Record'а модуля): там, где ответить нельзя, побеждает метод Record'а.
    /// </summary>
    private static bool IsDefinitelyNotRecord(ExprAst target, RewriteScope scope)
    {
        switch (target)
        {
            case ArrayLiteralExprAst:
            case StructLiteralExprAst:
                return true;
            case NewExprAst { TypeName: { Parts.Count: 1 } name }:
                // `Новый A.Box(…)` (2 части) — чужой модуль, про него проходу
                // ничего не известно: не разворачиваем.
                return !scope.RecordNames.Contains(name.Parts[0]);
            case IdentifierExprAst id:
                return scope.NonRecordVars.Contains(id.Name);
            case CallExprAst { Target: IdentifierExprAst id }
                when IntrinsicRegistry.TryGet(id.Name, out _):
                // Результат интринсика — коллекция, а не Record.
                return true;
            default:
                return false;
        }
    }

    // ───────────── аннотации переменных ─────────────

    /// <summary>
    /// Область функции: к переменным модуля добавляются параметры и локальные
    /// с их аннотациями (<c>Исходные: Массив</c> → заведомо не Record).
    /// </summary>
    private static RewriteScope ScopeForFunction(FuncDeclAst f, RewriteScope moduleScope)
    {
        var scope = moduleScope with
        {
            NonRecordVars = new HashSet<string>(
                moduleScope.NonRecordVars, StringComparer.OrdinalIgnoreCase),
        };
        var genericParams = f.GenericParamsOrEmpty.ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var p in f.Params) Classify(scope, p.Name, p.Type, genericParams);
        foreach (var v in f.LocalVars) Classify(scope, v.Name, v.Type, genericParams);
        return scope;
    }

    /// <summary>
    /// Кладёт имя в <see cref="RewriteScope.NonRecordVars"/>, если аннотация —
    /// простое имя типа, которое не объявлено Record'ом или алиасом модуля
    /// (и не параметр типа функции). Нет аннотации, union-тип, чужой
    /// квалифицированный тип — неизвестно, снимаем признак.
    /// </summary>
    private static void Classify(RewriteScope scope, string name, TypeRef? type,
        HashSet<string>? genericParams)
    {
        if (type is NamedTypeRef { Name.Parts: [var root] }
            && !scope.RecordNames.Contains(root)
            && !scope.AliasNames.Contains(root)
            && genericParams?.Contains(root) != true)
        {
            scope.NonRecordVars.Add(name);
            return;
        }
        scope.NonRecordVars.Remove(name);
    }

    /// <summary>
    /// Имена методов всех Record'ов, объявленных в модуле. Нужны, чтобы UFCS не
    /// подменил вызов метода Record'а интринсиком с тем же именем
    /// (<c>Рекорд Поле … Функция Преобразовать(Ф)</c>: <c>П.X.Преобразовать(Л)</c>
    /// — метод Record'а, а не <c>Преобразовать(П.X, Л)</c>).
    /// </summary>
    private static HashSet<string> RecordMethodNames(ModuleAst module)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var rec in module.RecordsOrEmpty)
            if (rec.Methods is not null)
                foreach (var method in rec.Methods)
                    names.Add(method.Name);
        return names;
    }

    /// <summary>
    /// Контекст переписывания: имена модулей проекта, имена методов Record'ов
    /// модуля, имена самих Record'ов и алиасов модуля (для проверки аннотаций)
    /// и переменные, аннотированные заведомо не-Record'ом (пересчитываются на
    /// каждую функцию: параметры + локальные).
    /// </summary>
    private sealed record RewriteScope(
        HashSet<string> KnownModules,
        HashSet<string> RecordMethods,
        HashSet<string> RecordNames,
        HashSet<string> AliasNames,
        HashSet<string> NonRecordVars);
}
