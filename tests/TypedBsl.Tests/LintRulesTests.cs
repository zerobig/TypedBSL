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

    [Fact]
    public void Record_Type_Param_Of_Method_Is_Not_Uninferable()
    {
        // Параметр типа Record'а приходит в helper метода через `__this`
        // (`__this: Box<T>`), поэтому выводим и правила 18 не нарушает.
        // Собственный параметр типа метода, встречающийся только в типе
        // возврата, по-прежнему диагностируется.
        var diags = Analyze("""
        Рекорд Box<T>(Value: T)
            Функция Get(): T
                Возврат this.Value;
            КонецФункции

            Функция ТолькоВозврат<R>(X: Число): R
                ВызватьИсключение "нет";
            КонецФункции
        КонецРекорда
        """);
        Assert.DoesNotContain(diags, d =>
            d.Code == LintRuleCodes.UninferableTypeParam && d.Message.Contains("<T>"));
        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.UninferableTypeParam && d.Message.Contains("<R>"));
    }

    // ───────────── Правило 19: одинаковые ветки Выбор ─────────────

    [Fact]
    public void Duplicate_Case_Branch_Is_Warning()
    {
        var diags = Analyze("""
        Функция Ф(X: Число): Строка
            Возврат Выбор X
                Когда 1 => "а"
                Когда 2 => "а"
                Иначе => "б"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.DuplicateCaseBranch);
    }

    [Fact]
    public void Distinct_Case_Branches_No_Warning()
    {
        var diags = Analyze("""
        Функция Ф(X: Число): Строка
            Возврат Выбор X
                Когда 1 => "а"
                Когда 2 => "б"
                Иначе => "в"
            КонецВыбора;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.DuplicateCaseBranch);
    }

    // ───────────── Правило 20: лишнее сравнение с Неопределено ─────────────

    [Fact]
    public void Null_Comparison_For_NonNullable_Type_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X = Неопределено Тогда
                Сообщить(X);
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.RedundantNullComparison &&
            d.Message.Contains("всегда ложь"));
    }

    [Fact]
    public void Not_Equal_Null_For_NonNullable_Type_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X <> Неопределено Тогда
                Сообщить(X);
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.RedundantNullComparison &&
            d.Message.Contains("всегда истина"));
    }

    [Fact]
    public void Null_Comparison_For_Nullable_Type_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число | Неопределено)
            Если X = Неопределено Тогда
                Сообщить("пусто");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.RedundantNullComparison);
    }

    // ───────────── Правило 21: ЭтоТипЗнч по точному типу ─────────────

    [Fact]
    public void Type_Check_For_Same_Record_Type_Is_Warning()
    {
        var diags = Analyze("""
        Record Точка(X: Число) Экспорт

        Процедура П(Т: Точка)
            Если ЭтоТипЗнч(Т, Точка) Тогда
                Сообщить(Т.X);
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.RedundantTypeCheck);
    }

    [Fact]
    public void Type_Check_For_Exact_Primitive_Type_Is_Warning()
    {
        // Примитив передаётся строкой: `ЭтоТипЗнч(X, "Число")`.
        var diags = Analyze("""
        Процедура П(X: Число)
            Если ЭтоТипЗнч(X, "Число") Тогда
                Сообщить(X);
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.RedundantTypeCheck);
    }

    [Fact]
    public void Type_Check_For_Union_Type_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число | Строка)
            Если ЭтоТипЗнч(X, "Число") Тогда
                Сообщить(X);
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.RedundantTypeCheck);
    }

    // ───────────── Правило 22: сравнение с булевым литералом ─────────────

    [Fact]
    public void Compare_With_Boolean_Literal_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(Флаг: Булево)
            Если Флаг = Истина Тогда
                Сообщить("да");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.CompareWithBoolean);
    }

    [Fact]
    public void Plain_Boolean_Condition_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(Флаг: Булево)
            Если Флаг Тогда
                Сообщить("да");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.CompareWithBoolean);
    }

    // ───────────── Правило 23: избыточный тернарник ─────────────

    [Fact]
    public void Useless_Ternary_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(У: Булево)
            Х = ?(У, Истина, Ложь);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.UselessTernary);
    }

    [Fact]
    public void Meaningful_Ternary_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(У: Булево)
            Х = ?(У, 1, 2);
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.UselessTernary);
    }


    // ───────────── Правило 24: вложенный тернарник ─────────────

    [Fact]
    public void Nested_Ternary_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(A: Булево, B: Булево)
            Х = ?(A, ?(B, 1, 2), 3);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.NestedTernary);
    }

    [Fact]
    public void Flat_Ternary_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(A: Булево)
            Х = ?(A, 1, 2);
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.NestedTernary);
    }

    // ───────────── Правило 25: присваивание параметру ─────────────

    [Fact]
    public void Param_Reassign_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            X = X + 1;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.ParamReassign &&
            d.Message.Contains("'X'"));
    }

    [Fact]
    public void Local_Variable_Reassign_No_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Перем X: Число;
            X = 1;
            X = X + 1;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.ParamReassign);
    }

    [Fact]
    public void Lambda_Param_Reassign_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Ф = (X: Число) => {
                X = X + 1;
                Возврат X;
            };
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.ParamReassign);
    }

    // ───────────── Правило 26: пустой блок ─────────────

    [Fact]
    public void Empty_If_Branch_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.EmptyBlock);
    }

    [Fact]
    public void Empty_Loop_Body_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Пока X > 0 Цикл
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.EmptyBlock);
    }

    [Fact]
    public void Non_Empty_Block_No_Empty_Block_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Сообщить(X);
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.EmptyBlock);
    }

    // ───────────── Правило 27: избыточное обращение к ЭтотОбъект ─────────────

    [Fact]
    public void Redundant_ThisObject_Access_Is_Warning()
    {
        var diags = Analyze("""
        Функция Ф(): Число
            Возврат 1;
        КонецФункции

        Процедура П()
            Х = ЭтотОбъект.Ф();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.RedundantObjectAccess);
    }

    [Fact]
    public void Direct_Object_Access_No_Warning()
    {
        var diags = Analyze("""
        Функция Ф(): Число
            Возврат 1;
        КонецФункции

        Процедура П()
            Х = Ф();
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.RedundantObjectAccess);
    }


    // ───────────── Правило 28: Yoda-условие ─────────────

    [Fact]
    public void Yoda_Condition_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если 5 = X Тогда
                Сообщить(X);
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.YodaConditions);
    }

    [Fact]
    public void Literal_On_Right_No_Yoda_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X = 5 Тогда
                Сообщить(X);
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.YodaConditions);
    }

    // ───────────── Правило 29: Перейти и метки ─────────────

    [Fact]
    public void Goto_And_Label_Are_Warnings()
    {
        var diags = Analyze("""
        Процедура П()
            Перейти ~Метка;
            ~Метка:
            Сообщить("ок");
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.UsingGoto);
        Assert.True(diags.Count(d => d.Code == LintRuleCodes.UsingGoto) >= 2);
    }

    // ───────────── Правило 30: неиспользуемый параметр лямбды ─────────────

    [Fact]
    public void Unused_Lambda_Param_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Ф = (X: Число, Y: Число) => X + 1;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.UnusedLambdaParam &&
            d.Message.Contains("'Y'"));
    }

    [Fact]
    public void Underscore_Lambda_Param_Is_Ignored()
    {
        var diags = Analyze("""
        Процедура П()
            Ф = (X: Число, _: Число) => X + 1;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.UnusedLambdaParam);
    }

    [Fact]
    public void Used_Lambda_Params_No_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Ф = (X: Число, Y: Число) => X + Y;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.UnusedLambdaParam);
    }


    // ───────────── Правило 31: глубокая вложенность блоков ─────────────

    [Fact]
    public void Deep_Nesting_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Если X > 1 Тогда
                    Если X > 2 Тогда
                        Если X > 3 Тогда
                            Если X > 4 Тогда
                                Сообщить(X);
                            КонецЕсли;
                        КонецЕсли;
                    КонецЕсли;
                КонецЕсли;
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.DeepNesting);
        Assert.Equal(1, diags.Count(d => d.Code == LintRuleCodes.DeepNesting));
    }

    [Fact]
    public void Nesting_Up_To_Limit_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Если X > 1 Тогда
                    Если X > 2 Тогда
                        Если X > 3 Тогда
                            Сообщить(X);
                        КонецЕсли;
                    КонецЕсли;
                КонецЕсли;
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.DeepNesting);
    }

    // ───────────── Правило 32: много Возврат в функции ─────────────

    [Fact]
    public void Too_Many_Returns_Is_Warning()
    {
        var diags = Analyze("""
        Функция Ф(X: Число): Число
            Если X = 1 Тогда
                Возврат 1;
            КонецЕсли;
            Если X = 2 Тогда
                Возврат 2;
            КонецЕсли;
            Если X = 3 Тогда
                Возврат 3;
            КонецЕсли;
            Если X = 4 Тогда
                Возврат 4;
            КонецЕсли;
            Если X = 5 Тогда
                Возврат 5;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.TooManyReturns);
    }

    [Fact]
    public void Few_Returns_No_Warning()
    {
        var diags = Analyze("""
        Функция Ф(X: Число): Число
            Если X = 1 Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.TooManyReturns);
    }

    // ───────────── Правило 33: bsldoc экспортных методов ─────────────

    /// <summary>Правило 33 работает только с исходником (комментарии над объявлением).</summary>
    private static IReadOnlyList<Diagnostic> AnalyzeWithSource(string source, bool strict = false)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateWithLint()
            .Run(module, isStrict: strict, sourceText: source).Diagnostics;
    }

    private static bool IsBsldocDiag(Diagnostic d)
        => d.Code == LintRuleCodes.MissingBsldoc || d.Code == LintRuleCodes.InvalidBsldoc;

    [Fact]
    public void Export_Method_Without_Bsldoc_Is_Warning()
    {
        var diags = AnalyzeWithSource("""
        Функция Ф(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.MissingBsldoc &&
            d.Message.Contains("экспортная функция 'Ф'"));
    }

    [Fact]
    public void Export_Method_With_Valid_Bsldoc_No_Warning()
    {
        var diags = AnalyzeWithSource("""
        // Возвращает значение, увеличенное на единицу.
        //
        // Параметры:
        //  * Х - Число - входное значение
        //
        // Возвращаемое значение:
        //  * Число - результат
        Функция Ф(Х: Число): Число Экспорт
            Возврат Х + 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, IsBsldocDiag);
    }

    [Fact]
    public void Non_Export_Method_Without_Bsldoc_No_Warning()
    {
        var diags = AnalyzeWithSource("""
        Функция Ф(): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, IsBsldocDiag);
    }

    [Fact]
    public void Bsldoc_Without_Description_Is_Warning()
    {
        var diags = AnalyzeWithSource("""
        // Параметры:
        //  * Х - Число - входное значение
        //
        // Возвращаемое значение:
        //  * Число - результат
        Функция Ф(Х: Число): Число Экспорт
            Возврат Х;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.InvalidBsldoc && d.Message.Contains("нет описания"));
    }

    [Fact]
    public void Bsldoc_Without_Params_Section_Is_Warning()
    {
        var diags = AnalyzeWithSource("""
        // Складывает два числа.
        //
        // Возвращаемое значение:
        //  * Число - сумма
        Функция Сумма(А: Число, Б: Число): Число Экспорт
            Возврат А + Б;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.InvalidBsldoc &&
            d.Message.Contains("нет секции «Параметры:»") &&
            d.Message.Contains("А, Б"));
    }

    [Fact]
    public void Bsldoc_With_Undescribed_Param_Is_Warning()
    {
        var diags = AnalyzeWithSource("""
        // Складывает два числа.
        //
        // Параметры:
        //  * А - Число - первое слагаемое
        //
        // Возвращаемое значение:
        //  * Число - сумма
        Функция Сумма(А: Число, Б: Число): Число Экспорт
            Возврат А + Б;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.InvalidBsldoc &&
            d.Message.Contains("не описаны параметры: Б"));
    }

    // T-8: тире (—) внутри описания параметра не должно ломать разбор строки
    // «* Имя - Тип - описание»: раньше строка резалась по первому тире, именем
    // оказывалось «А - Структура - описание», и параметр считался неописанным.
    [Fact]
    public void Bsldoc_Param_Description_With_Em_Dash_Is_Not_Broken()
    {
        var diags = AnalyzeWithSource("""
        // Возвращает значение.
        //
        // Параметры:
        //  * А - Структура - описание — по имени.
        //  * Б - Массив - ещё — тире.
        //
        // Возвращаемое значение:
        //  * Число - результат
        Функция Ф(А: Структура, Б: Массив): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, IsBsldocDiag);
    }

    [Fact]
    public void Bsldoc_With_Extra_Param_Is_Warning()
    {
        var diags = AnalyzeWithSource("""
        // Возвращает значение.
        //
        // Параметры:
        //  * А - Число - значение
        //  * Лишний - Строка - такого параметра нет
        //
        // Возвращаемое значение:
        //  * Число - результат
        Функция Ф(А: Число): Число Экспорт
            Возврат А;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.InvalidBsldoc &&
            d.Message.Contains("которых нет в сигнатуре: Лишний"));
    }

    [Fact]
    public void Bsldoc_Function_Without_Returns_Section_Is_Warning()
    {
        var diags = AnalyzeWithSource("""
        // Возвращает единицу.
        Функция Ф(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.InvalidBsldoc &&
            d.Message.Contains("нет секции «Возвращаемое значение:»"));
    }

    [Fact]
    public void Bsldoc_Procedure_Without_Returns_Section_No_Warning()
    {
        var diags = AnalyzeWithSource("""
        // Заполняет переданные данные.
        //
        // Параметры:
        //  * Данные - Структура - куда писать
        Процедура Заполнить(Знач Данные: Структура) Экспорт
            Данные.Вставить("Готово", Истина);
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, IsBsldocDiag);
    }

    [Fact]
    public void Bsldoc_Procedure_With_Returns_Section_Is_Warning()
    {
        var diags = AnalyzeWithSource("""
        // Делает что-то.
        //
        // Возвращаемое значение:
        //  * Булево - лишняя секция
        Процедура П() Экспорт
            Сообщить("ок");
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.InvalidBsldoc &&
            d.Message.Contains("у процедуры"));
    }

    [Fact]
    public void Bsldoc_Example_Section_After_Returns_No_Warning()
    {
        var diags = AnalyzeWithSource("""
        // Возвращает единицу.
        //
        // Возвращаемое значение:
        //  * Число - единица
        //
        // Пример:
        //  Результат = Ф();
        Функция Ф(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, IsBsldocDiag);
    }

    [Fact]
    public void Bsldoc_English_Headers_Accepted()
    {
        var diags = AnalyzeWithSource("""
        // Adds one.
        //
        // Parameters:
        //  * A - Number - input value
        //
        // Returns:
        //  * Number - result
        Функция Ф(A: Число): Число Экспорт
            Возврат A + 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, IsBsldocDiag);
    }

    [Fact]
    public void Bsldoc_Separated_By_Blank_Line_Is_Missing()
    {
        var diags = AnalyzeWithSource("""
        // Возвращает единицу.

        Функция Ф(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.MissingBsldoc);
    }

    [Fact]
    public void Bsldoc_Before_Annotation_Is_Found()
    {
        var diags = AnalyzeWithSource("""
        // Возвращает единицу.
        //
        // Возвращаемое значение:
        //  * Число - единица
        &НаСервере
        Функция Ф(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, IsBsldocDiag);
    }

    [Fact]
    public void Record_Method_Without_Bsldoc_Is_Warning()
    {
        var diags = AnalyzeWithSource("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.MissingBsldoc &&
            d.Message.Contains("метод 'Sum' Рекорда 'Point'"));
    }

    [Fact]
    public void Record_Method_With_Bsldoc_No_Warning()
    {
        var diags = AnalyzeWithSource("""
        Record Point(X: Число, Y: Число)
            // Сумма координат.
            //
            // Возвращаемое значение:
            //  * Число - сумма
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда
        """);
        Assert.DoesNotContain(diags, IsBsldocDiag);
    }

    [Fact]
    public void Bsldoc_Missing_Can_Be_Suppressed()
    {
        var diags = AnalyzeWithSource("""
        // typedbsl-lint-disable-next-line missing-bsldoc
        Функция Ф(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.MissingBsldoc);
    }

    [Fact]
    public void Bsldoc_Not_Checked_Without_Source_Text()
    {
        var diags = Analyze("""
        Функция Ф(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, IsBsldocDiag);
    }


    // ───────────── Правило 35: явный тип «Любое» ─────────────

    [Fact]
    public void Explicit_Any_In_Param_Is_Warning()
    {
        var diags = Analyze("""
        Функция Ф(З: Любое): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.ExplicitAny &&
            d.Message.Contains("'Любое'"));
    }

    /// <summary>Правило всегда Warning — эскалации в <c>--strict</c> нет.</summary>
    [Fact]
    public void Explicit_Any_Is_Warning_Even_In_Strict()
    {
        var diags = Analyze("""
        Функция Ф(З: Любое): Число
            Возврат 1;
        КонецФункции
        """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.ExplicitAny);
    }

    [Fact]
    public void Explicit_Any_In_Return_Type_Is_Warning()
    {
        var diags = Analyze("""
        Функция Ф(): Любое
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    [Fact]
    public void Explicit_Any_In_Local_Variable_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Перем Х: Любое;
            Х = 1;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    [Fact]
    public void Explicit_Any_In_Union_And_Type_Args_Is_Warning()
    {
        var diags = Analyze("""
        Функция Ф(З: Число | Любое, М: Массив<Любое>): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Equal(2, diags.Count(d => d.Code == LintRuleCodes.ExplicitAny));
    }

    [Fact]
    public void Explicit_Any_English_Spelling_Is_Warning()
    {
        var diags = Analyze("""
        Функция Ф(З: Any): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    [Fact]
    public void Explicit_Any_In_Lambda_Param_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Ф = (Х: Любое) => Х;
            Ф(1);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    /// <summary>Поля и алиас <c>Рекорд</c>а в <see cref="SemanticAnalyzer.CheckCodeSmells"/>
    /// не попадают (это объявление, а не функция) — их обходит проход по аннотациям
    /// уровня модуля.</summary>
    [Fact]
    public void Explicit_Any_In_Record_Field_Is_Warning()
    {
        var diags = Analyze("""
        Record Point(X: Любое, Y: Число)
        КонецРекорда
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    [Fact]
    public void Explicit_Any_In_Alias_Is_Warning()
    {
        var diags = Analyze("""
        Псевдоним Данные = Любое;
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    [Fact]
    public void Explicit_Any_In_Module_Variable_Is_Warning()
    {
        var diags = Analyze("""
        Перем Глоб: Любое Экспорт;
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    /// <summary>Функциональный тип (<c>(Любое) =&gt; Число</c>) — тоже аннотация:
    /// обходятся и параметры, и тип возврата.</summary>
    [Fact]
    public void Explicit_Any_In_Function_Type_Is_Warning()
    {
        var diags = Analyze("""
        Перем F: (Любое) => Любое;
        """);
        Assert.Equal(2, diags.Count(d => d.Code == LintRuleCodes.ExplicitAny));
    }

    [Fact]
    public void Concrete_Types_No_Explicit_Any_Warning()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число)
        КонецРекорда

        Псевдоним Данные = Число | Строка;
        Перем Глоб: Строка Экспорт;

        Функция Ф(З: Число, М: Массив<Строка>): Число
            Перем Х: Строка;
            Возврат 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    /// <summary>Вне <c>--lint</c> правило не считается: без линтера в редакторе
    /// и в обычной сборке лишних предупреждений нет.</summary>
    [Fact]
    public void Explicit_Any_Not_Reported_Without_Lint()
    {
        var parse = new BslParserService().Parse("""
        Функция Ф(З: Любое): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var diags = CompilationPipeline.CreateDefault().Run(module).Diagnostics;
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    [Fact]
    public void Explicit_Any_Can_Be_Suppressed()
    {
        var diags = AnalyzeWithSource("""
        Функция Ф(З: Любое): Число   // typedbsl-lint-disable-line explicit-any
            Возврат 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    // ───────────── Правило 37: исключение проглочено ─────────────

    [Fact]
    public void Try_Except_Without_Error_Usage_Is_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Попытка
                Сообщить("старт");
            Исключение
                Сообщить("не вышло");
            КонецПопытки;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.SwallowedException);
    }

    [Fact]
    public void Try_Except_With_ErrorDescription_No_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Попытка
                Сообщить("старт");
            Исключение
                Сообщить(ОписаниеОшибки());
            КонецПопытки;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.SwallowedException);
    }

    [Fact]
    public void Try_Except_With_Raise_No_Warning()
    {
        var diags = Analyze("""
        Процедура П()
            Попытка
                Сообщить("старт");
            Исключение
                ВызватьИсключение;
            КонецПопытки;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.SwallowedException);
    }

    [Fact]
    public void Empty_Except_Is_Empty_Except_Not_Swallowed()
    {
        // Пустой обработчик — правило 10; правило 37 его не дублирует.
        var diags = Analyze("""
        Процедура П()
            Попытка
                Сообщить("старт");
            Исключение
            КонецПопытки;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Code == LintRuleCodes.EmptyExcept);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.SwallowedException);
    }

    // ───────────── Правило 38: много параметров ─────────────

    [Fact]
    public void More_Than_Seven_Params_Is_Warning()
    {
        var diags = Analyze("""
        Функция Ф(A: Число, B: Число, C: Число, D: Число, E: Число, F: Число,
                  G: Число, H: Число): Число
            Возврат A;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.TooManyParams);
    }

    [Fact]
    public void Seven_Params_No_Warning()
    {
        var diags = Analyze("""
        Функция Ф(A: Число, B: Число, C: Число, D: Число, E: Число, F: Число,
                  G: Число): Число
            Возврат A;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.TooManyParams);
    }

    // ───────────── Правило 39: поле Record'а только пишется ─────────────

    [Fact]
    public void Write_Only_Record_Field_Is_Warning()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число)
            Процедура Сдвиг(DX: Число)
                this.X = this.X + DX;
                this.Y = 5;
            КонецПроцедуры
        КонецРекорда
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.WriteOnlyRecordField &&
            d.Message.Contains("'Y'"));
        // X читается (`this.X + DX`) — по нему предупреждения быть не должно.
        Assert.DoesNotContain(diags, d =>
            d.Code == LintRuleCodes.WriteOnlyRecordField && d.Message.Contains("'X'"));
    }

    [Fact]
    public void Read_Record_Field_No_Warning()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число)
            Функция Сумма(): Число
                this.X = 1;
                this.Y = 2;
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.WriteOnlyRecordField);
    }

    [Fact]
    public void Exported_Record_Field_No_Warning()
    {
        // Поля экспортного Record'а читают другие модули — линтеру не видно.
        var diags = Analyze("""
        Record Point(X: Число, Y: Число) Экспорт
            Процедура Сдвиг()
                this.Y = 5;
            КонецПроцедуры
        КонецРекорда
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.WriteOnlyRecordField);
    }

    // ───────────── Правило 40: Расширить без новых полей ─────────────

    [Fact]
    public void Extend_Without_New_Fields_Is_Warning()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число)
        КонецРекорда

        Рекорд Копия = Расширить<Point, {}>;
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.RedundantExtend);
    }

    [Fact]
    public void Extend_With_New_Field_No_Warning()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число)
        КонецРекорда

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>;
        """);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.RedundantExtend);
    }

}
