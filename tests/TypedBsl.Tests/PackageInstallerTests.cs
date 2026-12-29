using System.IO.Compression;
using TypedBsl.Compiler.Packages;
using TypedBsl.Packages;
using Xunit;

/// <summary>
/// Установка пакетов без сети: локальный каталог + zip-фикстура через
/// <see cref="IPackageArchiveSource"/>. Проверяются lock, идемпотентность,
/// <c>contentHash</c>, <c>--offline</c>, <c>--locked</c> и выбор версии.
/// </summary>
public class PackageInstallerTests
{
    private sealed class Env : IDisposable
    {
        public string Root { get; }
        public string Project => Path.Combine(Root, "project");
        public string Registry => Path.Combine(Root, "registry");
        public string Archives => Path.Combine(Root, "archives");
        private readonly string _work;
        private readonly string _cache;

        public Env()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-install-" + Guid.NewGuid().ToString("N"));
            _work = Path.Combine(Root, "work");
            _cache = Path.Combine(_work, "cache");
            Directory.CreateDirectory(Project);
            Directory.CreateDirectory(Registry);
            Directory.CreateDirectory(Archives);
        }

        public PackageInstaller Installer(bool offline = false)
            => new(
                new RegistryClient(new RegistryOptions
                {
                    Registry = Registry,
                    CacheDirectory = _cache,
                    Offline = offline,
                }),
                new LocalArchiveSource(Archives));

        /// <summary>Манифест проекта-потребителя: <c>{ "zod-1c": "^0.5.0" }</c> → <c>"zod-1c": "^0.5.0"</c>.</summary>
        public void Manifest(string dependencies)
            => File.WriteAllText(
                Path.Combine(Project, "typedbsl.json"),
                $$"""{ "version": 2, "name": "app", "dependencies": { {{dependencies}} }, "modules": [] }""");

        /// <summary>
        /// Пакет в каталоге и zip-архив к нему (корень <c>&lt;repo&gt;-&lt;commit&gt;/</c>,
        /// как отдаёт codeload GitHub). Возвращает <c>contentHash</c> поддерева пакета.
        /// </summary>
        public string AddPackage(
            string name, string version, string commit, string? path = "typedbsl")
        {
            var sourceDir = Path.Combine(_work, "src", name, commit);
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
            {
                File.Copy(file, Path.Combine(zipPackageDir, Path.GetFileName(file)), overwrite: true);
            }

            var archivePath = Path.Combine(Archives, "zerobig", name + "@" + commit + ".zip");
            Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
            if (File.Exists(archivePath)) File.Delete(archivePath);
            // includeBaseDirectory: true — как codeload GitHub: корень <repo>-<commit>/.
            ZipFile.CreateFromDirectory(zipRoot, archivePath, CompressionLevel.Optimal, includeBaseDirectory: true);

            RegisterVersion(name, version, hash, commit, path);
            return hash;
        }

        /// <summary>Записать версию в <c>packages/&lt;name&gt;.json</c> каталога-фикстуры.</summary>
        public void RegisterVersion(
            string name, string version, string? hash, string commit, string? path = "typedbsl")
        {
            var entryPath = Path.Combine(Registry, "packages", name + ".json");
            var entry = File.Exists(entryPath)
                ? PackageEntry.Load(entryPath)
                : new PackageEntry { Name = name, Repository = "https://github.com/zerobig/" + name };

            entry.Versions[version] = new PackageVersionEntry
            {
                Commit = commit,
                Path = path,
                ContentHash = hash,
                Size = 100,
                Files = 2,
            };
            entry.Save(entryPath);
        }

        public string PackageDir(string name, string version)
            => Path.Combine(Project, ".typedbsl", "packages", name, version);

        public LockFile? ReadLock()
        {
            var path = Path.Combine(Project, "typedbsl.lock.json");
            return File.Exists(path) ? LockFile.Load(path) : null;
        }

        /// <summary>Установка с флагами CLI: <c>--offline</c>, <c>--locked</c>, <c>--force</c>.</summary>
        public InstallResult Install(bool offline = false, bool locked = false, bool force = false)
            => Installer(offline).Install(Project, new InstallOptions
            {
                Offline = offline,
                Locked = locked,
                Force = force,
            });

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private const string ZOD = "\"zod-1c\": \"^0.5.0\"";

