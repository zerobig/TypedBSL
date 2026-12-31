using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.LanguageServer.Tests;

public class CompletionTests
{
    private static IReadOnlyList<string> Labels(CompletionList? list)
        => list?.Items?.Select(i => i.Label).ToList() ?? new List<string>();

    // ───────────── Record-members ─────────────

    [Fact]
    public async Task Completion_After_Record_Variable_Returns_Fields()
    {
        var h = new LspTestHarness();
        h.Open("""
        Record Point(X: Число, Y: Число) Экспорт
            Функция Length(): Число
                Возврат 0;
            КонецФункции
        КонецРекорда

        Функция F(P: Point)
            P.
        КонецФункции
        """);
        // "P." на line 8. P на col 4, `.` на 5, cursor после точки (LSP 7, 6).
        var list = await h.CompletionAtAsync(7, 6);
        var labels = Labels(list);
        Assert.Contains("X", labels);
        Assert.Contains("Y", labels);
        Assert.Contains("Length", labels);
    }

    [Fact]
    public async Task Completion_After_Record_MemberAccess_With_Prefix()
    {
        var h = new LspTestHarness();
        h.Open("""
        Record Point(X: Число, Y: Число) Экспорт

        Функция F(P: Point)
            P.X
        КонецФункции
        """);
        // "P.X" на line 4, cursor после X (LSP 3, 6)
        var list = await h.CompletionAtAsync(3, 6);
        var labels = Labels(list);
        Assert.Contains("X", labels);
    }

    // ───────────── Platform-types ─────────────

