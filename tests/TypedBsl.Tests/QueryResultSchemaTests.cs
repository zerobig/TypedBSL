using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// P2-15i: <c>РезультатЗапроса&lt;Record&gt;</c> — схема самого результата
/// запроса: <c>Выбрать()</c> отдаёт выборку со схемой, <c>Выгрузить()</c> —
/// таблицу со схемой, а <c>Выгрузить(ОбходРезультатаЗапроса.ПоГруппировкам)</c> —
/// дерево значений со схемой (<c>ДеревоЗначений&lt;Record&gt;</c>). Схема
/// объявляется аннотацией и от текста запроса не зависит (это P2-15c).
/// </summary>
public class QueryResultSchemaTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    /// <summary>Record-схема «СтрокаНоменклатуры» + функция, возвращающая результат.</summary>
    private const string SchemaAndFactory = """
        Рекорд СтрокаНоменклатуры(
            Ссылка: Строка,
            Номенклатура: Строка,
            Количество: Число) КонецРекорда

        Функция РезультатНоменклатуры(): РезультатЗапроса<СтрокаНоменклатуры> Экспорт
            Запрос = Новый Запрос;
            Запрос.Текст = "ВЫБРАТЬ Контрагенты.Ссылка КАК Ссылка, Контрагенты.Наименование КАК Номенклатура, 1 КАК Количество ИЗ Справочник.Контрагенты КАК Контрагенты";
            Возврат Запрос.Выполнить();
        КонецФункции
        """;

    // ───────────── Позитив: результат, выборка, таблица ─────────────

    [Fact]
    public void Result_In_Return_No_Diagnostics()
    {
        // Платформенный результат (без схемы) → схема: gradual, как у таблицы.
        var diags = Analyze(SchemaAndFactory);
        Assert.Empty(diags);
    }

    [Fact]
    public void Result_Select_Keeps_Schema()
    {
        // `Выбрать()` возвращает выборку с той же схемой — поля типизированы.
        var diags = Analyze(SchemaAndFactory + """

        Процедура Тест()
            Результат = РезультатНоменклатуры();
            Выборка: ВыборкаИзРезультатаЗапроса<СтрокаНоменклатуры> = Результат.Выбрать();
            Пока Выборка.Следующий() Цикл
                Количество: Число = Выборка.Количество;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Result_Unload_Without_Argument_Returns_Schema_Table()
    {
        // `Выгрузить()` без аргумента — прямой обход: таблица со схемой.
        var diags = Analyze(SchemaAndFactory + """

        Процедура Тест()
            Результат = РезультатНоменклатуры();
            ТЗ: ТаблицаЗначений<СтрокаНоменклатуры> = Результат.Выгрузить();
            Стр = ТЗ.Добавить();
            Количество: Число = Стр.Количество;
            Для Каждого Стр Из ТЗ Цикл
                Сумма: Число = Стр.Количество;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Result_Unload_With_Straight_Traversal_Returns_Schema_Table()
    {
        var diags = Analyze(SchemaAndFactory + """

        Процедура Тест()
            Результат = РезультатНоменклатуры();
            ТЗ: ТаблицаЗначений<СтрокаНоменклатуры> = Результат.Выгрузить(ОбходРезультатаЗапроса.Прямой);
            Количество: Число = ТЗ[0].Количество;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Дерево по группировкам ─────────────

    [Fact]
    public void Result_Unload_ByGroups_Returns_Schema_Tree()
    {
        // `ПоГруппировкам` — дерево значений, а не таблица: у строки дерева есть
        // `Строки`, `Родитель`, `Уровень()`.
        var diags = Analyze(SchemaAndFactory + """

        Процедура Тест()
            Результат = РезультатНоменклатуры();
            Дерево: ДеревоЗначений<СтрокаНоменклатуры> = Результат.Выгрузить(ОбходРезультатаЗапроса.ПоГруппировкам);
            Для Каждого Стр Из Дерево.Строки Цикл
                Количество: Число = Стр.Количество;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Result_Unload_ByGroupsWithHierarchy_Returns_Schema_Tree()
    {
        var diags = Analyze(SchemaAndFactory + """

        Процедура Тест()
            Результат = РезультатНоменклатуры();
            Дерево: ДеревоЗначений<СтрокаНоменклатуры> = Результат.Выгрузить(ОбходРезультатаЗапроса.ПоГруппировкамСИерархией);
            Стр = Дерево.Строки.Добавить();
            Количество: Число = Стр.Количество;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Tree_Row_Fields_Have_Schema_Types()
    {
        // Строка дерева: поля схемы — колонки, плюс реквизиты строки дерева.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка, Количество: Число) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Стр = Дерево.Строки[0];
            Ссылка: Строка = Стр.Ссылка;
            Количество: Число = Стр.Количество;
            Уровень: Число = Стр.Уровень();
            Строки: КоллекцияСтрокДереваЗначений<Данные> = Стр.Строки;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Tree_Row_Add_Returns_Schema_Row()
    {
        // `Дерево.Строки.Добавить()` — строка дерева со схемой, в т.ч. вложенная.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка, Количество: Число) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Верхняя = Дерево.Строки.Добавить();
            Верхняя.Количество = 1;
            Вложенная = Верхняя.Строки.Добавить();
            Количество: Число = Вложенная.Количество;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Tree_Row_Owner_Is_Schema_Tree()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Стр = Дерево.Строки[0];
            Владелец: ДеревоЗначений<Данные> = Стр.Владелец();
            Копия: ДеревоЗначений<Данные> = Дерево.Скопировать();
            Выбрано: СтрокаДереваЗначений<Данные> | Неопределено = Дерево.ВыбратьСтроку();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Tree_Row_Parent_Is_Nullable()
    {
        // У корневой строки родителя нет — `Родитель` это union с `Неопределено`.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Стр = Дерево.Строки[0];
            Родитель: СтрокаДереваЗначений<Данные> | Неопределено = Стр.Родитель;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void New_Tree_With_Schema_Types_Row()
    {
        // `Новый ДеревоЗначений<Данные>()` — дерево со схемой (P3-16).
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка, Количество: Число) КонецРекорда

        Процедура Тест()
            Дерево = Новый ДеревоЗначений<Данные>();
            Стр = Дерево.Строки.Добавить();
            Количество: Число = Стр.Количество;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Gradual: динамика ↔ схема ─────────────

    [Fact]
    public void Result_And_Tree_Dynamic_Compatible_With_Schema_In_Both_Directions()
    {
        // `РезультатЗапроса` ↔ `РезультатЗапроса<Record>`, `ДеревоЗначений` ↔
        // `ДеревоЗначений<Record>` — gradual в обе стороны, как у таблицы значений.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура ДинамическийРезультат(Р: РезультатЗапроса)
        КонецПроцедуры

        Процедура ДинамическоеДерево(Д: ДеревоЗначений)
        КонецПроцедуры

        Процедура Тест()
            Результат = Новый Запрос().Выполнить();
            ДинамическийРезультат(Результат);   // динамика → схема
            Схемный: РезультатЗапроса<Данные> = Новый Запрос().Выполнить();
            ДинамическийРезультат(Схемный);     // схема → динамика
            Дерево: ДеревоЗначений<Данные> = Новый ДеревоЗначений;
            ДинамическоеДерево(Дерево);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Result_And_Tree_With_Any_Schema_Are_Dynamic()
    {
        // `<Любое>` — схема не задана: имена полей не проверяются.
        var diags = Analyze("""
        Процедура Тест(Результат: РезультатЗапроса<Любое>, Дерево: ДеревоЗначений<Любое>)
            Н = Результат.ЧегоУгодно;
            Дерево.Строки.Добавить().ЧегоУгодно = 1;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Result_With_NonLiteral_Traversal_Stays_Dynamic()
    {
        // Вид обхода из переменной не разбирается (литеральных типов у перечислений
        // нет) — остаётся динамика из реестра: `ТаблицаЗначений | ДеревоЗначений`.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Результат: РезультатЗапроса<Данные>, ВидОбхода: ОбходРезультатаЗапроса)
            Выгрузка = Результат.Выгрузить(ВидОбхода);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Result_With_NonLiteral_Traversal_Union_Requires_Narrowing()
    {
        // Union `ТаблицаЗначений | ДеревоЗначений` не даёт доступа к члену: как и
        // везде в языке, сначала нужно сузить тип (`ЭтоТипЗнч`).
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Результат: РезультатЗапроса<Данные>, ВидОбхода: ОбходРезультатаЗапроса)
            Выгрузка = Результат.Выгрузить(ВидОбхода);
            Выгрузка.Добавить();
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("сузьте тип", diag.Message);
    }

    // ───────────── Диагностика ─────────────

    [Fact]
    public void Tree_Row_Field_Wrong_Type_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка, Количество: Число) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Стр = Дерево.Строки[0];
            Ссылка: Число = Стр.Ссылка;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Нельзя присвоить 'Строка' в 'Число'", diag.Message);
    }

    [Fact]
    public void Tree_Row_Unknown_Field_Is_Error()
    {
        // Опечатка в имени колонки ловится и в дереве, а не молчит.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Значение = Дерево.Строки[0].НетПоля;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Строка дерева значений (схема 'Данные') не имеет поля 'НетПоля'", diag.Message);
    }

    [Fact]
    public void Tree_Unknown_Member_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Значение = Дерево.НетТакого;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Дерево значений (схема 'Данные') не имеет поля 'НетТакого'", diag.Message);
    }

    [Fact]
    public void Tree_Row_Unknown_Member_In_NonStrict_Is_Warning()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Значение = Дерево.Строки[0].НетПоля;
        КонецПроцедуры
        """, strict: false);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
        Assert.Contains("не имеет поля 'НетПоля'", diag.Message);
    }

    [Fact]
    public void Tree_Row_Level_Is_Number()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Стр = Дерево.Строки[0];
            У: Строка = Стр.Уровень();
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Нельзя присвоить 'Число' в 'Строка'", diag.Message);
    }

    [Fact]
    public void Tree_Row_Parent_Is_Not_Whole_Without_Narrowing()
    {
        // `Родитель` — union с `Неопределено`: без сужения в строку дерева не идёт.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Родитель: СтрокаДереваЗначений<Данные> = Дерево.Строки[0].Родитель;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Неопределено", diag.Message);
    }

    [Fact]
    public void Result_Unknown_Member_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Результат: РезультатЗапроса<Данные>)
            Значение = Результат.НетТакого;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Результат запроса (схема 'Данные') не имеет поля 'НетТакого'", diag.Message);
    }

    [Fact]
    public void Result_And_Tree_With_NonRecord_Schema_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест(Результат: РезультатЗапроса<Число>, Дерево: ДеревоЗначений<Число>)
        КонецПроцедуры
        """);
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.All(diags, d => Assert.Contains("должна быть Record'ом", d.Message));
        Assert.Contains(diags, d => d.Message.Contains("'Число'"));
    }

    [Fact]
    public void Tree_With_Other_RecordSchema_Is_Incompatible()
    {
        // Разные схемы — разные типы (nominal по имени Record'а).
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда
        Рекорд Другие(Ссылка: Строка) КонецРекорда

        Процедура Обработать(Дерево: ДеревоЗначений<Данные>)
        КонецПроцедуры

        Процедура Тест(Чужое: ДеревоЗначений<Другие>)
            Обработать(Чужое);
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("ожидается 'ДеревоЗначений<Данные>'", diag.Message);
        Assert.Contains("получено 'ДеревоЗначений<Другие>'", diag.Message);
    }

    [Fact]
    public void Tree_Row_Is_Not_Compatible_With_Record()
    {
        // Строка дерева в рантайме — `СтрокаДереваЗначений`, а не `Структура` с
        // маркером Record'а: значение строки нельзя отдать туда, где ждут Record.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Обработать(Стр: Данные)
        КонецПроцедуры

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Обработать(Дерево.Строки[0]);
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
    }

    [Fact]
    public void Tree_Unload_Is_Not_Compatible_With_Table()
    {
        // Дерево и таблица значений — разные платформенные объекты.
        var diags = Analyze("""
        Рекорд Данные(Ссылка: Строка) КонецРекорда

        Процедура Тест(Результат: РезультатЗапроса<Данные>)
            Таблица: ТаблицаЗначений<Данные> = Результат.Выгрузить(ОбходРезультатаЗапроса.ПоГруппировкам);
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("ДеревоЗначений<Данные>", diag.Message);
        Assert.Contains("ТаблицаЗначений<Данные>", diag.Message);
    }

    // ───────────── Project mode ─────────────

    [Fact]
    public void CrossModule_Function_Returning_RecordSchemaResult_Keeps_Schema()
    {
        // Схема результата едет через границу модуля: `Выгрузить()` в другом
        // модуле отдаёт таблицу со схемой, а не динамику.
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        foreach (var (name, source) in new[]
        {
            ("A", """
                Рекорд Данные(X: Число) Экспорт;

                Функция РезультатЗапроса(): РезультатЗапроса<Данные> Экспорт
                    Запрос = Новый Запрос;
                    Возврат Запрос.Выполнить();
                КонецФункции
                """),
            ("B", """
                Процедура Тест()
                    Результат = A.РезультатЗапроса();
                    ТЗ = Результат.Выгрузить();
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
        Assert.Contains("Нельзя присвоить 'Число' в 'Строка'", diag.Message);
    }
}
