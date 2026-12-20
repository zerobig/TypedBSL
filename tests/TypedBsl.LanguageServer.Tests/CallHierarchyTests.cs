using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>Иерархия вызовов: кто вызывает функцию и кого вызывает она.</summary>
public class CallHierarchyTests
{
    private const string Source = """
    Функция Внутренняя(): Число
        Возврат 1;
    КонецФункции

    Функция Внешняя(): Число
        Возврат Внутренняя();
    КонецФункции

    Функция Верхняя(): Число
        Возврат Внешняя() + Внутренняя();
    КонецФункции
    """;

    [Fact]
    public async Task Prepare_On_Function_Declaration_Returns_Item()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        var items = await h.CallHierarchyAtAsync(0, 8);
        Assert.NotNull(items);
        var item = Assert.Single(items!);
        Assert.Equal("Внутренняя", item.Name);
        Assert.Equal(SymbolKind.Function, item.Kind);
        Assert.Equal(8, item.SelectionRange.Start.Character);
        Assert.Equal(0, item.Range.Start.Line);
    }

    [Fact]
    public async Task Incoming_Calls_Find_All_Callers()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        var item = (await h.CallHierarchyAtAsync(0, 8))!.Single();
        var incoming = await h.IncomingCallsAsync(item);

        Assert.NotNull(incoming);
        var calls = incoming!.ToList();
        Assert.Equal(2, calls.Count);
        Assert.Contains(calls, c => c.From.Name == "Внешняя");
        Assert.Contains(calls, c => c.From.Name == "Верхняя");
        Assert.All(calls, c => Assert.Single(c.FromRanges));
    }

    [Fact]
    public async Task Outgoing_Calls_List_Callees_With_Call_Ranges()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // «Внешняя» (LSP line 4, col 8)
        var item = (await h.CallHierarchyAtAsync(4, 8))!.Single();
        var outgoing = await h.OutgoingCallsAsync(item);

        Assert.NotNull(outgoing);
        var call = Assert.Single(outgoing!);
        Assert.Equal("Внутренняя", call.To.Name);
        Assert.Equal(5, call.FromRanges.Single().Start.Line);
    }

    [Fact]
    public async Task Prepare_On_Non_Callable_Returns_Null()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // `Возврат 1;` — литерал, иерархии вызовов нет.
        Assert.Null(await h.CallHierarchyAtAsync(1, 12));
    }
}
