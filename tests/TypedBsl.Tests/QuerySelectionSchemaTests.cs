using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// P2-15b: <c>ВыборкаИзРезультатаЗапроса&lt;Record&gt;</c> — схема строки выборки
/// из Record'а. Поля выборки — поля схемы (колонки запроса), поэтому
/// <c>Выборка.Номенклатура</c> типизируется без разбора текста запроса.
/// Схема объявляется аннотацией: текст запроса в 1С редко бывает одним
/// литералом (см. docs/experiments/platform-query.md, §8).
/// </summary>
public class QuerySelectionSchemaTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    /// <summary>Record-схема «СтрокаНоменклатуры» + функция, возвращающая выборку.</summary>
    private const string SchemaAndFactory = """
        Рекорд СтрокаНоменклатуры(
            Ссылка: Строка,
            Номенклатура: Строка,
            Количество: Число) КонецРекорда

        Функция ВыборкаНоменклатуры(): ВыборкаИзРезультатаЗапроса<СтрокаНоменклатуры> Экспорт
            Запрос = Новый Запрос;
            Запрос.Текст = "ВЫБРАТЬ Контрагенты.Ссылка КАК Ссылка, Контрагенты.Наименование КАК Номенклатура, 1 КАК Количество ИЗ Справочник.Контрагенты КАК Контрагенты";
            Возврат Запрос.Выполнить().Выбрать();
        КонецФункции
        """;

    // ───────────── Позитив: аннотация и поля ─────────────

    [Fact]
    public void Selection_In_Return_No_Diagnostics()
    {
        // Платформенная выборка (без схемы) → схема: gradual, как у ТаблицаЗначений.
        var diags = Analyze(SchemaAndFactory);
        Assert.Empty(diags);
    }

    [Fact]
    public void Selection_From_Query_In_Variable_No_Diagnostics()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка, Количество: Число) КонецРекорда

        Процедура Тест()
            Запрос = Новый Запрос;
            Запрос.Текст = "ВЫБРАТЬ 1 КАК Ссылка, 2 КАК Количество";
            Выборка: ВыборкаИзРезультатаЗапроса<Данные> = Запрос.Выполнить().Выбрать();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Selection_In_Parameter_No_Diagnostics()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка, Количество: Число) КонецРекорда

        Процедура Обработать(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Selection_Field_Has_Schema_Type()
    {
        // Поля выборки — поля Record-схемы: типы колонок известны без текста запроса.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка, Количество: Число) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Пока Выборка.Следующий() Цикл
                Ссылка: Строка = Выборка.Ссылка;
                Количество: Число = Выборка.Количество;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Selection_Loop_And_Field_Assignment_No_Diagnostics()
    {
        // Классический цикл по выборке + присваивание в типизированную переменную.
        var diags = Analyze(SchemaAndFactory + """

        Процедура Тест()
            Выборка = ВыборкаНоменклатуры();
            Сумма: Число = 0;
            Пока Выборка.Следующий() Цикл
                Сумма = Сумма + Выборка.Количество;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Selection_Next_Method_Stays_Platform_Boolean()
    {
        // `Следующий()` — по-прежнему платформенный метод (Булево), а не поле схемы.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Пока Выборка.Следующий() Цикл
            КонецЦикла;
            Б: Строка = Выборка.Следующий();
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Нельзя присвоить 'Булево' в 'Строка'", diag.Message);
    }

    [Fact]
    public void Selection_ForEach_Row_Fields_Have_Schema_Types()
    {
        // Обход выборки через `Для Каждого` — строка тоже Record-схема.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка, Количество: Число) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Для Каждого Стр Из Выборка Цикл
                Количество: Число = Стр.Количество;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Selection_Index_Row_Field_Has_Schema_Type()
    {
        // Доступ по индексу (indexAccess у выборки в platform-types.json) — строка-схема.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Ссылка: Строка = Выборка[0].Ссылка;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Selection_Select_Keeps_Schema()
    {
        // `Выбрать()` (обход группировок) возвращает выборку с той же схемой.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Вложенная = Выборка.Выбрать();
            Пока Вложенная.Следующий() Цикл
                Ссылка: Строка = Вложенная.Ссылка;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Selection_Owner_Method_Returns_QueryResult()
    {
        // Прочие методы выборки остаются платформенными: `Владелец()` → РезультатЗапроса.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Владелец: РезультатЗапроса = Выборка.Владелец();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Gradual: динамика ↔ схема ─────────────

    [Fact]
    public void Selection_With_Any_Schema_Is_Dynamic()
    {
        // `ВыборкаИзРезультатаЗапроса<Любое>` — схема не задана, поля — Любое.
        var diags = Analyze("""
        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Любое>)
            Пока Выборка.Следующий() Цикл
                Выборка.ЧегоУгодно = 1;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Selection_Dynamic_Is_Compatible_With_Schema_In_Both_Directions()
    {
        // `ВыборкаИзРезультатаЗапроса` (динамика) ↔ `ВыборкаИзРезультатаЗапроса<Record>`.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Функция ПолучитьВыборку(): ВыборкаИзРезультатаЗапроса<Данные>
            Запрос = Новый Запрос;
            Возврат Запрос.Выполнить().Выбрать();   // динамика → схема
        КонецФункции

        Процедура Обработать(В: ВыборкаИзРезультатаЗапроса)   // схема → динамика
        КонецПроцедуры

        Процедура Тест()
            Обработать(ПолучитьВыборку());
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Selection_With_RecordSchema_In_Generic_Parameter_Is_Dynamic()
    {
        // Схема generic-параметра не выводится — молча динамика (gradual).
        var diags = Analyze("""
        Процедура Тест<T>(Выборка: ВыборкаИзРезультатаЗапроса<T>)
            Пока Выборка.Следующий() Цикл
                Выборка.ЧегоУгодно = 1;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Диагностика ─────────────

    [Fact]
    public void Selection_Field_Wrong_Type_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка, Количество: Число) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Пока Выборка.Следующий() Цикл
                Ссылка: Число = Выборка.Ссылка;
            КонецЦикла;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Нельзя присвоить 'Строка' в 'Число'", diag.Message);
    }

    [Fact]
    public void Selection_Unknown_Field_Is_Error()
    {
        // Опечатка в имени колонки ловится, а не превращается в молчаливый «Любое».
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Значение = Выборка.НетПоля;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("не имеет поля 'НетПоля'", diag.Message);
        Assert.Contains("'Данные'", diag.Message);
    }

    [Fact]
    public void Selection_Unknown_Field_In_NonStrict_Is_Warning()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Значение = Выборка.НетПоля;
        КонецПроцедуры
        """, strict: false);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("не имеет поля 'НетПоля'", diag.Message);
    }

    [Fact]
    public void Selection_With_NonRecord_Schema_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Число>)
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("должна быть Record'ом", diag.Message);
        Assert.Contains("'Число'", diag.Message);
    }

    [Fact]
    public void Selection_With_Other_RecordSchema_Is_Incompatible()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда
        Рекорд Другие(Ссылка: Строка) КонецРекорда

        Процедура Обработать(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
        КонецПроцедуры

        Процедура Тест(Чужая: ВыборкаИзРезультатаЗапроса<Другие>)
            Обработать(Чужая);
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("ожидается 'ВыборкаИзРезультатаЗапроса<Данные>'", diag.Message);
        Assert.Contains("получено 'ВыборкаИзРезультатаЗапроса<Другие>'", diag.Message);
    }

    // ───────────── Project mode ─────────────

    [Fact]
    public void CrossModule_Function_Returning_RecordSchemaSelection_Keeps_Schema()
    {
        // Схема едет через границу модуля (ProjectSymbolTable резолвит
        // `ВыборкаИзРезультатаЗапроса<X>` в схему, а не в динамику).
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        foreach (var (name, source) in new[]
        {
            ("A", """
                Рекорд Данные(X: Число) Экспорт;

                Функция ДанныеВыборкой(): ВыборкаИзРезультатаЗапроса<Данные> Экспорт
                    Запрос = Новый Запрос;
                    Возврат Запрос.Выполнить().Выбрать();
                КонецФункции
                """),
            ("B", """
                Процедура Тест()
                    Выборка = A.ДанныеВыборкой();
                    N: Число = Выборка.X;
                    СтрокаИзЧисла: Строка = Выборка.X;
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
        Assert.Contains("Нельзя присвоить 'Число' в 'Строка'", diag.Message);
    }
}
