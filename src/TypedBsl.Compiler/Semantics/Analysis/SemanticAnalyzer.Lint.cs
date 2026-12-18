using TypedBsl.Compiler.Ast;
using static TypedBsl.Compiler.Semantics.Types.TypeCompat;

namespace TypedBsl.Compiler.Semantics.Analysis;

public sealed partial class SemanticAnalyzer
{
    // ───────────── Проверки корректности (lint, P4-14) ─────────────
    //
    // Отдельный слой поверх soundness-типизации: ловит код, который формально
    // «компилируется», но почти наверняка ошибочен. Цель — чтобы разработчик
    // видел проблему до отправки в конфигурацию 1С.
    //
    // Каждое правило — отдельный метод с задокументированной семантикой и
    // severity. Модель severity:
    //   • Error(span, ...)            — всегда ошибка (soundness / гарантированный баг).
    //   • TypeErrorOrWarn(span, ...)  — Warn, в --strict — Error (типизация — суть проекта).
    //   • Warn(span, ...)             — всегда предупреждение (code smell, не блокер).
    //
    // Список правил (добавлять сюда):
    //   1. Unused type param          — <Б> объявлен, но не в сигнатуре.
    //   2. Missing return annotation  — Функция без ': Тип'.
    //   3. Missing return             — объявлен ': Тип', но нет 'Возврат'.
    //   4. Break/Continue outside loop — 'Прервать'/'Продолжить' вне цикла.
    //   5. Unreachable code            — код после терминатора в том же блоке.
    //   6. Missing return value       — Функция без 'Возврат X' (вернёт 'Неопределено').

    /// <summary>Правила корректности на уровне функции. Вызывается из CheckFunction
    /// после проверки тела — <paramref name="returnType"/> уже резолвнут.</summary>
    private void CheckFunctionLint(FuncDeclAst f, Type returnType)
    {
        CheckUnusedTypeParams(f);
        CheckMissingReturnAnnotation(f);
        CheckMissingReturn(f, returnType);
        CheckMissingReturnValue(f);
        CheckFlowRules(f.Body);
    }

    // ───────────── Правило 1: неиспользуемый generic-параметр ─────────────

    /// <summary>
    /// <c>Функция А1&lt;Б&gt;()</c> — <c>Б</c> объявлен, но не встречается ни в
    /// параметрах, ни в типе возврата. Такой параметр невозможно вывести из вызова.
    /// Severity: Warning (code smell, не soundness).
    /// </summary>
    private void CheckUnusedTypeParams(FuncDeclAst f)
    {
        foreach (var tv in f.GenericParamsOrEmpty)
        {
            var used = f.Params.Any(p => TypeRefUsesTypeVar(p.Type, tv))
                       || TypeRefUsesTypeVar(f.ReturnType, tv);
            if (used) continue;
            Warn(f.Span,
                $"Обобщённый параметр '<{tv}>' объявлен, но не используется " +
                "в параметрах или типе возврата.");
        }
    }

    // ───────────── Правило 2: функция без типа возврата ─────────────

    /// <summary>
    /// <c>Функция А2&lt;Б&gt;(В: Б)</c> — это функция (не процедура), но тип возврата
    /// не аннотирован. Результат вызова будет <c>Unknown</c> — типизация «затухает».
    /// Severity: Warning всегда. Эскалация в Error при --strict — отдельная задача:
    /// существующий код повсеместно использует «процедурообразные» Функции без
    /// аннотации, и разовый переход сломал бы компиляцию (аналог TS noImplicitAny —
    /// опциональная строгость, не дефолтная).
    /// </summary>
    private void CheckMissingReturnAnnotation(FuncDeclAst f)
    {
        if (f.IsFunction && f.ReturnType is null)
            Warn(f.Span,
                "Функция без явного типа возвращаемого значения. Укажите ': Тип' — " +
                "иначе результат вызова не типизируется.");
    }

    // ───────────── Правило 3: объявлен тип возврата, но нет Возврат ─────────────

    /// <summary>
    /// <c>Функция А3(В): Число</c> без <c>Возврат</c> — в 1С такая функция «провалится»
    /// в конец и вернёт <c>Неопределено</c>, нарушив объявленный тип. Severity: Error
    /// (soundness). Не срабатывает, если <c>Неопределено</c>/<c>Null</c> совместимы
    /// с типом возврата (тогда падение в конец корректно).
    ///
    /// Упрощение: ловит «нет ни одного Возврат в теле». Полный control-flow
    /// «не все ветки возвращают» — отдельная задача (см. backlog).
    /// </summary>
    private void CheckMissingReturn(FuncDeclAst f, Type returnType)
    {
        if (!f.IsFunction || f.ReturnType is null) return;
        if (IsCompatible(returnType, Type.Undefined)) return;   // nullable — ок
        if (ContainsReturn(f.Body)) return;

        Error(f.Span,
            $"Функция объявляет возврат '{returnType}', но в теле нет 'Возврат'. " +
            "В 1С она вернёт 'Неопределено'.");
    }

