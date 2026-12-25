using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>«Переход к символу в рабочей области» (Ctrl+T).</summary>
public class WorkspaceSymbolTests
{
    private sealed class Project : IDisposable
    {
        public string Dir { get; }
        public string MainPath { get; }

        public Project()
        {
            Dir = Path.Combine(Path.GetTempPath(), "ls_wsym_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            File.WriteAllText(Path.Combine(Dir, "typedbsl.json"), """
            { "version": 1, "modules": [
                { "file": "Core.tbsl", "name": "Core", "kind": "server-common" },
                { "file": "Main.tbsl", "name": "Main", "kind": "server" }
            ] }
            """);
            File.WriteAllText(Path.Combine(Dir, "Core.tbsl"), """
            Рекорд Данные(X: Число) Экспорт
                Функция ЕстьX(): Булево
                    Возврат this.X > 0;
                КонецФункции
            КонецРекорда

            Функция Плюс(А: Число, Б: Число): Число Экспорт
                Возврат А + Б;
            КонецФункции
            """);
            MainPath = Path.GetFullPath(Path.Combine(Dir, "Main.tbsl"));
            File.WriteAllText(MainPath, """
            Функция Тест(): Число
                Возврат Core.Плюс(1, 2);
            КонецФункции
            """);
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, recursive: true); } catch { }
        }
    }

    private static async Task<IReadOnlyList<WorkspaceSymbol>> SymbolsAsync(Project project, string query)
    {
        var h = new LspTestHarness(uri: new Uri(project.MainPath));
        h.Workspace.NoteDocument(new Uri(project.MainPath), h.Loader);
        var result = await h.WorkspaceSymbols.Handle(
            new WorkspaceSymbolParams { Query = query }, CancellationToken.None);
        return result?.ToList() ?? new List<WorkspaceSymbol>();
    }

    [Fact]
    public async Task Finds_Functions_Records_And_Methods_Across_Modules()
    {
        using var project = new Project();

        var symbols = await SymbolsAsync(project, "");
        var names = symbols.Select(s => s.Name).ToList();

        Assert.Contains("Плюс", names);
        Assert.Contains("Данные", names);
        Assert.Contains("ЕстьX", names);
        Assert.Contains("Тест", names);

        // Имя проекта в ContainerName разводит одноимённые модули разных проектов.
        var projectName = Path.GetFileName(project.Dir);
        var plus = symbols.Single(s => s.Name == "Плюс");
        Assert.Equal(SymbolKind.Function, plus.Kind);
        Assert.Equal($"{projectName} · Core", plus.ContainerName);
        Assert.Equal(project.Dir, Path.GetDirectoryName(plus.Location.Location!.Uri.ToUri().LocalPath));

        var method = symbols.Single(s => s.Name == "ЕстьX");
        Assert.Equal(SymbolKind.Method, method.Kind);
        Assert.Equal($"{projectName} · Core.Данные", method.ContainerName);
    }

    [Fact]
    public async Task Finds_Symbols_In_All_Projects_Of_Workspace()
    {
        // Один сервер — несколько проектов в окне: манифесты пришли списком
        // (initializationOptions.projects), в т.ч. вложенный (внутри app).
        var root = Path.Combine(Path.GetTempPath(), "ls_wsym_ws_" + Guid.NewGuid().ToString("N"));
        var app = Path.Combine(root, "app");
        var lib = Path.Combine(root, "lib");
        var nested = Path.Combine(app, "nested");
        try
        {
            foreach (var (dir, name, fn) in new[]
                     {
                         (app, "Приложение", "ПлюсПриложения"),
                         (lib, "Библиотека", "ПлюсБиблиотеки"),
                         (nested, "Вложенный", "ПлюсВложенного"),
                     })
            {
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, "typedbsl.json"), $$"""
                { "version": 1, "name": "{{name}}", "modules": [
                    { "file": "Core.tbsl", "name": "Core", "kind": "server-common" }
                ] }
                """);
                File.WriteAllText(Path.Combine(dir, "Core.tbsl"), $$"""
                Функция {{fn}}(): Число Экспорт
                    Возврат 1;
                КонецФункции
                """);
            }

            var h = new LspTestHarness(uri: new Uri(Path.Combine(app, "Core.tbsl")));
            h.Workspace.Apply(new Newtonsoft.Json.Linq.JObject
            {
                ["projects"] = new Newtonsoft.Json.Linq.JArray(
                    Path.Combine(app, "typedbsl.json"),
                    Path.Combine(lib, "typedbsl.json")),
            });

            var result = await h.WorkspaceSymbols.Handle(
                new WorkspaceSymbolParams { Query = "" }, CancellationToken.None);
            var symbols = result?.ToList() ?? new List<WorkspaceSymbol>();
            var names = symbols.Select(s => s.Name).ToList();

            // Все проекты окна, включая вложенный (обход не остановился на app).
            Assert.Contains("ПлюсПриложения", names);
            Assert.Contains("ПлюсБиблиотеки", names);
            Assert.Contains("ПлюсВложенного", names);

            // Одноимённые модули разных проектов разведены именем проекта.
            Assert.Equal("Приложение · Core",
                symbols.Single(s => s.Name == "ПлюсПриложения").ContainerName);
            Assert.Equal("Библиотека · Core",
                symbols.Single(s => s.Name == "ПлюсБиблиотеки").ContainerName);
            Assert.Equal("Вложенный · Core",
                symbols.Single(s => s.Name == "ПлюсВложенного").ContainerName);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Filters_Symbols_By_Query()
    {
        using var project = new Project();

        var symbols = await SymbolsAsync(project, "плюс");
        var symbol = Assert.Single(symbols);
        Assert.Equal("Плюс", symbol.Name);
    }

    [Fact]
    public async Task Location_Points_To_Declaration_Name()
    {
        using var project = new Project();

        var symbols = await SymbolsAsync(project, "Данные");
        var record = symbols.Single(s => s.Name == "Данные");
        Assert.Equal(0, record.Location.Location!.Range.Start.Line);
        Assert.Equal(7, record.Location.Location!.Range.Start.Character);
    }
}
