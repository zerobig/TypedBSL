using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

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
        Record Point(X: Число, Y: Число) Экспорт {
            Функция Length(): Число
                Возврат 0;
            КонецФункции
        }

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
}