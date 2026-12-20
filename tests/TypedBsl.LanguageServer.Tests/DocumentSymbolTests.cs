using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>Структура файла (Outline / breadcrumbs / Ctrl+Shift+O).</summary>
public class DocumentSymbolTests
{
    private static IReadOnlyList<DocumentSymbol> Symbols(
        SymbolInformationOrDocumentSymbolContainer? container)
        => container is null
            ? Array.Empty<DocumentSymbol>()
            : container.Where(s => s.IsDocumentSymbol).Select(s => s.DocumentSymbol!).ToList();

    [Fact]
    public async Task DocumentSymbols_List_Module_Variables_Functions_And_Records()
    {
        var h = new LspTestHarness();
        h.Open("""
        Перем Модульная: Число;

        Рекорд Точка(X: Число)
            Функция ЕстьX(): Булево
                Возврат this.X > 0;
            КонецФункции
        КонецРекорда

        Функция Сумма(А: Число): Число
            Возврат А;
        КонецФункции
        """);

        var symbols = Symbols(await h.DocumentSymbolsAsync());
        Assert.Equal(new[] { "Модульная", "Точка", "Сумма" }, symbols.Select(s => s.Name).ToArray());

        var record = symbols[1];
        Assert.Equal(SymbolKind.Struct, record.Kind);
        Assert.Equal(2, record.SelectionRange.Start.Line);
        Assert.Equal(7, record.SelectionRange.Start.Character);

        var children = record.Children!.ToList();
        Assert.Equal(new[] { "X", "ЕстьX" }, children.Select(c => c.Name).ToArray());
        Assert.Equal(SymbolKind.Field, children[0].Kind);
        Assert.Equal("Число", children[0].Detail);
        Assert.Equal(SymbolKind.Method, children[1].Kind);
    }

    [Fact]
    public async Task DocumentSymbols_Map_Procedure_To_Method_And_Function_To_Function()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Сделать()
        КонецПроцедуры

        Функция Получить(): Число
            Возврат 1;
        КонецФункции
        """);

        var symbols = Symbols(await h.DocumentSymbolsAsync());
        Assert.Equal(2, symbols.Count);
        Assert.Equal(SymbolKind.Method, symbols[0].Kind);
        Assert.Equal(SymbolKind.Function, symbols[1].Kind);
        Assert.Null(symbols[0].Children);
    }
}
