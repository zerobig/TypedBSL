using TypedBsl.LanguageServer;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Кастомный запрос панели «TypedBSL: Проект»: <c>typedbsl/projects/list</c> —
/// проекты окна, их модули (вид, внешняя декларация) и Records модуля.
/// </summary>
public class ProjectsListTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "ls-projects-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(Root, "extern"));
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            File.WriteAllText(ManifestPath, """
            { "version": 1, "name": "ls-projects", "modules": [
                { "file": "Точка.tbsl", "kind": "server-common", "name": "Точка" },
                { "file": "extern/_JSON.d.tbsl", "kind": "server-common", "name": "_JSON", "external": true }
            ] }
            """);
            File.WriteAllText(Path.Combine(Root, "Точка.tbsl"), """
            Рекорд Точка(X: Число)
                Функция ЕстьX(): Булево
                    Возврат this.X > 0;
                КонецФункции
            КонецРекорда

            Функция Сумма(А: Число): Число
                Возврат А;
            КонецФункции
            """);
            File.WriteAllText(Path.Combine(Root, "extern", "_JSON.d.tbsl"), """
            Функция Разобрать(Текст: Строка) Экспорт
            КонецФункции
            """);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task List_Returns_Modules_With_Kind_And_Records()
    {
        using var p = new TempProject();
        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());

        var result = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { p.ManifestPath } }, CancellationToken.None);

        Assert.Empty(result.Errors);
        var project = Assert.Single(result.Projects);
        Assert.Equal("ls-projects", project.Name);
        Assert.Equal(p.ManifestPath, project.Manifest);
        Assert.Equal(Path.GetFullPath(p.Root), project.Directory);
        Assert.Empty(project.Errors);

        Assert.Equal(2, project.Modules.Count);
        var module = project.Modules[0];
        Assert.Equal("Точка", module.Name);
        Assert.Equal("server-common", module.Kind);
        Assert.False(module.External);
        Assert.Equal(Path.Combine(p.Root, "Точка.tbsl"), module.File);

        // Records модуля — по AST: Точка; обычные функции в список не попадают.
        var record = Assert.Single(module.Records);
        Assert.Equal("Точка", record.Name);
        // Range — 0-based LSP: объявление на 1-й строке, имя — после `Рекорд `.
        Assert.Equal(0, record.Range.Start.Line);
        Assert.True(record.Range.Start.Character > 0);

        // Внешняя декларация помечена `external`: BSL для неё не генерируется.
        var external = project.Modules[1];
        Assert.Equal("_JSON", external.Name);
        Assert.True(external.External);
        Assert.Empty(external.Records);
    }

    [Fact]
    public async Task List_Uses_Workspace_Roots_When_Manifests_Are_Empty()
    {
        using var p = new TempProject();
        var loader = new ProjectLoader();
        var workspace = new WorkspaceState();
        workspace.NoteDocument(new Uri(Path.Combine(p.Root, "Точка.tbsl")), loader);

        var handler = new ProjectsListHandler(loader, workspace);
        var result = await handler.Handle(new ProjectsListParams(), CancellationToken.None);

        Assert.Equal("ls-projects", Assert.Single(result.Projects).Name);
    }

    [Fact]
    public async Task List_Reports_Missing_Module_File()
    {
        using var p = new TempProject();
        File.WriteAllText(p.ManifestPath, """
        { "version": 1, "modules": [
            { "file": "Нет.tbsl", "kind": "server-common", "name": "Нет" }
        ] }
        """);

        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());
        var result = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { p.ManifestPath } }, CancellationToken.None);

        var project = Assert.Single(result.Projects);
        // Имя проекта без поля `name` — имя каталога.
        Assert.Equal(Path.GetFileName(p.Root), project.Name);
        Assert.Empty(project.Modules);
        Assert.Contains(project.Errors, e => e.Contains("Файл модуля не найден: Нет.tbsl"));
    }

    [Fact]
    public async Task List_Reports_Broken_Manifest()
    {
        using var p = new TempProject();
        File.WriteAllText(p.ManifestPath, "{ это не JSON");

        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());
        var result = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { p.ManifestPath } }, CancellationToken.None);

        var project = Assert.Single(result.Projects);
        Assert.Empty(project.Modules);
        Assert.Contains(project.Errors, e => e.Contains("Не удалось загрузить typedbsl.json"));
    }

    [Fact]
    public async Task List_Reports_Missing_Manifest()
    {
        var manifest = Path.Combine(Path.GetTempPath(), "ls-projects-none-" + Guid.NewGuid().ToString("N"), "typedbsl.json");
        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());

        var result = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { manifest } }, CancellationToken.None);

        Assert.Empty(result.Projects);
        Assert.Contains(result.Errors, e => e.Contains("Проект не загрузился"));
    }

    [Fact]
    public async Task List_Shows_Package_And_Version_Of_Module()
    {
        // PKG-6: модули пакета-зависимости в панели «Проект» видны с именем и
        // версией пакета (`пакет zod-1c 0.5.0` в описании узла), а модули самого
        // проекта пакета не имеют.
        using var p = new TempProject();
        File.WriteAllText(p.ManifestPath, """
        { "version": 2, "name": "ls-projects", "dependencies": { "zod-1c": "^0.5.0" },
          "modules": [ { "file": "Точка.tbsl", "kind": "server-common", "name": "Точка" } ] }
        """);
        var packageDir = Path.Combine(p.Root, ".typedbsl", "packages", "zod-1c", "0.5.0");
        Directory.CreateDirectory(Path.Combine(packageDir, "src"));
        File.WriteAllText(Path.Combine(packageDir, "typedbsl.json"), """
        { "name": "zod-1c", "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
        """);
        File.WriteAllText(Path.Combine(packageDir, "src", "Zod.tbsl"), """
        Рекорд Значение(X: Число)
        КонецРекорда
        """);
        File.WriteAllText(Path.Combine(p.Root, "typedbsl.lock.json"), """
        { "version": 1, "packages": {
            "zod-1c": { "requested": "^0.5.0", "version": "0.5.0",
              "source": { "type": "github", "repo": "zerobig/zod-1c", "commit": "abc123" } } } }
        """);

        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());
        var result = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { p.ManifestPath } }, CancellationToken.None);

        var project = Assert.Single(result.Projects);
        var own = Assert.Single(project.Modules, m => m.Name == "Точка");
        Assert.Null(own.Package);
        Assert.Null(own.PackageVersion);

        var zod = Assert.Single(project.Modules, m => m.Name == "Zod");
        Assert.Equal("zod-1c", zod.Package);
        Assert.Equal("0.5.0", zod.PackageVersion);
        Assert.Equal(Path.Combine(packageDir, "src", "Zod.tbsl"), zod.File);
    }
}
