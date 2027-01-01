using System.Diagnostics;
using System.IO.Compression;
using TypedBsl.Cli;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Packages;
using TypedBsl.Packages;
using Xunit;

/// <summary>
/// Контракт команды <c>typedbsl package</c> (docs/design/packages.md §4):
/// разбор аргументов, коды выхода 0/1/2, сквозные сценарии install/list/
/// remove/update и сборка записи каталога в <c>publish</c>. Сеть не нужна:
/// каталог — локальный каталог-фикстура, архивы — <see cref="LocalArchiveSource"/>.
/// </summary>
public class PackageCommandTests
{
    private sealed class Env : IDisposable
    {
        public string Root { get; }
        public string Project => Path.Combine(Root, "project");
        public string Registry => Path.Combine(Root, "registry");
        public string Archives => Path.Combine(Root, "archives");
        private string Cache => Path.Combine(Root, "cache");
        private readonly string _work;

        public Env()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-cli-pkg-" + Guid.NewGuid().ToString("N"));
            _work = Path.Combine(Root, "work");
            Directory.CreateDirectory(Project);
            Directory.CreateDirectory(Registry);
            Directory.CreateDirectory(Archives);
        }

        /// <summary>Запуск команды с подставленными <c>--project</c> и <c>--registry</c>.</summary>
        public (int Code, string Out, string Err) Run(params string[] args)
        {
            var all = new List<string>(args) { "--project", Project, "--registry", Registry };
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var code = PackageCommand.Execute(
                all.ToArray(), stdout, stderr, Cache, new LocalArchiveSource(Archives));
            return (code, stdout.ToString().Replace("\r\n", "\n"), stderr.ToString().Replace("\r\n", "\n"));
        }

        /// <summary>Манифест проекта-потребителя: <c>"zod-1c": "^0.5.0"</c> → строка dependencies.</summary>
        public void Manifest(string dependencies)
            => File.WriteAllText(
                Path.Combine(Project, "typedbsl.json"),
                $$"""{ "version": 2, "name": "app", "dependencies": { {{dependencies}} }, "modules": [] }""");

        /// <summary>Манифест без <c>dependencies</c> и с <c>version: 1</c> — как у проекта до пакетов.</summary>
        public void ManifestWithoutDependencies()
            => File.WriteAllText(
                Path.Combine(Project, "typedbsl.json"),
                """{ "version": 1, "name": "app", "modules": [] }""");

        public string PackageDir(string name, string version)
            => Path.Combine(Project, ".typedbsl", "packages", name, version);

        public LockFile? ReadLock()
        {
            var path = Path.Combine(Project, "typedbsl.lock.json");
            return File.Exists(path) ? LockFile.Load(path) : null;
        }

