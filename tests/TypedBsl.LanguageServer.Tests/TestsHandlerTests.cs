using TypedBsl.LanguageServer;
using TypedBsl.Testing;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Кастомные запросы Test Explorer'а: <c>typedbsl/tests/list</c> (статический
/// список наборов и кейсов) и <c>typedbsl/tests/run</c> (прогон через OneScript).
/// </summary>
public class TestsHandlerTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "ls-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            File.WriteAllText(ManifestPath, """
            { "version": 1, "name": "ls-tests", "modules": [
                { "file": "ТестыАрифметика.tbsl", "kind": "server-common", "name": "ТестыАрифметика" }
            ], "tests": ["smoke.os"] }
            """);
            File.WriteAllText(Path.Combine(Root, "ТестыАрифметика.tbsl"), """
            Процедура Зарегистрировать() Экспорт
                Тесты.Набор("Арифметика");
                Тесты.Кейс("Сложение", () => {
                    Утверждения.Равно(4, 2 + 2);
                });
            КонецПроцедуры
            """);
            File.Copy(
                Path.Combine(RepoRoot(), "tools", "onescript", "smoke.os"),
                Path.Combine(Root, "smoke.os"));
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "tools", "onescript", "smoke.os")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            $"Корень репозитория не найден (искали tools/onescript/smoke.os) от '{AppContext.BaseDirectory}'.");
    }

    [Fact]
    public async Task List_Returns_Suites_With_Cases_And_Ranges()
    {
        using var p = new TempProject();
        var handler = new TestsListHandler(new ProjectLoader(), new WorkspaceState());

        var result = await handler.Handle(
            new TestsListParams { Manifests = new List<string> { p.ManifestPath } }, CancellationToken.None);

        Assert.Empty(result.Errors);
        var suite = Assert.Single(result.Suites);
        Assert.Equal("Арифметика", suite.Name);
        Assert.Equal("ТестыАрифметика", suite.Module);
        Assert.Equal(p.ManifestPath, suite.Manifest);
        // Имя проекта — группа в дереве Test Explorer.
        Assert.Equal("ls-tests", suite.Project);
        Assert.Equal(Path.GetFullPath(p.Root), Path.GetDirectoryName(suite.File));

        var testCase = Assert.Single(suite.Cases);
        Assert.Equal("Сложение", testCase.Name);
        // Range — 0-based LSP: Тесты.Кейс(...) в исходнике на 3-й строке.
        Assert.Equal(2, testCase.Range.Start.Line);
        Assert.True(testCase.Range.Start.Character > 0);
    }

    [Fact]
    public async Task List_Uses_Workspace_Roots_When_Manifests_Are_Empty()
    {
        using var p = new TempProject();
        var loader = new ProjectLoader();
        var workspace = new WorkspaceState();
        workspace.NoteDocument(new Uri(Path.Combine(p.Root, "ТестыАрифметика.tbsl")), loader);

        var handler = new TestsListHandler(loader, workspace);
        var result = await handler.Handle(new TestsListParams(), CancellationToken.None);

        Assert.Equal("Сложение", Assert.Single(Assert.Single(result.Suites).Cases).Name);
    }

    [Fact]
    public async Task List_Returns_Suites_From_All_Projects_Of_Workspace()
    {
        using var p = new TempProject();
        // Второй проект окна — без поля `name`: имя проекта берётся из каталога.
        var otherRoot = Path.Combine(p.Root, "lib");
        Directory.CreateDirectory(otherRoot);
        var otherManifest = Path.Combine(otherRoot, "typedbsl.json");
        File.WriteAllText(otherManifest, """
        { "version": 1, "modules": [
            { "file": "ТестыБиблиотека.tbsl", "kind": "server-common", "name": "ТестыБиблиотека" }
        ] }
        """);
        File.WriteAllText(Path.Combine(otherRoot, "ТестыБиблиотека.tbsl"), """
        Процедура Зарегистрировать() Экспорт
            Тесты.Набор("Библиотека");
            Тесты.Кейс("Просто", () => {
                Утверждения.Равно(1, 1);
            });
        КонецПроцедуры
        """);

        var loader = new ProjectLoader();
        var workspace = new WorkspaceState();
        workspace.Apply(new Newtonsoft.Json.Linq.JObject
        {
            ["projects"] = new Newtonsoft.Json.Linq.JArray(p.ManifestPath, otherManifest),
        });

        var handler = new TestsListHandler(loader, workspace);
        var result = await handler.Handle(new TestsListParams(), CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal(2, result.Suites.Count);
        Assert.Equal("ls-tests", Assert.Single(result.Suites, s => s.Manifest == p.ManifestPath).Project);
        Assert.Equal("lib", Assert.Single(result.Suites, s => s.Manifest == otherManifest).Project);
    }

    [Fact]
    public async Task Run_Without_Oscript_Reports_RunError()
    {
        using var p = new TempProject();
        var settings = new TypedBslSettings
        {
            OscriptPath = Path.Combine(p.Root, "no-such-oscript.exe"),
        };
        var handler = new TestsRunHandler(settings);

        var result = await handler.Handle(
            new TestsRunParams { Manifest = p.ManifestPath }, CancellationToken.None);

        Assert.Equal("runError", result.Status);
        Assert.Contains(result.Errors, e => e.Contains("не найден oscript"));
    }

    [Fact]
    public async Task Run_Executes_Framework_Cases()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject();
        var handler = new TestsRunHandler(new TypedBslSettings { Strict = false, Lint = false });

        var result = await handler.Handle(
            new TestsRunParams { Manifest = p.ManifestPath }, CancellationToken.None);

        Assert.Equal("ok", result.Status);
        var outcome = Assert.Single(result.Cases);
        Assert.Equal("Арифметика", outcome.Suite);
        Assert.Equal("Сложение", outcome.Case);
        Assert.True(outcome.Passed);
        Assert.Contains(result.Output, line => line.Contains("Кейсов: 1, провалов: 0"));
    }

    [Fact]
    public async Task Run_Reports_Skipped_Case()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject();
        File.WriteAllText(Path.Combine(p.Root, "ТестыАрифметика.tbsl"), """
        Процедура Зарегистрировать() Экспорт
            Тесты.Набор("Арифметика");
            Тесты.Кейс("Деление", () => {
                ЕстьДанные: Булево = Ложь;
                Если Не ЕстьДанные Тогда
                    Тесты.Пропустить("нет данных для деления");
                КонецЕсли;
                Утверждения.Равно(2, 4 / 2);
            });
        КонецПроцедуры
        """);
        var handler = new TestsRunHandler(new TypedBslSettings { Strict = false, Lint = false });

        var result = await handler.Handle(
            new TestsRunParams { Manifest = p.ManifestPath }, CancellationToken.None);

        // Пропуск — не провал: прогон успешен, а кейс помечен `Skipped` с причиной
        // (расширение красит его серым через `run.skipped`).
        Assert.Equal("ok", result.Status);
        var outcome = Assert.Single(result.Cases);
        Assert.False(outcome.Passed);
        Assert.True(outcome.Skipped);
        Assert.Equal("нет данных для деления", outcome.Message);
    }

    [Fact]
    public async Task Run_Filters_By_Case_Name()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject();
        var handler = new TestsRunHandler(new TypedBslSettings { Strict = false, Lint = false });

        var result = await handler.Handle(new TestsRunParams
        {
            Manifest = p.ManifestPath,
            Suite = "Арифметика",
            Case = "Сложение",
        }, CancellationToken.None);

        Assert.Equal("ok", result.Status);
        Assert.Equal("Сложение", Assert.Single(result.Cases).Case);
    }
}
