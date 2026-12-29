using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>Переименование символа (F2) и prepareRename.</summary>
public class RenameTests
{
    private const string LocalSource = """
    Функция Тест(): Число
        Т = 1;
        Возврат Т + Т;
    КонецФункции
    """;

    [Fact]
    public async Task Rename_Of_Local_Variable_Edits_All_Occurrences()
    {
        var h = new LspTestHarness();
        h.Open(LocalSource);
        // Курсор на `Т = 1;` (LSP line 1, col 4)
        var edit = await h.RenameAtAsync(1, 4, "Счёт");
        Assert.NotNull(edit);
        var fileEdits = Assert.Single(edit!.Changes!);
        var textEdits = fileEdits.Value.ToList();
        Assert.Equal(3, textEdits.Count);
        Assert.All(textEdits, e => Assert.Equal("Счёт", e.NewText));
        var starts = textEdits.Select(e => (e.Range.Start.Line, e.Range.Start.Character)).ToList();
        Assert.Contains((1, 4), starts);
        Assert.Contains((2, 12), starts);
        Assert.Contains((2, 16), starts);
    }

    [Fact]
    public async Task Rename_To_Invalid_Identifier_Returns_Null()
    {
        var h = new LspTestHarness();
        h.Open(LocalSource);
        Assert.Null(await h.RenameAtAsync(1, 4, "1abc"));
    }

    [Fact]
    public async Task Rename_To_Reserved_Word_Returns_Null()
    {
        var h = new LspTestHarness();
        h.Open(LocalSource);
        Assert.Null(await h.RenameAtAsync(1, 4, "функция"));
    }

    // T-9: список зарезервированных слов теперь один (BslKeywords) — им
    // пользуются и парсер, и проверка переименования. «Исключение» из
    // `Попытка … Исключение … КонецПопытки` занять под имя нельзя.
    [Theory]
    [InlineData("Исключение")]
    [InlineData("Except")]
    [InlineData("Неопределено")]
    public async Task Rename_To_Keyword_Of_Exception_Returns_Null(string name)
    {
        var h = new LspTestHarness();
        h.Open(LocalSource);
        Assert.Null(await h.RenameAtAsync(1, 4, name));
    }

    [Fact]
    public async Task Rename_To_Name_Occupied_In_Same_Scope_Returns_Null()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция Тест(): Число
            Т = 1;
            П = 2;
            Возврат Т + П;
        КонецФункции
        """);
        // `П` уже занята в этой же функции
        Assert.Null(await h.RenameAtAsync(1, 4, "П"));
    }

    [Fact]
    public async Task Rename_Of_Record_Field_Used_In_Derived_Schema_Returns_Null()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число)
        КонецРекорда

        Рекорд Точка3 = Расширить<Точка, {Z: Число}>
        """);
        // Поле `X` участвует в `Расширить<Точка, …>`: имена в схеме — строки без спанов.
        Assert.Null(await h.RenameAtAsync(0, 13, "Y"));
    }

    [Fact]
    public async Task Rename_Of_Plain_Record_Field_Edits_Declaration_And_Access()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число)
        КонецРекорда

        Функция Тест(): Число
            Т = Новый Точка(1);
            Возврат Т.X;
        КонецФункции
        """);
        var edit = await h.RenameAtAsync(0, 13, "Абсцисса");
        Assert.NotNull(edit);
        var textEdits = Assert.Single(edit!.Changes!).Value.ToList();
        Assert.Equal(2, textEdits.Count);
        var starts = textEdits.Select(e => (e.Range.Start.Line, e.Range.Start.Character)).ToList();
        Assert.Contains((0, 13), starts);
        Assert.Contains((5, 14), starts);
    }

    [Fact]
    public async Task PrepareRename_Returns_Range_And_Placeholder()
    {
        var h = new LspTestHarness();
        h.Open(LocalSource);
        var prepared = await h.PrepareRenameAtAsync(1, 4);
        Assert.NotNull(prepared);
        Assert.True(prepared!.IsPlaceholderRange);
        var placeholder = prepared.PlaceholderRange!;
        Assert.Equal("Т", placeholder.Placeholder);
        Assert.Equal(1, placeholder.Range.Start.Line);
        Assert.Equal(4, placeholder.Range.Start.Character);
        Assert.Equal(5, placeholder.Range.End.Character);
    }

    [Fact]
    public async Task Rename_On_Platform_Function_Returns_Null()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция Тест(): Число
            Возврат СтрДлина("abc");
        КонецФункции
        """);
        // Платформенная функция — не наш символ, переименовывать нечего.
        Assert.Null(await h.RenameAtAsync(1, 12, "НовоеИмя"));
    }
}