        public ProjectManifest ReadManifest()
            => ProjectManifest.Load(Path.Combine(Project, "typedbsl.json"));

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }

        // ── фикстура каталога ───────────────────────────────────────────────

        /// <summary>
        /// Пакет в каталоге и zip-архив к нему (корень <c>&lt;repo&gt;-&lt;commit&gt;/</c>,
        /// как отдаёт codeload GitHub). Возвращает <c>contentHash</c> поддерева пакета.
        /// </summary>
        public string AddPackage(
            string name, string version, string commit, string? path = "typedbsl",
            string description = "")
        {
            var sourceDir = Path.Combine(_work, "src", name, commit, path ?? "");
            var packageDir = path is null ? sourceDir : Path.Combine(sourceDir, path);
            Directory.CreateDirectory(packageDir);
            File.WriteAllText(
                Path.Combine(packageDir, "typedbsl.json"),
                $$"""{ "version": 2, "name": "{{name}}", "modules": [ { "file": "Zod.tbsl", "name": "Zod" } ] }""");
            File.WriteAllText(
                Path.Combine(packageDir, "Zod.tbsl"),
                "Функция Проверить() Экспорт\n    Возврат Истина;\nКонецФункции\n");

            var hash = ContentHash.Compute(packageDir);

            var zipRoot = Path.Combine(_work, "zip", name + "-" + commit);
            var zipPackageDir = path is null ? zipRoot : Path.Combine(zipRoot, path);
            Directory.CreateDirectory(zipPackageDir);
            foreach (var file in Directory.GetFiles(packageDir))
                File.Copy(file, Path.Combine(zipPackageDir, Path.GetFileName(file)), overwrite: true);

            var archivePath = Path.Combine(Archives, "zerobig", name + "@" + commit + ".zip");
            Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
            if (File.Exists(archivePath)) File.Delete(archivePath);
            // includeBaseDirectory: true — как codeload GitHub: корень <repo>-<commit>/.
            ZipFile.CreateFromDirectory(
                zipRoot, archivePath, CompressionLevel.Optimal, includeBaseDirectory: true);

            RegisterVersion(name, version, hash, commit, path, description);
            return hash;
        }

        /// <summary>Записать версию в <c>packages/&lt;name&gt;.json</c> и пересобрать <c>index.json</c>.</summary>
        public void RegisterVersion(
            string name, string version, string? hash, string commit, string? path = "typedbsl",
            string description = "")
        {
            var entryPath = Path.Combine(Registry, "packages", name + ".json");
            var entry = File.Exists(entryPath)
                ? PackageEntry.Load(entryPath)
                : new PackageEntry
                {
                    Name = name,
                    Description = description,
                    Repository = "https://github.com/zerobig/" + name,
                };

            entry.Versions[version] = new PackageVersionEntry
            {
                Commit = commit,
                Path = path,
                ContentHash = hash,
                Size = 100,
                Files = 2,
            };
            entry.Save(entryPath);
            WriteIndex();
        }

        /// <summary><c>index.json</c> каталога — как его генерирует CI из <c>packages/*.json</c>.</summary>
        private void WriteIndex()
        {
            var index = new RegistryIndex();
            foreach (var file in Directory.GetFiles(Path.Combine(Registry, "packages"), "*.json"))
            {
                var entry = PackageEntry.Load(file);
                index.Packages[entry.Name] = new RegistryIndexEntry
                {
                    Latest = entry.Versions.Keys
                        .Where(key => SemVer.TryParse(key, out var parsed) && !parsed.IsPreRelease)
                        .OrderBy(key => SemVer.Parse(key))
                        .LastOrDefault(),
                    Description = entry.Description,
                    Repository = entry.Repository,
                };
            }
            index.Save(Path.Combine(Registry, "index.json"));
        }
    }

    // ── разбор аргументов ───────────────────────────────────────────────────

    [Fact]
    public void Parse_Takes_Verb_Positional_And_Flags()
    {
        var parsed = PackageArguments.Parse(new[]
        {
            "add", "zod-1c@^0.5.0", "--project=dir", "--registry", "http://example", "--force",
        });

        Assert.Null(parsed.Error);
        Assert.Equal("add", parsed.Verb);
        Assert.Equal(new[] { "zod-1c@^0.5.0" }, parsed.Positional);
        Assert.Equal("dir", parsed.ProjectPath);
        Assert.Equal("http://example", parsed.Registry);
        Assert.True(parsed.Force);
        Assert.Empty(parsed.Warnings);
    }

    [Fact]
    public void Parse_Unknown_Flag_Is_Error()
    {
        var parsed = PackageArguments.Parse(new[] { "list", "--nope" });

        Assert.Contains("--nope", parsed.Error);
    }

    [Fact]
    public void Parse_In_Line_Value_On_Boolean_Flag_Warns()
    {
        var parsed = PackageArguments.Parse(new[] { "install", "--locked=yes" });

        Assert.Null(parsed.Error);
        Assert.True(parsed.Locked);
        Assert.Contains("--locked", Assert.Single(parsed.Warnings));
    }

    [Fact]
    public void Parse_Flag_Without_Value_Is_Error()
    {
        var parsed = PackageArguments.Parse(new[] { "add", "zod-1c", "--version" });

        Assert.NotNull(parsed.Error);
    }

    // ── коды выхода и справка ───────────────────────────────────────────────

    [Fact]
    public void Unknown_Verb_Returns_Usage()
    {
        using var env = new Env();

        var (code, _, err) = env.Run("nope");

        Assert.Equal(PackageCommand.ExitUsage, code);
        Assert.Contains("nope", err);
    }

    [Fact]
    public void No_Verb_Prints_Help_And_Returns_Usage()
    {
        using var env = new Env();

        var (code, stdout, err) = env.Run();

        Assert.Equal(PackageCommand.ExitUsage, code);
        Assert.Contains("typedbsl package add", stdout);
        Assert.Contains("не указана команда", err);
    }

    [Fact]
    public void Help_Returns_Ok()
    {
        using var env = new Env();

        var (code, stdout, _) = env.Run("--help");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Contains("typedbsl package install", stdout);
        Assert.Contains("Коды выхода", stdout);
    }

    [Fact]
    public void Unknown_Flag_Returns_Usage()
    {
        using var env = new Env();

        var (code, _, err) = env.Run("list", "--nope");

        Assert.Equal(PackageCommand.ExitUsage, code);
        Assert.Contains("--nope", err);
    }

    // ── add ─────────────────────────────────────────────────────────────────

    private const string ZOD = "\"zod-1c\": \"^0.5.0\"";

    [Fact]
    public void Add_Without_Version_Takes_Latest_Stable_And_Writes_Caret()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.AddPackage("zod-1c", "0.6.0", "bbb");
        env.AddPackage("zod-1c", "0.7.0-beta", "ccc");
        env.ManifestWithoutDependencies();

        var (code, stdout, _) = env.Run("add", "zod-1c");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Contains("^0.6.0", stdout);

        var manifest = env.ReadManifest();
        // Тест: 'add' поднимает манифест до версии с dependencies — не выше
        // (provides в манифесте не появился, лишних требований к typedbsl нет).
        Assert.Equal(ProjectManifest.DependenciesVersion, manifest.Version);
        Assert.Equal("^0.6.0", manifest.Dependencies!["zod-1c"].Version);
        Assert.Equal("0.6.0", env.ReadLock()!.Packages["zod-1c"].Version);
        Assert.True(Directory.Exists(env.PackageDir("zod-1c", "0.6.0")));
    }

    [Fact]
    public void Add_With_Version_Records_Range_As_Given()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.AddPackage("zod-1c", "0.5.1", "bbb");
        env.ManifestWithoutDependencies();

        var (code, _, _) = env.Run("add", "zod-1c@0.5.0");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Equal("0.5.0", env.ReadManifest().Dependencies!["zod-1c"].Version);
        Assert.Equal("0.5.0", env.ReadLock()!.Packages["zod-1c"].Version);
    }

    [Fact]
    public void Add_With_Bad_Version_Returns_Error()
    {
        using var env = new Env();
        env.ManifestWithoutDependencies();

        var (code, _, err) = env.Run("add", "zod-1c@~oops");

        Assert.Equal(PackageCommand.ExitError, code);
        Assert.Contains("~oops", err);
    }

    [Fact]
    public void Add_With_Path_Stores_Relative_Path_And_Skips_Install()
    {
        using var env = new Env();
        env.ManifestWithoutDependencies();
        Directory.CreateDirectory(Path.Combine(env.Root, "lib", "zod-1c"));

        var lib = Path.Combine(env.Root, "lib", "zod-1c");
        var (code, stdout, _) = env.Run("add", "zod-1c", "--path", lib);

        Assert.Equal(PackageCommand.ExitOk, code);
        var dependency = env.ReadManifest().Dependencies!["zod-1c"];
        Assert.True(dependency.IsPath);
        Assert.Equal("../lib/zod-1c", dependency.Path);
        Assert.Contains("path:../lib/zod-1c", stdout.Replace('\\', '/'));
        Assert.Null(env.ReadLock());
    }

    [Fact]
    public void Add_With_Relative_Path_Resolves_Against_Project_Directory()
    {
        using var env = new Env();
        env.ManifestWithoutDependencies();
        Directory.CreateDirectory(Path.Combine(env.Root, "lib", "zod-1c"));

        // Относительный --path считается от каталога манифеста, а не от
        // текущего каталога процесса (у теста это bin/Debug): при запуске с
        // --project из другого каталога раньше в манифест попадал путь от
        // текущего каталога — мусор вроде «../../repo/lib/zod-1c».
        var (code, stdout, _) = env.Run("add", "zod-1c", "--path", "../lib/zod-1c");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Equal("../lib/zod-1c", env.ReadManifest().Dependencies!["zod-1c"].Path);
        Assert.Contains("path:../lib/zod-1c", stdout.Replace('\\', '/'));
    }

    [Fact]
    public void Add_With_Path_As_Version_Hints_Object_Form()
    {
        using var env = new Env();
        env.ManifestWithoutDependencies();

        var (code, _, err) = env.Run("add", "zod-1c@path:lib/zod-1c");

        Assert.Equal(PackageCommand.ExitError, code);
        Assert.Contains("Некорректный диапазон версии 'path:lib/zod-1c'", err);
        Assert.Contains("{ \"path\": \"…\" }", err);
    }

    [Fact]
    public void Add_Unknown_Package_Returns_Error()
    {
        using var env = new Env();
        env.ManifestWithoutDependencies();

        var (code, _, err) = env.Run("add", "nope");

        Assert.Equal(PackageCommand.ExitError, code);
        Assert.Contains("'nope'", err);
    }

    // ── install / list / remove / update ────────────────────────────────────

    [Fact]
    public void Install_Then_List_Shows_Locked_And_Latest_Versions()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.Manifest(ZOD);

        var install = env.Run("install");

        Assert.Equal(PackageCommand.ExitOk, install.Code);
        Assert.Contains("zod-1c 0.5.0", install.Out);

        // В каталоге появилась новая версия — lock без явного update не едет.
        env.AddPackage("zod-1c", "0.5.1", "bbb");
        var list = env.Run("list");

        Assert.Equal(PackageCommand.ExitOk, list.Code);
        Assert.Contains("Имя", list.Out);
        Assert.Contains("0.5.1", list.Out);
        Assert.Contains("1 источн., 0 декл.", list.Out);
        Assert.Equal("0.5.0", env.ReadLock()!.Packages["zod-1c"].Version);
    }

    [Fact]
    public void List_Outdated_Shows_Only_Packages_With_Newer_Version()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.AddPackage("zod-extra", "1.0.0", "xxx");
        env.Manifest(ZOD + ", \"zod-extra\": \"1.0.0\"");
        env.Run("install");
        env.AddPackage("zod-1c", "0.5.1", "bbb");

        var (code, stdout, _) = env.Run("list", "--outdated");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Contains("zod-1c", stdout);
        Assert.DoesNotContain("zod-extra", stdout);
    }

    [Fact]
    public void List_Without_Dependencies_Is_Ok()
    {
        using var env = new Env();
        env.ManifestWithoutDependencies();

        var (code, stdout, _) = env.Run("list");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Contains("Зависимостей нет", stdout);
    }

    [Fact]
    public void Install_Locked_Without_Lock_Returns_Error()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.Manifest(ZOD);

        var (code, _, err) = env.Run("install", "--locked");

        Assert.Equal(PackageCommand.ExitError, code);
        Assert.Contains("typedbsl.lock.json", err);
    }

    [Fact]
    public void Remove_Drops_Manifest_Lock_And_Directory()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.Manifest(ZOD);
        env.Run("install");

        var (code, stdout, _) = env.Run("remove", "zod-1c");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Contains("удалён", stdout);
        Assert.Null(env.ReadManifest().Dependencies);
        Assert.Null(env.ReadLock());
        Assert.False(Directory.Exists(Path.Combine(env.Project, ".typedbsl", "packages", "zod-1c")));
    }

    [Fact]
    public void Remove_Unknown_Package_Returns_Error()
    {
        using var env = new Env();
        env.Manifest(ZOD);

        var (code, _, err) = env.Run("remove", "nope");

        Assert.Equal(PackageCommand.ExitError, code);
        Assert.Contains("не указан в dependencies", err);
    }

    [Fact]
    public void Update_Raises_Version_Within_Declared_Range()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.Manifest(ZOD);
        env.Run("install");
        env.AddPackage("zod-1c", "0.5.1", "bbb");

        var (code, stdout, _) = env.Run("update");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Contains("0.5.0 → 0.5.1", stdout);
        Assert.Equal("0.5.1", env.ReadLock()!.Packages["zod-1c"].Version);
        Assert.True(Directory.Exists(env.PackageDir("zod-1c", "0.5.1")));
    }

    [Fact]
    public void Update_Does_Not_Leave_Declared_Range()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.Manifest(ZOD);
        env.Run("install");
        env.AddPackage("zod-1c", "0.6.0", "bbb");

        var (code, _, _) = env.Run("update");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Equal("0.5.0", env.ReadLock()!.Packages["zod-1c"].Version);
    }

    [Fact]
    public void Update_Unknown_Package_Returns_Error()
    {
        using var env = new Env();
        env.Manifest(ZOD);

        var (code, _, err) = env.Run("update", "nope");

        Assert.Equal(PackageCommand.ExitError, code);
        Assert.Contains("не указан в dependencies", err);
    }

    // ── search / info ───────────────────────────────────────────────────────

    [Fact]
    public void Search_Filters_By_Description()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa", description: "Zod-подобная валидация схем");
        env.AddPackage("typedbsl-types-bsp", "1.0.0", "bbb");

        var (code, stdout, _) = env.Run("search", "валидац");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Contains("zod-1c", stdout);
        Assert.DoesNotContain("typedbsl-types-bsp", stdout);
    }

    [Fact]
    public void Search_Without_Query_Lists_All_Packages()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.AddPackage("typedbsl-types-bsp", "1.0.0", "bbb");

        var (code, stdout, _) = env.Run("search");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Contains("zod-1c", stdout);
        Assert.Contains("typedbsl-types-bsp", stdout);
    }

    [Fact]
    public void Info_Shows_Repository_And_Versions()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.AddPackage("zod-1c", "0.5.1", "bbb");

        var (code, stdout, _) = env.Run("info", "zod-1c");

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.Contains("Пакет: zod-1c", stdout);
        Assert.Contains("https://github.com/zerobig/zod-1c", stdout);
        Assert.Contains("коммит aaa", stdout);
        Assert.Contains("коммит bbb", stdout);
    }

    [Fact]
    public void Info_Unknown_Package_Returns_Error()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");

        var (code, _, err) = env.Run("info", "nope");

        Assert.Equal(PackageCommand.ExitError, code);
        Assert.Contains("'nope'", err);
        Assert.Contains("не найден", err);
    }

    // ── publish ─────────────────────────────────────────────────────────────

    /// <summary>Временный git-репозиторий пакета: сеть не нужна, git — локальный.</summary>
    private sealed class GitRepo : IDisposable
    {
        public string Root { get; }

        public GitRepo()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-pkg-cli-git-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            Git("init", "-q", "-b", "main");
            Git("remote", "add", "origin", "https://github.com/zerobig/zod-1c.git");
            Git("config", "user.email", "tester@example.invalid");
            Git("config", "user.name", "Tester");
            Git("config", "commit.gpgsign", "false");
        }

        public string Git(params string[] args)
        {
            var startInfo = new ProcessStartInfo
            {
                FileName = "git",
                WorkingDirectory = Root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
            };
            foreach (var arg in args) startInfo.ArgumentList.Add(arg);

            using var process = Process.Start(startInfo)!;
            var output = process.StandardOutput.ReadToEnd();
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new InvalidOperationException($"git {string.Join(' ', args)}: {error}");

            return output;
        }

        public void Write(string relative, string content)
        {
            var full = Path.Combine(Root, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        public void Commit()
        {
            Git("add", "-A");
            Git("commit", "-q", "-m", "пакет");
        }

        public string Head() => Git("rev-parse", "HEAD").Trim();

        public void Dispose()
        {
            try
            {
                foreach (var file in Directory.EnumerateFiles(Root, "*", SearchOption.AllDirectories))
                {
                    try { File.SetAttributes(file, FileAttributes.Normal); } catch { }
                }
                Directory.Delete(Root, recursive: true);
            }
            catch { }
        }
    }

    private const string PublishManifest = """
    {
      "version": 2,
      "name": "zod-1c",
      "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ]
    }
    """;

    private const string PublishModule = """
    Функция Проверить() Экспорт
        Возврат Истина;
    КонецФункции
    """;

    [Fact]
    public void Publish_Prints_Catalog_Entry_Json()
    {
        using var repo = new GitRepo();
        repo.Write("typedbsl.json", PublishManifest);
        repo.Write("src/Zod.tbsl", PublishModule);
        repo.Commit();
        var registry = Path.Combine(repo.Root, "registry");
        Directory.CreateDirectory(registry);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = PackageCommand.Execute(
            new[] { "publish", "--project", repo.Root, "--version", "0.5.0", "--registry", registry },
            stdout, stderr, Path.Combine(repo.Root, "cache"));

        Assert.Equal(PackageCommand.ExitOk, code);
        var entry = PackageEntry.Parse(stdout.ToString());
        Assert.Equal("zod-1c", entry.Name);
        Assert.Equal("https://github.com/zerobig/zod-1c", entry.Repository);
        Assert.Equal(repo.Head(), entry.Versions["0.5.0"].Commit);
        Assert.Contains("packages/zod-1c.json", stderr.ToString());
    }

    [Fact]
    public void Publish_Out_Writes_Entry_File()
    {
        using var repo = new GitRepo();
        repo.Write("typedbsl.json", PublishManifest);
        repo.Write("src/Zod.tbsl", PublishModule);
        repo.Commit();
        var registry = Path.Combine(repo.Root, "registry");
        var outPath = Path.Combine(registry, "packages", "zod-1c.json");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = PackageCommand.Execute(
            new[]
            {
                "publish", "--project", repo.Root, "--version", "0.5.0",
                "--out", outPath, "--registry", registry,
            },
            stdout, stderr, Path.Combine(repo.Root, "cache"));

        Assert.Equal(PackageCommand.ExitOk, code);
        Assert.True(File.Exists(outPath));
        Assert.Contains("zod-1c", stdout.ToString());
        Assert.Equal("0.5.0", Assert.Single(PackageEntry.Load(outPath).Versions.Keys));
    }

    [Fact]
    public void Publish_Fails_When_Version_Is_Published_With_Other_Content()
    {
        // Версии в каталоге неизменяемы: та же версия с другим содержимым — ошибка
        // «опубликуйте новую версию», а не молчаливая перезапись записи.
        using var repo = new GitRepo();
        repo.Write("typedbsl.json", PublishManifest);
        repo.Write("src/Zod.tbsl", PublishModule);
        repo.Commit();

        // Каталог — вне репозитория пакета: иначе неотслеживаемый файл записи
        // сделал бы рабочую копию пакета «грязной» (EnsureCommitted).
        var registry = Path.Combine(Path.GetTempPath(),
            "typedbsl-pkg-cli-reg-" + Guid.NewGuid().ToString("N"));
        var entryPath = Path.Combine(registry, "packages", "zod-1c.json");
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(entryPath)!);
            File.WriteAllText(entryPath, """
            { "name": "zod-1c", "description": "", "repository": "https://github.com/zerobig/zod-1c",
              "versions": { "0.5.0": {
                "commit": "0000000000000000000000000000000000000000",
                "contentHash": "sha256:0000000000000000000000000000000000000000000000000000000000000000" } } }
            """);

            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var code = PackageCommand.Execute(
                new[] { "publish", "--project", repo.Root, "--version", "0.5.0", "--registry", registry },
                stdout, stderr, Path.Combine(repo.Root, "cache"));

            Assert.Equal(PackageCommand.ExitError, code);
            Assert.Equal("", stdout.ToString().Trim());
            Assert.Contains("уже опубликована", stderr.ToString());
            Assert.Contains("Опубликуйте новую версию", stderr.ToString());
        }
        finally
        {
            try { Directory.Delete(registry, recursive: true); } catch { }
        }
    }
}
