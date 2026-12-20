using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>«Найти все использования» (Shift+F12) в пределах модуля.</summary>
public class ReferencesTests
{
    private const string Source = """
    Рекорд Точка(X: Число)
    КонецРекорда

    Функция Сумма(А: Число): Число
        Возврат А;
    КонецФункции

    Функция Тест(): Число
        Т = Новый Точка(1);
        Возврат Сумма(Т.X) + Сумма(2);
    КонецФункции
    """;

    [Fact]
    public async Task References_Of_Function_Include_Declaration_And_Calls()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // Курсор на объявлении `Функция Сумма` (LSP line 3, col 8)
        var refs = await h.ReferencesAtAsync(3, 8);
        Assert.NotNull(refs);
        var ranges = refs!.Select(l => (l.Range.Start.Line, l.Range.Start.Character)).ToList();
        Assert.Equal(3, ranges.Count);
        Assert.Contains((3, 8), ranges);
        Assert.Contains((9, 12), ranges);
        Assert.Contains((9, 25), ranges);
    }

    [Fact]
    public async Task References_Without_Declaration_Exclude_Declaration()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        var refs = await h.ReferencesAtAsync(3, 8, includeDeclaration: false);
        Assert.NotNull(refs);
        var ranges = refs!.Select(l => (l.Range.Start.Line, l.Range.Start.Character)).ToList();
        Assert.Equal(2, ranges.Count);
        Assert.DoesNotContain((3, 8), ranges);
    }

    [Fact]
    public async Task References_Of_Record_Field_Cover_Declaration_And_Access()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // «X» в `Т.X` (LSP line 9, col 20)
        var refs = await h.ReferencesAtAsync(9, 20);
        Assert.NotNull(refs);
        var ranges = refs!.Select(l => (l.Range.Start.Line, l.Range.Start.Character)).ToList();
        Assert.Equal(2, ranges.Count);
        Assert.Contains((0, 13), ranges);   // объявление поля
        Assert.Contains((9, 20), ranges);   // обращение Т.X
    }

    [Fact]
    public async Task References_Of_Local_Variable_Stay_In_Function()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // «Т» в `Т.X` (LSP line 9, col 18)
        var refs = await h.ReferencesAtAsync(9, 18);
        Assert.NotNull(refs);
        var ranges = refs!.Select(l => (l.Range.Start.Line, l.Range.Start.Character)).ToList();
        Assert.Equal(new[] { (8, 4), (9, 18) }, ranges.OrderBy(r => r.Item1).ThenBy(r => r.Item2).ToArray());
    }

    [Fact]
    public async Task Highlights_On_Function_Mark_Declaration_As_Write()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        var highlights = await h.HighlightsAtAsync(9, 12);
        Assert.NotNull(highlights);
        var list = highlights!.ToList();
        Assert.Equal(3, list.Count);
        var declaration = Assert.Single(list, x => x.Range.Start.Line == 3);
        Assert.Equal(DocumentHighlightKind.Write, declaration.Kind);
        Assert.All(list.Where(x => x.Range.Start.Line == 9),
            x => Assert.Equal(DocumentHighlightKind.Read, x.Kind));
    }
}
