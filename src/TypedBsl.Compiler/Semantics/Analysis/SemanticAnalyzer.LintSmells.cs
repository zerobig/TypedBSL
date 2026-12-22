using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.Compiler.Semantics.Analysis;

public sealed partial class SemanticAnalyzer
{
    // ───────────── Code smells: правила по узлам AST (lint, P4-14) ─────────────
    //
    // Правила 1–6 (возвраты, generic-параметры, недостижимый код, циклы) —
    // SemanticAnalyzer.Lint.cs. Здесь — проверки, которым достаточно одного
    // узла: состояние не накапливается, обход — через AstQuery.ChildrenOf.
    //
    //   7. Constant condition  — `Если Истина`/`Если Ложь`, `?(Истина, А, Б)`,
    //                            `Пока Истина` без выхода из цикла. Warning.
    //   8. Self assignment     — `X = X;`. Warning.
    //   9. Self comparison     — `X = X` в выражении. Warning.
    //  10. Empty exception     — `Попытка … Исключение КонецПопытки;`. Warning.
    //  11. Double negation     — `Не (Не X)`. Warning.
    //  12. Lonely if           — `Иначе` + вложенный `Если` вместо `ИначеЕсли`. Warning.
    //  13. Useless return      — `Возврат;` последним оператором процедуры. Warning.
    //
    // Все правила — code smell (не soundness): типизация их не ловит, поэтому
    // severity всегда Warning, эскалация в --strict не делается.

    private void CheckCodeSmells(FuncDeclAst f)
    {
        WalkSmells(f.Body);
        CheckUselessReturn(f);
    }

    private void WalkSmells(AstNode node)
    {
        switch (node)
        {
            case IfStmtAst i:
                CheckConstantCondition(i.Condition);
                foreach (var (cond, _) in i.ElseIfs) CheckConstantCondition(cond);
                CheckLonelyIf(i);
                break;

            case WhileStmtAst w:
                CheckLoopCondition(w);
                break;

            case TernaryExprAst t:
                CheckConstantCondition(t.Condition);
                break;

            case AssignmentStmtAst a:
                CheckSelfAssign(a);
                break;

            case BinaryExprAst b:
                CheckSelfCompare(b);
                break;

            case UnaryExprAst u:
                CheckDoubleNegation(u);
                break;

            case TryStmtAst t:
                CheckEmptyExcept(t);
                break;
        }

        foreach (var child in AstQuery.ChildrenOf(node))
            WalkSmells(child);
    }

    // ───────────── Правило 7: константное условие ─────────────

    /// <summary>
    /// 7. Условие — булевый литерал (<c>Если Истина Тогда</c>, <c>Если Ложь Тогда</c>,
    /// тернарный оператор <c>?(Истина, А, Б)</c>): ветка выполняется всегда или
    /// никогда — это отладка или ошибка. ESLint: <c>no-constant-condition</c>.
    ///
    /// Для <c>Пока Истина Цикл</c> — отдельно (<see cref="CheckLoopCondition"/>):
    /// «бесконечный цикл с Прервать» — распространённый в 1С паттерн.
    /// </summary>
    private void CheckConstantCondition(ExprAst condition)
    {
        if (BooleanLiteral(condition) is not { } value) return;
        Warn(condition.Span, value
            ? "Условие всегда истинно — проверка не имеет смысла."
            : "Условие всегда ложно — ветка недостижима.",
            LintRuleCodes.ConstantCondition);
    }

    /// <summary>
    /// 7 (циклы). <c>Пока Истина Цикл</c> без <c>Прервать</c>/<c>Возврат</c>/
    /// <c>ВызватьИсключение</c> — цикл не завершится; <c>Пока Ложь</c> — тело
    /// не выполнится ни разу. <c>Пока Истина</c> с выходом — норма (как
    /// <c>while (true)</c> в ESLint: <c>checkLoops: allExceptWhileTrue</c>).
    /// </summary>
    private void CheckLoopCondition(WhileStmtAst w)
    {
        if (BooleanLiteral(w.Condition) is not { } value) return;
        if (!value)
        {
            Warn(w.Condition.Span, "Условие цикла всегда ложно — цикл никогда не выполнится.",
                LintRuleCodes.ConstantCondition);
            return;
        }
        if (!HasLoopExit(w.Body))
            Warn(w.Condition.Span,
                "Условие цикла всегда истинно, а 'Прервать'/'Возврат'/'ВызватьИсключение' " +
                "в цикле нет — цикл не завершится.",
                LintRuleCodes.ConstantCondition);
    }

    private static bool? BooleanLiteral(ExprAst expr)
        => expr is LiteralExprAst { Kind: LiteralKind.Boolean, Value: bool value } ? value : null;

    /// <summary>
    /// Есть ли в теле цикла выход наружу: <c>Прервать</c> этого цикла (в
    /// вложенном цикле <c>Прервать</c> к нашему не относится),
    /// <c>Возврат</c>/<c>ВызватьИсключение</c> в любом месте, кроме лямбд
    /// (лямбда исполняется не в момент объявления).
    /// </summary>
    private static bool HasLoopExit(AstNode node, bool inNestedLoop = false)
    {
        foreach (var child in AstQuery.ChildrenOf(node))
        {
            switch (child)
            {
                case ReturnStmtAst or RaiseStmtAst:
                    return true;

                case BreakStmtAst when !inNestedLoop:
                    return true;

                case LambdaExprAst:
                    continue;

                case WhileStmtAst or ForStmtAst or ForEachStmtAst:
                    if (HasLoopExit(child, inNestedLoop: true)) return true;
                    continue;

                default:
                    if (HasLoopExit(child, inNestedLoop)) return true;
                    break;
            }
        }
        return false;
    }

