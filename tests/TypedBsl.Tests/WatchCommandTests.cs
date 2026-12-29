using TypedBsl.Cli;
using Xunit;

/// <summary>
/// P5-47: <c>typedbsl watch</c> — пересборка проекта при изменении файлов.
/// Таймеров здесь нет: <see cref="WatchSession.Tick"/> детерминированно
/// проверяет штампы входов и, если они изменились, пересобирает проект.
/// </summary>
public class WatchCommandTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }
        public string OutDir { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-watch-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            OutDir = Path.Combine(Root, "out");
            File.WriteAllText(ManifestPath, """
            { "version": 1, "name": "watch-test", "modules": [
                { "file": "A.tbsl", "name": "A", "kind": "server-common" },
                { "file": "B.tbsl", "name": "B", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(Root, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 1; КонецФункции");
            File.WriteAllText(Path.Combine(Root, "B.tbsl"),
                "Функция B1(): Число Экспорт Возврат 2; КонецФункции");
        }

        public string Out(string relative) => Path.Combine(OutDir, relative);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static (WatchSession Session, StringWriter Out, StringWriter Err) Start(TempProject p)
    {
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var session = new WatchSession(p.ManifestPath, p.OutDir, strict: false, lint: false, stdout, stderr);
        return (session, stdout, stderr);
    }

    [Fact]
    public void First_Tick_Builds_Project()
    {
        using var p = new TempProject();
        var (session, stdout, _) = Start(p);

        var code = session.Tick();

        Assert.Equal(0, code);
        Assert.True(File.Exists(p.Out("A.bsl")));
        Assert.True(File.Exists(p.Out("B.bsl")));
        Assert.Contains("Функция A1()", File.ReadAllText(p.Out("A.bsl")));
        Assert.Contains("обновлено модулей — 2", stdout.ToString());
    }

    [Fact]
    public void Tick_Without_Changes_Is_Silent()
    {
        using var p = new TempProject();
        var (session, stdout, stderr) = Start(p);
        session.Tick();
        var outAfterFirst = stdout.ToString();
        var errAfterFirst = stderr.ToString();

        var code = session.Tick();

        Assert.Equal(0, code);
        Assert.Equal(outAfterFirst, stdout.ToString());
        Assert.Equal(errAfterFirst, stderr.ToString());
    }

    [Fact]
    public void Changed_Module_Rebuilds_Only_It()
    {
        using var p = new TempProject();
        var (session, stdout, _) = Start(p);
        session.Tick();
        var bTime = File.GetLastWriteTimeUtc(p.Out("B.bsl"));

        File.WriteAllText(Path.Combine(p.Root, "A.tbsl"),
            "Функция A1(): Число Экспорт Возврат 42; КонецФункции");
        File.SetLastWriteTimeUtc(Path.Combine(p.Root, "A.tbsl"), DateTime.UtcNow.AddSeconds(5));
        var before = stdout.ToString();

        var code = session.Tick();

        Assert.Equal(0, code);
        Assert.Contains("Возврат 42", File.ReadAllText(p.Out("A.bsl")));
        Assert.Equal(bTime, File.GetLastWriteTimeUtc(p.Out("B.bsl")));   // не переписывался
        var added = stdout.ToString()[before.Length..];
        Assert.Contains("обновлено модулей — 1", added);
    }

    [Fact]
    public void Compile_Error_Keeps_Files_And_Returns_Error()
    {
        // strict: несовместимость типов — ошибка (в обычном режиме это warning).
        using var p = new TempProject();
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var session = new WatchSession(
            p.ManifestPath, p.OutDir, strict: true, lint: false, stdout, stderr);
        session.Tick();
        var previous = File.ReadAllText(p.Out("A.bsl"));

        File.WriteAllText(Path.Combine(p.Root, "A.tbsl"),
            "Функция A1(): Число Экспорт Возврат \"нет\"; КонецФункции");
        File.SetLastWriteTimeUtc(Path.Combine(p.Root, "A.tbsl"), DateTime.UtcNow.AddSeconds(5));

        var code = session.Tick();

        Assert.Equal(1, code);
        Assert.Equal(previous, File.ReadAllText(p.Out("A.bsl")));   // файлы не тронуты
        Assert.Contains("Сборка не удалась", stderr.ToString());
    }

    [Fact]
    public void Manifest_Change_Rebuilds_Project()
    {
        using var p = new TempProject();
        var (session, _, _) = Start(p);
        session.Tick();

        File.WriteAllText(Path.Combine(p.Root, "C.tbsl"),
            "Функция C1(): Число Экспорт Возврат 3; КонецФункции");
        File.WriteAllText(p.ManifestPath, """
        { "version": 1, "name": "watch-test", "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" },
            { "file": "B.tbsl", "name": "B", "kind": "server-common" },
            { "file": "C.tbsl", "name": "C", "kind": "server-common" }
        ] }
        """);
        File.SetLastWriteTimeUtc(p.ManifestPath, DateTime.UtcNow.AddSeconds(5));

        var code = session.Tick();

        Assert.Equal(0, code);
        Assert.True(File.Exists(p.Out("C.bsl")));
    }

    [Fact]
    public void Watch_Arguments_Are_Parsed()
    {
        var parsed = ArgumentParser.Parse(new[]
        {
            "watch", "--project", "proj", "--out-dir", "out", "--strict", "--lint",
        });

        Assert.Null(parsed.Error);
        Assert.True(parsed.Watch);
        Assert.Equal("proj", parsed.ProjectPath);
        Assert.Equal("out", parsed.OutputDir);
        Assert.True(parsed.Strict);
        Assert.True(parsed.Lint);
    }

    [Fact]
    public void Watch_Requires_Project_And_OutDir()
    {
        var noProject = WatchCommand.Validate(ArgumentParser.Parse(new[] { "watch", "--out-dir", "out" }));
        Assert.NotNull(noProject);
        Assert.Contains("--project", noProject);

        var noOutDir = WatchCommand.Validate(ArgumentParser.Parse(new[] { "watch", "--project", "proj" }));
        Assert.NotNull(noOutDir);
        Assert.Contains("--out-dir", noOutDir);

        var ok = WatchCommand.Validate(ArgumentParser.Parse(new[]
        {
            "watch", "--project", "proj", "--out-dir", "out",
        }));
        Assert.Null(ok);
    }
}
