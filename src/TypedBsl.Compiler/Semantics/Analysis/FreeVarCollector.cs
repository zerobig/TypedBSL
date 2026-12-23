using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Semantics.Platform;

namespace TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// Единый обходчик для сбора свободных переменных лямбды.
///
/// Правила:
///   - Параметры лямбды связаны в её теле.
///   - Переменные, объявленные через `Перем`/`let` в блоке, связаны
///     с момента объявления (block-local, не захватываются).
///   - Переменная цикла `Для I = ... По ...` связана только в теле цикла.
///   - Переменная `Для Каждого X Из ...` — то же.
///   - Имя функции в позиции `c.Target` (IdentifierExprAst) НЕ является
///     свободной переменной. `Сообщить(x)` → `Сообщить` не захватывается.
///   - Cross-module helper call: `Модуль.__typedbsl_xxx(...)` — `Модуль`
///     НЕ является свободной переменной. Это имя модуля, не переменная.
///   - `globalsToSkip` — имена модульных переменных и функций модуля,
///     которые видны из любого места и потому не считаются захватами.
/// </summary>
public static class FreeVarCollector
{
    /// <summary>
    /// Свободные переменные лямбды в порядке первого появления.
    /// Параметры лямбды и globalsToSkip исключены.
    /// </summary>
    public static IReadOnlyList<string> Collect(
        LambdaExprAst lambda,
        IReadOnlySet<string>? globalsToSkip = null)
    {
        var bound = new HashSet<string>(
            lambda.Params.Select(p => p.Name),
            StringComparer.OrdinalIgnoreCase);

        var raw = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        if (lambda.BlockBody is not null)
            WalkStmt(lambda.BlockBody, bound, raw, seen);
        else
            WalkExpr(lambda.Body, bound, raw, seen);

        return Filter(raw, globalsToSkip);
    }

    /// <summary>
    /// Свободные переменные в выражении при заданном множестве связанных имён.
    /// Используется кодогенератором для inline-лямбд (block-форма там уже
    /// материализована в LambdaMaterializer).
    /// </summary>
    public static IReadOnlyList<string> Collect(
        ExprAst expr,
        IReadOnlySet<string> bound,
        IReadOnlySet<string>? globalsToSkip = null)
    {
        var raw = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        WalkExpr(expr, bound, raw, seen);
        return Filter(raw, globalsToSkip);
    }

    private static List<string> Filter(
        List<string> raw, IReadOnlySet<string>? globalsToSkip)
    {
        if (globalsToSkip is null || globalsToSkip.Count == 0)
            return raw;

        var result = new List<string>(raw.Count);
        foreach (var name in raw)
            if (!globalsToSkip.Contains(name))
                result.Add(name);
        return result;
    }

    /// <summary>
    /// Имя в позиции <c>c.Target</c> — заведомо вызываемая сущность (платформенная
    /// функция, глобал, интринсик или helper компилятора), а не переменная.
    /// Функции модуля здесь не проверяются: их отсеивает <c>globalsToSkip</c>.
    /// </summary>
    private static bool IsKnownCallable(string name)
    {
        if (name.StartsWith(GeneratedNames.Prefix, StringComparison.OrdinalIgnoreCase))
            return true;
        if (IntrinsicRegistry.TryGet(name, out _)) return true;
        if (PlatformFunctionRegistry.TryGet(name, out _)) return true;
        return PlatformTypeRegistry.IsKnownGlobalName(name);
    }

    // ───────────── statements ─────────────

    private static void WalkStmt(
        StmtAst stmt,
        HashSet<string> bound,
        List<string> result,
        HashSet<string> seen)
    {
        // BlockStmtAst — контейнер, рекурсируем сразу
        if (stmt is BlockStmtAst block)
        {
            foreach (var s in block.Statements) WalkStmt(s, bound, result, seen);
            return;
        }

        switch (stmt)
        {
            case VarDeclStmtAst vd:
                bound.Add(vd.Decl.Name);
                break;

            case LetStmtAst let:
                WalkExpr(let.Initializer, bound, result, seen);
                bound.Add(let.Name);
                break;

            case AssignmentStmtAst a:
                // Auto-declaration: X = value в 1C-семантике объявляет X
                // в текущей функции (не block-scoped). Это важно для лямбд:
                // X объявленный в блоке, виден и после блока.
                if (a.Target is IdentifierExprAst idTarget)
                {
                    WalkExpr(a.Value, bound, result, seen);
                    bound.Add(idTarget.Name);
                }
                else
                {
                    WalkExpr(a.Target, bound, result, seen);
                    WalkExpr(a.Value, bound, result, seen);
                }
                break;

            case CallStmtAst c:
                WalkExpr(c.Call, bound, result, seen);
                break;

            case ReturnStmtAst r:
                if (r.Value is not null) WalkExpr(r.Value, bound, result, seen);
                break;

            case IfStmtAst i:
                // Все ветви работают с ОДНИМ bound. Объявления в любой ветви
                // (через let / auto-decl) — function-scoped в лямбде (в сгенерированном
                // body-функции они идут в LocalVars, а не в блок). Значит после if
                // они видны — мержим обратно неявно (bound общий).
                WalkExpr(i.Condition, bound, result, seen);
                WalkStmt(i.ThenBody, bound, result, seen);
                foreach (var (cond, body) in i.ElseIfs)
                {
                    WalkExpr(cond, bound, result, seen);
                    WalkStmt(body, bound, result, seen);
                }
                if (i.ElseBody is not null)
                    WalkStmt(i.ElseBody, bound, result, seen);
                break;

            case WhileStmtAst w:
                WalkExpr(w.Condition, bound, result, seen);
                WalkStmt(w.Body, bound, result, seen);
                break;

            case ForStmtAst f:
                {
                    // For I = ... — I loop-scoped, остальные объявления в теле —
                    // function-scoped (мержатся обратно в bound).
                    WalkExpr(f.From, bound, result, seen);
                    WalkExpr(f.To, bound, result, seen);
                    var forBound = new HashSet<string>(bound, StringComparer.OrdinalIgnoreCase) { f.Variable };
                    WalkStmt(f.Body, forBound, result, seen);
                    forBound.Remove(f.Variable);
                    foreach (var n in forBound) bound.Add(n);
                    break;
                }

            case ForEachStmtAst fe:
                {
                    WalkExpr(fe.In, bound, result, seen);
                    var feBound = new HashSet<string>(bound, StringComparer.OrdinalIgnoreCase) { fe.Variable };
                    WalkStmt(fe.Body, feBound, result, seen);
                    feBound.Remove(fe.Variable);
                    foreach (var n in feBound) bound.Add(n);
                    break;
                }

            case TryStmtAst t:
                WalkStmt(t.TryBody, bound, result, seen);
                WalkStmt(t.ExceptBody, bound, result, seen);
                break;

            case RaiseStmtAst ra:
                if (ra.Value is not null) WalkExpr(ra.Value, bound, result, seen);
                break;

            case ExecuteStmtAst ex:
                WalkExpr(ex.Arg, bound, result, seen);
                break;

            case AddHandlerStmtAst ah:
                WalkExpr(ah.Event, bound, result, seen);
                WalkExpr(ah.Handler, bound, result, seen);
                break;

            case RemoveHandlerStmtAst rh:
                WalkExpr(rh.Event, bound, result, seen);
                WalkExpr(rh.Handler, bound, result, seen);
                break;

            case WaitStmtAst ws:
                WalkExpr(ws.Operand, bound, result, seen);
                break;

            case LabelStmtAst lbl:
                if (lbl.Inner is not null) WalkStmt(lbl.Inner, bound, result, seen);
                break;

                // RegionStmtAst, EndRegionStmtAst, ContinueStmtAst, BreakStmtAst,
                // GotoStmtAst — без выражений
        }
    }