    [Fact]
    public void Install_Puts_Package_Into_Cache_And_Writes_Lock()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "abc123");
        env.Manifest(ZOD);

        var result = env.Install();

        Assert.Equal("zod-1c", Assert.Single(result.Changed));
        Assert.True(result.LockChanged);
        var installed = Assert.Single(result.Packages);
        Assert.Equal("0.5.0", installed.Version);
        Assert.True(installed.FromCatalog);

        var locked = env.ReadLock()!.Packages["zod-1c"];
        Assert.Equal("^0.5.0", locked.Requested);
        Assert.Equal("0.5.0", locked.Version);
        Assert.Equal("github", locked.Source.Type);
        Assert.Equal("zerobig/zod-1c", locked.Source.Repo);
        Assert.Equal("typedbsl", locked.Source.Path);
        Assert.Equal("abc123", locked.Source.Commit);
        Assert.StartsWith("sha256:", locked.ContentHash);
        Assert.True(File.Exists(Path.Combine(env.PackageDir("zod-1c", "0.5.0"), "typedbsl.json")));
        Assert.True(File.Exists(Path.Combine(env.PackageDir("zod-1c", "0.5.0"), "Zod.tbsl")));
    }

    [Fact]
    public void Install_Is_Idempotent()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "abc123");
        env.Manifest(ZOD);
        env.Install();

        var second = env.Install();

        Assert.Empty(second.Changed);
        Assert.False(second.LockChanged);
    }

    [Fact]
    public void ContentHash_Mismatch_Fails_And_Installs_Nothing()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "abc123");
        // Каталог «испортили»: хеш не от того содержимого.
        env.RegisterVersion("zod-1c", "0.5.0", "sha256:deadbeef", "abc123");
        env.Manifest(ZOD);

        var error = Assert.Throws<PackageException>(() => env.Install());

        Assert.Contains("contentHash", error.Message);
        Assert.False(Directory.Exists(env.PackageDir("zod-1c", "0.5.0")));
        Assert.Null(env.ReadLock());
    }

    [Fact]
    public void Offline_Without_Lock_Is_Error()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "abc123");
        env.Manifest(ZOD);

        var error = Assert.Throws<PackageException>(() => env.Install(offline: true));

        Assert.Contains("--offline", error.Message);
        Assert.Null(env.ReadLock());
    }

    [Fact]
    public void Offline_With_Installed_Package_Works()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "abc123");
        env.Manifest(ZOD);
        env.Install();

        var result = env.Install(offline: true);

        Assert.Empty(result.Changed);
        Assert.False(result.LockChanged);
        Assert.Equal("0.5.0", Assert.Single(result.Packages).Version);
    }

    [Fact]
    public void Offline_Fails_When_Package_Is_Not_Unpacked()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "abc123");
        env.Manifest(ZOD);
        env.Install();
        Directory.Delete(Path.Combine(env.Project, ".typedbsl"), recursive: true);

        var error = Assert.Throws<PackageException>(() => env.Install(offline: true));

        Assert.Contains("не установлен", error.Message);
        Assert.Contains("--offline", error.Message);
    }

    [Fact]
    public void Locked_Fails_When_Lock_Is_Missing()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "abc123");
        env.Manifest(ZOD);

        var error = Assert.Throws<PackageException>(
            () => env.Install(locked: true));

        Assert.Contains("typedbsl.lock.json", error.Message);
        Assert.Null(env.ReadLock());
        Assert.False(Directory.Exists(Path.Combine(env.Project, ".typedbsl")));
    }

    [Fact]
    public void Locked_Passes_When_Lock_Is_Up_To_Date()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "abc123");
        env.Manifest(ZOD);
        env.Install();

        var result = env.Install(locked: true);

        Assert.Empty(result.Changed);
        Assert.False(result.LockChanged);
    }

    [Fact]
    public void Range_Picks_Highest_Compatible_Version()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.AddPackage("zod-1c", "0.5.1", "bbb");
        env.AddPackage("zod-1c", "0.6.0", "ccc");
        env.Manifest(ZOD);

        var result = env.Install();

        Assert.Equal("0.5.1", Assert.Single(result.Packages).Version);
        Assert.Equal("bbb", env.ReadLock()!.Packages["zod-1c"].Source.Commit);
    }

    [Fact]
    public void Lock_Pins_Version_Even_When_Catalog_Has_Newer()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.Manifest(ZOD);
        env.Install();

        // В каталоге появилась новая версия — без правки манифеста lock не едет.
        env.AddPackage("zod-1c", "0.5.1", "bbb");
        var result = env.Install();

        Assert.Empty(result.Changed);
        Assert.False(result.LockChanged);
        Assert.Equal("0.5.0", Assert.Single(result.Packages).Version);
    }

    [Fact]
    public void No_Matching_Version_Is_Error()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.Manifest("\"zod-1c\": \"^1.0.0\"");

        var error = Assert.Throws<PackageException>(() => env.Install());

        Assert.Contains("нет версии пакета 'zod-1c'", error.Message);
        Assert.Contains("0.5.0", error.Message);
    }

    [Fact]
    public void Path_Dependency_Is_Not_Written_To_Lock()
    {
        using var env = new Env();
        env.Manifest("\"zod-1c\": { \"path\": \"../lib/zod-1c\" }");

        var result = env.Install();

        Assert.Empty(result.Packages);
        Assert.False(result.LockChanged);
        Assert.Null(env.ReadLock());
    }

    [Fact]
    public void Removed_Dependency_Is_Cleaned_From_Lock_And_Cache()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.AddPackage("zod-extra", "1.0.0", "xxx");
        env.Manifest(ZOD + ", \"zod-extra\": \"1.0.0\"");
        env.Install();

        env.Manifest(ZOD);
        var result = env.Install();

        Assert.True(result.LockChanged);
        Assert.Equal("zod-1c", Assert.Single(env.ReadLock()!.Packages.Keys));
        Assert.False(Directory.Exists(Path.Combine(env.Project, ".typedbsl", "packages", "zod-extra")));
        Assert.True(Directory.Exists(env.PackageDir("zod-1c", "0.5.0")));
    }

    [Fact]
    public void Force_Reinstalls_Package()
    {
        using var env = new Env();
        env.AddPackage("zod-1c", "0.5.0", "aaa");
        env.Manifest(ZOD);
        env.Install();

        var result = env.Install(force: true);

        Assert.Equal("zod-1c", Assert.Single(result.Changed));
        Assert.False(result.LockChanged);
    }
}