    // ───────────── Правила 8–9: самосравнение ─────────────

    /// <summary>
    /// 8. <c>X = X;</c> — присваивание переменной самой себе. ESLint:
    /// <c>no-self-assign</c>; BSL LS: <c>SelfAssign</c>.
    /// Только простое имя: <c>X.Поле = X.Поле</c> не проверяется (нужно
    /// структурное сравнение выражений).
    /// </summary>
    private void CheckSelfAssign(AssignmentStmtAst a)
    {
        if (a.Target is IdentifierExprAst target && a.Value is IdentifierExprAst value
            && target.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase))
            Warn(a.Span, $"Присваивание переменной самой себе: '{target.Name} = {value.Name};'.",
                LintRuleCodes.SelfAssign);
    }

    /// <summary>
    /// 9. <c>X = X</c>, <c>X &lt;&gt; X</c>, <c>X &lt; X</c>… — сравнение с самим
    /// собой: результат предопределён (<c>X = X</c> всегда истина, <c>X &lt;&gt; X</c>
    /// — всегда ложь). ESLint: <c>no-self-compare</c>; PVS-Studio: V3001.
    /// </summary>
    private void CheckSelfCompare(BinaryExprAst b)
    {
        if (b.Op is not (BinaryOp.Eq or BinaryOp.Neq or BinaryOp.Lt
            or BinaryOp.Gt or BinaryOp.Lte or BinaryOp.Gte)) return;
        if (b.Left is IdentifierExprAst left && b.Right is IdentifierExprAst right
            && left.Name.Equals(right.Name, StringComparison.OrdinalIgnoreCase))
            Warn(b.Span, $"Сравнение '{left.Name}' с самим собой — результат предопределён.",
                LintRuleCodes.SelfCompare);
    }

    // ───────────── Правило 10: пустой обработчик исключения ─────────────

    /// <summary>
    /// 10. <c>Попытка … Исключение КонецПопытки;</c> — ошибка проглатывается
    /// молча. Стандарт 1С «Обработка исключений» требует действий в обработчике
    /// (запись в журнал, повторное исключение). BSL LS: <c>EmptyCodeBlock</c>.
    /// </summary>
    private void CheckEmptyExcept(TryStmtAst t)
    {
        if (t.ExceptBody.Statements.Count > 0) return;
        var span = t.ExceptBody.Span == SourceSpan.None ? t.Span : t.ExceptBody.Span;
        Warn(span,
            "Пустой обработчик исключения — ошибка проглатывается. Запишите её в журнал " +
            "или пробросьте дальше ('ВызватьИсключение').",
            LintRuleCodes.EmptyExcept);
    }

    // ───────────── Правило 11: двойное отрицание ─────────────

    /// <summary>
    /// 11. <c>Не (Не X)</c> — двойное отрицание, лишнее. Грамматика допускает
    /// только один <c>Не</c> перед операндом (<c>Не Не X</c> — синтаксическая
    /// ошибка), поэтому двойное отрицание выражается скобками. BSL LS: <c>DoubleNegatives</c>.
    /// </summary>
    private void CheckDoubleNegation(UnaryExprAst u)
    {
        if (u is { Op: UnaryOp.Not, Operand: UnaryExprAst { Op: UnaryOp.Not } })
            Warn(u.Span, "Двойное отрицание 'Не Не' — лишнее.", LintRuleCodes.DoubleNegation);
    }

    // ───────────── Правило 12: вложенный Если в Иначе ─────────────

    /// <summary>
    /// 12. <c>Если … Тогда … Иначе Если … Тогда … КонецЕсли; КонецЕсли;</c> —
    /// вложенный <c>Если</c> единственным оператором <c>Иначе</c> читается хуже,
    /// чем <c>ИначеЕсли</c>. ESLint: <c>no-lonely-if</c>.
    /// </summary>
    private void CheckLonelyIf(IfStmtAst i)
    {
        if (i.ElseIfs.Count > 0) return;
        if (i.ElseBody is { Statements.Count: 1 } elseBody
            && elseBody.Statements[0] is IfStmtAst nested)
            Warn(nested.Span, "Вложенный 'Если' единственным оператором 'Иначе' — используйте 'ИначеЕсли'.",
                LintRuleCodes.LonelyIf);
    }

    // ───────────── Правило 13: лишний Возврат в конце процедуры ─────────────

    /// <summary>
    /// 13. <c>Процедура П() … Возврат; КонецПроцедуры</c> — <c>Возврат;</c>
    /// последним оператором тела ничего не меняет. ESLint: <c>no-useless-return</c>.
    /// В функции голый <c>Возврат;</c> — ошибка семантики (P4-24c), не lint.
    /// </summary>
    private void CheckUselessReturn(FuncDeclAst f)
    {
        if (f.IsFunction || f.Body.Statements.Count == 0) return;
        if (f.Body.Statements[^1] is ReturnStmtAst { Value: null } ret)
            Warn(ret.Span, "Лишний 'Возврат' в конце процедуры.", LintRuleCodes.UselessReturn);
    }
}
