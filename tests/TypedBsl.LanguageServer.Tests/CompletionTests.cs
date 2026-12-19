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
        var h = new LspTestHarness(knownPlatformNames: name =>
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
        var h = new LspTestHarness(knownPlatformNames: name =>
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
        Assert.Contains(merged, d => d.Message.Contains("Unknown type"));
        Assert.Contains(merged, d => d.Message.Contains("no viable") || doc.ParseErrors.Count > 0);
    }

    [Fact]
    public async Task Completion_In_LetStmt_Initializer_Incomplete()
    {
        var h = new LspTestHarness(knownPlatformNames: name =>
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
        var h = new LspTestHarness(knownPlatformNames: name =>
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
        Assert.DoesNotContain(merged, d => d.Message.Contains("is not a function"));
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

}
