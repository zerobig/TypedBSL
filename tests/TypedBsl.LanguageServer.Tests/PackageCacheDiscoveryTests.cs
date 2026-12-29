using TypedBsl.LanguageServer;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// PKG-6: `typedbsl package install` распаковывает пакеты в
/// <c>.typedbsl/packages/&lt;имя&gt;/&lt;версия&gt;/</c>, и у каждого пакета свой
/// <c>typedbsl.json</c>. Проектом окна (Ctrl+T, дерево тестов, панель «Проект»)
/// такой манифест быть не должен — ни из <c>initializationOptions</c>, ни из
/// didOpen, ни из watcher'а.
/// </summary>
public class PackageCacheDiscoveryTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "ls-pkgcache-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);

            File.WriteAllText(Path.Combine(Root, "typedbsl.json"), """
            { "version": 2, "name": "consumer", "dependencies": { "zod-1c": "^0.5.0" },
              "modules": [ { "file": "A.tbsl", "name": "A", "kind": "server-common" } ] }
            """);
            File.WriteAllText(Path.Combine(Root, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 1; КонецФункции");

            var packageDir = Path.Combine(Root, ".typedbsl", "packages", "zod-1c", "0.5.0");
            Directory.CreateDirectory(Path.Combine(packageDir, "src"));
            File.WriteAllText(Path.Combine(packageDir, "typedbsl.json"), """
            { "name": "zod-1c", "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
            """);
            File.WriteAllText(Path.Combine(packageDir, "src", "Zod.tbsl"),
                "Функция Удвоить(X: Число): Число Экспорт Возврат X * 2; КонецФункции");
        }

        public string ConsumerManifest => Path.Combine(Root, "typedbsl.json");

        public string PackageManifest
            => Path.Combine(Root, ".typedbsl", "packages", "zod-1c", "0.5.0", "typedbsl.json");

        public string PackageModule
            => Path.Combine(Root, ".typedbsl", "packages", "zod-1c", "0.5.0", "src", "Zod.tbsl");

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Workspace_Ignores_Manifest_In_Package_Cache()
    {
        using var p = new TempProject();
        var workspace = new WorkspaceState();

        // initializationOptions / watcher: манифест пакета проектом окна не становится.
        workspace.AddProject(p.PackageManifest);
        Assert.Empty(workspace.Roots);

        // Манифест потребителя — становится (контроль: фильтр не съел лишнего).
        workspace.AddProject(p.ConsumerManifest);
        Assert.Equal(new[] { Path.GetFullPath(p.Root) }, workspace.Roots);
    }

    [Fact]
    public void Workspace_NoteDocument_Of_Package_File_Registers_Consumer_Project()
    {
        using var p = new TempProject();
        var loader = new ProjectLoader();
        var workspace = new WorkspaceState();

        // Открыли исходник пакета (переход по F12): владелец файла — проект
        // потребителя, а не «проект» из .typedbsl/packages/zod-1c/0.5.0.
        workspace.NoteDocument(new Uri(Path.GetFullPath(p.PackageModule)), loader);

        Assert.Equal(new[] { Path.GetFullPath(p.Root) }, workspace.Roots);
    }
}
