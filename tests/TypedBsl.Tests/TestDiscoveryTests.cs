using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Testing;
using Xunit;

/// <summary>
/// Статический список тестов (<see cref="TestDiscovery"/>) — то, что Test Explorer
/// показывает до прогона: наборы = модули <c>Тесты&lt;...&gt;</c>, кейсы = вызовы
/// <c>Тесты.Кейс("...", …)</c> под заголовком <c>Тесты.Набор("...")</c>.
/// </summary>
public class TestDiscoveryTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-discovery-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Write(string relativePath, string content)
        {
            var full = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static ProjectContext Load(TempProject p)
    {
        var ctx = new ProjectContext(isStrict: false, p.Root);
        new LoadProjectPass().Run(ctx);
        return ctx;
    }

    private const string SuiteSource = """
        Процедура Зарегистрировать() Экспорт
            Тесты.Набор("Арифметика");
            Тесты.Кейс("Сложение", () => {
                Утверждения.Равно(4, 2 + 2);
            });
            Тесты.Кейс("Умножение", () => {
                Утверждения.Равно(6, 2 * 3);
            });
        КонецПроцедуры
        """;

    private const string TwoSuitesSource = """
        Процедура Зарегистрировать() Экспорт
            Тесты.Набор("Первая");
            Тесты.Кейс("Один", () => {
                Утверждения.Равно(1, 1);
            });
            Тесты.Набор("Вторая");
            Тесты.Кейс("Два", () => {
                Утверждения.Равно(2, 2);
            });
        КонецПроцедуры
        """;

    [Theory]
    [InlineData("ТестыКоллекции", true)]
    [InlineData("тестыabc", true)]
    [InlineData("Тесты", false)]
    [InlineData("Модели", false)]
    [InlineData(null, false)]
    public void IsSuiteModule_Matches_Launcher_Convention(string? moduleName, bool expected)
        => Assert.Equal(expected, TestDiscovery.IsSuiteModule(moduleName));

    [Fact]
    public void FindSuites_Returns_Suite_With_Cases()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "ТестыАрифметика.tbsl", "kind": "server-common", "name": "ТестыАрифметика" }
        ] }
        """);
        var suitePath = p.Write("ТестыАрифметика.tbsl", SuiteSource);

        var suites = TestDiscovery.FindSuites(Load(p));

        var suite = Assert.Single(suites);
        Assert.Equal("Арифметика", suite.Suite);
        Assert.Equal("ТестыАрифметика", suite.Module);
        Assert.Equal(Path.GetFullPath(suitePath), Path.GetFullPath(suite.FilePath));
        Assert.Equal(new[] { "Сложение", "Умножение" }, suite.Cases.Select(c => c.Case));
        Assert.All(suite.Cases, c => Assert.Equal("Арифметика", c.Suite));
    }

    [Fact]
    public void FindSuites_Keeps_Source_Ranges()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "ТестыАрифметика.tbsl", "kind": "server-common", "name": "ТестыАрифметика" }
        ] }
        """);
        p.Write("ТестыАрифметика.tbsl", SuiteSource);

        var suite = Assert.Single(TestDiscovery.FindSuites(Load(p)));

        // Заголовок набора — на строке Тесты.Набор(...), кейсы — на строках ниже.
        Assert.Equal(2, suite.Span.Line);
        Assert.Equal(3, suite.Cases[0].Span.Line);
        Assert.Equal(6, suite.Cases[1].Span.Line);
        Assert.True(suite.Cases[0].Span.Column > 0);
    }

    [Fact]
    public void FindSuites_Splits_Several_Nabors_In_One_Module()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "ТестыНаборы.tbsl", "kind": "server-common", "name": "ТестыНаборы" }
        ] }
        """);
        p.Write("ТестыНаборы.tbsl", TwoSuitesSource);

        var suites = TestDiscovery.FindSuites(Load(p));

        Assert.Equal(new[] { "Первая", "Вторая" }, suites.Select(s => s.Suite));
        Assert.Equal("Один", Assert.Single(suites[0].Cases).Case);
        Assert.Equal("Два", Assert.Single(suites[1].Cases).Case);
    }

    [Fact]
    public void FindSuites_Uses_Module_Name_Without_Nabor()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "ТестыБезЗаголовка.tbsl", "kind": "server-common", "name": "ТестыБезЗаголовка" }
        ] }
        """);
        p.Write("ТестыБезЗаголовка.tbsl", """
        Процедура Зарегистрировать() Экспорт
            Тесты.Кейс("Без набора", () => {
                Утверждения.Равно(1, 1);
            });
        КонецПроцедуры
        """);

        var suite = Assert.Single(TestDiscovery.FindSuites(Load(p)));

        Assert.Equal("ТестыБезЗаголовка", suite.Suite);
        Assert.Equal("Без набора", Assert.Single(suite.Cases).Case);
    }

    [Fact]
    public void FindSuites_Ignores_Modules_That_Are_Not_Suites()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "Модели.tbsl", "kind": "server-common", "name": "Модели" }
        ] }
        """);
        p.Write("Модели.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);

        Assert.Empty(TestDiscovery.FindSuites(Load(p)));
    }
}