    [Fact]
    public async Task Completion_After_Array_Variable_Returns_Methods()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(A: Массив<Число>)
            A.
        КонецФункции
        """);
        var list = await h.CompletionAtAsync(1, 6);
        var labels = Labels(list);
        Assert.Contains("Добавить", labels);
        Assert.Contains("Получить", labels);
        Assert.Contains("Количество", labels);
    }

    [Fact]
    public async Task Completion_After_Query_Variable_Returns_Methods()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(Q: Запрос)
            Q.
        КонецФункции
        """);
        var list = await h.CompletionAtAsync(1, 6);
        var labels = Labels(list);
        Assert.Contains("Выполнить", labels);
        Assert.Contains("УстановитьПараметр", labels);
    }

    [Fact]
    public async Task Completion_After_TableZna_Columns_Chain_Returns_Collection_Methods()
    {
        // Regression: `ТаблицаЗначений.Колонки.` — свойство платформенного типа
        // (`platform-types.json` → `properties`) резолвится в
        // КоллекцияКолонокТаблицыЗначений, и после точки появляются её методы.
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            ТаблицаЗначений = Новый ТаблицаЗначений;
            ТаблицаЗначений.Колонки.
        КонецПроцедуры
        """);
        // `    ТаблицаЗначений.Колонки.` — 28 символов; cursor после точки (0-based col 28).
        var list = await h.CompletionAtAsync(2, 28);
        var labels = Labels(list);
        Assert.Contains("Добавить", labels);
        Assert.Contains("Получить", labels);
        Assert.Contains("Найти", labels);
        Assert.DoesNotContain(labels, l => l.Contains('<'));
    }

    // ───────────── Root completion (P2-11a) ─────────────

    [Fact]
    public async Task Completion_After_Справочники_Returns_Known_Names()
    {
        // Mock: Справочники → { Номенклатура, Сотрудники }
        var h = new LspTestHarness(knownPlatformNames: (_, name) =>
            string.Equals(name, "Справочники", StringComparison.OrdinalIgnoreCase)
                ? new[] { "Номенклатура", "Сотрудники" }
                : null);
        h.Open("""
        Функция F()
            Справочники.
        КонецФункции
        """);
        var list = await h.CompletionAtAsync(1, 16);
        var labels = Labels(list);
        Assert.Contains("Номенклатура", labels);
        Assert.Contains("Сотрудники", labels);
    }

    [Fact]
    public async Task Completion_Справочники_In_Assignment_Returns_Known_Names()
    {
        var h = new LspTestHarness(knownPlatformNames: (_, name) =>
            string.Equals(name, "Справочники", StringComparison.OrdinalIgnoreCase)
                ? new[] { "Номенклатура" }
                : null);
        h.Open("""
        Функция F()
            X = Справочники.
        КонецФункции
        """);
        // "X = Справочники." на line 2. С на col 8, `.` на 19, cursor (LSP 1, 20).
        var list = await h.CompletionAtAsync(1, 20);
        var labels = Labels(list);
        Assert.Contains("Номенклатура", labels);
    }

    // ───────────── Expression-completion ─────────────

    [Fact]
    public async Task Completion_In_Expression_Returns_Locals_And_Params()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(X: Число): Число
            Y: Число = 5;
            Возврат 
        КонецФункции
        """);
        // Cursor после "Возврат " на line 3 (LSP 2, 12)
        var list = await h.CompletionAtAsync(2, 12);
        var labels = Labels(list);
        Assert.Contains("X", labels);
        Assert.Contains("Y", labels);
    }

    // ───────────── Не в комментарии/строке ─────────────

    [Fact]
    public async Task Completion_In_Comment_Returns_Empty()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            // X.
            Возврат 0;
        КонецФункции
        """);
        var list = await h.CompletionAtAsync(1, 8);
        Assert.Empty(Labels(list));
    }

    [Fact]
    public async Task Completion_In_String_Returns_Empty()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            X = "abc.";
            Возврат 0;
        КонецФункции
        """);
        var list = await h.CompletionAtAsync(1, 12);
        Assert.Empty(Labels(list));
    }

    [Fact]
    public async Task Completion_In_BlockComment_Returns_Empty()
    {
        // P3-17: блочный комментарий `/* … */` — тоже не место для completion.
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            /* X. */
            Возврат 0;
        КонецФункции
        """);
        var list = await h.CompletionAtAsync(1, 9);
        Assert.Empty(Labels(list));
    }

    [Fact]
    public void Diagnostics_Both_ParseError_And_SemanticError()
    {
        var h = new LspTestHarness();
        h.Open("""
    Функция F()
        Г: Абракадабра = "";
        Е = Выбор А
    КонецФункции
    """);
        var doc = h.Store.Get(h.Uri)!;
        var provider = h.Cache.GetOrCreate(h.Uri, doc, null);
        var merged = TypedBsl.LanguageServer.DiagnosticsHandler.MergeDiagnostics(doc, provider);
        Assert.Contains(merged, d => d.Message.Contains("Неизвестный тип"));
        Assert.Contains(merged, d => d.Message.Contains("no viable") || doc.ParseErrors.Count > 0);
    }

    [Fact]
    public async Task Completion_In_LetStmt_Initializer_Incomplete()
    {
        var h = new LspTestHarness(knownPlatformNames: (_, name) =>
            string.Equals(name, "Справочники", StringComparison.OrdinalIgnoreCase)
                ? new[] { "Номенклатура" }
                : null);
        h.Open("""
    Функция F()
        А: Число = Справочники.
    КонецФункции
    """);
        // cursor после `.` (LSP line 1, col 27)
        var list = await h.CompletionAtAsync(1, 27);
        Assert.Contains("Номенклатура", Labels(list));
    }

    [Fact]
    public async Task Completion_In_LetStmt_After_MemberAccess_Incomplete()
    {
        var h = new LspTestHarness();
        h.Open("""
    Функция F()
        А: Число = Справочники.Номенклатура.
    КонецФункции
    """);
        // `    А: Число = Справочники.Номенклатура.` — 40 символов (Номенклатура=12).
        // Trailing `.` на col 39, cursor после = 40 (0-based).
        var list = await h.CompletionAtAsync(1, 40);
        Assert.Contains("НайтиПоКоду", Labels(list));
        Assert.Contains("НайтиПоНаименованию", Labels(list));
    }

    [Fact]
    public async Task Completion_In_ReturnStmt_Incomplete()
    {
        var h = new LspTestHarness(knownPlatformNames: (_, name) =>
            string.Equals(name, "Документы", StringComparison.OrdinalIgnoreCase)
                ? new[] { "ЗаказКлиента" }
                : null);
        h.Open("""
    Функция F()
        Возврат Документы.
    КонецФункции
    """);
        // `    Возврат Документы.` — 22 символа. Trailing `.` на col 21,
        // cursor после = 22.
        var list = await h.CompletionAtAsync(1, 22);
        Assert.Contains("ЗаказКлиента", Labels(list));
    }

    [Fact]
    public void TrailingDot_MemberAccess_NoIsNotFunction()
    {
        var h = new LspTestHarness();
        h.Open("""
        Record П(И: Булево) Экспорт
        Функция F(Д: П | Неопределено)
            Если Д <> Неопределено И Д.П <> Неопределено Тогда
                А = Д.П.
            КонецЕсли;
        КонецФункции
        """);
        var doc = h.Store.Get(h.Uri)!;
        var provider = h.Cache.GetOrCreate(h.Uri, doc, null);
        var merged = TypedBsl.LanguageServer.DiagnosticsHandler.MergeDiagnostics(doc, provider);
        Assert.DoesNotContain(merged, d => d.Message.Contains("не функция"));
    }

    // ───────────── Системные перечисления ─────────────

    [Fact]
    public async Task Completion_After_System_Enum_Returns_Values()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            З = ДопустимыйЗнак.
        КонецПроцедуры
        """);
        // `    З = ДопустимыйЗнак.` — `.` на col 22, cursor после точки = 23.
        var list = await h.CompletionAtAsync(1, 23);
        var labels = Labels(list);
        Assert.Contains("Любой", labels);
        Assert.Contains("Неотрицательный", labels);
    }

    // ───────────── Библиотеки значений (БиблиотекаКартинок) ─────────────

    [Fact]
    public async Task Completion_After_PictureLib_Returns_Pictures_As_Fields()
    {
        // `БиблиотекаКартинок` — не системное перечисление, а библиотека значений
        // (`PictureLib`): значения имеют тип `Картинка`. Без метаданных видны
        // предопределённые картинки платформы; wildcard-ключ `<Имя картинки>`
        // в подсказку не попадает.
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            К = БиблиотекаКартинок.
        КонецПроцедуры
        """);
        // `    К = БиблиотекаКартинок.` — `.` на col 26, cursor после точки = 27.
        var list = await h.CompletionAtAsync(1, 27);
        var labels = Labels(list);
        Assert.Contains("АктивироватьЗадачу", labels);
        Assert.DoesNotContain(labels, l => l.Contains('<'));

        var activate = list.Items!.First(i => i.Label == "АктивироватьЗадачу");
        Assert.Equal(CompletionItemKind.Field, activate.Kind);
        Assert.Equal("Картинка", activate.Detail);
    }

    // ───────────── Колонки таблицы значений (P2-8b) ─────────────

    [Fact]
    public async Task Completion_After_TableRow_Variable_Returns_Columns_And_Methods()
    {
        // `СтрокаТаблицыЗначений` сам по себе колонок не знает (wildcard
        // `<Имя колонки>: Любое`), но они известны из `Колонки.Добавить(...)`.
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            ОписаниеТипов = Новый ОписаниеТипов("Число");
            ТаблицаЗначений = Новый ТаблицаЗначений;
            ТаблицаЗначений.Колонки.Добавить("Сумма", ОписаниеТипов);
            ТаблицаЗначений.Колонки.Добавить("Комментарий");
            НоваяСтрока = ТаблицаЗначений.Добавить();
            НоваяСтрока.
        КонецПроцедуры
        """);
        // `    НоваяСтрока.` — 16 символов, cursor после точки (LSP 6, 16).
        var list = await h.CompletionAtAsync(6, 16);
        var labels = Labels(list);
        Assert.Contains("Сумма", labels);
        Assert.Contains("Комментарий", labels);
        // Методы строки таблицы значений остаются.
        Assert.Contains("Владелец", labels);
        Assert.Contains("Получить", labels);
        Assert.Contains("Установить", labels);

        var items = list.Items!.ToList();
        // Тип задан описанием — показываем его; не задан — «Любой».
        var sum = items.First(i => i.Label == "Сумма");
        Assert.Equal(CompletionItemKind.Field, sum.Kind);
        Assert.Equal("Число", sum.Detail);
        var comment = items.First(i => i.Label == "Комментарий");
        Assert.Equal(CompletionItemKind.Field, comment.Kind);
        Assert.Equal("Любой", comment.Detail);
        // Колонки идут раньше методов.
        Assert.True(
            items.ToList().FindIndex(i => i.Label == "Сумма")
            < items.ToList().FindIndex(i => i.Label == "Владелец"));
    }

    [Fact]
    public async Task Completion_After_TableRow_Foreach_Variable_Returns_Columns()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            ТаблицаЗначений = Новый ТаблицаЗначений;
            ТаблицаЗначений.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            Для Каждого Стр Из ТаблицаЗначений Цикл
                Стр.
            КонецЦикла;
        КонецПроцедуры
        """);
        // `        Стр.` — 12 символов, cursor после точки (LSP 4, 12).
        var list = await h.CompletionAtAsync(4, 12);
        var labels = Labels(list);
        Assert.Contains("Сумма", labels);
        Assert.Equal("Число", list.Items!.First(i => i.Label == "Сумма").Detail);
    }

    [Fact]
    public async Task Completion_After_Table_Get_Call_Returns_Columns()
    {
        // `ТЗ.Получить(0).` — строка таблицы без промежуточной переменной.
        const string source = """
        Процедура Тест()
            ТаблицаЗначений = Новый ТаблицаЗначений;
            ТаблицаЗначений.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            Значение = ТаблицаЗначений.Получить(0).
        КонецПроцедуры
        """;
        var h = new LspTestHarness();
        h.Open(source);
        var line = source.Split('\n')[3];
        var col = line.IndexOf('.', line.IndexOf("Получить")) + 1;
        var list = await h.CompletionAtAsync(3, col);
        var labels = Labels(list);
        Assert.Contains("Сумма", labels);
        Assert.Contains("Владелец", labels);
        Assert.Equal("Число", list.Items!.First(i => i.Label == "Сумма").Detail);
    }

    [Fact]
    public async Task Completion_After_TableRow_In_Not_Last_Function_Returns_Columns()
    {
        // Снимок табличных подсказок хранится по функции: курсор в первой
        // функции модуля не должен терять колонки из-за анализа второй.
        var h = new LspTestHarness();
        h.Open("""
        Процедура Первая()
            ТаблицаЗначений = Новый ТаблицаЗначений;
            ТаблицаЗначений.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            НоваяСтрока = ТаблицаЗначений.Добавить();
            НоваяСтрока.
        КонецПроцедуры

        Процедура Вторая()
            ТаблицаЗначений = Новый ТаблицаЗначений;
            ТаблицаЗначений.Колонки.Добавить("Другое", Новый ОписаниеТипов("Строка"));
            НоваяСтрока = ТаблицаЗначений.Добавить();
            НоваяСтрока.
        КонецПроцедуры
        """);
        // `    НоваяСтрока.` — 16 символов, cursor после точки (LSP 4, 16).
        var first = await h.CompletionAtAsync(4, 16);
        var firstLabels = Labels(first);
        Assert.Contains("Сумма", firstLabels);
        Assert.DoesNotContain("Другое", firstLabels);
        Assert.Equal("Число", first.Items!.First(i => i.Label == "Сумма").Detail);

        // Та же строка во второй функции — её собственные колонки (LSP 11, 16).
        var second = await h.CompletionAtAsync(11, 16);
        var secondLabels = Labels(second);
        Assert.Contains("Другое", secondLabels);
        Assert.DoesNotContain("Сумма", secondLabels);
    }

    [Fact]
    public async Task Completion_After_Variable_From_Forward_Referenced_Function_Returns_Fields()
    {
        // P4-24b: служебная функция объявлена НИЖЕ вызывающей (обычный стиль 1С),
        // но её тип возврата уже выведен fixpoint'ом — поля Record видны.
        var h = new LspTestHarness();
        h.Open("""
        Record Point(X: Число, Y: Число) Экспорт

        Функция Экспортная() Экспорт
            Точка = СоздатьТочку();
            Точка.
        КонецФункции

        Функция СоздатьТочку()
            Возврат Новый Point(1, 2);
        КонецФункции
        """);
        // `    Точка.` — 10 символов, cursor после точки (LSP 4, 10).
        var list = await h.CompletionAtAsync(4, 10);
        var labels = Labels(list);
        Assert.Contains("X", labels);
        Assert.Contains("Y", labels);
    }

    // ───────────── ТаблицаЗначений<Record> (P2-15a) ─────────────

    [Fact]
    public async Task Completion_After_RecordSchema_TableRow_Returns_RecordFields()
    {
        // P2-15a: схема таблицы — Record, строка `ТЗ.Добавить()` типизируется
        // схемой, поэтому после `Стр.` видны поля Record'а.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число, Дата: Дата) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Данные>)
            Стр = ТЗ.Добавить();
            Стр.
        КонецПроцедуры
        """);
        // `    Стр.` — 8 символов, cursor после точки (LSP 4, 8).
        var list = await h.CompletionAtAsync(4, 8);
        var labels = Labels(list);
        Assert.Contains("X", labels);
        Assert.Contains("Дата", labels);
    }

    [Fact]
    public async Task Completion_After_RecordSchema_Foreach_Row_Returns_RecordFields()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число, Дата: Дата) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Данные>)
            Для Каждого Стр Из ТЗ Цикл
                Стр.
            КонецЦикла;
        КонецПроцедуры
        """);
        // `        Стр.` — 12 символов, cursor после точки (LSP 4, 12).
        var list = await h.CompletionAtAsync(4, 12);
        var labels = Labels(list);
        Assert.Contains("X", labels);
        Assert.Contains("Дата", labels);
    }

    [Fact]
    public async Task Completion_After_RecordSchema_Table_Returns_TableMembers()
    {
        // На самой таблице со схемой — методы ТаблицаЗначений и `Колонки`.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Данные>)
            ТЗ.
        КонецПроцедуры
        """);
        // `    ТЗ.` — 7 символов, cursor после точки (LSP 3, 7).
        var list = await h.CompletionAtAsync(3, 7);
        var labels = Labels(list);
        Assert.Contains("Добавить", labels);
        Assert.Contains("Колонки", labels);
    }

    // ───────────── ВыборкаИзРезультатаЗапроса<Record> (P2-15b) ─────────────

    [Fact]
    public async Task Completion_After_RecordSchema_QuerySelection_Returns_RecordFields()
    {
        // P2-15b: схема выборки — Record, поэтому после `Выборка.` видны поля
        // схемы и платформенные методы выборки (без wildcard-поля `<Имя поля>`).
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число, Дата: Дата) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Выборка.
        КонецПроцедуры
        """);
        // `    Выборка.` — 12 символов, cursor после точки (LSP 3, 12).
        var list = await h.CompletionAtAsync(3, 12);
        var labels = Labels(list);
        Assert.Contains("X", labels);
        Assert.Contains("Дата", labels);
        Assert.Contains("Следующий", labels);
        Assert.DoesNotContain("<Имя поля>", labels);
    }

    [Fact]
    public async Task Completion_After_RecordSchema_QuerySelection_Foreach_Row_Returns_RecordFields()
    {
        // Строка выборки в `Для Каждого` — та же Record-схема.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число, Дата: Дата) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Для Каждого Стр Из Выборка Цикл
                Стр.
            КонецЦикла;
        КонецПроцедуры
        """);
        // `        Стр.` — 12 символов, cursor после точки (LSP 4, 12).
        var list = await h.CompletionAtAsync(4, 12);
        var labels = Labels(list);
        Assert.Contains("X", labels);
        Assert.Contains("Дата", labels);
    }

    // ───────────── РезультатЗапроса<Record> и дерево (P2-15i) ─────────────

    [Fact]
    public async Task Completion_After_RecordSchema_QueryResult_Returns_ResultMembers()
    {
        // P2-15i: на результате запроса со схемой — методы РезультатаЗапроса.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест(Результат: РезультатЗапроса<Данные>)
            Результат.
        КонецПроцедуры
        """);
        // `    Результат.` — 14 символов, cursor после точки (LSP 3, 14).
        var list = await h.CompletionAtAsync(3, 14);
        var labels = Labels(list);
        Assert.Contains("Выбрать", labels);
        Assert.Contains("Выгрузить", labels);
        Assert.Contains("Колонки", labels);
    }

    [Fact]
    public async Task Completion_After_RecordSchema_Tree_Returns_TreeMembers()
    {
        // Дерево по группировкам: методы ДеревоЗначений и `Строки`/`Колонки`.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Дерево.
        КонецПроцедуры
        """);
        // `    Дерево.` — 11 символов, cursor после точки (LSP 3, 11).
        var list = await h.CompletionAtAsync(3, 11);
        var labels = Labels(list);
        Assert.Contains("Строки", labels);
        Assert.Contains("Колонки", labels);
        Assert.Contains("Скопировать", labels);
    }

    [Fact]
    public async Task Completion_After_RecordSchema_TreeRow_Returns_Fields_And_TreeMembers()
    {
        // Строка дерева: колонки-поля схемы + реквизиты строки дерева.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число, Дата: Дата) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Стр = Дерево.Строки[0];
            Стр.
        КонецПроцедуры
        """);
        // `    Стр.` — 8 символов, cursor после точки (LSP 4, 8).
        var list = await h.CompletionAtAsync(4, 8);
        var labels = Labels(list);
        Assert.Contains("X", labels);
        Assert.Contains("Дата", labels);
        Assert.Contains("Родитель", labels);
        Assert.Contains("Строки", labels);
        Assert.Contains("Уровень", labels);
        Assert.DoesNotContain("<Имя колонки>", labels);
    }

    // ───────────── Производные Record'ы (P2-15g) ─────────────
    // ───────────── Производные Record'ы (P2-15g) ─────────────

    [Fact]
    public async Task Completion_After_Derived_Record_Row_Returns_Remaining_Fields()
    {
        // Строка схемы `БезПолей<Point, "А">` — производный Record: видно
        // оставшееся поле и не видно исключённое.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Point(А: Число, Б: Строка) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, "А">>)
            Стр = ТЗ.Добавить();
            Стр.
        КонецПроцедуры
        """);
        // `    Стр.` — 8 символов, cursor после точки (LSP 4, 8).
        var list = await h.CompletionAtAsync(4, 8);
        var labels = Labels(list);
        Assert.Contains("Б", labels);
        Assert.DoesNotContain("А", labels);
    }

    [Fact]
    public async Task Completion_After_Extended_Record_Row_Returns_Added_Fields()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Point(А: Число) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Расширить<Point, {Цвет: Строка}>>)
            Стр = ТЗ.Добавить();
            Стр.
        КонецПроцедуры
        """);
        // `    Стр.` — 8 символов, cursor после точки (LSP 4, 8).
        var list = await h.CompletionAtAsync(4, 8);
        var labels = Labels(list);
        Assert.Contains("А", labels);
        Assert.Contains("Цвет", labels);
    }

    // ───────────── ОбъектМетаданных (виды объектов метаданных) ─────────────

    [Fact]
    public async Task Completion_After_MetadataObject_Variable_Returns_Kind_Members()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест(М: ОбъектМетаданных.Справочник)
            М.
        КонецПроцедуры
        """);
        // `    М.` — 6 символов, cursor после точки (LSP 1, 6).
        var list = await h.CompletionAtAsync(1, 6);
        var labels = Labels(list);
        // Общие члены вида (синтезированы из hbk)...
        Assert.Contains("Имя", labels);
        Assert.Contains("ПолноеИмя", labels);
        // ...и специфичные для вида «Справочник».
        Assert.Contains("Реквизиты", labels);
    }

    [Fact]
    public async Task Completion_After_MetadataObject_Base_Variable_Returns_Common_Members()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест(Б: ОбъектМетаданных)
            Б.
        КонецПроцедуры
        """);
        // `    Б.` — 6 символов, cursor после точки (LSP 1, 6).
        var list = await h.CompletionAtAsync(1, 6);
        var labels = Labels(list);
        Assert.Contains("Имя", labels);
        Assert.Contains("ПолноеИмя", labels);
        // Члены конкретных видов в общий тип не попадают.
        Assert.DoesNotContain("Реквизиты", labels);
    }

    // ───────────── bsldoc: документация в completion ─────────────

    [Fact]
    public async Task Completion_On_Record_Method_Shows_Bsldoc_Documentation()
    {
        // Документация метода Record'а — bsldoc над его объявлением: комментарий
        // берётся из исходника (в AST его нет).
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число)
            // Длина радиус-вектора.
            Функция Длина(): Число
                Возврат this.X;
            КонецФункции
        КонецРекорда

        Функция F(Т: Точка)
            Т.
        КонецФункции
        """);
        // "    Т." — «Т» на 4, точка на 5, курсор после точки (LSP 8, 6).
        var list = await h.CompletionAtAsync(8, 6);
        var item = list.Items!.First(i => i.Label == "Длина");

        Assert.NotNull(item.Documentation);
        var doc = item.Documentation!.MarkupContent?.Value ?? item.Documentation.String;
        Assert.Contains("Длина радиус-вектора.", doc);
        // У поля bsldoc не бывает — документации нет.
        Assert.Null(list.Items!.First(i => i.Label == "X").Documentation);
    }

    [Fact]
    public async Task Completion_In_Expression_Shows_Bsldoc_For_Local_Function()
    {
        // В expression-позиции функции модуля видны как методы — с bsldoc.
        var h = new LspTestHarness();
        h.Open("""
        // Сумма двух чисел.
        Функция Сложить(А: Число, Б: Число): Число
            Возврат А + Б;
        КонецФункции

        Функция F(): Число
            Возврат Слож
        КонецФункции
        """);
        // "    Возврат Слож" — курсор в конце строки (LSP 6, 16).
        var list = await h.CompletionAtAsync(6, 16);
        var item = list.Items!.First(i => i.Label == "Сложить");

        Assert.NotNull(item.Documentation);
        var doc = item.Documentation!.MarkupContent?.Value ?? item.Documentation.String;
        Assert.Contains("Сумма двух чисел.", doc);
    }

    [Fact]
    public async Task Completion_On_Module_Shows_Bsldoc_From_Other_Module()
    {
        // `Core.|` — документация экспортированных функций берётся из bsldoc
        // в файле модуля Core (кросс-модульный bsldoc).
        var dir = Path.Combine(Path.GetTempPath(), "ls_bsldoc_c_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 1, "modules": [
                { "file": "Core.tbsl", "name": "Core", "kind": "server-common" },
                { "file": "Main.tbsl", "name": "Main", "kind": "server" }
            ] }
            """);
            var corePath = Path.GetFullPath(Path.Combine(dir, "Core.tbsl"));
            var mainPath = Path.GetFullPath(Path.Combine(dir, "Main.tbsl"));
            File.WriteAllText(corePath, """
            // Сумма двух чисел.
            Функция Плюс(А: Число, Б: Число): Число Экспорт
                Возврат А + Б;
            КонецФункции
            """);
            const string mainSource = """
            Функция Тест(): Число
                Возврат Core.Плюс(1, 2);
            КонецФункции
            """;
            File.WriteAllText(mainPath, mainSource);

            var h = new LspTestHarness(uri: new Uri(mainPath));
            h.Open(mainSource);

            // `Core.` в `Возврат Core.Плюс(1, 2)` — курсор сразу после точки
            // (LSP line 1, col 17), как при наборе `Модуль.|`.
            var list = await h.CompletionAtAsync(1, 17);
            var item = list.Items!.First(i => i.Label == "Плюс");

            Assert.NotNull(item.Documentation);
            var doc = item.Documentation!.MarkupContent?.Value ?? item.Documentation.String;
            Assert.Contains("Сумма двух чисел.", doc);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // ───────────── P2-7g: свойства глобального контекста ─────────────

    // `Метаданные` типизируется как `ОбъектМетаданныхКонфигурация` (справка 1С),
    // поэтому после точки — его члены (`Справочники`, `Документы`, ...).
    [Fact]
    public async Task Completion_After_Metadata_Global_Property_Returns_Members()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(): Число
            Возврат Метаданные.
        КонецФункции
        """);
        // `    Возврат Метаданные.` — курсор сразу после точки (LSP 1, 23).
        var labels = Labels(await h.CompletionAtAsync(1, 23));

        Assert.Contains("Справочники", labels);
        Assert.Contains("Документы", labels);
    }
}
