using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>«Расширить/сузить выделение» (Shift+Alt+→/←) по AST.</summary>
public class SelectionRangeTests
{
    [Fact]
    public async Task SelectionRange_Grows_From_Literal_To_Module()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(): Число
            Возврат 1 + 2;
        КонецФункции
        """);
        // Курсор на `1` (LSP line 1, col 12)
        var result = await h.SelectionRangesAtAsync(1, 12);
        Assert.NotNull(result);

        var chain = new List<Range>();
        for (var current = result!.Single(); current is not null; current = current.Parent)
            chain.Add(current.Range);

        // Самое узкое — сам литерал `1`.
        Assert.Equal(1, chain[0].Start.Line);
        Assert.Equal(12, chain[0].Start.Character);
        Assert.Equal(13, chain[0].End.Character);

        // Цепочка строго расширяется и заканчивается модулем.
        Assert.True(chain.Count >= 4, $"chain: {string.Join(", ", chain)}");
        Assert.Equal(0, chain[^1].Start.Line);
        Assert.Equal(2, chain[^1].End.Line);
    }

    [Fact]
    public async Task SelectionRange_Inside_Type_Annotation_Includes_Type()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(X: Число): Число
            Возврат X;
        КонецФункции
        """);
        // Курсор на `Число` в аннотации параметра (LSP line 0, col 16)
        var result = await h.SelectionRangesAtAsync(0, 16);
        Assert.NotNull(result);
        var innermost = result!.Single();
        Assert.Equal(0, innermost.Range.Start.Line);
        Assert.Equal(13, innermost.Range.Start.Character);
        Assert.Equal(18, innermost.Range.End.Character);
    }
}
