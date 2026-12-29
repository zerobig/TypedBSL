using TypedBsl.Packages;
using Xunit;

/// <summary>
/// Каталог пакетов без сети: локальный каталог-фикстура (<c>--registry &lt;dir&gt;</c>,
/// env <c>TYPEDBSL_REGISTRY</c>) и кэш URL-каталога (<c>--offline</c>, TTL).
/// </summary>
public class PackageRegistryTests
{
    private sealed class Fixture : IDisposable
    {
        public string Registry { get; }
        public string Cache { get; }

        public Fixture()
        {
            var root = Path.Combine(Path.GetTempPath(), "typedbsl-registry-" + Guid.NewGuid().ToString("N"));
            Registry = Path.Combine(root, "registry");
            Cache = Path.Combine(root, "cache");
            foreach (var dir in new[] { Registry, Cache })
                Directory.CreateDirectory(dir);
        }

        public string Write(string relative, string content)
        {
            var full = Path.Combine(Registry, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public string WriteCache(string relative, string content)
        {
            var full = Path.Combine(Cache, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            try { Directory.Delete(Path.GetDirectoryName(Registry)!, recursive: true); } catch { }
        }
    }

    private const string IndexJson = """
    {
      "version": 1,
      "packages": {
        "zod-1c": {
          "latest": "0.5.0",
          "description": "Zod-подобная валидация схем для 1С",
          "repository": "https://github.com/zerobig/zod-1c"
        },
        "typedbsl-types-bsp": {
          "latest": "1.0.0",
          "description": "Декларации БСП",
          "repository": "https://github.com/zerobig/TypedBSL.types"
        }
      }
    }
    """;

    private const string ZodEntryJson = """
    {
      "name": "zod-1c",
      "description": "Zod-подобная валидация схем для 1С",
      "repository": "https://github.com/zerobig/zod-1c",
      "versions": {
        "0.5.0": {
          "commit": "3f28a59826e45e7c8f19ae59714a405c2c501eea",
          "path": "typedbsl",
          "contentHash": "sha256:abc",
          "size": 512000,
          "files": 42
        }
      }
    }
    """;

    [Fact]
    public void Index_Reads_From_Local_Directory()
    {
        using var f = new Fixture();
        f.Write("index.json", IndexJson);

        var index = new RegistryClient(new RegistryOptions { Registry = f.Registry }).GetIndex();

        Assert.Equal(1, index.Version);
        Assert.Equal(2, index.Packages.Count);
        Assert.Equal("0.5.0", index.Packages["zod-1c"].Latest);
        Assert.Equal("https://github.com/zerobig/zod-1c", index.Packages["zod-1c"].Repository);
    }

    [Fact]
    public void Package_Entry_Reads_From_Local_Directory()
    {
        using var f = new Fixture();
        f.Write("packages/zod-1c.json", ZodEntryJson);

        var entry = new RegistryClient(new RegistryOptions { Registry = f.Registry }).GetPackage("zod-1c");

        Assert.Equal("zod-1c", entry.Name);
        Assert.Equal("https://github.com/zerobig/zod-1c", entry.Repository);
        var version = Assert.Single(entry.Versions);
        Assert.Equal("0.5.0", version.Key);
        Assert.Equal("3f28a59826e45e7c8f19ae59714a405c2c501eea", version.Value.Commit);
        Assert.Equal("typedbsl", version.Value.Path);
        Assert.Equal("sha256:abc", version.Value.ContentHash);
        Assert.Equal(512000, version.Value.Size);
        Assert.Equal(42, version.Value.Files);
    }

    [Fact]
    public void Unknown_Package_Is_Error_With_Name()
    {
        using var f = new Fixture();
        f.Write("index.json", IndexJson);

        var error = Assert.Throws<PackageException>(
            () => new RegistryClient(new RegistryOptions { Registry = f.Registry }).GetPackage("nope"));

        Assert.Contains("'nope'", error.Message);
        Assert.Contains("не найден", error.Message);
    }

    [Fact]
    public void Invalid_Package_Name_Rejected_Before_Fs()
    {
        using var f = new Fixture();

        var error = Assert.Throws<PackageException>(
            () => new RegistryClient(new RegistryOptions { Registry = f.Registry }).GetPackage("../secret"));

        Assert.Contains("Недопустимое имя пакета", error.Message);
    }

    [Fact]
    public void Missing_Index_Is_Error()
    {
        using var f = new Fixture();

        var error = Assert.Throws<PackageException>(
            () => new RegistryClient(new RegistryOptions { Registry = f.Registry }).GetIndex());

        Assert.Contains("index.json", error.Message);
    }

    [Fact]
    public void Registry_From_Environment_Variable()
    {
        using var f = new Fixture();
        f.Write("index.json", IndexJson);

        var previous = Environment.GetEnvironmentVariable(RegistryOptions.RegistryEnvironmentVariable);
        try
        {
            Environment.SetEnvironmentVariable(RegistryOptions.RegistryEnvironmentVariable, f.Registry);
            Assert.Equal(2, new RegistryClient().GetIndex().Packages.Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable(RegistryOptions.RegistryEnvironmentVariable, previous);
        }
    }

    [Fact]
    public void Offline_Reads_Cached_Registry_Without_Network()
    {
        using var f = new Fixture();
        f.WriteCache("index.json", IndexJson);

        var client = new RegistryClient(new RegistryOptions
        {
            // Домен .invalid не резолвится: обращение в сеть дало бы ошибку.
            Registry = "https://example.invalid/registry/",
            CacheDirectory = f.Cache,
            Offline = true,
        });

        Assert.Equal(2, client.GetIndex().Packages.Count);
    }

    [Fact]
    public void Fresh_Cache_Is_Used_Even_Online()
    {
        using var f = new Fixture();
        f.WriteCache("packages/zod-1c.json", ZodEntryJson);

        var client = new RegistryClient(new RegistryOptions
        {
            Registry = "https://example.invalid/registry/",
            CacheDirectory = f.Cache,
            CacheTtl = TimeSpan.FromHours(24),
        });

        Assert.Equal("0.5.0", Assert.Single(client.GetPackage("zod-1c").Versions).Key);
    }

    [Fact]
    public void Offline_Without_Cache_Is_Error()
    {
        using var f = new Fixture();

        var client = new RegistryClient(new RegistryOptions
        {
            Registry = "https://example.invalid/registry/",
            CacheDirectory = f.Cache,
            Offline = true,
        });

        var error = Assert.Throws<PackageException>(() => client.GetIndex());
        Assert.Contains("--offline", error.Message);
    }

    [Fact]
    public void Local_Directory_Works_Offline()
    {
        using var f = new Fixture();
        f.Write("index.json", IndexJson);

        var client = new RegistryClient(new RegistryOptions
        {
            Registry = f.Registry,
            Offline = true,
        });

        Assert.Equal(2, client.GetIndex().Packages.Count);
    }
}
