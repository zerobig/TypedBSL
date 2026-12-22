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
    //  14. Duplicate condition — условие `ИначеЕсли` повторяет уже проверенное. Warning.
    //  15. Duplicate branch    — две ветки `Если` с одинаковым кодом. Warning.
    //  16. Duplicate alternative — `Число | Число` в аннотации типа (union). Warning.
    //                            Дубль в `Когда A | A` — уже Error семантики.
    //  17. StrTemplate args    — плейсхолдеры `СтрШаблон` не совпадают с аргументами. Warning.
    //
    // Все правила — code smell (не soundness): типизация их не ловит, поэтому
    // severity всегда Warning, эскалация в --strict не делается.

    private void CheckCodeSmells(FuncDeclAst f)
    {
        WalkSmells(f.Body);
        CheckUselessReturn(f);
        // Аннотации сигнатуры в тело не входят — проверяем отдельно.
        foreach (var p in f.Params) CheckDuplicateUnionAlternatives(p.Type);
        CheckDuplicateUnionAlternatives(f.ReturnType);
        foreach (var v in f.LocalVars) CheckDuplicateUnionAlternatives(v.Type);
    }

    private void WalkSmells(AstNode node)
    {
        switch (node)
        {
            case IfStmtAst i:
                CheckConstantCondition(i.Condition);
                foreach (var (cond, _) in i.ElseIfs) CheckConstantCondition(cond);
                CheckLonelyIf(i);
                CheckDuplicateConditions(i);
                CheckDuplicateBranches(i);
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

            case CallExprAst c:
                CheckStrTemplateArgs(c);
                break;

            case VarDeclStmtAst v:
                CheckDuplicateUnionAlternatives(v.Decl.Type);
                break;

            case LetStmtAst let:
                CheckDuplicateUnionAlternatives(let.Type);
                break;

            case ParamAst p:
                // Параметры лямбд (параметры функции проверяются в CheckCodeSmells).
                CheckDuplicateUnionAlternatives(p.Type);
                break;

            case NewExprAst n:
                foreach (var ta in n.TypeArgsOrEmpty) CheckDuplicateUnionAlternatives(ta);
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

    // ───────────── Правило 14: дублирующееся условие ─────────────

    /// <summary>
    /// 14. <c>Если X Тогда … ИначеЕсли X Тогда …</c> — условие ветки
    /// <c>ИначеЕсли</c> повторяет уже проверенное выше условие: ветка
    /// недостижима. Сравнение структурное (<see cref="AstFingerprint"/>),
    /// поэтому ловятся и одинаковые по смыслу выражения с разным регистром
    /// (<c>X &gt; 0</c> и <c>X&gt;0</c>).
    /// ESLint: <c>no-dupe-else-if</c>; BSL LS: <c>IfElseDuplicatedCondition</c>.
    /// </summary>
    private void CheckDuplicateConditions(IfStmtAst i)
    {
        if (i.ElseIfs.Count == 0) return;
        var seen = new HashSet<string>(StringComparer.Ordinal) { AstFingerprint.Of(i.Condition) };
        foreach (var (cond, _) in i.ElseIfs)
        {
            if (!seen.Add(AstFingerprint.Of(cond)))
                Warn(cond.Span,
                    "Условие 'ИначеЕсли' повторяет уже проверенное условие — ветка недостижима.",
                    LintRuleCodes.DuplicateCondition);
        }
    }

    // ───────────── Правило 15: одинаковые ветки Если ─────────────

    /// <summary>
    /// 15. <c>Если X Тогда A; Иначе A;</c> (и <c>ИначеЕсли</c>) — код веток
    /// совпадает, значит условие на результат не влияет: ветки стоит объединить
    /// или это ошибка копипасты. Пустые ветки не сравниваются (их ловит
    /// правило пустых блоков, в пуле идей). PVS-Studio: V3004;
    /// BSL LS: <c>IfElseDuplicatedCodeBlock</c>.
    /// </summary>
    private void CheckDuplicateBranches(IfStmtAst i)
    {
        var branches = new List<(string Kind, BlockStmtAst Body)>(2 + i.ElseIfs.Count)
        {
            ("Если", i.ThenBody),
        };
        foreach (var (_, body) in i.ElseIfs) branches.Add(("ИначеЕсли", body));
        if (i.ElseBody is not null) branches.Add(("Иначе", i.ElseBody));

        for (var j = 1; j < branches.Count; j++)
        {
            var (kind, body) = branches[j];
            if (body.Statements.Count == 0) continue;
            var key = AstFingerprint.Of(body);
            for (var k = 0; k < j; k++)
            {
                var (prevKind, prevBody) = branches[k];
                if (prevBody.Statements.Count == 0) continue;
                if (!string.Equals(AstFingerprint.Of(prevBody), key, StringComparison.Ordinal))
                    continue;
                var span = body.Span == SourceSpan.None ? i.Span : body.Span;
                Warn(span,
                    $"Ветка '{kind}' повторяет ветку '{prevKind}' — одинаковый код в разных ветках.",
                    LintRuleCodes.DuplicateBranch);
                break;
            }
        }
    }

    // ───────────── Правило 16: дублирующаяся альтернатива ─────────────

    /// <summary>
    /// 16. <c>Число | Число</c> в аннотации типа — альтернатива повторяется:
    /// <c>UnionType.Normalize</c> молча выбрасывает дубль, поэтому тип не ломается,
    /// но исходник читается хуже и обычно означает опечатку копипасты.
    /// Дубль в or-паттерне (<c>Когда A | A</c>) проверять не нужно — это уже
    /// Error семантики («Недостижимый паттерн/литерал»).
    /// Сравнение структурное (<see cref="AstFingerprint"/>): <c>Число | число</c> —
    /// дубль (BSL регистронезависим).
    ///
    /// Обходит <see cref="TypeRef"/>-дерево (оно не входит в
    /// <see cref="AstQuery.ChildrenOf"/>): <c>Перем X: Число | Число</c>,
    /// <c>Функция Ф(А: Строка | Строка)</c>, <c>Новый Массив&lt;Число | Число&gt;()</c>.
    /// </summary>
    private void CheckDuplicateUnionAlternatives(TypeRef? typeRef)
    {
        switch (typeRef)
        {
            case UnionTypeRef u:
                CheckUnionAlternatives(u);
                foreach (var alt in u.Alternatives) CheckDuplicateUnionAlternatives(alt);
                break;

            case NamedTypeRef n:
                foreach (var ta in n.TypeArgsOrEmpty) CheckDuplicateUnionAlternatives(ta);
                break;

            case FunctionTypeRef f:
                foreach (var p in f.Parameters) CheckDuplicateUnionAlternatives(p);
                CheckDuplicateUnionAlternatives(f.Return);
                break;

            case StructTypeRef s:
                foreach (var v in s.Fields.Values) CheckDuplicateUnionAlternatives(v);
                break;
        }
    }

    private void CheckUnionAlternatives(UnionTypeRef u)
    {
        if (u.Alternatives.Count < 2) return;
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var alt in u.Alternatives)
        {
            if (seen.Add(AstFingerprint.OfType(alt))) continue;
            var name = alt is NamedTypeRef n ? n.Name.ToString() : "альтернатива";
            Warn(alt.Span,
                $"Тип '{name}' повторяется в union-типе — альтернатива избыточна.",
                LintRuleCodes.DuplicateAlternative);
        }
    }

    // ───────────── Правило 17: СтрШаблон — аргументы vs шаблон ─────────────

    /// <summary>
    /// 17. <c>СтрШаблон("%1 %2", А)</c> — в шаблоне есть <c>%2</c>, а второго
    /// аргумента нет (1С подставит пустую строку); <c>СтрШаблон("%1", А, Б)</c>
    /// — лишний аргумент, который в шаблоне не используется. Проверяется только
    /// литеральный шаблон (первый аргумент — строковый литерал): вычислять
    /// строки константным сворачиванием линтер не умеет. 1С: <c>%1</c>…<c>%10</c>,
    /// <c>%%</c> — экранированный процент. PVS-Studio: V3025;
    /// BSL LS: <c>IncorrectUseOfStrTemplate</c>.
    /// </summary>
    private void CheckStrTemplateArgs(CallExprAst call)
    {
        if (call.Target is not IdentifierExprAst { Name: var name }) return;
        if (!name.Equals("СтрШаблон", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("StrTemplate", StringComparison.OrdinalIgnoreCase)) return;
        if (call.Arguments.Count == 0) return;
        if (StringLiteralContent(call.Arguments[0]) is not { } template) return;

        var used = new HashSet<int>();
        var max = 0;
        for (var i = 0; i < template.Length; i++)
        {
            if (template[i] != '%') continue;
            // `%%` — экранированный процент, не плейсхолдер.
            if (i + 1 < template.Length && template[i + 1] == '%')
            {
                i++;
                continue;
            }
            var j = i + 1;
            while (j < template.Length && char.IsAsciiDigit(template[j])) j++;
            if (j == i + 1) continue;
            if (int.TryParse(template.AsSpan(i + 1, j - i - 1), out var n) && n is >= 1 and <= 10)
            {
                used.Add(n);
                if (n > max) max = n;
            }
            i = j - 1;
        }

        var passed = call.Arguments.Count - 1;
        if (max > passed)
        {
            Warn(call.Span,
                $"Шаблон 'СтрШаблон' использует плейсхолдеры до %{max}, а аргументов передано: {passed}.",
                LintRuleCodes.StrTemplateArgs);
            return;
        }
        if (passed > used.Count)
            Warn(call.Span,
                $"В 'СтрШаблон' передано больше аргументов ({passed}), чем плейсхолдеров " +
                $"в шаблоне ({used.Count}) — лишние не используются.",
                LintRuleCodes.StrTemplateArgs);
    }
}
