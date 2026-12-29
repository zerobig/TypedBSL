using System.Diagnostics;
using TypedBsl.Compiler.Packages;
using TypedBsl.Packages;
using Xunit;

/// <summary>
/// <c>package publish</c>: запись каталога собирается по коммиту и
/// закоммиченным файлам (<c>git ls-files</c>), а не по рабочей копии. Git —
/// локальный временный репозиторий, сеть не нужна.
/// </summary>
public class PackagePublisherTests
{
    private sealed class GitRepo : IDisposable
    {
        public string Root { get; }

        /// <summary>Каталог пакета внутри репозитория — как <c>zod-1c/typedbsl</c>.</summary>
        public string PackageDir => Path.Combine(Root, "typedbsl");

        public GitRepo()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-publish-" + Guid.NewGuid().ToString("N"));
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

        public string Write(string relative, string content)
        {
            var full = Path.Combine(PackageDir, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Commit(string message = "пакет")
        {
            Git("add", "-A");
            Git("commit", "-q", "-m", message);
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

    private const string Manifest = """
    {
      "version": 2,
      "name": "zod-1c",
      "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ]
    }
    """;

    private const string Module = """
    Функция Проверить() Экспорт
        Возврат Истина;
    КонецФункции
    """;

    private static GitRepo Repo()
    {
        var repo = new GitRepo();
        repo.Write("typedbsl.json", Manifest);
        repo.Write("src/Zod.tbsl", Module);
        return repo;
    }

    [Fact]
    public void Publish_Builds_Entry_From_Commit_And_Committed_Files()
    {
        using var repo = Repo();
        repo.Commit();
        var commit = repo.Head();

        var entry = new PackagePublisher().Publish(new PublishOptions
        {
            PackageDirectory = repo.PackageDir,
            Version = "0.5.0",
        });

        Assert.Equal("zod-1c", entry.Name);
        Assert.Equal("https://github.com/zerobig/zod-1c", entry.Repository);
        var version = Assert.Single(entry.Versions);
        Assert.Equal("0.5.0", version.Key);
        Assert.Equal(commit, version.Value.Commit);
        Assert.Equal("typedbsl", version.Value.Path);
        Assert.Equal(ContentHash.Compute(repo.PackageDir), version.Value.ContentHash);
        Assert.Equal(2, version.Value.Files);
        Assert.True(version.Value.Size > 0);
    }

    [Fact]
    public void Publish_Takes_Version_From_Tag_On_Head()
    {
        using var repo = Repo();
        repo.Commit();
        repo.Git("tag", "v0.5.0");

        var entry = new PackagePublisher().Publish(new PublishOptions
        {
            PackageDirectory = repo.PackageDir,
        });

        Assert.Equal("0.5.0", Assert.Single(entry.Versions).Key);
    }

    [Fact]
    public void Publish_Without_Version_And_Tag_Is_Error()
    {
        using var repo = Repo();
        repo.Commit();

        var error = Assert.Throws<PackageException>(
            () => new PackagePublisher().Publish(new PublishOptions { PackageDirectory = repo.PackageDir }));

        Assert.Contains("--version", error.Message);
    }

    [Fact]
    public void Publish_Fails_On_Uncommitted_Changes()
    {
        using var repo = Repo();
        repo.Commit();
        repo.Write("src/Zod.tbsl", Module + "\n// правка не закоммичена\n");

        var error = Assert.Throws<PackageException>(() => new PackagePublisher().Publish(new PublishOptions
        {
            PackageDirectory = repo.PackageDir,
            Version = "0.5.0",
        }));

        Assert.Contains("незакоммиченные изменения", error.Message);
    }

    [Fact]
    public void Publish_Fails_When_Module_Does_Not_Parse()
    {
        using var repo = new GitRepo();
        repo.Write("typedbsl.json", Manifest);
        repo.Write("src/Zod.tbsl", "Функция Сломанная( Экспорт\n");
        repo.Commit();

        var error = Assert.Throws<PackageException>(() => new PackagePublisher().Publish(new PublishOptions
        {
            PackageDirectory = repo.PackageDir,
            Version = "0.5.0",
        }));

        Assert.Contains("Zod", error.Message);
        Assert.Contains("ошибка разбора", error.Message);
    }

    [Fact]
    public void Publish_Requires_Name_In_Manifest()
    {
        using var repo = new GitRepo();
        repo.Write("typedbsl.json", """{ "version": 2, "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }""");
        repo.Write("src/Zod.tbsl", Module);
        repo.Commit();

        var error = Assert.Throws<PackageException>(() => new PackagePublisher().Publish(new PublishOptions
        {
            PackageDirectory = repo.PackageDir,
            Version = "0.5.0",
        }));

        Assert.Contains("name", error.Message);
    }

    [Fact]
    public void Published_Version_With_Other_Content_Is_Error()
    {
        using var repo = Repo();
        repo.Commit();

        var existing = new PackageEntry
        {
            Name = "zod-1c",
            Repository = "https://github.com/zerobig/zod-1c",
            Versions =
            {
                ["0.5.0"] = new PackageVersionEntry
                {
                    Commit = "старый-коммит",
                    Path = "typedbsl",
                    ContentHash = "sha256:old",
                },
            },
        };

        var error = Assert.Throws<PackageException>(() => new PackagePublisher().Publish(new PublishOptions
        {
            PackageDirectory = repo.PackageDir,
            Version = "0.5.0",
            Existing = existing,
        }));

        Assert.Contains("уже опубликована", error.Message);
        Assert.Contains("новую версию", error.Message);
    }

    [Fact]
    public void Publish_Is_Idempotent_For_Same_Content()
    {
        using var repo = Repo();
        repo.Commit();

        var first = new PackagePublisher().Publish(new PublishOptions
        {
            PackageDirectory = repo.PackageDir,
            Version = "0.5.0",
        });
        var second = new PackagePublisher().Publish(new PublishOptions
        {
            PackageDirectory = repo.PackageDir,
            Version = "0.5.0",
            Existing = first,
        });

        var version = Assert.Single(second.Versions);
        Assert.Equal("0.5.0", version.Key);
        Assert.Equal(first.Versions["0.5.0"].ContentHash, version.Value.ContentHash);
    }

    [Fact]
    public void New_Version_Is_Added_To_Existing_Entry_In_SemVer_Order()
    {
        using var repo = Repo();
        repo.Commit();

        var existing = new PackageEntry
        {
            Name = "zod-1c",
            Description = "Zod-подобная валидация схем",
            Repository = "https://github.com/zerobig/zod-1c",
            Versions =
            {
                ["1.0.0"] = new PackageVersionEntry { Commit = "old", Path = "typedbsl", ContentHash = "sha256:old" },
            },
        };

        var entry = new PackagePublisher().Publish(new PublishOptions
        {
            PackageDirectory = repo.PackageDir,
            Version = "0.5.0",
            Existing = existing,
        });

        Assert.Equal(new[] { "0.5.0", "1.0.0" }, entry.Versions.Keys.ToArray());
        Assert.Equal("Zod-подобная валидация схем", entry.Description);
    }
}
