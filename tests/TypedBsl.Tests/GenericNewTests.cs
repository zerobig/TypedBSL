using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// P3-16: generic-аргументы в <c>Новый</c> — <c>Новый ТаблицаЗначений&lt;Record&gt;()</c>,
/// <c>Новый Массив&lt;T&gt;()</c>, <c>Новый Соответствие&lt;K, V&gt;()</c>. Тип создаваемого
/// объекта известен сразу, без аннотации: <c>ТЗ = Новый ТаблицаЗначений&lt;Данные&gt;()</c>
/// — и <c>ТЗ.Добавить()</c> возвращает строку-схему.
/// </summary>
public class GenericNewTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    private static string Compile(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true, sourceText: source);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        return new BslCodeGenerator()
            .Generate(result.FinalModule, comments: result.Comments)
            .Code.Replace("\r\n", "\n");
    }

    // ───────────── ТаблицаЗначений<Record> ─────────────

    [Fact]
    public void New_ValueTable_With_RecordSchema_Types_Row()
    {
        // Тип таблицы известен из `Новый` — аннотация не нужна.
        var diags = Analyze("""
        Рекорд Данные(X: Число, Y: Строка) КонецРекорда

        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений<Данные>();
            Стр = ТЗ.Добавить();
            X: Число = Стр.X;
            Стр.Y = "текст";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void New_ValueTable_With_RecordSchema_Row_Field_Wrong_Type_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число, Y: Строка) КонецРекорда

        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений<Данные>();
            Стр = ТЗ.Добавить();
            N: Число = Стр.Y;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Нельзя присвоить 'String' в 'Number'", diag.Message);
    }

    [Fact]
    public void New_ValueTable_With_RecordSchema_Unknown_Row_Field_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений<Данные>();
            Стр = ТЗ.Добавить();
            Стр.НетПоля = 1;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Record 'Данные' не имеет поля 'НетПоля'", diag.Message);
    }

    [Fact]
    public void New_ValueTable_With_RecordSchema_ForEach_Row_Has_Schema()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число, Дата: Дата) КонецРекорда

        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений<Данные>();
            Для Каждого Стр Из ТЗ Цикл
                X: Число = Стр.X;
                Д: Дата = Стр.Дата;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void New_ValueTable_Schema_Matches_Annotation()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест()
            ТЗ: ТаблицаЗначений<Данные> = Новый ТаблицаЗначений<Данные>();
            X: Число = ТЗ[0].X;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void New_ValueTable_With_Other_Schema_Is_Incompatible_With_Annotation()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число) КонецРекорда
        Рекорд Другие(X: Число) КонецРекорда

        Процедура Тест()
            ТЗ: ТаблицаЗначений<Данные> = Новый ТаблицаЗначений<Другие>();
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("ТаблицаЗначений<Другие>", diag.Message);
        Assert.Contains("ТаблицаЗначений<Данные>", diag.Message);
    }

    [Fact]
    public void New_ValueTable_With_Any_Schema_Is_Dynamic()
    {
        // `ТаблицаЗначений<Любое>` — схема не задана: таблица как обычная
        // `ТаблицаЗначений`, колонки выводятся flow-подсказками (P2-8a).
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений<Любое>();
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            Стр = ТЗ.Добавить();
            Стр.Сумма = 1;
            С: Число = Стр.Сумма;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void New_ValueTable_With_NonRecord_Schema_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений<Число>();
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("должна быть Record'ом", diag.Message);
    }

    [Fact]
    public void New_ValueTable_With_Two_TypeArgs_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений<Данные, Данные>();
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("ожидает параметров типа: 1, передано: 2", diag.Message);
    }

    // ───────────── Массив<T> / Соответствие<K, V> ─────────────

    [Fact]
    public void New_Array_With_ElementType_Types_Elements()
    {
        var diags = Analyze("""
        Процедура Тест()
            А = Новый Массив<Число>();
            А.Добавить(1);
            X: Число = А[0];
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void New_Array_With_ElementType_Add_Wrong_Value_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            А = Новый Массив<Число>();
            А.Добавить("строка");
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // R7: фактический тип аргумента — литеральный (`"строка"`), а не Строка.
        Assert.Contains("\"строка\"", diag.Message);
        Assert.Contains("'Number'", diag.Message);
    }

    [Fact]
    public void New_Map_With_KeyAndValueTypes_Types_Value()
    {
        var diags = Analyze("""
        Процедура Тест()
            М = Новый Соответствие<Строка, Число>();
            М.Вставить("к", 1);
            X: Число = М.Получить("к");
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void New_Map_With_KeyAndValueTypes_Insert_Wrong_Value_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            М = Новый Соответствие<Строка, Число>();
            М.Вставить("к", "строка");
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        // R7: фактический тип аргумента — литеральный (`"строка"`), а не Строка.
        Assert.Contains("\"строка\"", diag.Message);
        Assert.Contains("'Number'", diag.Message);
    }

    // ───────────── Диагностика параметров типа ─────────────

    [Fact]
    public void New_NonGeneric_Type_With_TypeArgs_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            С = Новый Структура<Число>();
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Тип 'Структура' не имеет параметров типа", diag.Message);
    }

    [Fact]
    public void New_Record_With_TypeArgs_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Point(X: Число, Y: Число) КонецРекорда

        Процедура Тест()
            P = Новый Point<Число>(1, 2);
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Record 'Point' не имеет параметров типа", diag.Message);
    }

    // ───────────── Кодогенерация ─────────────

    [Fact]
    public void Generic_Args_Are_Not_Emitted_To_Bsl()
    {
        // В BSL generic-аргументов нет: `Новый ТаблицаЗначений<Данные>()` → `Новый ТаблицаЗначений`.
        var code = Compile("""
        Рекорд Данные(X: Число, Y: Строка) КонецРекорда

        Функция ДанныеТаблицей(): ТаблицаЗначений<Данные> Экспорт
            ТЗ = Новый ТаблицаЗначений<Данные>();
            Возврат ТЗ;
        КонецФункции
        """);
        Assert.Contains("ТЗ = Новый ТаблицаЗначений;", code);
        // В самом BSL generic-аргументов нет. В комментарии bsldoc тип сохранён
        // текстом (`// Возвращаемое значение: ТаблицаЗначений<Данные>`) — его
        // читает человек и EDT/BSL LS, но это не синтаксис.
        var codeLines = code.Split('\n').Where(l => !l.TrimStart().StartsWith("//"));
        Assert.DoesNotContain(codeLines, l => l.Contains("<Данные>"));
    }

    [Fact]
    public void Generic_Args_Of_Array_And_Map_Are_Not_Emitted_To_Bsl()
    {
        var code = Compile("""
        Процедура Тест()
            А = Новый Массив<Число>();
            М = Новый Соответствие<Строка, Число>();
        КонецПроцедуры
        """);
        Assert.Contains("А = Новый Массив;", code);
        Assert.Contains("М = Новый Соответствие;", code);
        Assert.DoesNotContain("<Число>", code);
        Assert.DoesNotContain("<Строка, Число>", code);
    }
}
