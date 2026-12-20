using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>«Перейти к определению типа»: выражение/переменная → Рекорд её типа.</summary>
public class TypeDefinitionTests
{
    private static IReadOnlyList<Location> Locations(LocationOrLocationLinks? links)
        => links is null
            ? Array.Empty<Location>()
            : links.Where(l => l.IsLocation).Select(l => l.Location!).ToList();

    [Fact]
    public async Task TypeDefinition_On_Variable_Jumps_To_Record()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число)
        КонецРекорда

        Функция Тест()
            Т = Новый Точка(1);
        КонецФункции
        """);
        // «Т» слева в `Т = Новый Точка(1);` (LSP line 4, col 4)
        var location = Assert.Single(Locations(await h.TypeDefinitionAtAsync(4, 4)));
        Assert.Equal(0, location.Range.Start.Line);
        Assert.Equal(7, location.Range.Start.Character);
    }

    [Fact]
    public async Task TypeDefinition_On_Union_Returns_All_Record_Alternatives()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число)
        КонецРекорда

        Рекорд Отрезок(А: Число)
        КонецРекорда

        Функция Тест(U: Точка | Отрезок)
            Y = U;
        КонецФункции
        """);
        // «U» в `Y = U;` (LSP line 7, col 8)
        var locations = Locations(await h.TypeDefinitionAtAsync(7, 8));
        Assert.Equal(2, locations.Count);
        Assert.Contains(locations, l => l.Range.Start.Line == 0 && l.Range.Start.Character == 7);
        Assert.Contains(locations, l => l.Range.Start.Line == 3 && l.Range.Start.Character == 7);
    }

    [Fact]
    public async Task TypeDefinition_On_Record_Annotation_Returns_The_Record()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число)
        КонецРекорда

        Функция Тест(П: Точка)
        КонецФункции
        """);
        // «Точка» в аннотации параметра (LSP line 3, col 16)
        var location = Assert.Single(Locations(await h.TypeDefinitionAtAsync(3, 16)));
        Assert.Equal(0, location.Range.Start.Line);
        Assert.Equal(7, location.Range.Start.Character);
    }

    [Fact]
    public async Task TypeDefinition_On_Primitive_Returns_Nothing()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция Тест()
            X = 5;
        КонецФункции
        """);
        // «X» (LSP line 1, col 4) — тип Число, определения у него нет.
        Assert.Null(await h.TypeDefinitionAtAsync(1, 4));
    }
}
