using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Навигация через границу модуля (проектный индекс): <c>Core.Плюс</c> из
/// Main.tbsl ведёт в файл Core.tbsl, использования/переименование правят оба модуля.
/// </summary>
public class ProjectNavigationTests
{
    private const string CoreSource = """
    Рекорд Данные(X: Число) Экспорт
    КонецРекорда

    Функция Плюс(А: Число, Б: Число): Число Экспорт
        Возврат А + Б;
    КонецФункции
    """;

    private const string MainSource = """
    Функция Тест(): Число
        Возврат Core.Плюс(1, 2);
    КонецФункции

    Функция Тест2(): Core.Данные
        Д = Новый Core.Данные(1);
        Возврат Д;
    КонецФункции
    """;

    private sealed class Project : IDisposable
    {
        public string Dir { get; }
        public string MainPath { get; }
        public string CorePath { get; }

        public Project()
        {
            Dir = Path.Combine(Path.GetTempPath(), "ls_nav_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            File.WriteAllText(Path.Combine(Dir, "typedbsl.json"), """
            { "version": 1, "modules": [
                { "file": "Core.tbsl", "name": "Core", "kind": "server-common" },
                { "file": "Main.tbsl", "name": "Main", "kind": "server" }
            ] }
            """);
            CorePath = Path.GetFullPath(Path.Combine(Dir, "Core.tbsl"));
            MainPath = Path.GetFullPath(Path.Combine(Dir, "Main.tbsl"));
            File.WriteAllText(CorePath, CoreSource);
            File.WriteAllText(MainPath, MainSource);
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, recursive: true); } catch { }
        }
    }

    private static LspTestHarness Harness(Project project)
    {
        var h = new LspTestHarness(uri: new Uri(project.MainPath));
        h.Open(MainSource);
        return h;
    }

    private static IReadOnlyList<Location> Locations(LocationOrLocationLinks? links)
        => links is null
            ? Array.Empty<Location>()
            : links.Where(l => l.IsLocation).Select(l => l.Location!).ToList();

    [Fact]
    public async Task Definition_On_Cross_Module_Function_Jumps_To_Other_File()
    {
        using var project = new Project();
        var h = Harness(project);

        // «Плюс» в `Core.Плюс(1, 2)` (LSP line 1, col 17)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(1, 17)));

        Assert.Equal(project.CorePath, location.Uri.ToUri().LocalPath);
        Assert.Equal(3, location.Range.Start.Line);
        Assert.Equal(8, location.Range.Start.Character);
    }

    [Fact]
    public async Task Definition_On_Cross_Module_Record_Jumps_To_Other_File()
    {
        using var project = new Project();
        var h = Harness(project);

        // «Данные» в `Новый Core.Данные(1)` (LSP line 5, col 19)
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(5, 19)));

        Assert.Equal(project.CorePath, location.Uri.ToUri().LocalPath);
        Assert.Equal(0, location.Range.Start.Line);
        Assert.Equal(7, location.Range.Start.Character);
    }

    [Fact]
    public async Task TypeDefinition_On_Cross_Module_Variable_Jumps_To_Core_Record()
    {
        using var project = new Project();
        var h = Harness(project);

        // «Д» в `Возврат Д;` (LSP line 6, col 12)
        var location = Assert.Single(Locations(await h.TypeDefinitionAtAsync(6, 12)));

        Assert.Equal(project.CorePath, location.Uri.ToUri().LocalPath);
        Assert.Equal(0, location.Range.Start.Line);
    }

    [Fact]
    public async Task References_Include_Cross_Module_Declaration()
    {
        using var project = new Project();
        var h = Harness(project);

        var refs = await h.ReferencesAtAsync(1, 17);
        Assert.NotNull(refs);
        var locations = refs!.ToList();
        Assert.Equal(2, locations.Count);
        Assert.Contains(locations, l => l.Uri.ToUri().LocalPath == project.CorePath
            && l.Range.Start.Line == 3 && l.Range.Start.Character == 8);
        Assert.Contains(locations, l => l.Uri.ToUri().LocalPath == project.MainPath
            && l.Range.Start.Line == 1 && l.Range.Start.Character == 17);
    }

    [Fact]
    public async Task References_Without_Declaration_Exclude_Cross_Module_Declaration()
    {
        using var project = new Project();
        var h = Harness(project);

        var refs = await h.ReferencesAtAsync(1, 17, includeDeclaration: false);
        Assert.NotNull(refs);
        var location = Assert.Single(refs!);
        Assert.Equal(project.MainPath, location.Uri.ToUri().LocalPath);
    }

    [Fact]
    public async Task Rename_Edits_Both_Modules()
    {
        using var project = new Project();
        var h = Harness(project);

        var edit = await h.RenameAtAsync(1, 17, "Сложить");
        Assert.NotNull(edit);
        Assert.Equal(2, edit!.Changes!.Count);

        var coreEdit = edit.Changes!.Single(c => c.Key.ToUri().LocalPath == project.CorePath).Value.Single();
        Assert.Equal(3, coreEdit.Range.Start.Line);
        Assert.Equal(8, coreEdit.Range.Start.Character);
        Assert.Equal("Сложить", coreEdit.NewText);

        var mainEdit = edit.Changes!.Single(c => c.Key.ToUri().LocalPath == project.MainPath).Value.Single();
        Assert.Equal(1, mainEdit.Range.Start.Line);
        Assert.Equal(17, mainEdit.Range.Start.Character);
    }

    [Fact]
    public async Task Incoming_Calls_See_Call_From_Other_Module()
    {
        using var project = new Project();
        var h = Harness(project);

        // Курсор на `Core.Плюс` — цель в Core, вызывающий — Тест из Main.
        var item = (await h.CallHierarchyAtAsync(1, 17))!.Single();
        Assert.Equal("Плюс", item.Name);
        Assert.Equal(project.CorePath, item.Uri.ToUri().LocalPath);

        var incoming = await h.IncomingCallsAsync(item);
        Assert.NotNull(incoming);
        var call = Assert.Single(incoming!);
        Assert.Equal("Тест", call.From.Name);
        Assert.Equal(project.MainPath, call.From.Uri.ToUri().LocalPath);
    }

    [Fact]
    public async Task Unsaved_Buffer_Of_Open_Module_Rebuilds_Project_Index()
    {
        using var project = new Project();
        var h = Harness(project);

        var before = await h.ReferencesAtAsync(1, 17, includeDeclaration: false);
        Assert.Single(before!);

        // В редакторе появился второй вызов (не сохранён на диск) — версия документа выросла.
        h.Open("""
        Функция Тест(): Число
            Возврат Core.Плюс(1, 2) + Core.Плюс(3, 4);
        КонецФункции
        """, version: 2);

        var after = (await h.ReferencesAtAsync(1, 17, includeDeclaration: false))!.ToList();
        Assert.Equal(2, after.Count);
        Assert.All(after, l => Assert.Equal(project.MainPath, l.Uri.ToUri().LocalPath));
    }
}
