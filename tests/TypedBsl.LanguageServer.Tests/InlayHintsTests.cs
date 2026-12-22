using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Inlay hints: имена полей в позиционных вызовах конструктора Record'а
/// (всегда) и выведенный тип неявных переменных — по настройке
/// <c>typedbsl.inlayHints.variableTypes</c> (по умолчанию выключено).
/// </summary>
public class InlayHintsTests
{
    [Fact]
    public async Task InlayHints_Hide_Variable_Types_By_Default()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            X = 5;
        КонецФункции
        """);
        var hints = (await h.InlayHintsAsync())!.ToList();
        Assert.Empty(hints);
    }

    [Fact]
    public async Task InlayHints_Show_Inferred_Type_Of_Implicit_Variable_When_Enabled()
    {
        var h = new LspTestHarness();
        h.Settings.InlayHintsVariableTypes = true;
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
        Assert.Equal(InlayHintKind.Type, hint.Kind);
    }

    [Fact]
    public async Task InlayHints_Skip_Annotated_Declaration()
    {
        var h = new LspTestHarness();
        h.Settings.InlayHintsVariableTypes = true;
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
        // Тип неявной переменной по умолчанию не показывается — только поля конструктора.
        var parameterHints = hints.Where(x => x.Kind == InlayHintKind.Parameter).ToList();
        Assert.Equal(new[] { "X:", "Y:" }, parameterHints.Select(x => x.Label.String).ToArray());
        Assert.Equal(new[] { 20, 23 }, parameterHints.Select(x => x.Position.Character).ToArray());
        Assert.DoesNotContain(hints, x => x.Kind == InlayHintKind.Type);
    }

    [Fact]
    public async Task InlayHints_Show_Record_Name_For_Implicit_Variable_When_Enabled()
    {
        var h = new LspTestHarness();
        h.Settings.InlayHintsVariableTypes = true;
        h.Open("""
        Рекорд Точка(X: Число, Y: Число)
        КонецРекорда

        Функция F()
            Т = Новый Точка(1, 2);
        КонецФункции
        """);
        var hints = (await h.InlayHintsAsync())!.ToList();
        // Тип неявной переменной — просто имя Record'а, без модуля и списка полей.
        var typeHint = Assert.Single(hints, x => x.Kind == InlayHintKind.Type);
        Assert.Equal(": Точка", typeHint.Label.String);
    }

    [Fact]
    public async Task InlayHints_Follow_DidChangeConfiguration_Notification()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            X = 5;
        КонецФункции
        """);
        Assert.Empty((await h.InlayHintsAsync())!);

        var settingsHandler = new SettingsHandler(h.Settings, h.Loader);
        await settingsHandler.Handle(new DidChangeConfigurationParams
        {
            Settings = JToken.Parse("""{"typedbsl":{"inlayHints":{"variableTypes":true}}}"""),
        }, CancellationToken.None);

        var hint = Assert.Single((await h.InlayHintsAsync())!);
        Assert.Equal(": Число", hint.Label.String);

        await settingsHandler.Handle(new DidChangeConfigurationParams
        {
            Settings = JToken.Parse("""{"typedbsl":{"inlayHints":{"variableTypes":false}}}"""),
        }, CancellationToken.None);
        Assert.Empty((await h.InlayHintsAsync())!);
    }

    [Fact]
    public void Settings_Read_VariableTypes_From_Initialization_Options()
    {
        var settings = new TypedBslSettings();
        Assert.False(settings.InlayHintsVariableTypes);

        settings.Apply(JToken.Parse("""{"inlayHints":{"variableTypes":true}}"""));
        Assert.True(settings.InlayHintsVariableTypes);

        // Формат workspace/didChangeConfiguration — с секцией typedbsl.
        settings.Apply((object)JToken.Parse(
            """{"typedbsl":{"inlayHints":{"variableTypes":false}}}"""));
        Assert.False(settings.InlayHintsVariableTypes);
    }

    [Fact]
    public void Settings_Strict_Defaults_To_True_And_Is_Read_From_Options()
    {
        // `typedbsl.strict` по умолчанию включён: в редакторе ошибка типа — Error.
        var settings = new TypedBslSettings();
        Assert.True(settings.Strict);

        settings.Apply(JToken.Parse("""{"strict":false}"""));
        Assert.False(settings.Strict);

        settings.Apply((object)JToken.Parse("""{"typedbsl":{"strict":true}}"""));
        Assert.True(settings.Strict);

        // Не булево значение — настройка не меняется.
        settings.Apply(JToken.Parse("""{"typedbsl":{"strict":"нет"}}"""));
        Assert.True(settings.Strict);
    }

    [Fact]
    public async Task Settings_Strict_Follows_DidChangeConfiguration_Notification()
    {
        // Смена настройки уходит в загрузчик проекта (флаг зашит в ProjectContext).
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            X = 5;
        КонецФункции
        """);

        var settingsHandler = new SettingsHandler(h.Settings, h.Loader);
        await settingsHandler.Handle(new DidChangeConfigurationParams
        {
            Settings = JToken.Parse("""{"typedbsl":{"strict":false}}"""),
        }, CancellationToken.None);

        Assert.False(h.Settings.Strict);
        Assert.False(h.Loader.Strict);

        await settingsHandler.Handle(new DidChangeConfigurationParams
        {
            Settings = JToken.Parse("""{"typedbsl":{"strict":true}}"""),
        }, CancellationToken.None);
        Assert.True(h.Loader.Strict);
    }

    [Fact]
    public void Settings_Ignore_Unknown_Or_Non_Object_Payload()
    {
        var settings = new TypedBslSettings();
        settings.InlayHintsVariableTypes = true;

        settings.Apply((object?)null);
        settings.Apply(JToken.Parse("{}"));
        settings.Apply(JToken.Parse("""{"typedbsl":{"inlayHints":{}}}"""));
        settings.Apply(JToken.Parse("""{"typedbsl":{"inlayHints":"да"}}"""));
        settings.Apply((object)"не-объект");

        Assert.True(settings.InlayHintsVariableTypes);
    }
}