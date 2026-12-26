using Newtonsoft.Json.Linq;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>CodeLens «N использований» над функциями и Records; «▷ Запустить кейс/набор» в тестовых модулях.</summary>
public class CodeLensTests
{
    /// <summary>Проект на диске: манифест + модуль-набор <c>ТестыАрифметика.tbsl</c>.</summary>
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }
        public string SuitePath { get; }
        public string SuiteSource { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "ls-codelens-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            File.WriteAllText(ManifestPath, """
            { "version": 1, "name": "ls-codelens", "modules": [
                { "file": "ТестыАрифметика.tbsl", "kind": "server-common", "name": "ТестыАрифметика" }
            ] }
            """);
            SuiteSource = """
            Процедура Зарегистрировать() Экспорт
                Тесты.Набор("Арифметика");
                Тесты.Кейс("Сложение", () => {
                    Утверждения.Равно(4, 2 + 2);
                });
            КонецПроцедуры
            """;
            SuitePath = Path.Combine(Root, "ТестыАрифметика.tbsl");
            File.WriteAllText(SuitePath, SuiteSource);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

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

    [Fact]
    public async Task CodeLens_Offers_Run_For_Suite_And_Case()
    {
        using var p = new TempProject();
        var h = new LspTestHarness(uri: new Uri(p.SuitePath));
        h.Open(p.SuiteSource, moduleName: "ТестыАрифметика");

        var lenses = (await h.CodeLensAsync())!.ToList();

        var suite = Assert.Single(lenses, l => l.Command?.Title == "▷ Запустить набор");
        Assert.Equal(CodeLensHandler.RunTestCommand, suite.Command!.Name);
        Assert.Equal(1, suite.Range.Start.Line);  // Тесты.Набор("Арифметика")
        Assert.Equal(p.ManifestPath, suite.Command.Arguments![1].Value<string>());
        Assert.Equal("Арифметика", suite.Command.Arguments[2].Value<string>());
        Assert.Equal(JTokenType.Null, suite.Command.Arguments[3].Type);

        var testCase = Assert.Single(lenses, l => l.Command?.Title == "▷ Запустить кейс");
        Assert.Equal(CodeLensHandler.RunTestCommand, testCase.Command!.Name);
        Assert.Equal(2, testCase.Range.Start.Line);  // Тесты.Кейс("Сложение", …)
        Assert.Equal("Сложение", testCase.Command.Arguments![3].Value<string>());
        // Range — точка (CodeLens должен занимать одну строку), а не весь вызов с лямбдой.
        Assert.Equal(testCase.Range.Start, testCase.Range.End);
    }

    [Fact]
    public async Task CodeLens_Run_Is_Not_Offered_For_Non_Suite_Module()
    {
        using var p = new TempProject();
        // Тот же код, но модуль не «Тесты<…>» — запускать набор нечего.
        var path = Path.Combine(p.Root, "Модуль.tbsl");
        File.WriteAllText(path, p.SuiteSource);
        var h = new LspTestHarness(uri: new Uri(path));
        h.Open(p.SuiteSource, moduleName: "Модуль");

        var lenses = (await h.CodeLensAsync())?.ToList() ?? new();
        Assert.DoesNotContain(lenses, l => l.Command?.Name == CodeLensHandler.RunTestCommand);
    }

    [Fact]
    public async Task CodeLens_Run_Is_Not_Offered_Without_Manifest()
    {
        using var p = new TempProject();
        // Модуль «Тесты<…>» вне проекта: прогон идёт по манифесту, линз нет.
        var uri = new Uri(Path.Combine(Path.GetTempPath(), "ТестыОтдельно.tbsl"));
        var h = new LspTestHarness(uri: uri);
        h.Open(p.SuiteSource, moduleName: "ТестыОтдельно");

        var lenses = (await h.CodeLensAsync())?.ToList() ?? new();
        Assert.DoesNotContain(lenses, l => l.Command?.Name == CodeLensHandler.RunTestCommand);
    }
}
