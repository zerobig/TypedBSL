using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>«Перейти к определению» (F12) / «к объявлению».</summary>
public class DefinitionTests
{
    private const string Source = """
    Рекорд Точка(X: Число, Y: Число) Экспорт
    КонецРекорда

    Функция Сумма(А: Число, Б: Число): Число
        Возврат А + Б;
    КонецФункции

    Функция Тест(): Число
        Т = Новый Точка(1, 2);
        Возврат Сумма(Т.X, 3);
    КонецФункции

    Функция Создать(): Точка
        П: Точка = Новый Точка(0, 0);
        Возврат П;
    КонецФункции
    """;

    private static IReadOnlyList<Location> Locations(LocationOrLocationLinks? links)
        => links is null
            ? Array.Empty<Location>()
            : links.Where(l => l.IsLocation).Select(l => l.Location!).ToList();

    private static bool IsAt(Location location, int lspLine, int lspCol)
        => location.Range.Start.Line == lspLine && location.Range.Start.Character == lspCol;

    [Fact]
    public async Task Definition_On_Function_Call_Jumps_To_Function()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // «Сумма» в `Возврат Сумма(Т.X, 3);` (LSP line 9, col 12)
        var locations = Locations(await h.DefinitionAtAsync(9, 12));
        var location = Assert.Single(locations);
        Assert.True(IsAt(location, 3, 8), location.Range.ToString());
        Assert.Equal(5, location.Range.End.Character - location.Range.Start.Character);
    }

    [Fact]
    public async Task Definition_On_Parameter_Jumps_To_Parameter()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // «А» в `Возврат А + Б;` (LSP line 4, col 12)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(4, 12)));
        Assert.True(IsAt(location, 3, 14), location.Range.ToString());
    }

    [Fact]
    public async Task Definition_On_Record_Constructor_Jumps_To_Record()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // «Точка» в `Т = Новый Точка(1, 2);` (LSP line 8, col 14)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(8, 14)));
        Assert.True(IsAt(location, 0, 7), location.Range.ToString());
    }

    [Fact]
    public async Task Definition_On_Record_Field_Jumps_To_Field_Declaration()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // «X» в `Т.X` (LSP line 9, col 20)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(9, 20)));
        Assert.True(IsAt(location, 0, 13), location.Range.ToString());
    }

    [Fact]
    public async Task Definition_On_Implicit_Local_Assignment_Jumps_To_First_Assignment()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // «Т» в `Т.X` (LSP line 9, col 18) → `Т = Новый Точка(1, 2);` (line 8, col 4)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(9, 18)));
        Assert.True(IsAt(location, 8, 4), location.Range.ToString());
    }

    [Fact]
    public async Task Definition_On_Type_Annotation_Jumps_To_Record()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // «Точка» в `П: Точка = ...` (LSP line 13, col 7)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(13, 7)));
        Assert.True(IsAt(location, 0, 7), location.Range.ToString());
    }

    [Fact]
    public async Task Definition_On_Record_Type_In_Return_Annotation_Jumps_To_Record()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        // «Точка» в `Функция Создать(): Точка` (LSP line 12, col 19)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(12, 19)));
        Assert.True(IsAt(location, 0, 7), location.Range.ToString());
    }

    [Fact]
    public async Task Declaration_Answers_Same_As_Definition()
    {
        var h = new LspTestHarness();
        h.Open(Source);
        var location = Assert.Single(Locations(await h.DeclarationAtAsync(9, 12)));
        Assert.True(IsAt(location, 3, 8), location.Range.ToString());
    }

    [Fact]
    public async Task Definition_Inside_Record_Method_On_This_Field()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число)
            Функция ЕстьX(): Булево
                Возврат this.X > 0;
            КонецФункции
        КонецРекорда
        """);
        // «X» в `this.X` (LSP line 2, col 21)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(2, 21)));
        Assert.True(IsAt(location, 0, 13), location.Range.ToString());
    }

    [Fact]
    public async Task Definition_On_This_Jumps_To_Record()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число)
            Функция ЕстьX(): Булево
                Возврат this.X > 0;
            КонецФункции
        КонецРекорда
        """);
        // «this» (LSP line 2, col 16) → имя Record'а (line 0, col 7)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(2, 16)));
        Assert.True(IsAt(location, 0, 7), location.Range.ToString());
    }

    [Fact]
    public async Task Definition_On_Record_Method_Inside_Method()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число)
            Функция ЕстьX(): Булево
                Возврат this.X > 0;
            КонецФункции
            Функция ДвойнойX(): Булево
                Возврат this.ЕстьX();
            КонецФункции
        КонецРекорда
        """);
        // «ЕстьX» в `this.ЕстьX()` (LSP line 5, col 21) → `Функция ЕстьX` (line 1, col 12)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(5, 21)));
        Assert.True(IsAt(location, 1, 12), location.Range.ToString());
    }
}
