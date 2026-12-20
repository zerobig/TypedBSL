using Newtonsoft.Json.Linq;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>CodeLens «N использований» над функциями и Records.</summary>
public class CodeLensTests
{
    [Fact]
    public async Task CodeLens_Counts_Usages_Of_Function()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция Сумма(А: Число): Число
            Возврат А;
        КонецФункции

        Функция Тест(): Число
            Возврат Сумма(1) + Сумма(2);
        КонецФункции
        """);

        var lenses = (await h.CodeLensAsync())!.ToList();
        var lens = Assert.Single(lenses);
        Assert.Equal(0, lens.Range.Start.Line);
        Assert.Equal(8, lens.Range.Start.Character);
        Assert.Equal("2 использований", lens.Command!.Title);
        Assert.Equal(CodeLensHandler.ShowReferencesCommand, lens.Command.Name);
        Assert.Equal(h.Uri.ToString(), lens.Command.Arguments![0].Value<string>());
    }

    [Fact]
    public async Task CodeLens_Omits_Unused_Functions()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция НикогдаНеВызывается(): Число
            Возврат 1;
        КонецФункции
        """);

        Assert.Empty((await h.CodeLensAsync())!.ToList());
    }
}
