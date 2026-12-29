using TypedBsl.LanguageServer;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Экспорт внешней декларации из редактора: <c>typedbsl/project/export</c> —
/// <c>.d.tbsl</c> строится тем же генератором, что у <c>typedbsl --gen-extern</c>,
/// в проекте кладётся в <c>extern/</c> и прописывается в <c>typedbsl.json</c>.
/// </summary>
public class ProjectExportTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }
        public string ModulePath { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "ls-export-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            ModulePath = Path.GetFullPath(Path.Combine(Root, "Модуль.tbsl"));
            File.WriteAllText(ManifestPath, """
            { "version": 1, "name": "ls-export", "modules": [
                { "file": "Модуль.tbsl", "kind": "server-common", "name": "Модуль" }
            ] }
            """);
            File.WriteAllText(ModulePath, """
            Рекорд Точка(X: Число) Экспорт
            КонецРекорда

            Функция Удвоить(А: Число): Число Экспорт
                Возврат А * 2;
            КонецФункции

            Функция Скрытая(): Число
                Возврат 1;
            КонецФункции
            """);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static string UriOf(string path) => new Uri(path).ToString();

    [Fact]
    public async Task Export_Writes_Declaration_And_Registers_In_Manifest()
    {
        using var p = new TempProject();
        var handler = new ProjectExportHandler(new ProjectLoader(), new DocumentStore());

        var result = await handler.Handle(
            new ProjectExportParams { Uri = UriOf(p.ModulePath) }, CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal("Модуль", result.Module);
        var expectedFile = Path.GetFullPath(Path.Combine(p.Root, "extern", "Модуль.d.tbsl"));
        Assert.Equal(expectedFile, result.File);
        Assert.Equal(p.ManifestPath, result.Manifest);

        var declaration = File.ReadAllText(expectedFile);
        // Только экспортное: типы — из AST исходника, тела не переносятся.
        Assert.Contains("// Внешняя декларация общего модуля Модуль.", declaration);
        Assert.Contains("Рекорд Точка(X: Число) Экспорт;", declaration);
        Assert.Contains("Функция Удвоить(А: Число): Число Экспорт", declaration);
        Assert.DoesNotContain("Скрытая", declaration);

        // Модуль самого проекта уже объявлен в манифесте: декларация — его
        // контракт, поэтому в манифест не прописывается (предупреждение).
        Assert.False(result.Registered);
        Assert.False(result.Overwritten);
        Assert.Contains(result.Warnings, w => w.Contains("в typedbsl.json не прописана"));
        var manifest = File.ReadAllText(p.ManifestPath);
        Assert.DoesNotContain("extern/Модуль.d.tbsl", manifest);
    }

    /// <summary>
    /// URI «как от VS Code» (`file:///c%3A/…`): из него `new Uri(…).LocalPath`
    /// на Windows делает `/c:/…`, и экспорт отвечал «Файл не найден». Строка
    /// разбирается через <c>DocumentUri</c> — как `textDocument`-запросы.
    /// </summary>
    [Fact]
    public async Task Export_Accepts_Vscode_Style_Uri()
    {
        using var p = new TempProject();
        var handler = new ProjectExportHandler(new ProjectLoader(), new DocumentStore());

        var result = await handler.Handle(
            new ProjectExportParams { Uri = TestUri.VscodeStyle(p.ModulePath) },
            CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal("Модуль", result.Module);
        Assert.True(File.Exists(result.File));
    }

    [Fact]
    public async Task Export_Registers_Declaration_For_File_Outside_Manifest()
    {
        using var p = new TempProject();
        // Файл в каталоге проекта, но в манифесте его нет: декларация
        // прописывается внешней (external: true), как `--gen-extern --project`.
        var extraPath = Path.Combine(p.Root, "Доп.tbsl");
        File.WriteAllText(extraPath, """
        Функция Привет(): Строка Экспорт
            Возврат "привет";
        КонецФункции
        """);
        var handler = new ProjectExportHandler(new ProjectLoader(), new DocumentStore());

        var result = await handler.Handle(
            new ProjectExportParams { Uri = UriOf(extraPath) }, CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal("Доп", result.Module);
        Assert.Equal(Path.GetFullPath(Path.Combine(p.Root, "extern", "Доп.d.tbsl")), result.File);
        Assert.True(result.Registered);
        Assert.Contains("Функция Привет(): Строка Экспорт", File.ReadAllText(result.File));

        var manifest = File.ReadAllText(p.ManifestPath);
        Assert.Contains("\"file\": \"extern/Доп.d.tbsl\"", manifest);
        Assert.Contains("\"external\": true", manifest);
    }

    [Fact]
    public async Task Export_Is_Idempotent()
    {
        using var p = new TempProject();
        var handler = new ProjectExportHandler(new ProjectLoader(), new DocumentStore());

        await handler.Handle(new ProjectExportParams { Uri = UriOf(p.ModulePath) }, CancellationToken.None);
        var second = await handler.Handle(
            new ProjectExportParams { Uri = UriOf(p.ModulePath) }, CancellationToken.None);

        Assert.Empty(second.Errors);
        // Файл перезаписан, манифест не изменился (запись уже была).
        Assert.False(second.Registered);
        Assert.True(second.Overwritten);
        var manifest = File.ReadAllText(p.ManifestPath);
        Assert.DoesNotContain("extern/Модуль.d.tbsl", manifest);
    }

    [Fact]
    public async Task Export_Uses_Editor_Text_When_Document_Is_Open()
    {
        using var p = new TempProject();
        // В редакторе функция добавлена, но на диск ещё не сохранена.
        var documents = new DocumentStore();
        documents.Set(new Uri(p.ModulePath), 1, """
        Функция Новая(А: Число): Число Экспорт
            Возврат А;
        КонецФункции
        """, "Модуль");
        var handler = new ProjectExportHandler(new ProjectLoader(), documents);

        var result = await handler.Handle(
            new ProjectExportParams { Uri = UriOf(p.ModulePath) }, CancellationToken.None);

        Assert.Empty(result.Errors);
        var declaration = File.ReadAllText(result.File);
        Assert.Contains("Функция Новая(А: Число): Число Экспорт", declaration);
        Assert.DoesNotContain("Удвоить", declaration);
    }

    [Fact]
    public async Task Export_Outside_Project_Writes_Next_To_Module()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ls-export-single-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var modulePath = Path.Combine(dir, "Утилиты.tbsl");
            File.WriteAllText(modulePath, """
            Функция Плюс(А: Число, Б: Число): Число Экспорт
                Возврат А + Б;
            КонецФункции
            """);

            var handler = new ProjectExportHandler(new ProjectLoader(), new DocumentStore());
            var result = await handler.Handle(
                new ProjectExportParams { Uri = UriOf(modulePath) }, CancellationToken.None);

            Assert.Empty(result.Errors);
            Assert.Equal("Утилиты", result.Module);
            // Вне проекта — рядом с модулем, без манифеста.
            var expected = Path.GetFullPath(Path.Combine(dir, "Утилиты.d.tbsl"));
            Assert.Equal(expected, result.File);
            Assert.Equal("", result.Manifest);
            Assert.False(result.Registered);
            Assert.Contains("Функция Плюс(А: Число, Б: Число): Число Экспорт", File.ReadAllText(expected));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Export_Of_External_Declaration_Reports_Error()
    {
        using var p = new TempProject();
        var declaration = Path.Combine(p.Root, "extern", "Модуль.d.tbsl");
        Directory.CreateDirectory(Path.GetDirectoryName(declaration)!);
        File.WriteAllText(declaration, "// Внешняя декларация общего модуля Модуль.");

        var handler = new ProjectExportHandler(new ProjectLoader(), new DocumentStore());
        var result = await handler.Handle(
            new ProjectExportParams { Uri = UriOf(declaration) }, CancellationToken.None);

        Assert.Equal("", result.File);
        Assert.Contains(result.Errors, e => e.Contains("уже внешняя декларация"));
    }
}