    // ───────────── expressions ─────────────

    private static void WalkExpr(
        ExprAst expr,
        IReadOnlySet<string> bound,
        List<string> result,
        HashSet<string> seen)
    {
        switch (expr)
        {
            case LiteralExprAst:
                break;

            case IdentifierExprAst id:
                if (!bound.Contains(id.Name) && seen.Add(id.Name))
                    result.Add(id.Name);
                break;

            case MemberAccessExprAst m:
                // Cross-module helper: Модуль.__typedbsl_xxx — Модуль не переменная.
                if (m.Target is IdentifierExprAst
                    && m.Member.StartsWith(GeneratedNames.Prefix, StringComparison.Ordinal))
                    break;
                WalkExpr(m.Target, bound, result, seen);
                break;

            case IndexAccessExprAst ix:
                WalkExpr(ix.Target, bound, result, seen);
                WalkExpr(ix.Index, bound, result, seen);
                break;

            case CallExprAst c:
                // Target в CallExprAst — обычно имя функции (платформенной или
                // функции модуля), но может быть и переменной/параметром
                // функционального типа: `Ф(x)` внутри `x => Ф(x) + 1`. Тогда это
                // захват (без него в теле body-функции остаётся висячее имя).
                // Имена платформенных функций/глобалов, интринсиков и
                // сгенерированных helper'ов — не переменные; имя функции модуля
                // отсеивается позже через globalsToSkip.
                if (c.Target is IdentifierExprAst targetId)
                {
                    if (!bound.Contains(targetId.Name)
                        && !IsKnownCallable(targetId.Name)
                        && seen.Add(targetId.Name))
                    {
                        result.Add(targetId.Name);
                    }
                }
                else
                {
                    WalkExpr(c.Target, bound, result, seen);
                }
                foreach (var a in c.Arguments)
                    if (a is not null) WalkExpr(a, bound, result, seen);
                break;

            case BinaryExprAst b:
                WalkExpr(b.Left, bound, result, seen);
                WalkExpr(b.Right, bound, result, seen);
                break;

            case UnaryExprAst u:
                WalkExpr(u.Operand, bound, result, seen);
                break;

            case TernaryExprAst t:
                WalkExpr(t.Condition, bound, result, seen);
                WalkExpr(t.Then, bound, result, seen);
                WalkExpr(t.Else, bound, result, seen);
                break;

            case NewExprAst n:
                if (n.TypeExpr is not null) WalkExpr(n.TypeExpr, bound, result, seen);
                foreach (var a in n.Arguments)
                    if (a is not null) WalkExpr(a, bound, result, seen);
                break;

            case WaitExprAst w:
                WalkExpr(w.Operand, bound, result, seen);
                break;

            case LambdaExprAst lam:
                {
                    var innerBound = new HashSet<string>(bound, StringComparer.OrdinalIgnoreCase);
                    foreach (var p in lam.Params) innerBound.Add(p.Name);
                    if (lam.BlockBody is not null)
                        WalkStmt(lam.BlockBody, innerBound, result, seen);
                    else
                        WalkExpr(lam.Body, innerBound, result, seen);
                    break;
                }

            case ArrayLiteralExprAst arr:
                foreach (var el in arr.Elements) WalkExpr(el.Value, bound, result, seen);
                break;

            case StructLiteralExprAst s:
                foreach (var f in s.Fields)
                {
                    switch (f)
                    {
                        case NamedStructFieldAst nf: WalkExpr(nf.Value, bound, result, seen); break;
                        case SpreadStructFieldAst sf: WalkExpr(sf.Value, bound, result, seen); break;
                    }
                }
                break;
        }
    }
}
