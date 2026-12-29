using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Query;
using static TypedBsl.Compiler.Semantics.Types.TypeCompat;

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
    //  19. Duplicate case branch — две ветки `Выбор` с одинаковым телом. Warning.
    //  20. Redundant null compare — `X = Неопределено`, когда тип X его не допускает. Warning.
    //  21. Redundant type check — `ЭтоТипЗнч(X, T)` по уже точному типу X. Warning.
    //  22. Compare with boolean — `X = Истина` / `X = Ложь`. Warning.
    //  23. Useless ternary     — `?(Условие, Истина, Ложь)`. Warning.
    //  24. Nested ternary      — тернарник в ветке тернарника. Warning.
    //  25. Param reassign      — присваивание параметру метода/лямбды. Warning.
    //  26. Empty block         — пустой блок `Если`/цикла/`Попытка`. Warning.
    //  27. Redundant object access — `ЭтотОбъект.Метод()`. Warning.
    //  28. Yoda conditions     — константа слева в сравнении. Warning.
    //  29. Using goto          — `Перейти` и метки. Warning.
    //  30. Unused lambda param — параметр лямбды не читается в теле. Warning.
    //  31. Deep nesting        — вложенность блоков больше 4. Warning.
    //  32. Too many returns    — больше 5 `Возврат` в функции. Warning.
    //  35. Explicit any        — тип `Любое`/`Any` в аннотации (типизация для
    //                            значения выключается). Warning.
    //
    // Все правила — code smell (не soundness): типизация их не ловит, поэтому
    // severity всегда Warning, эскалация в --strict не делается.

    private void CheckCodeSmells(FuncDeclAst f)
    {
        WalkSmells(f.Body, ParamNames(f.Params));
        CheckUselessReturn(f);
        CheckNestingDepth(f);
        CheckTooManyReturns(f);
        CheckTooManyParams(f);
        // Аннотации сигнатуры в тело не входят — проверяем отдельно.
        foreach (var p in f.Params)
        {
            CheckDuplicateUnionAlternatives(p.Type);
            CheckExplicitAny(p.Type);
        }
        CheckDuplicateUnionAlternatives(f.ReturnType);
        CheckExplicitAny(f.ReturnType);
        foreach (var v in f.LocalVars)
        {
            CheckDuplicateUnionAlternatives(v.Type);
            CheckExplicitAny(v.Type);
        }
    }

    /// <summary>
    /// Обход тела функции. <paramref name="paramNames"/> — параметры текущего
    /// метода/лямбды (правило 25 <c>param-reassign</c>): при входе в лямбду к
    /// набору добавляются её параметры (замыкание видит и внешние параметры).
    /// </summary>
    private void WalkSmells(AstNode node, IReadOnlySet<string> paramNames)
    {
        switch (node)
        {
            case IfStmtAst i:
                CheckConstantCondition(i.Condition);
                foreach (var (cond, _) in i.ElseIfs) CheckConstantCondition(cond);
                CheckLonelyIf(i);
                CheckDuplicateConditions(i);
                CheckDuplicateBranches(i);
                CheckEmptyIfBranches(i);
                break;

            case WhileStmtAst w:
                CheckLoopCondition(w);
                CheckEmptyBlock(w.Body, "Пока", w.Span);
                break;

            case ForStmtAst f:
                CheckEmptyBlock(f.Body, "Для", f.Span);
                break;

            case ForEachStmtAst fe:
                CheckEmptyBlock(fe.Body, "Для Каждого", fe.Span);
                break;

            case TernaryExprAst t:
                CheckConstantCondition(t.Condition);
                CheckUselessTernary(t);
                CheckNestedTernary(t);
                break;

            case AssignmentStmtAst a:
                CheckSelfAssign(a);
                CheckParamReassign(a, paramNames);
                break;

            case BinaryExprAst b:
                CheckSelfCompare(b);
                CheckCompareWithBoolean(b);
                CheckYodaCondition(b);
                CheckRedundantNullComparison(b);
                CheckRedundantCoalesce(b);
                break;

            case UnaryExprAst u:
                CheckDoubleNegation(u);
                break;

            case TryStmtAst t:
                CheckEmptyExcept(t);
                CheckSwallowedException(t);
                CheckEmptyBlock(t.TryBody, "Попытка", t.Span);
                break;

            case CallExprAst c:
                CheckStrTemplateArgs(c);
                CheckRedundantTypeCheck(c);
                break;

            case MemberAccessExprAst m:
                CheckRedundantObjectAccess(m);
                CheckRedundantSafeAccess(m);
                break;

            case CaseExprAst ce:
                CheckDuplicateCaseBranches(ce);
                break;

            case GotoStmtAst g:
                CheckUsingGoto(g.Span);
                break;

            case LabelStmtAst lbl:
                CheckUsingGoto(lbl.Span);
                break;

            case LambdaExprAst lam:
            {
                CheckUnusedLambdaParams(lam);
                var inner = WithLambdaParams(paramNames, lam.Params);
                foreach (var child in AstQuery.ChildrenOf(lam))
                    WalkSmells(child, inner);
                return;   // дети уже обойдены с новым набором параметров
            }

            case VarDeclStmtAst v:
                CheckDuplicateUnionAlternatives(v.Decl.Type);
                CheckExplicitAny(v.Decl.Type);
                break;

            case LetStmtAst let:
                CheckDuplicateUnionAlternatives(let.Type);
                CheckExplicitAny(let.Type);
                break;

            case ParamAst p:
                // Параметры лямбд (параметры функции проверяются в CheckCodeSmells).
                CheckDuplicateUnionAlternatives(p.Type);
                CheckExplicitAny(p.Type);
                break;

            case NewExprAst n:
                foreach (var ta in n.TypeArgsOrEmpty)
                {
                    CheckDuplicateUnionAlternatives(ta);
                    CheckExplicitAny(ta);
                }
                break;
        }

        foreach (var child in AstQuery.ChildrenOf(node))
            WalkSmells(child, paramNames);
    }

    private static HashSet<string> ParamNames(IReadOnlyList<ParamAst> parameters)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in parameters) names.Add(p.Name);
        return names;
    }

    private static HashSet<string> WithLambdaParams(
        IReadOnlySet<string> outer, IReadOnlyList<ParamAst> parameters)
    {
        var names = new HashSet<string>(outer, StringComparer.OrdinalIgnoreCase);
        foreach (var p in parameters) names.Add(p.Name);
        return names;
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

    // ───────────── Правило 35: явный тип «Любое» ─────────────

    /// <summary>
    /// 35. <c>Любое</c>/<c>Any</c> в аннотации типа — тот же <c>any</c> из
    /// TypeScript: типизация для значения выключается (<c>Type.Unknown</c>), и
    /// именно там, где автор написал тип руками, проверки перестают работать.
    /// Обычно это заглушка «пока не знаю тип»: её заменяют конкретным типом,
    /// union'ом или generic-параметром (<c>Функция Ф&lt;Т&gt;(З: Т)</c>). В
    /// тестовом фреймворке <c>Любое</c> осознанно (утверждения принимают любое
    /// значение), поэтому <c>TypedBsl.Testing</c> идёт с <c>Lint = false</c>.
    ///
    /// Сравнение — по написанному имени (<c>Любое</c>/<c>Any</c>, BSL
    /// регистронезависим), а не по разрешённому типу: оба дают <c>Unknown</c>.
    /// Обходит <see cref="TypeRef"/>-дерево целиком (оно не входит в
    /// <see cref="AstQuery.ChildrenOf"/>): <c>Перем X: Любое</c>,
    /// <c>Функция Ф(А: Любое): Любое</c>, <c>Новый Массив&lt;Любое&gt;()</c>,
    /// <c>Число | Любое</c>, <c>(Любое) =&gt; Любое</c>.
    /// Severity: Warning всегда (запах кода, не soundness).
    /// </summary>
    private void CheckExplicitAny(TypeRef? typeRef)
    {
        switch (typeRef)
        {
            case NamedTypeRef n:
                if (IsAnyTypeName(n.Name.ToString()))
                    Warn(n.Span,
                        $"Тип '{n.Name}' — явный any: типизация для значения выключается. " +
                        "Укажите конкретный тип или generic-параметр.",
                        LintRuleCodes.ExplicitAny);
                foreach (var ta in n.TypeArgsOrEmpty) CheckExplicitAny(ta);
                break;

            case UnionTypeRef u:
                foreach (var alt in u.Alternatives) CheckExplicitAny(alt);
                break;

            case FunctionTypeRef f:
                foreach (var p in f.Parameters) CheckExplicitAny(p);
                CheckExplicitAny(f.Return);
                break;

            case StructTypeRef s:
                foreach (var v in s.Fields.Values) CheckExplicitAny(v);
                break;
        }
    }

    /// <summary>«Любое»/«Any» — имя типа, выключающее типизацию (BSL регистронезависим).</summary>
    private static bool IsAnyTypeName(string name) =>
        string.Equals(name, "Любое", StringComparison.OrdinalIgnoreCase)
        || string.Equals(name, "Any", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Правило 35 на аннотациях уровня модуля: их не обходит ни
    /// <see cref="CheckFunction"/> (переменные модуля — <c>Перем X: Любое Экспорт</c>),
    /// ни <see cref="CheckCodeSmells"/> (типы полей <c>Рекорд</c>а, <c>Псевдоним</c>а
    /// и bound'ы generic-параметров). Аннотации методов проверяются функциональным
    /// путём: <c>RecordDesugarPass</c> кладёт helper-копии методов <c>Рекорд</c>а в
    /// <c>module.Declarations</c> до семантического прохода. Вызывается только при
    /// <c>_lint</c> — вне линтера правила 35 быть не должно.
    /// </summary>
    private void CheckModuleTypeAnnotations(ModuleAst module)
    {
        foreach (var v in module.Variables) CheckExplicitAny(v.Type);

        foreach (var a in module.AliasesOrEmpty)
        {
            CheckExplicitAny(a.Type);
            foreach (var bound in a.GenericParamBoundsOrEmpty.Values) CheckExplicitAny(bound);
        }

        foreach (var r in module.RecordsOrEmpty)
        {
            CheckExplicitAny(r.AliasType);
            foreach (var field in r.Fields) CheckExplicitAny(field.Type);
            foreach (var bound in r.GenericParamBoundsOrEmpty.Values) CheckExplicitAny(bound);
            // P2-10: аннотации методов Record'а проверяются через helper'ы —
            // `RecordDesugarPass` кладёт копию метода в `module.Declarations`
            // (у generic-Record'а helper тоже есть, с параметрами типа Record'а).
            // Исключение — коллизия имён параметров типа: helper'а нет.
            foreach (var m in r.MethodsOrEmpty)
            {
                if (!RecordMethodGenerics.HasCollision(r, m)) continue;
                foreach (var p in m.Params) CheckExplicitAny(p.Type);
                CheckExplicitAny(m.ReturnType);
                foreach (var bound in m.GenericParamBoundsOrEmpty.Values) CheckExplicitAny(bound);
            }
        }

        foreach (var f in module.Declarations)
            foreach (var bound in f.GenericParamBoundsOrEmpty.Values) CheckExplicitAny(bound);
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

    // ───────────── Правило 19: одинаковые ветки Выбор ─────────────

    /// <summary>
    /// 19. <c>Выбор X Когда 1 => А Когда 2 => А КонецВыбора</c> — тела ветвей
    /// совпадают: различие условий на результат не влияет (ветки стоит объединить
    /// в or-паттерн <c>Когда 1 | 2 => А</c> или это копипаста). Обобщение
    /// правила 15 на <c>Выбор</c>; сравнение структурное (<see cref="AstFingerprint"/>).
    /// PVS-Studio: V3004; BSL LS: <c>IfElseDuplicatedCodeBlock</c>.
    /// </summary>
    private void CheckDuplicateCaseBranches(CaseExprAst c)
    {
        var branches = new List<(string Kind, ExprAst Body)>(c.Branches.Count + 1);
        foreach (var b in c.Branches) branches.Add(("Когда", b.Body));
        if (c.Else is not null) branches.Add(("Иначе", c.Else));

        for (var j = 1; j < branches.Count; j++)
        {
            var (kind, body) = branches[j];
            var key = AstFingerprint.Of(body);
            for (var k = 0; k < j; k++)
            {
                var (prevKind, prevBody) = branches[k];
                if (!string.Equals(AstFingerprint.Of(prevBody), key, StringComparison.Ordinal))
                    continue;
                Warn(body.Span == SourceSpan.None ? c.Span : body.Span,
                    $"Ветка '{kind}' повторяет ветку '{prevKind}' — одинаковый код в разных ветках 'Выбор'.",
                    LintRuleCodes.DuplicateCaseBranch);
                break;
            }
        }
    }

    // ───────────── Правило 20: лишнее сравнение с Неопределено ─────────────

    /// <summary>
    /// 20. <c>Если X = Неопределено Тогда</c>, где <c>X: Число</c> (тип не
    /// допускает <c>Неопределено</c>/<c>Null</c>) — условие всегда ложно, а
    /// <c>X &lt;&gt; Неопределено</c> — всегда истинно. Тип берётся из таблицы
    /// типизации (<see cref="TryGetType(SourceSpan)"/>): <c>Unknown</c>,
    /// union и type-var пропускаются (там сравнение осмысленно).
    /// ESLint / TS: <c>no-unnecessary-condition</c>.
    /// </summary>
    private void CheckRedundantNullComparison(BinaryExprAst b)
    {
        if (b.Op is not (BinaryOp.Eq or BinaryOp.Neq)) return;
        if (IsUndefinedOrNullLiteral(b.Left) == IsUndefinedOrNullLiteral(b.Right)) return;
        var other = IsUndefinedOrNullLiteral(b.Left) ? b.Right : b.Left;

        var type = TryGetType(other.Span);
        if (type is null or UnknownType or TypeVarType) return;
        if (IsCompatible(type, Type.Undefined) || IsCompatible(type, Type.Null)) return;

        Warn(b.Span,
            $"Сравнение с 'Неопределено'/'Null' для типа '{type}' — всегда " +
            $"{(b.Op == BinaryOp.Neq ? "истина" : "ложь")}: тип не допускает такое значение.",
            LintRuleCodes.RedundantNullComparison);
    }

    // ───────────── Правило 41: лишний `??` ─────────────

    /// <summary>
    /// 41. <c>А ?? Б</c>, где тип <c>А</c> не допускает <c>Неопределено</c>:
    /// левая часть всегда определена, правый операнд никогда не вычисляется.
    /// Аналог правила 20 для <c>??</c> (P3-21). <c>Unknown</c>, union с
    /// <c>Неопределено</c> и type-параметры пропускаются — там <c>??</c>
    /// осмыслен. Severity: Warning.
    /// </summary>
    private void CheckRedundantCoalesce(BinaryExprAst b)
    {
        if (b.Op != BinaryOp.Coalesce) return;

        var type = TryGetType(b.Left.Span);
        if (type is null or UnknownType or TypeVarType) return;
        if (IsCompatible(type, Type.Undefined)) return;

        Warn(b.Span,
            $"Слева от '??' тип '{type}' — 'Неопределено' там невозможно, " +
            "правый операнд не вычислится.",
            LintRuleCodes.RedundantCoalesce);
    }

    // ───────────── Правило 42: лишний `?.` ─────────────

    /// <summary>
    /// 42. <c>Х?.Член</c> (и <c>Х?.Метод()</c>), где тип <c>Х</c> не допускает
    /// <c>Неопределено</c>: опциональная цепочка ничего не проверяет — хватит
    /// обычной точки. Аналог правила 20 для <c>?.</c> (P3-21). <c>Unknown</c>,
    /// union с <c>Неопределено</c> и type-параметры пропускаются. Severity: Warning.
    /// </summary>
    private void CheckRedundantSafeAccess(MemberAccessExprAst m)
    {
        if (!m.Safe) return;

        var type = TryGetType(m.Target.Span);
        if (type is null or UnknownType or TypeVarType) return;
        if (IsCompatible(type, Type.Undefined)) return;

        Warn(m.Span,
            $"'?.' на типе '{type}': 'Неопределено' там невозможно — " +
            "достаточно обычной точки.",
            LintRuleCodes.RedundantSafeAccess);
    }

    // ───────────── Правило 21: ЭтоТипЗнч по точному типу ─────────────

    /// <summary>
    /// 21. <c>X: Точка</c> → <c>ЭтоТипЗнч(X, Точка)</c> всегда истина: тип X уже
    /// известен и совпадает с проверяемым. Union и <c>Unknown</c> пропускаются
    /// (проверка там осмысленна). Второй аргумент — имя Record'а (второй
    /// аргумент-идентификатор типизация не кладёт в таблицу типов, поэтому
    /// Record резолвится через module-scope) либо строковый литерал с именем
    /// типа (<see cref="TypeConversion.FromName"/>).
    /// ESLint / TS: <c>no-unnecessary-condition</c>.
    /// </summary>
    private void CheckRedundantTypeCheck(CallExprAst call)
    {
        if (call.Target is not IdentifierExprAst { Name: var name }) return;
        if (!name.Equals("ЭтоТипЗнч", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("IsValueOfType", StringComparison.OrdinalIgnoreCase)) return;
        if (call.Arguments.Count < 2) return;
        if (call.Arguments[0] is not { } value || call.Arguments[1] is not { } typeArg) return;

        var valueType = TryGetType(value.Span);
        if (valueType is null or UnknownType or UnionType or TypeVarType) return;

        var checkType = TypeArgOf(typeArg);
        if (checkType is null or UnknownType) return;
        if (!SameType(valueType, checkType)) return;

        Warn(call.Span,
            $"Проверка 'ЭтоТипЗнч' по типу '{checkType}' всегда истинна: выражение уже имеет этот тип.",
            LintRuleCodes.RedundantTypeCheck);
    }

    /// <summary>
    /// Тип из второго аргумента <c>ЭтоТипЗнч</c>: имя Record'а (локального или
    /// квалифицированного <c>A.Point</c>) или строковый литерал с именем типа
    /// (<c>"Число"</c> — так записывают примитивы и платформенные типы).
    /// </summary>
    private Type? TypeArgOf(ExprAst arg)
    {
        switch (arg)
        {
            case IdentifierExprAst id:
                return TryGetType(id.Span) ?? ResolveRecordType(id.Name, _moduleScope);
            case MemberAccessExprAst m:
                return TryGetType(m.Span) ?? ResolveTypeArg(m, _moduleScope);
            case LiteralExprAst { Kind: LiteralKind.String } lit
                when StringLiteralContent(lit) is { } name:
                return TypeConversion.FromName(name);
            default:
                return null;
        }
    }


    // ───────────── Правило 22: сравнение с булевым литералом ─────────────

    /// <summary>
    /// 22. <c>Если Флаг = Истина Тогда</c> / <c>Если Флаг = Ложь Тогда</c> —
    /// сравнение с булевым литералом читается хуже, чем <c>Если Флаг Тогда</c> /
    /// <c>Если Не Флаг Тогда</c>. BSL LS: <c>CompareWithBoolean</c>.
    /// </summary>
    private void CheckCompareWithBoolean(BinaryExprAst b)
    {
        if (b.Op is not (BinaryOp.Eq or BinaryOp.Neq)) return;
        var leftBool = BooleanLiteral(b.Left) is not null;
        var rightBool = BooleanLiteral(b.Right) is not null;
        if (leftBool == rightBool) return;   // оба литерала или ни одного

        Warn(b.Span,
            "Сравнение с булевым литералом — лишнее: используйте 'Если X Тогда' или 'Если Не X Тогда'.",
            LintRuleCodes.CompareWithBoolean);
    }

    // ───────────── Правило 23: избыточный тернарник ─────────────

    /// <summary>
    /// 23. <c>?(Условие, Истина, Ложь)</c> — это просто <c>Условие</c>,
    /// <c>?(Условие, Ложь, Истина)</c> — <c>Не Условие</c>.
    /// BSL LS: <c>UselessTernaryOperator</c>.
    /// </summary>
    private void CheckUselessTernary(TernaryExprAst t)
    {
        if (BooleanLiteral(t.Then) is not { } then) return;
        if (BooleanLiteral(t.Else) is not { } els) return;
        if (then == els) return;   // ?(У, Истина, Истина) — это уже правило 7
        Warn(t.Span, then
                ? "Тернарный оператор возвращает 'Истина'/'Ложь' — достаточно самого условия."
                : "Тернарный оператор возвращает 'Ложь'/'Истина' — достаточно 'Не Условие'.",
            LintRuleCodes.UselessTernary);
    }

    // ───────────── Правило 24: вложенный тернарник ─────────────

    /// <summary>
    /// 24. Тернарник внутри другого тернарника: <c>?(A, ?(B, X, Y), Z)</c> —
    /// читается хуже, чем <c>Если</c>. BSL LS: <c>NestedTernaryOperator</c>.
    /// </summary>
    private void CheckNestedTernary(TernaryExprAst t)
    {
        if (t.Condition is TernaryExprAst inCondition) WarnNestedTernary(inCondition);
        if (t.Then is TernaryExprAst inThen) WarnNestedTernary(inThen);
        if (t.Else is TernaryExprAst inElse) WarnNestedTernary(inElse);
    }

    private void WarnNestedTernary(TernaryExprAst inner)
        => Warn(inner.Span,
            "Вложенный тернарный оператор — вынесите ветку в 'Если' или отдельную функцию.",
            LintRuleCodes.NestedTernary);

    // ───────────── Правило 25: присваивание параметру ─────────────

    /// <summary>
    /// 25. <c>Процедура П(X: Число) X = X + 1; КонецПроцедуры</c> — параметр
    /// изменяется в теле метода (или лямбды). Аргумент вызова при этом не
    /// меняется, а читатель ожидает неизменности входа.
    /// ESLint: <c>no-param-reassign</c>; BSL LS: <c>RewriteMethodParameter</c>.
    /// </summary>
    private void CheckParamReassign(AssignmentStmtAst a, IReadOnlySet<string> paramNames)
    {
        if (a.Target is not IdentifierExprAst target) return;
        if (!paramNames.Contains(target.Name)) return;
        Warn(a.Span,
            $"Присваивание параметру '{target.Name}' — параметр метода изменяется в теле.",
            LintRuleCodes.ParamReassign);
    }

    // ───────────── Правило 26: пустой блок ─────────────

    /// <summary>
    /// 26. <c>Если X Тогда Иначе … КонецЕсли</c>, <c>Пока X Цикл КонецЦикла</c>,
    /// <c>Для … Цикл КонецЦикла</c>, <c>Попытка КонецПопытки</c> — пустой блок:
    /// условие/цикл ничего не делают. Пустой <c>Исключение</c> — правило 10
    /// (<c>empty-except</c>). BSL LS: <c>EmptyCodeBlock</c>.
    /// </summary>
    private void CheckEmptyIfBranches(IfStmtAst i)
    {
        CheckEmptyBlock(i.ThenBody, "Если", i.Span);
        foreach (var (cond, body) in i.ElseIfs) CheckEmptyBlock(body, "ИначеЕсли", cond.Span);
        if (i.ElseBody is not null) CheckEmptyBlock(i.ElseBody, "Иначе", i.Span);
    }

    private void CheckEmptyBlock(BlockStmtAst? body, string what, SourceSpan fallback)
    {
        if (body is null || body.Statements.Count > 0) return;
        Warn(body.Span == SourceSpan.None ? fallback : body.Span,
            $"Пустой блок '{what}' ничего не делает.",
            LintRuleCodes.EmptyBlock);
    }


    // ───────────── Правило 27: избыточное обращение к ЭтотОбъект ─────────────

    /// <summary>
    /// 27. <c>ЭтотОбъект.Метод()</c> — внутри метода объекта к его членам можно
    /// обращаться без квалификатора. BSL LS: <c>RedundantAccessToObject</c>.
    /// </summary>
    private void CheckRedundantObjectAccess(MemberAccessExprAst m)
    {
        if (m.Target is not IdentifierExprAst { Name: var name }) return;
        if (!name.Equals("ЭтотОбъект", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("ThisObject", StringComparison.OrdinalIgnoreCase)) return;
        Warn(m.Span,
            $"Обращение '{name}.{m.Member}' избыточно — внутри метода объекта доступно '{m.Member}'.",
            LintRuleCodes.RedundantObjectAccess);
    }

    // ───────────── Правило 28: Yoda-условие ─────────────

    /// <summary>
    /// 28. <c>Если 5 = X Тогда</c> — константа слева от сравнения читается хуже,
    /// чем <c>Если X = 5 Тогда</c>. BSL LS: <c>YodaConditions</c>.
    /// </summary>
    private void CheckYodaCondition(BinaryExprAst b)
    {
        if (b.Op is not (BinaryOp.Eq or BinaryOp.Neq or BinaryOp.Lt
            or BinaryOp.Gt or BinaryOp.Lte or BinaryOp.Gte)) return;
        if (!IsConstantLiteral(b.Left) || IsConstantLiteral(b.Right)) return;
        Warn(b.Span,
            "Константа слева от сравнения (Yoda-условие) — поменяйте операнды местами.",
            LintRuleCodes.YodaConditions);
    }

    /// <summary>Литерал (в т.ч. с унарным знаком: <c>-1</c>, <c>+5</c>).</summary>
    private static bool IsConstantLiteral(ExprAst expr) => expr switch
    {
        LiteralExprAst => true,
        UnaryExprAst { Op: UnaryOp.Minus or UnaryOp.Plus, Operand: LiteralExprAst } => true,
        _ => false,
    };

    // ───────────── Правило 29: Перейти и метки ─────────────

    /// <summary>
    /// 29. <c>Перейти ~Метка;</c> и метки — неструктурный поток управления.
    /// BSL LS: <c>UsingGoto</c>.
    /// </summary>
    private void CheckUsingGoto(SourceSpan span)
        => Warn(span,
            "'Перейти' и метки — неструктурный поток управления; используйте циклы и условия.",
            LintRuleCodes.UsingGoto);


    // ───────────── Правило 30: неиспользуемый параметр лямбды ─────────────

    /// <summary>
    /// 30. <c>(X, Y) =&gt; X + 1</c> — параметр <c>Y</c> не читается в теле.
    /// Игнорируемые параметры по соглашению начинаются с <c>_</c> (<c>_</c>,
    /// <c>_Значение</c>). ESLint: <c>no-unused-vars</c> (args).
    /// </summary>
    private void CheckUnusedLambdaParams(LambdaExprAst lam)
    {
        if (lam.Params.Count == 0) return;
        var used = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectIdentifierNames(lam.Body, used);
        if (lam.BlockBody is not null) CollectIdentifierNames(lam.BlockBody, used);

        foreach (var p in lam.Params)
        {
            if (p.Name.StartsWith('_')) continue;
            if (used.Contains(p.Name)) continue;
            Warn(p.NameSpan ?? p.Span,
                $"Параметр лямбды '{p.Name}' не используется — обозначьте '_' или уберите из списка.",
                LintRuleCodes.UnusedLambdaParam);
        }
    }

    /// <summary>
    /// Все имена-идентификаторы в поддереве. Грубо (без учёта областей), зато
    /// без ложных срабатываний: затенение/вложенные лямбды дают только
    /// false negative.
    /// </summary>
    private static void CollectIdentifierNames(AstNode node, HashSet<string> names)
    {
        if (node is IdentifierExprAst id) names.Add(id.Name);
        foreach (var child in AstQuery.ChildrenOf(node)) CollectIdentifierNames(child, names);
    }


    // ───────────── Правило 31: глубокая вложенность блоков ─────────────

    private const int MaxNestingDepth = 4;

    /// <summary>
    /// 31. Вложенность управляющих конструкций (<c>Если</c>, циклы,
    /// <c>Попытка</c>, <c>Выбор</c>) больше <see cref="MaxNestingDepth"/> —
    /// метод тяжело читать; выделите вложенную часть в отдельную функцию.
    /// Лямбда — отдельная единица (глубина сбрасывается). Одно предупреждение
    /// на функцию. BSL LS: <c>NestedStatements</c>.
    /// </summary>
    private void CheckNestingDepth(FuncDeclAst f)
    {
        var reported = false;
        WalkNesting(f.Body, 0, ref reported);
    }

    private void WalkNesting(AstNode node, int depth, ref bool reported)
    {
        if (node is LambdaExprAst) return;
        var next = node is IfStmtAst or WhileStmtAst or ForStmtAst or ForEachStmtAst
            or TryStmtAst or CaseExprAst
            ? depth + 1
            : depth;
        if (next > MaxNestingDepth)
        {
            if (reported) return;
            reported = true;
            Warn(node.Span,
                $"Вложенность блоков {next} — больше допустимой ({MaxNestingDepth}). " +
                "Выделите вложенную часть в отдельную функцию.",
                LintRuleCodes.DeepNesting);
            return;
        }
        foreach (var child in AstQuery.ChildrenOf(node)) WalkNesting(child, next, ref reported);
    }

    // ───────────── Правило 32: много Возврат в функции ─────────────

    private const int MaxReturns = 5;

    /// <summary>
    /// 32. Больше <see cref="MaxReturns"/> <c>Возврат</c> в одной функции —
    /// много точек выхода, метод тяжело читать. <c>Возврат</c> внутри лямбд не
    /// считается (лямбда — отдельная функция). BSL LS: <c>TooManyReturns</c>.
    /// </summary>
    private void CheckTooManyReturns(FuncDeclAst f)
    {
        var count = CountReturns(f.Body);
        if (count <= MaxReturns) return;
        Warn(f.Span,
            $"В функции {count} операторов 'Возврат' (допустимо {MaxReturns}) — упростите метод.",
            LintRuleCodes.TooManyReturns);
    }

    private static int CountReturns(AstNode node)
    {
        if (node is LambdaExprAst) return 0;
        var count = node is ReturnStmtAst ? 1 : 0;
        foreach (var child in AstQuery.ChildrenOf(node)) count += CountReturns(child);
        return count;
    }

}
