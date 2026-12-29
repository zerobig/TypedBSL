using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ProjectInitTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-init-" + Guid.NewGuid().ToString("N"));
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

    private const string SimpleModule = """
        Функция Тест(): Число Экспорт
            Возврат 1;
        КонецФункции
        """;

    private const string Declaration = """
        Функция ИзСтроки(СтрокаJSON: Строка): Структура Экспорт
        КонецФункции
        """;

    // ───────────── DiscoverSourceFiles ─────────────

    [Fact]
    public void Discover_Finds_Tbsl_And_Skips_Build_And_Hidden_Dirs()
    {
        using var p = new TempProject();
        p.Write("common/Модели.tbsl", SimpleModule);
        p.Write("extern/_JSON.d.tbsl", Declaration);
        p.Write("bin/Generated.tbsl", SimpleModule);
        p.Write("obj/Generated.tbsl", SimpleModule);
        p.Write("generated/common/Модели.tbsl", SimpleModule);
        p.Write("node_modules/pkg/Модуль.tbsl", SimpleModule);
        p.Write(".git/hook.tbsl", SimpleModule);
        p.Write(".vscode/Task.tbsl", SimpleModule);
        p.Write(".typedbsl/packages/zod-1c/0.5.0/src/Zod.tbsl", SimpleModule);
        p.Write("notes.txt", "не модуль");

        var files = ProjectInitializer.DiscoverSourceFiles(p.Root);

        Assert.Equal(
            new[] { "common/Модели.tbsl", "extern/_JSON.d.tbsl" },
            files.ToArray());
    }

    [Fact]
    public void Discover_Empty_Dir_Returns_Empty()
    {
        using var p = new TempProject();
        Assert.Empty(ProjectInitializer.DiscoverSourceFiles(p.Root));
    }

    [Fact]
    public void Discover_Skips_Files_Of_Nested_Project()
    {
        using var p = new TempProject();
        p.Write("common/Модели.tbsl", SimpleModule);
        // Вложенный проект: свой typedbsl.json, его файлы родителю не принадлежат.
        p.Write("lib/typedbsl.json", """{ "version": 1, "modules": [] }""");
        p.Write("lib/Коллекции.tbsl", SimpleModule);
        p.Write("lib/deep/Ещё.tbsl", SimpleModule);

        var files = ProjectInitializer.DiscoverSourceFiles(p.Root);

        Assert.Equal(new[] { "common/Модели.tbsl" }, files.ToArray());
    }

    [Fact]
    public void Initialize_Does_Not_Take_Files_Of_Nested_Project()
    {
        using var p = new TempProject();
        p.Write("common/Модели.tbsl", SimpleModule);
        p.Write("lib/typedbsl.json", """{ "version": 1, "modules": [] }""");
        p.Write("lib/Коллекции.tbsl", SimpleModule);

        var result = ProjectInitializer.Initialize(Path.Combine(p.Root, "typedbsl.json"));

        Assert.Equal("common/Модели.tbsl", Assert.Single(result.Added).File);
        // Манифест вложенного проекта не тронут.
        Assert.Empty(ProjectManifest.Load(Path.Combine(p.Root, "lib", "typedbsl.json")).Modules);
    }

    // ───────────── BuildEntry ─────────────

    [Fact]
    public void BuildEntry_Name_From_FileName_No_Kind()
    {
        var e = ProjectInitializer.BuildEntry("common/Модели.tbsl", SimpleModule);

        Assert.Equal("common/Модели.tbsl", e.File);
        Assert.Equal("Модели", e.Name);
        Assert.False(e.External);
        Assert.Null(e.Kind);   // без control comment kind не выдумываем
    }

    [Fact]
    public void BuildEntry_Declaration_Is_External_And_Strips_DSuffix()
    {
        // Windows-разделители нормализуются в POSIX.
        var e = ProjectInitializer.BuildEntry(@"extern\_JSON.d.tbsl", Declaration);

        Assert.Equal("extern/_JSON.d.tbsl", e.File);
        Assert.Equal("_JSON", e.Name);
        Assert.True(e.External);
        Assert.Null(e.Kind);
    }

    [Fact]
    public void BuildEntry_Takes_Name_And_Kind_From_Control_Comment()
    {
        var e = ProjectInitializer.BuildEntry("common/Модуль.tbsl", """
            // typedbsl --module-type=server-common --module-name=Коллекции
            Функция Ф(): Число Экспорт
                Возврат 1;
            КонецФункции
            """);

        Assert.Equal("Коллекции", e.Name);
        Assert.Equal("server-common", e.Kind);
        Assert.False(e.External);
    }

    [Fact]
    public void BuildEntry_Declaration_Ignores_Kind_From_Control_Comment()
    {
        var e = ProjectInitializer.BuildEntry("extern/_JSON.d.tbsl", """
            // typedbsl --module-type=server-common
            Функция ИзСтроки(СтрокаJSON: Строка): Структура Экспорт
            КонецФункции
            """);

        Assert.True(e.External);
        Assert.Null(e.Kind);   // для декларации kind не нужен
    }

    // ───────────── Initialize ─────────────

    [Fact]
    public void Initialize_Creates_Manifest_From_Scanned_Files()
    {
        using var p = new TempProject();
        p.Write("common/Модели.tbsl", SimpleModule);
        p.Write("extern/_JSON.d.tbsl", Declaration);
        var manifestPath = Path.Combine(p.Root, "typedbsl.json");

        var result = ProjectInitializer.Initialize(manifestPath);

        Assert.True(result.Created);
        Assert.Empty(result.Warnings);
        Assert.Equal(2, result.Added.Count);
        Assert.True(File.Exists(manifestPath));

        var saved = ProjectManifest.Load(manifestPath);
        // `--init` пишет минимальную версию формата: проект без зависимостей
        // открывается и прежним typedbsl; до 2 манифест поднимает `package add`.
        Assert.Equal(ProjectManifest.MinVersion, saved.Version);
        Assert.Null(saved.Metadata);
        Assert.Equal(2, saved.Modules.Count);

        Assert.Equal("common/Модели.tbsl", saved.Modules[0].File);
        Assert.Equal("Модели", saved.Modules[0].Name);
        Assert.False(saved.Modules[0].External);

        Assert.Equal("extern/_JSON.d.tbsl", saved.Modules[1].File);
        Assert.Equal("_JSON", saved.Modules[1].Name);
        Assert.True(saved.Modules[1].External);
    }

    [Fact]
    public void Initialize_Creates_Empty_Manifest_In_Empty_Dir()
    {
        using var p = new TempProject();
        var manifestPath = Path.Combine(p.Root, "typedbsl.json");

        var result = ProjectInitializer.Initialize(manifestPath);

        Assert.True(result.Created);
        Assert.Empty(result.Added);
        Assert.Empty(ProjectManifest.Load(manifestPath).Modules);
    }

    [Fact]
    public void Initialize_Merges_Missing_And_Keeps_Existing_Entries()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
            {
                "version": 1,
                "metadata": "../dump",
                "modules": [
                    { "file": "common/Модели.tbsl", "kind": "server-common", "name": "Модели" }
                ]
            }
            """);
        p.Write("common/Модели.tbsl", SimpleModule);
        p.Write("common/Коллекции.tbsl", SimpleModule);
        var manifestPath = Path.Combine(p.Root, "typedbsl.json");

        var result = ProjectInitializer.Initialize(manifestPath);

        Assert.False(result.Created);
        Assert.Empty(result.Warnings);
        Assert.Single(result.Added);
        Assert.Equal("common/Коллекции.tbsl", result.Added[0].File);

        // Верхнеуровневые поля и «ручные» поля существующей записи не потеряны.
        var saved = ProjectManifest.Load(manifestPath);
        Assert.Equal("../dump", saved.Metadata);
        Assert.Equal(2, saved.Modules.Count);
        Assert.Equal("Модели", saved.Modules[0].Name);
        Assert.Equal("server-common", saved.Modules[0].Kind);
        Assert.Equal("Коллекции", saved.Modules[1].Name);
    }

    [Fact]
    public void Initialize_Is_Idempotent_On_Second_Run()
    {
        using var p = new TempProject();
        p.Write("common/Модели.tbsl", SimpleModule);
        var manifestPath = Path.Combine(p.Root, "typedbsl.json");

        var first = ProjectInitializer.Initialize(manifestPath);
        var second = ProjectInitializer.Initialize(manifestPath);

        Assert.Single(first.Added);
        Assert.Empty(second.Added);
        Assert.Single(ProjectManifest.Load(manifestPath).Modules);
    }

    [Fact]
    public void Initialize_Skips_Entry_With_Conflicting_Name_And_Warns()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
            { "version": 1, "modules": [
                { "file": "common/Модели.tbsl", "name": "Модели" }
            ] }
            """);
        p.Write("common/Модели.tbsl", SimpleModule);
        p.Write("forms/Модели.tbsl", SimpleModule);   // то же имя модуля в другом файле
        var manifestPath = Path.Combine(p.Root, "typedbsl.json");

        var result = ProjectInitializer.Initialize(manifestPath);

        Assert.Empty(result.Added);
        var warning = Assert.Single(result.Warnings);
        Assert.Contains("forms/Модели.tbsl", warning);
        Assert.Contains("common/Модели.tbsl", warning);
        Assert.Contains("№1", warning);   // номер записи манифеста — где искать дубль
        Assert.Single(ProjectManifest.Load(manifestPath).Modules);
    }

    [Fact]
    public void Initialize_Skips_Second_New_File_With_Same_Name_And_Warns()
    {
        using var p = new TempProject();
        p.Write("common/Модуль.tbsl", SimpleModule);
        p.Write("forms/Модуль.tbsl", SimpleModule);
        var manifestPath = Path.Combine(p.Root, "typedbsl.json");

        var result = ProjectInitializer.Initialize(manifestPath);

        // Первый по порядку сканирования попал в манифест, второй — предупреждение.
        Assert.Single(result.Added);
        Assert.Equal("common/Модуль.tbsl", result.Added[0].File);
        Assert.Single(result.Warnings);
        Assert.Single(ProjectManifest.Load(manifestPath).Modules);
    }

    [Fact]
    public void Initialize_Creates_Missing_Target_Directory()
    {
        using var p = new TempProject();
        var manifestPath = Path.Combine(p.Root, "nested", "project", "typedbsl.json");

        var result = ProjectInitializer.Initialize(manifestPath);

        Assert.True(result.Created);
        Assert.True(File.Exists(manifestPath));
    }

    [Fact]
    public void Initialize_Broken_Manifest_Throws_And_Is_Not_Overwritten()
    {
        using var p = new TempProject();
        var broken = p.Write("typedbsl.json", "{ not a json");
        p.Write("common/Модели.tbsl", SimpleModule);

        Assert.ThrowsAny<System.Text.Json.JsonException>(
            () => ProjectInitializer.Initialize(broken));
        Assert.Equal("{ not a json", File.ReadAllText(broken));
    }

    // ───────────── .gitignore: кэш пакетов (.typedbsl/) ─────────────

    [Fact]
    public void Initialize_Creates_GitIgnore_With_Package_Cache()
    {
        using var p = new TempProject();
        p.Write("common/Модели.tbsl", SimpleModule);

        ProjectInitializer.Initialize(Path.Combine(p.Root, "typedbsl.json"));

        var gitignore = Path.Combine(p.Root, ".gitignore");
        Assert.True(File.Exists(gitignore));
        Assert.Contains(".typedbsl/", File.ReadAllLines(gitignore));
    }

    [Fact]
    public void Initialize_Appends_Package_Cache_To_Existing_GitIgnore()
    {
        using var p = new TempProject();
        p.Write("common/Модели.tbsl", SimpleModule);
        p.Write(".gitignore", "bin/\nobj/");

        ProjectInitializer.Initialize(Path.Combine(p.Root, "typedbsl.json"));

        var lines = File.ReadAllLines(Path.Combine(p.Root, ".gitignore"));
        Assert.Equal(new[] { "bin/", "obj/", ".typedbsl/" }, lines);
    }

    [Fact]
    public void Initialize_Does_Not_Duplicate_Package_Cache_In_GitIgnore()
    {
        using var p = new TempProject();
        p.Write("common/Модели.tbsl", SimpleModule);
        p.Write(".gitignore", ".typedbsl\n");

        ProjectInitializer.Initialize(Path.Combine(p.Root, "typedbsl.json"));
        ProjectInitializer.Initialize(Path.Combine(p.Root, "typedbsl.json"));

        Assert.Equal(new[] { ".typedbsl" },
            File.ReadAllLines(Path.Combine(p.Root, ".gitignore")));
    }
}
