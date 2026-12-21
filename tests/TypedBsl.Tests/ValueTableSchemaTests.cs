using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// P2-15a: <c>ТаблицаЗначений&lt;Record&gt;</c> — схема строки из полей Record'а.
/// Строка таблицы типизируется схемой: <c>ТЗ.Добавить()</c>, <c>ТЗ[i]</c>,
/// <c>Для Каждого Стр Из ТЗ</c> → Record; колонки — его поля.
/// </summary>
public class ValueTableSchemaTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    /// <summary>Record-схема «Данные» + функция, возвращающая таблицу с этой схемой.</summary>
    private const string SchemaAndFactory = """
        Рекорд Данные(
            Объект: Любое,
            Вид: Строка,
            Значение: Строка,
            Дата: Дата) КонецРекорда

        Функция ДанныеТаблицей(): ТаблицаЗначений<Данные> Экспорт
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Объект");
            ТЗ.Колонки.Добавить("Вид", Новый ОписаниеТипов("Строка"));
            ТЗ.Колонки.Добавить("Значение", Новый ОписаниеТипов("Строка"));
            ТЗ.Колонки.Добавить("Дата", Новый ОписаниеТипов("Дата"));
            Возврат ТЗ;
        КонецФункции
        """;

    // ───────────── Парсинг / позитив ─────────────

    [Fact]
    public void Table_With_RecordSchema_In_Return_No_Diagnostics()
    {
        var diags = Analyze(SchemaAndFactory);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_With_RecordSchema_In_Parameter_No_Diagnostics()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число, Y: Строка) КонецРекорда

        Процедура Обработать(ТЗ: ТаблицаЗначений<Данные>)
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_With_RecordSchema_In_Variable_No_Diagnostics()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число, Y: Строка) КонецРекорда

        Процедура Тест(Источник: ТаблицаЗначений<Данные>)
            Копия: ТаблицаЗначений<Данные> = Источник.Скопировать();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_With_RecordSchema_ForEach_Row_Field_Has_Schema_Type()
    {
        // `Стр` из `Для Каждого Стр Из ТЗ` — Record-схема: поле `Дата` имеет тип Дата.
        var diags = Analyze(SchemaAndFactory + """

        Процедура Тест()
            Для Каждого Стр Из ДанныеТаблицей() Цикл
                Дата: Дата = Стр.Дата;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_With_RecordSchema_Add_Row_Field_Has_Schema_Type()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число, Y: Строка) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Данные>)
            Стр = ТЗ.Добавить();
            X: Число = Стр.X;
            Стр.Y = "текст";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_With_RecordSchema_Index_Row_Field_Has_Schema_Type()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число, Y: Строка) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Данные>)
            X: Число = ТЗ[0].X;
            ТЗ[0].Y = "текст";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_With_RecordSchema_Copy_Preserves_Schema()
    {
        // Скопировать()/СкопироватьКолонки() возвращают таблицу с той же схемой.
        var diags = Analyze("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Данные>)
            Копия = ТЗ.Скопировать();
            X: Число = Копия.Получить(0).X;
            БезСтрок = ТЗ.СкопироватьКолонки();
            X2: Число = БезСтрок[0].X;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_With_Any_Schema_Is_Dynamic()
    {
        // `ТаблицаЗначений<Любое>` — схема не задана: поведение как у обычной
        // ТаблицаЗначений, строка — динамическая (никаких «нет такой колонки»).
        var diags = Analyze("""
        Процедура Тест(ТЗ: ТаблицаЗначений<Любое>)
            Стр = ТЗ.Добавить();
            Стр.ЧегоУгодно = 1;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Dynamic_Is_Compatible_With_RecordSchema_In_Both_Directions()
    {
        // Gradual: `ТаблицаЗначений` (динамика) ↔ `ТаблицаЗначений<Record>`.
        var diags = Analyze("""
        Рекорд Данные(X: Число) КонецРекорда

        Функция ДанныеТаблицей(): ТаблицаЗначений<Данные>
            ТЗ = Новый ТаблицаЗначений;          // динамика
            Возврат ТЗ;                          // динамика → схема
        КонецФункции

        Процедура Обработать(Т: ТаблицаЗначений)   // схема → динамика
        КонецПроцедуры

        Процедура Тест()
            Обработать(ДанныеТаблицей());
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Диагностика ─────────────

    [Fact]
    public void Table_With_RecordSchema_Row_Field_Wrong_Type_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число, Дата: Дата) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Данные>)
            Стр = ТЗ.Добавить();
            N: Число = Стр.Дата;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Нельзя присвоить 'Date' в 'Number'", diag.Message);
    }

    [Fact]
    public void Table_With_RecordSchema_Unknown_Field_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Данные>)
            Стр = ТЗ.Добавить();
            Стр.НетПоля = 1;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Record 'Данные' не имеет поля 'НетПоля'", diag.Message);
    }

    [Fact]
    public void Table_With_RecordSchema_Row_Field_Assignment_Wrong_Type_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число, Дата: Дата) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Данные>)
            Для Каждого Стр Из ТЗ Цикл
                Стр.Дата = "строка";
            КонецЦикла;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("в поле 'Дата'", diag.Message);
    }

    [Fact]
    public void Table_With_RecordSchema_Reassignment_Keeps_Schema()
    {
        // `ТЗ: ТаблицаЗначений<Данные> = Новый ТаблицаЗначений` — динамическое
        // значение не сужает объявленную схему: у `ТЗ` она остаётся.
        var diags = Analyze("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест()
            ТЗ: ТаблицаЗначений<Данные> = Новый ТаблицаЗначений;
            Стр = ТЗ.Добавить();
            Стр.НетПоля = 1;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Contains("Record 'Данные' не имеет поля 'НетПоля'", diag.Message);
    }

    [Fact]
    public void Table_With_Other_RecordSchema_Is_Incompatible()
    {
        var diags = Analyze("""
        Рекорд Данные(X: Число) КонецРекорда
        Рекорд Другие(X: Число) КонецРекорда

        Процедура Обработать(ТЗ: ТаблицаЗначений<Данные>)
        КонецПроцедуры

        Процедура Тест(Чужая: ТаблицаЗначений<Другие>)
            Обработать(Чужая);
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("ожидается 'ТаблицаЗначений<Данные>'", diag.Message);
        Assert.Contains("получено 'ТаблицаЗначений<Другие>'", diag.Message);
    }

    [Fact]
    public void Table_With_NonRecord_Schema_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест(ТЗ: ТаблицаЗначений<Число>)
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("должна быть Record'ом", diag.Message);
        Assert.Contains("'Number'", diag.Message);
    }

    [Fact]
    public void Table_With_RecordSchema_In_Generic_Parameter_Is_Dynamic()
    {
        // Схема generic-параметра не выводится — молча динамика (gradual).
        var diags = Analyze("""
        Процедура Тест<T>(ТЗ: ТаблицаЗначений<T>)
            Стр = ТЗ.Добавить();
            Стр.ЧегоУгодно = 1;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Project mode ─────────────

    [Fact]
    public void CrossModule_Function_Returning_RecordSchemaTable_Keeps_Schema()
    {
        // Схема едет через границу модуля (ProjectSymbolTable резолвит
        // `ТаблицаЗначений<X>` в схему, а не в динамику).
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        foreach (var (name, source) in new[]
        {
            ("A", """
                Рекорд Данные(X: Число) Экспорт;

                Функция ДанныеТаблицей(): ТаблицаЗначений<Данные> Экспорт
                    Возврат Новый ТаблицаЗначений;
                КонецФункции
                """),
            ("B", """
                Процедура Тест()
                    ТЗ = A.ДанныеТаблицей();
                    N: Число = ТЗ[0].X;
                    СтрокаИзЧисла: Строка = ТЗ[0].X;
                КонецПроцедуры
                """),
        })
        {
            var parse = new BslParserService().Parse(source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = name };
            ctx.AddModule(new ModuleInfo(name, "/tmp/" + name, ModuleKind.ServerCommon, ast));
        }
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));

        var pipeline = CompilationPipeline.CreateDefault().Run(
            ctx.ByName["B"].Ast, isStrict: true, project: ctx);
        var diag = Assert.Single(pipeline.Diagnostics);
        Assert.Contains("Нельзя присвоить 'Number' в 'String'", diag.Message);
    }
}
