using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class PlatformTypeSemanticTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Позитив ─────────────

    [Fact]
    public void Query_Execute_Returns_ResultQuery()
    {
        var diags = Analyze("""
        Процедура Тест()
            Запрос = Новый Запрос("ВЫБРАТЬ 1");
            Результат: РезультатЗапроса = Запрос.Выполнить();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Query_Chain_Returns_Boolean()
    {
        var diags = Analyze("""
        Процедура Тест()
            Запрос = Новый Запрос("ВЫБРАТЬ 1");
            Выборка = Запрос.Выполнить().Выбрать();
            Если Выборка.Следующий() Тогда
                Сообщить("есть");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Array_Count_Returns_Number()
    {
        var diags = Analyze("""
        Процедура Тест()
            Массив = Новый Массив;
            N: Число = Массив.Количество();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Struct_Literal_Count_Returns_Number()
    {
        // {X: 1} → StructType → нормализуется в "Структура" → реестр
        var diags = Analyze("""
        Процедура Тест()
            S = {X: 1};
            N: Число = S.Количество();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Query_Text_Property_Returns_String()
    {
        var diags = Analyze("""
        Процедура Тест()
            Запрос = Новый Запрос("ВЫБРАТЬ 1");
            S: Строка = Запрос.Текст;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ResultQuery_Empty_Property_Returns_Boolean()
    {
        var diags = Analyze("""
        Процедура Тест()
            Запрос = Новый Запрос("ВЫБРАТЬ 1");
            Результат = Запрос.Выполнить();
            B: Булево = Результат.Пустой;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Add_Returns_Row()
    {
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            Стр: СтрокаТаблицыЗначений = ТЗ.Добавить();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Columns_Property_Returns_ColumnCollection()
    {
        // Свойство платформенного типа (platform-types.json → `properties`):
        // ТЗ.Колонки → КоллекцияКолонокТаблицыЗначений. Раньше было Unknown
        // (свойства искались только у PlatformType/ref-типов, а не у NamedType).
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            Колонки: КоллекцияКолонокТаблицыЗначений = ТЗ.Колонки;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Columns_Chain_Add_Returns_Column()
    {
        // Цепочка свойство → метод → свойство: ТЗ.Колонки.Добавить("Цена").Имя
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            Колонка: КолонкаТаблицыЗначений = ТЗ.Колонки.Добавить("Цена");
            Имя: Строка = Колонка.Имя;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Columns_Add_With_Skipped_Optional_Arg_Is_Ok()
    {
        // Пропуск optional-параметра через запятую (`Добавить("Цена", , "Цена", 10)`)
        // раньше давал ложную ошибку «Параметр 2 не может быть пропущен»:
        // у платформенных методов FunctionType.OptionalCount был 0.
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Цена", , "Цена", 10);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Platform_Function_With_Skipped_Optional_Arg_Is_Ok()
    {
        // Формат(Значение, ФорматнаяСтрока = ...) — пропуск ФорматнойСтроки.
        var diags = Analyze("""
        Процедура Тест()
            С = Формат(5, , "ЧГ=0");
            Сообщить(С);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Негатив ─────────────

    [Fact]
    public void Platform_Method_Skipped_Required_Arg_Is_Still_Error()
    {
        // УстановитьПараметр(Имя: Строка, Значение: Любое) — оба обязательны.
        var diags = Analyze("""
        Процедура Тест()
            Запрос = Новый Запрос;
            Запрос.УстановитьПараметр(, 1);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не может быть пропущен"));
    }


    [Fact]
    public void Table_Columns_Property_Type_Mismatch_Is_Error()
    {
        // Свойство резолвится в реальный тип (а не Unknown) — несовместимое
        // присваивание должно ловиться.
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            N: Число = ТЗ.Колонки;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("КоллекцияКолонокТаблицыЗначений"));
    }

    [Fact]
    public void Array_Insert_Wrong_Arg_Type_Is_Error()
    {
        // Массив.Вставить(Число, T) — передаём Строку первым аргументом.
        var diags = Analyze("""
        Процедура Тест()
            Массив = Новый Массив;
            Массив.Вставить("x", 5);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Argument 1"));
    }

    [Fact]
    public void Array_Get_Returns_Element_Type()
    {
        // P2-7: A.Получить(i) → T (элемент Массив<T>).
        var diags = Analyze("""
        Функция F(A: Массив<Число>): Число
            Возврат A.Получить(0);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Array_Add_Wrong_Element_Type_Is_Error()
    {
        // P2-7: A.Добавить(x) — x должен быть T (элемент Массив<T>).
        var diags = Analyze("""
        Процедура Тест()
            A: Массив<Число> = Новый Массив;
            A.Добавить("строка");
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Array_Count_Assigned_To_String_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            Массив = Новый Массив;
            S: Строка = Массив.Количество();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Регрессия: StructType без реестра ─────────────

    [Fact]
    public void Struct_Unknown_Field_Still_Errors()
    {
        // {X: 1}.Y — Y нет в реестре, нет в полях, HasUnknownFields = false → Error
        var diags = Analyze("""
        Процедура Тест()
            S = {X: 1};
            N = S.Y;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("не имеет поля 'Y'"));
    }
}
