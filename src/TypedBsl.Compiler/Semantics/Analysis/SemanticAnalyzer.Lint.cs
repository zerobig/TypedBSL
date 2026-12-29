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
    //   7–17, 19–32, 35. Code smells по узлам AST — SemanticAnalyzer.LintSmells.cs:
    //         constant condition, self-assign/self-compare, empty exception/block,
    //         double negation, lonely if, useless return, duplicate condition/
    //         branch/case-branch/alternative, СтрШаблон args, лишние сравнения
    //         (Неопределено, истина/ложь, Yoda), тернарники, param-reassign,
    //         ЭтотОбъект., goto, неиспользуемый параметр лямбды, вложенность,
    //         много Возврат, явный тип Любое (35 — аннотации, в т. ч. уровня
    //         модуля) (полный список — в шапке LintSmells.cs).
    //  18. Uninferable type param     — <T> только в типе возврата (вызов не выведет).
    //
    //  33. bsldoc экспортных методов (отдельный файл — BsldocLint.cs, проход
    //      BsldocLintPass): правилу нужен исходник — комментарии над объявлением.
    //
    // Реестр правил (реализованные + пул идей): docs/lint-rules.md.

    /// <summary>Правила корректности на уровне функции. Вызывается из CheckFunction
    /// после проверки тела — <paramref name="returnType"/> уже резолвнут.</summary>
    private void CheckFunctionLint(FuncDeclAst f, Type returnType)
    {
        CheckUnusedTypeParams(f);
        CheckUninferableTypeParams(f);
        CheckMissingReturnAnnotation(f);
        // Объявления без тел (`.d.tbsl`, <see cref="_declarationsOnly"/>):
        // правила про тела здесь дали бы «нет Возврат» на каждой сигнатуре.
        if (_declarationsOnly) return;
        CheckMissingReturn(f, returnType);
        CheckMissingReturnValue(f);
        CheckFlowRules(f.Body);
        CheckCodeSmells(f);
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
                "в параметрах или типе возврата.",
                LintRuleCodes.UnusedTypeParam);
        }
    }

    // ───────────── Правило 18: generic-параметр не выводится ─────────────

    /// <summary>
    /// <c>Функция Ф&lt;Т&gt;(): Т</c> — <c>Т</c> встречается только в типе возврата
    /// (в параметрах его нет), поэтому вывести его из аргументов вызова нельзя:
    /// подстановка берётся только из фактических аргументов
    /// (<c>CheckFunctionCallArgs</c>), и результат вызова остаётся с
    /// неразрешённой type-переменной. Явного синтаксиса <c>Ф&lt;Число&gt;()</c> в
    /// языке нет — такой generic бесполезен. Severity: Warning.
    ///
    /// Не срабатывает, если <c>Т</c> не используется вовсе — это правило 1
    /// (<see cref="CheckUnusedTypeParams"/>).
    /// </summary>
    private void CheckUninferableTypeParams(FuncDeclAst f)
    {
        foreach (var tv in f.GenericParamsOrEmpty)
        {
            if (f.Params.Any(p => TypeRefUsesTypeVar(p.Type, tv))) continue;
            if (!TypeRefUsesTypeVar(f.ReturnType, tv)) continue;
            Warn(f.Span,
                $"Обобщённый параметр '<{tv}>' встречается только в типе возврата — " +
                "из аргументов вызова его тип не выводится.",
                LintRuleCodes.UninferableTypeParam);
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
        if (!f.IsFunction || f.ReturnType is not null) return;

        // P5-46: если тип возврата уже выведен из `Возврат X` — подсказываем его
        // в быстром исправлении (`: <Тип>`). Вывод — тот же, что у
        // ApplyInferredReturnType (`Возврат` без значения сюда не попадает).
        DiagnosticFix? fix = null;
        var known = _inferredReturnTypes?.Where(t => t is not UnknownType).ToList();
        if (known is { Count: > 0 })
        {
            var inferred = UnionType.Normalize(known);
            if (inferred is not UnknownType)
                fix = new DiagnosticFix(DiagnosticFixKinds.ReturnType,
                    new[] { TypeText.Format(inferred, _currentModuleName) });
        }

        Warn(f.Span,
            "Функция без явного типа возвращаемого значения. Укажите ': Тип' — " +
            "иначе результат вызова не типизируется.",
            LintRuleCodes.MissingReturnAnnotation, fix);
    }

    // ───────────── Правило 3: объявлен тип возврата, но нет Возврат ─────────────

    /// <summary>
    /// <c>Функция А3(В): Число</c> без <c>Возврат</c> (или с <c>Возврат</c> не во всех
    /// ветках) — в 1С такая функция «провалится» в конец и вернёт <c>Неопределено</c>,
    /// нарушив объявленный тип. Severity: Error (soundness). Не срабатывает, если
    /// <c>Неопределено</c>/<c>Null</c> совместимы с типом возврата (тогда падение
    /// в конец корректно).
    ///
    /// P4-14b: проверка control-flow — <see cref="AllPathsReturn"/> (учтены ветки
    /// <c>Если</c>/<c>ИначеЕсли</c>/<c>Иначе</c>, <c>Попытка</c> и
    /// <c>ВызватьИсключение</c>). Циклы считаются «могут не выполниться»: даже
    /// <c>Пока Истина Цикл Возврат ... КонецЦикла</c> без выхода не считается
    /// терминатором (в 1С такой цикл — почти всегда ошибка, и требовать от
    /// анализатора его доказательства не стоит).
    /// </summary>
    private void CheckMissingReturn(FuncDeclAst f, Type returnType)
    {
        if (!f.IsFunction || f.ReturnType is null) return;
        if (IsCompatible(returnType, Type.Undefined)) return;   // nullable — ок
        if (AllPathsReturn(f.Body)) return;

        if (!ContainsReturn(f.Body))
            Error(f.Span,
                $"Функция объявляет возврат '{returnType}', но в теле нет 'Возврат'. " +
                "В 1С она вернёт 'Неопределено'.",
                LintRuleCodes.MissingReturn);
        else
            Error(f.Span,
                $"Функция объявляет возврат '{returnType}', но не все ветки выполнения " +
                "завершаются 'Возврат'. В 1С такой путь вернёт 'Неопределено'.",
                LintRuleCodes.MissingReturn);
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
            "'Неопределено'. Добавьте 'Возврат X' или объявите как 'Процедуру'.",
            LintRuleCodes.MissingReturnValue);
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

    /// <summary>
    /// P4-14b: все пути выполнения блока завершаются <c>Возврат</c> или
    /// <c>ВызватьИсключение</c> (то есть блок не может «провалиться» в конец).
    ///
    /// Учитываются: ветвление с полным набором веток (<c>Если … ИначеЕсли … Иначе</c>,
    /// все ветки — терминаторы), <c>Попытка … Исключение</c> (терминатор —
    /// если терминатор в обеих частях: нормальный путь и путь обработки ошибки),
    /// линейный блок (перебор до первого терминатора), метка с телом.
    ///
    /// Не учитываются (считаются «может не завершиться»): циклы любой формы
    /// (даже <c>Пока Истина</c>), вызовы методов, <c>Возврат;</c> без значения
    /// в процедуре. Консервативно в сторону «не доказано» — лучше лишняя
    /// диагностика «не все ветки возвращают», чем пропущенный <c>Неопределено</c>.
    /// </summary>
    private static bool AllPathsReturn(BlockStmtAst block)
    {
        foreach (var stmt in block.Statements)
            if (TerminatesFlow(stmt)) return true;
        return false;
    }

    private static bool TerminatesFlow(StmtAst stmt) => stmt switch
    {
        ReturnStmtAst or RaiseStmtAst => true,
        BlockStmtAst b => AllPathsReturn(b),
        IfStmtAst i => i.ElseBody is not null
                       && AllPathsReturn(i.ThenBody)
                       && i.ElseIfs.All(e => AllPathsReturn(e.Body))
                       && AllPathsReturn(i.ElseBody),
        TryStmtAst t => AllPathsReturn(t.TryBody) && AllPathsReturn(t.ExceptBody),
        LabelStmtAst l => l.Inner is not null && TerminatesFlow(l.Inner),
        _ => false,
    };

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
                Warn(stmt.Span, "Недостижимый код: оператор не выполнится.",
                    LintRuleCodes.UnreachableCode);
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
                    Error(stmt.Span, "'Прервать' вне цикла.", LintRuleCodes.BreakOutsideLoop);
                return true;

            case ContinueStmtAst:
                if (loopDepth == 0)
                    Error(stmt.Span, "'Продолжить' вне цикла.", LintRuleCodes.ContinueOutsideLoop);
                return true;

            case IfStmtAst i:
                WalkBlock(i.ThenBody, loopDepth);
                foreach (var (_, body) in i.ElseIfs) WalkBlock(body, loopDepth);
                if (i.ElseBody is not null) WalkBlock(i.ElseBody, loopDepth);
                // P4-14b: если все ветки — терминаторы, код после `Если` недостижим.
                return TerminatesFlow(i);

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
                // P4-14b: терминатор в обеих частях → код после `Попытка` недостижим.
                return TerminatesFlow(t);

            case LabelStmtAst l:
                return l.Inner is not null && WalkStmt(l.Inner, loopDepth);

            default:
                return false;
        }
    }
}
