using TypedBsl.LanguageServer;
using Xunit;

/// <summary>
/// Кастомный запрос <c>typedbsl/project/init</c> — кнопка «TypedBSL:
/// инициализировать проект» в VS Code (тот же <c>ProjectInitializer</c>, что у
/// <c>typedbsl --init</c>).
/// </summary>
public class ProjectInitTests
{
    private sealed class TempDir : IDisposable
    {
        public string Root { get; }

        public TempDir()
        {
            Root = Path.Combine(Path.GetTempPath(), "ls-init-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Init_Creates_Manifest_And_Is_Idempotent()
    {
        using var d = new TempDir();
        File.WriteAllText(Path.Combine(d.Root, "Модуль.tbsl"), """
        // typedbsl --module-type=server-common --module-name=Модуль
        Процедура П() Экспорт
        КонецПроцедуры
        """);
        var handler = new ProjectInitHandler(new ProjectLoader());

        var first = await handler.Handle(
            new ProjectInitParams { Directory = d.Root }, CancellationToken.None);

        Assert.True(first.Created);
        Assert.Empty(first.Warnings);
        Assert.Equal(new[] { "Модуль.tbsl" }, first.Added);
        Assert.Equal(1, first.Modules);
        Assert.Equal(Path.Combine(Path.GetFullPath(d.Root), "typedbsl.json"), first.Manifest);
        Assert.True(File.Exists(first.Manifest));
        Assert.Contains("\"Модуль.tbsl\"", File.ReadAllText(first.Manifest));

        // Повторный вызов ничего не добавляет (merge по file).
        var second = await handler.Handle(
            new ProjectInitParams { Directory = d.Root }, CancellationToken.None);
        Assert.False(second.Created);
        Assert.Empty(second.Added);
        Assert.Equal(1, second.Modules);
    }

    [Fact]
    public async Task Init_Empty_Directory_Creates_Manifest_Without_Modules()
    {
        using var d = new TempDir();
        var handler = new ProjectInitHandler(new ProjectLoader());

        var result = await handler.Handle(
            new ProjectInitParams { Directory = d.Root }, CancellationToken.None);

        Assert.True(result.Created);
        Assert.Empty(result.Added);
        Assert.Equal(0, result.Modules);
        Assert.Empty(result.Warnings);
        Assert.True(File.Exists(result.Manifest));
    }

    [Fact]
    public async Task Init_Broken_Manifest_Is_Warning_Not_Crash()
    {
        using var d = new TempDir();
        File.WriteAllText(Path.Combine(d.Root, "typedbsl.json"), "{ не json");
        var handler = new ProjectInitHandler(new ProjectLoader());

        var result = await handler.Handle(
            new ProjectInitParams { Directory = d.Root }, CancellationToken.None);

        Assert.NotEmpty(result.Warnings);
        Assert.Equal(0, result.Modules);
    }

    [Fact]
    public async Task Init_Without_Directory_Is_Warning()
    {
        var handler = new ProjectInitHandler(new ProjectLoader());

        var result = await handler.Handle(
            new ProjectInitParams { Directory = "" }, CancellationToken.None);

        Assert.NotEmpty(result.Warnings);
        Assert.False(result.Created);
    }
}