    /// <summary>
    /// 6. <c>Функция</c> без явной аннотации, в теле которой нет ни одного
    /// <c>Возврат X</c> со значением (только <c>Возврат;</c> или вовсе ничего).
    /// В 1С такая функция «провалится» в конец и вернёт <c>Неопределено</c>,
    /// при этом выведенный тип возврата остаётся <c>Unknown</c> (см. P4-24).
    /// Severity: Warning (code smell, не soundness). Аннотированные функции
    /// покрывает правило 3 + семантика <see cref="CheckReturn"/>.
    /// </summary>
    private void CheckMissingReturnValue(FuncDeclAst f)
    {
        if (!f.IsFunction || f.ReturnType is not null) return;
        if (ContainsReturn(f.Body, requireValue: true)) return;

        Warn(f.Span,
            "Функция не возвращает значение (нет 'Возврат X'). В 1С она вернёт " +
            "'Неопределено'. Добавьте 'Возврат X' или объявите как 'Процедуру'.");
    }

    // ───────────── helpers ─────────────

    /// <summary>Встречается ли type-var <paramref name="name"/> в аннотации типа.</summary>
    private static bool TypeRefUsesTypeVar(TypeRef? tref, string name) => tref switch
    {
        null => false,
        NamedTypeRef n => n.Name.ToString() == name
                          || n.TypeArgsOrEmpty.Any(a => TypeRefUsesTypeVar(a, name)),
        UnionTypeRef u => u.Alternatives.Any(a => TypeRefUsesTypeVar(a, name)),
        FunctionTypeRef ft => ft.Parameters.Any(p => TypeRefUsesTypeVar(p, name))
                              || TypeRefUsesTypeVar(ft.Return, name),
        StructTypeRef s => s.Fields.Values.Any(v => TypeRefUsesTypeVar(v, name)),
        _ => false,
    };

    private static bool ContainsReturn(BlockStmtAst body, bool requireValue = false)
    {
        foreach (var stmt in body.Statements)
            if (ContainsReturn(stmt, requireValue)) return true;
        return false;
    }

    private static bool ContainsReturn(StmtAst stmt, bool requireValue = false) => stmt switch
    {
        ReturnStmtAst r => !requireValue || r.Value is not null,
        IfStmtAst i => ContainsReturn(i.ThenBody, requireValue)
                       || i.ElseIfs.Any(e => ContainsReturn(e.Body, requireValue))
                       || (i.ElseBody is not null && ContainsReturn(i.ElseBody, requireValue)),
        WhileStmtAst w => ContainsReturn(w.Body, requireValue),
        ForStmtAst f => ContainsReturn(f.Body, requireValue),
        ForEachStmtAst fe => ContainsReturn(fe.Body, requireValue),
        TryStmtAst t => ContainsReturn(t.TryBody, requireValue) || ContainsReturn(t.ExceptBody, requireValue),
        LabelStmtAst l => l.Inner is not null && ContainsReturn(l.Inner, requireValue),
        _ => false,
    };

    // ───────────── Правила 4-5: control-flow ─────────────

    /// <summary>
    /// 4. <c>Прервать</c>/<c>Продолжить</c> вне цикла — runtime error в 1С. Severity: Error.
    /// 5. Недостижимый код после <c>Возврат</c>/<c>Прервать</c>/<c>Продолжить</c>/
    ///    <c>ВызватьИсключение</c> в том же блоке. Severity: Warning.
    /// </summary>
    private void CheckFlowRules(BlockStmtAst body)
        => WalkBlock(body, loopDepth: 0);

    private void WalkBlock(BlockStmtAst block, int loopDepth)
    {
        var terminated = false;
        foreach (var stmt in block.Statements)
        {
            if (terminated)
                Warn(stmt.Span, "Недостижимый код: оператор не выполнится.");
            if (WalkStmt(stmt, loopDepth))
                terminated = true;
        }
    }

    private bool WalkStmt(StmtAst stmt, int loopDepth)
    {
        switch (stmt)
        {
            case ReturnStmtAst:
            case RaiseStmtAst:
                return true;

            case BreakStmtAst:
                if (loopDepth == 0)
                    Error(stmt.Span, "'Прервать' вне цикла.");
                return true;

            case ContinueStmtAst:
                if (loopDepth == 0)
                    Error(stmt.Span, "'Продолжить' вне цикла.");
                return true;

            case IfStmtAst i:
                WalkBlock(i.ThenBody, loopDepth);
                foreach (var (_, body) in i.ElseIfs) WalkBlock(body, loopDepth);
                if (i.ElseBody is not null) WalkBlock(i.ElseBody, loopDepth);
                return false;

            case WhileStmtAst w:
                WalkBlock(w.Body, loopDepth + 1);
                return false;

            case ForStmtAst f:
                WalkBlock(f.Body, loopDepth + 1);
                return false;

            case ForEachStmtAst fe:
                WalkBlock(fe.Body, loopDepth + 1);
                return false;

            case TryStmtAst t:
                WalkBlock(t.TryBody, loopDepth);
                WalkBlock(t.ExceptBody, loopDepth);
                return false;

            case LabelStmtAst l:
                return l.Inner is not null && WalkStmt(l.Inner, loopDepth);

            default:
                return false;
        }
    }
}
