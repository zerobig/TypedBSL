using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

public class LintRulesTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = false)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateWithLint().Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Правило 1: неиспользуемый generic-параметр ─────────────

    [Fact]
    public void Unused_Generic_Param_Is_Warning()
    {
        var diags = Analyze("""
        Функция А1<Б>()
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("<Б>"));
    }

    [Fact]
    public void Used_Generic_Param_No_Warning()
    {
        var diags = Analyze("""
        Функция А<Б>(В: Б): Б
            Возврат В;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Обобщённый параметр"));
    }

    // ───────────── Правило 2: функция без типа возврата ─────────────

    [Fact]
    public void Function_Without_Return_Annotation_Is_Warning()
    {
        var diags = Analyze("""
        Функция А2(В: Число)
            Возврат В;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("типа возвращаемого значения"));
    }

    [Fact]
    public void Function_Without_Return_Annotation_Is_Warning_Even_In_Strict()
    {
        // Пока Warning всегда (эскалация в Error — отдельная задача).
        var diags = Analyze("""
        Функция А2(В: Число)
            Возврат В;
        КонецФункции
        """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("типа возвращаемого значения"));
    }

    [Fact]
    public void Procedure_Without_Return_Annotation_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(В: Число)
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("типа возвращаемого значения"));
    }

    // ───────────── Правило 3: объявлен тип возврата, но нет Возврат ─────────────

    [Fact]
    public void Declared_Return_Type_But_No_Return_Is_Error()
    {
        var diags = Analyze("""
        Функция А3(В: Число): Число
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("нет 'Возврат'"));
    }

    [Fact]
    public void Nullable_Return_Type_No_Return_Is_Ok()
    {
        var diags = Analyze("""
        Функция А(В: Число): Число | Неопределено
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("нет 'Возврат'"));
    }

    [Fact]
    public void With_Return_Statement_No_Error()
    {
        var diags = Analyze("""
        Функция А(В: Число): Число
            Возврат В;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Правило 6: Функция без 'Возврат X' ─────────────

    [Fact]
    public void Function_Without_Return_Value_Is_Warning()
    {
        var diags = Analyze("""
        Функция А(В: Число)
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("не возвращает значение"));
    }

    [Fact]
    public void Function_With_Bare_Return_Is_Warning()
    {
        var diags = Analyze("""
        Функция А(В: Число)
            Возврат;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("не возвращает значение"));
    }

    [Fact]
    public void Function_With_Return_Value_No_Missing_Return_Value_Warning()
    {
        var diags = Analyze("""
        Функция А(В: Число)
            Возврат В;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("не возвращает значение"));
    }

    [Fact]
    public void Procedure_Without_Return_Value_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(В: Число)
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("не возвращает значение"));
    }

    // ───────────── Правило 4: Прервать/Продолжить вне цикла ─────────────

    [Fact]
    public void Break_Outside_Loop_Is_Error()
    {
        var diags = Analyze("""
        Функция F(): Число
            Прервать;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'Прервать' вне цикла"));
    }

    [Fact]
    public void Continue_Outside_Loop_Is_Error()
    {
        var diags = Analyze("""
        Функция F(): Число
            Продолжить;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'Продолжить' вне цикла"));
    }

    [Fact]
    public void Break_Inside_Loop_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(): Число
            Для X = 1 По 10 Цикл
                Прервать;
            КонецЦикла;
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("'Прервать' вне цикла"));
    }

    // ───────────── Правило 5: недостижимый код ─────────────

    [Fact]
    public void Unreachable_Code_After_Return_Is_Warning()
    {
        var diags = Analyze("""
        Функция F(): Число
            Возврат 1;
            Возврат 2;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("Недостижимый код"));
    }

    [Fact]
    public void Code_After_Return_Inside_If_Branch_Is_Not_Unreachable_Outside()
    {
        var diags = Analyze("""
        Функция F(X: Булево): Число
            Если X Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Недостижимый код"));
    }

    // ───────────── Правило 7: константное условие ─────────────

    [Fact]
    public void If_With_True_Literal_Is_Warning()
    {
        var diags = Analyze("""
        Функция F(): Число
            Если Истина Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("всегда истинно"));
    }

    [Fact]
    public void If_With_False_Literal_Is_Warning()
    {
        var diags = Analyze("""
        Функция F(): Число
            Если Ложь Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("всегда ложно"));
    }

    [Fact]
    public void ElseIf_With_True_Literal_Is_Warning()
    {
        var diags = Analyze("""
        Функция F(X: Булево): Число
            Если X Тогда
                Возврат 1;
            ИначеЕсли Истина Тогда
                Возврат 2;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("всегда истинно"));
    }

    [Fact]
    public void Ternary_With_True_Literal_Is_Warning()
    {
        // Тернарный оператор 1С: ?(Условие, Тогда, Иначе).
        var diags = Analyze("""
        Функция F(): Число
            Возврат ?(Истина, 1, 2);
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("всегда истинно"));
    }

    [Fact]
    public void While_True_With_Break_No_Constant_Condition_Warning()
    {
        // `Пока Истина … Прервать;` — обычный в 1С паттерн, не ругаемся.
        var diags = Analyze("""
        Функция F(): Число
            Пока Истина Цикл
                Прервать;
            КонецЦикла;
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Условие цикла"));
    }

    [Fact]
    public void While_True_Without_Exit_Is_Warning()
    {
        var diags = Analyze("""
        Функция F(): Число
            Пока Истина Цикл
                Сообщить("шаг");
            КонецЦикла;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("цикл не завершится"));
    }

    [Fact]
    public void While_False_Is_Warning()
    {
        var diags = Analyze("""
        Функция F(): Число
            Пока Ложь Цикл
                Прервать;
            КонецЦикла;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("цикл никогда не выполнится"));
    }

    // ───────────── Правила 8–9: самосравнение ─────────────

    [Fact]
    public void Self_Assignment_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            X = X;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("самой себе"));
    }

    [Fact]
    public void Self_Comparison_Is_Warning()
    {
        var diags = Analyze("""
        Функция F(X: Число): Число
            Если X = X Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("с самим собой"));
    }

    // ───────────── Правило 10: пустой обработчик исключения ─────────────

    [Fact]
    public void Empty_Except_Handler_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Попытка
                Сообщить("а");
            Исключение
            КонецПопытки;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("Пустой обработчик исключения"));
    }

    [Fact]
    public void Non_Empty_Except_Handler_No_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Попытка
                Сообщить("а");
            Исключение
                Сообщить(ОписаниеОшибки());
            КонецПопытки;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Пустой обработчик исключения"));
    }

    // ───────────── Правило 11: двойное отрицание ─────────────

    [Fact]
    public void Double_Negation_Is_Warning()
    {
        // Грамматика допускает только один `Не` перед операндом, поэтому
        // двойное отрицание выражается скобками: `Не (Не X)`.
        var diags = Analyze("""
        Функция F(X: Булево): Булево
            Возврат Не (Не X);
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("Двойное отрицание"));
    }

    // ───────────── Правило 12: вложенный Если в Иначе ─────────────

    [Fact]
    public void Nested_If_In_Else_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Сообщить("+");
            Иначе
                Если X < 0 Тогда
                    Сообщить("-");
                КонецЕсли;
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("Вложенный 'Если'"));
    }

    [Fact]
    public void ElseIf_Chain_No_Lonely_If_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Сообщить("+");
            ИначеЕсли X < 0 Тогда
                Сообщить("-");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Вложенный 'Если'"));
    }

    // ───────────── Правило 13: лишний Возврат в конце процедуры ─────────────

    [Fact]
    public void Useless_Return_At_End_Of_Procedure_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Сообщить("а");
            Возврат;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("Лишний 'Возврат'"));
    }

    [Fact]
    public void Return_In_Middle_Of_Procedure_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Возврат;
            КонецЕсли;
            Сообщить(X);
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Лишний 'Возврат'"));
    }

    // ───────────── Правило 14: дублирующееся условие ─────────────

    [Fact]
    public void Duplicate_ElseIf_Condition_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Сообщить("+");
            ИначеЕсли X > 0 Тогда
                Сообщить("-");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.DuplicateCondition);
    }

    [Fact]
    public void Duplicate_ElseIf_Condition_Is_Case_Insensitive()
    {
        // BSL регистронезависим: `X > 0` и `x > 0` — одно и то же условие.
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Сообщить("+");
            ИначеЕсли x > 0 Тогда
                Сообщить("-");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.DuplicateCondition);
    }

    [Fact]
    public void Distinct_ElseIf_Conditions_No_Duplicate_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Сообщить("+");
            ИначеЕсли X > 1 Тогда
                Сообщить("-");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.DuplicateCondition);
    }

    // ───────────── Правило 15: одинаковые ветки Если ─────────────

    [Fact]
    public void Duplicate_If_Else_Branches_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Сообщить("да");
            Иначе
                Сообщить("да");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.DuplicateBranch);
    }

    [Fact]
    public void Duplicate_ElseIf_Branches_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Сообщить(1);
            ИначеЕсли X < 0 Тогда
                Сообщить(1);
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.DuplicateBranch);
    }

    [Fact]
    public void Different_If_Branches_No_Duplicate_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Сообщить("да");
            Иначе
                Сообщить("нет");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.DuplicateBranch);
    }

    [Fact]
    public void Empty_If_Branches_No_Duplicate_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
            Иначе
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.DuplicateBranch);
    }

    // ───────────── Правило 16: дублирующаяся альтернатива union-типа ─────────────

    [Fact]
    public void Duplicate_Union_Alternative_In_Param_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число | Число)
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.DuplicateAlternative);
    }

    [Fact]
    public void Duplicate_Union_Alternative_In_Local_Type_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Перем X: Строка | Строка;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.DuplicateAlternative);
    }

    [Fact]
    public void Duplicate_Union_Alternative_In_Return_Type_Is_Warning()
    {
        var diags = Analyze("""
        Функция Ф(): Число | Строка | Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.DuplicateAlternative);
    }

    [Fact]
    public void Distinct_Union_Alternatives_No_Duplicate_Warning()
    {
        var diags = Analyze("""
        Функция Ф(X: Число | Строка): Число | Строка
            Возврат X;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.DuplicateAlternative);
    }

    // ───────────── Правило 17: СтрШаблон — плейсхолдеры vs аргументы ─────────────

    [Fact]
    public void StrTemplate_Missing_Argument_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Сообщить(СтрШаблон("%1 %2", "а"));
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.StrTemplateArgs);
    }

    [Fact]
    public void StrTemplate_Extra_Argument_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Сообщить(СтрШаблон("%1", "а", "б"));
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.StrTemplateArgs);
    }

    [Fact]
    public void StrTemplate_Matched_Args_No_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Сообщить(СтрШаблон("%1 %2", "а", "б"));
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.StrTemplateArgs);
    }

    [Fact]
    public void StrTemplate_Escaped_Percent_Is_Not_Placeholder()
    {
        var diags = Analyze("""
        Процедура П()
            Сообщить(СтрШаблон("%% %1", "а"));
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.StrTemplateArgs);
    }

    [Fact]
    public void StrTemplate_Non_Literal_Template_No_Warning()
    {
        // Шаблон-не-литерал не проверяется: его содержимое неизвестно.
        var diags = Analyze("""
        Процедура П(Т: Строка)
            Сообщить(СтрШаблон(Т, "а"));
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.StrTemplateArgs);
    }

    // ───────────── Правило 18: generic-параметр не выводится ─────────────

    [Fact]
    public void Generic_Param_Only_In_Return_Type_Is_Warning()
    {
        var diags = Analyze("""
        Функция Ф<Т>(): Т
            ВызватьИсключение "нет";
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.UninferableTypeParam &&
            d.Message.Contains("<Т>"));
    }

    [Fact]
    public void Generic_Param_In_Params_No_Uninferable_Warning()
    {
        var diags = Analyze("""
        Функция Ф<Т>(X: Т): Т
            Возврат X;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.UninferableTypeParam);
    }

    [Fact]
    public void Unused_Generic_Param_Is_Not_Uninferable()
    {
        // Неиспользуемый параметр — правило 1, а не 18.
        var diags = Analyze("""
        Процедура П<Т>()
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.UninferableTypeParam);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.UnusedTypeParam);
    }
}
