using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.LanguageServer;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Незакрытая скобка вызова (<c>Х = Сумма(</c>) — штатное состояние
/// недописанного кода. Разбор документа идёт с восстановлением скобок
/// (<c>ParenRecovery</c>), поэтому вызов есть в AST и работает всё, а не только
/// signature help: hover, переход к определению, диагностики остального модуля.
/// </summary>
public class UnclosedParenRecoveryTests
{
    private static IReadOnlyList<Location> Locations(LocationOrLocationLinks? links)
        => links is null
            ? Array.Empty<Location>()
            : links.Where(l => l.IsLocation).Select(l => l.Location!).ToList();

    [Fact]
    public void Parse_Error_Is_One_Clear_Message()
    {
        var h = new LspTestHarness();
        var doc = h.Open("""
        Функция F(): Число
            Возврат СтрДлина(
        КонецФункции
        """);

        var error = Assert.Single(doc.ParseErrors);
        Assert.Contains("Незакрытая скобка вызова", error.Message);
        Assert.Equal(2, error.Line);
        Assert.Equal(20, error.Column);
    }

    [Fact]
    public void Rest_Of_Module_Is_Still_Analyzed()
    {
        // Без восстановления ANTLR теряет и вызов, и всё, что после него:
        // «Неизвестный тип» в G не появлялся.
        var h = new LspTestHarness();
        var doc = h.Open("""
        Функция F(): Число
            Возврат СтрДлина(
        КонецФункции

        Функция G(): Число
            Г: Абракадабра = "";
            Возврат 0;
        КонецФункции
        """);
        var provider = h.Cache.GetOrCreate(h.Uri, doc, null);
        var merged = DiagnosticsHandler.MergeDiagnostics(doc, provider);

        Assert.Contains(merged, d => d.Message.Contains("Неизвестный тип"));
        Assert.Contains(merged, d => d.Message.Contains("Незакрытая скобка вызова"));
    }

    [Fact]
    public async Task Hover_On_Argument_Of_Unclosed_Call_Shows_Type()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(): Число
            А: Число = 1;
            Х = СтрДлина(А
        КонецФункции
        """);

        // «А» — аргумент незакрытого вызова (LSP 2, col 17).
        var text = (await h.HoverAtAsync(2, 17)).Markdown();
        Assert.NotNull(text);
        Assert.Contains("Число", text);
    }

    [Fact]
    public async Task Definition_In_Unclosed_Call_Jumps_To_Function()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция Сумма(А: Число): Число
            Возврат А;
        КонецФункции

        Функция F(): Число
            Х = Сумма(
        КонецФункции
        """);

        var location = Assert.Single(Locations(await h.DefinitionAtAsync(5, 8)));
        Assert.Equal(0, location.Range.Start.Line);
        Assert.Equal(8, location.Range.Start.Character);
    }
}
