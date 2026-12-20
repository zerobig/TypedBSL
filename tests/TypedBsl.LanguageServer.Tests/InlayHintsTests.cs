using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>Inlay hints: выведенные типы и имена полей конструктора Record'а.</summary>
public class InlayHintsTests
{
    [Fact]
    public async Task InlayHints_Show_Inferred_Type_Of_Implicit_Variable()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            X = 5;
        КонецФункции
        """);
        var hints = (await h.InlayHintsAsync())!.ToList();
        var hint = Assert.Single(hints);
        Assert.Equal(1, hint.Position.Line);
        Assert.Equal(5, hint.Position.Character);
        Assert.Equal(": Число", hint.Label.String);
        Assert.Equal(OmniSharp.Extensions.LanguageServer.Protocol.Models.InlayHintKind.Type, hint.Kind);
    }

    [Fact]
    public async Task InlayHints_Skip_Annotated_Declaration()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            X: Число = 5;
        КонецФункции
        """);
        var hints = (await h.InlayHintsAsync())!.ToList();
        Assert.Empty(hints);
    }

    [Fact]
    public async Task InlayHints_Show_Record_Field_Names_In_Constructor()
    {
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число, Y: Число)
        КонецРекорда

        Функция F()
            Т = Новый Точка(1, 2);
        КонецФункции
        """);
        var hints = (await h.InlayHintsAsync())!.ToList();
        var parameterHints = hints
            .Where(x => x.Kind == OmniSharp.Extensions.LanguageServer.Protocol.Models.InlayHintKind.Parameter)
            .ToList();
        Assert.Equal(new[] { "X:", "Y:" }, parameterHints.Select(x => x.Label.String).ToArray());
        Assert.Equal(new[] { 20, 23 }, parameterHints.Select(x => x.Position.Character).ToArray());

        // Тип неявной переменной — просто имя Record'а, без модуля и списка полей.
        var typeHint = Assert.Single(hints, x =>
            x.Kind == OmniSharp.Extensions.LanguageServer.Protocol.Models.InlayHintKind.Type);
        Assert.Equal(": Точка", typeHint.Label.String);
    }
}
