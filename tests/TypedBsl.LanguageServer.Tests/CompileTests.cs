using TypedBsl.LanguageServer;
using TypedBsl.LanguageServer.Tests;
using Xunit;

/// <summary>
/// Кастомный запрос <c>typedbsl/compile</c> — «TypedBSL: показать
/// сгенерированный BSL» в редакторе. Компиляция тем же кодом, что у CLI:
/// модуль проекта — <c>ProjectPipeline</c> (символы проекта, диспетчер лямбд),
/// одиночный файл — <c>CompilationPipeline</c> (как <c>typedbsl Модуль.tbsl</c>).
/// </summary>
public class CompileTests
{
    private sealed class TempDir : IDisposable
    {
        public string Root { get; }

        public TempDir()
        {
            Root = Path.Combine(Path.GetTempPath(), "ls-compile-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string Write(string rel, string content)
        {
            var full = Path.Combine(Root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static Task<CompileResult> CompileAsync(
        ProjectLoader loader, DocumentStore store, string path)
        => new CompileHandler(loader, store).Handle(
            new CompileParams { Uri = new Uri(path).AbsoluteUri }, CancellationToken.None);

    private const string Manifest = """
        { "version": 1, "name": "ls-compile", "modules": [
            { "file": "Модуль.tbsl", "name": "Модуль", "kind": "server-common" },
            { "file": "Потребитель.tbsl", "name": "Потребитель", "kind": "server-common" }
        ] }
        """;

    [Fact]
    public async Task Project_Module_Compiles_With_Project_Symbols()
    {
        using var d = new TempDir();
        d.Write("typedbsl.json", Manifest);
        var module = d.Write("Модуль.tbsl", """
        Функция Удвоить(Х: Число): Число Экспорт
            Возврат Х * 2;
        КонецФункции
        """);
        // Обращение к другому модулю проекта: в одиночном режиме не собралось бы.
        d.Write("Потребитель.tbsl", """
        Функция ПлюсДва(): Число Экспорт
            Возврат Модуль.Удвоить(2);
        КонецФункции
        """);

        var result = await CompileAsync(new ProjectLoader(), new DocumentStore(), module);

        Assert.Empty(result.Errors);
        Assert.True(result.FromProject);
        Assert.Equal("Модуль", result.Module);
        Assert.Contains("Функция Удвоить(Х)", result.Code);
        Assert.Contains("Возврат Х * 2;", result.Code);

        var consumer = await CompileAsync(new ProjectLoader(), new DocumentStore(),
            Path.Combine(d.Root, "Потребитель.tbsl"));
        Assert.Empty(consumer.Errors);
        Assert.Contains("Модуль.Удвоить(2)", consumer.Code);
    }

    [Fact]
    public async Task File_Outside_Project_Compiles_Single_File()
    {
        using var d = new TempDir();
        var file = d.Write("Отдельный.tbsl", """
        Функция Плюс(А: Число): Число
            Возврат А + 1;
        КонецФункции
        """);

        var result = await CompileAsync(new ProjectLoader(), new DocumentStore(), file);

        Assert.Empty(result.Errors);
        Assert.False(result.FromProject);
        Assert.False(result.Stale);
        Assert.Equal("Отдельный", result.Module);
        Assert.Contains("Функция Плюс(А)", result.Code);
    }

    [Fact]
    public async Task Compile_Error_Returns_Errors_And_No_Code()
    {
        using var d = new TempDir();
        d.Write("typedbsl.json", Manifest);
        var module = d.Write("Модуль.tbsl", """
        Процедура П() Экспорт
            Возврат 5;
        КонецПроцедуры
        """);
        d.Write("Потребитель.tbsl", """
        Функция ПлюсДва(): Число Экспорт
            Возврат 1 + 1;
        КонецФункции
        """);

        var result = await CompileAsync(new ProjectLoader(), new DocumentStore(), module);

        Assert.NotEmpty(result.Errors);
        Assert.Contains(result.Errors, e => e.StartsWith("Ошибка [return-with-value] (", StringComparison.Ordinal));
        Assert.Equal("", result.Code);
    }

    [Fact]
    public async Task Unsaved_Changes_Mark_Result_Stale()
    {
        using var d = new TempDir();
        d.Write("typedbsl.json", Manifest);
        var module = d.Write("Модуль.tbsl", """
        Функция Старая(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        d.Write("Потребитель.tbsl", """
        Функция ПлюсДва(): Число Экспорт
            Возврат Модуль.Старая() + 2;
        КонецФункции
        """);

        // В редакторе — несохранённая правка: ProjectPipeline читает файл с диска.
        var store = new DocumentStore();
        store.Set(new Uri(module), 1, """
            Функция Новая(): Число Экспорт
                Возврат 2;
            КонецФункции
            """, "Модуль");

        var result = await CompileAsync(new ProjectLoader(), store, module);

        Assert.Empty(result.Errors);
        Assert.True(result.Stale);
        Assert.Contains("Старая", result.Code);
        Assert.DoesNotContain("Новая", result.Code);
    }

    /// <summary>
    /// URI «как от VS Code» (`file:///c%3A/…`): из него `new Uri(…).LocalPath`
    /// на Windows делает `/c:/…`, и превью отвечало «Файл не найден». Строка
    /// разбирается через <c>DocumentUri</c> — как `textDocument`-запросы.
    /// </summary>
    [Fact]
    public async Task Vscode_Style_Uri_Compiles_Project_Module()
    {
        using var d = new TempDir();
        d.Write("typedbsl.json", Manifest);
        var module = d.Write("Модуль.tbsl", """
        Функция Удвоить(Х: Число): Число Экспорт
            Возврат Х * 2;
        КонецФункции
        """);
        d.Write("Потребитель.tbsl", """
        Функция ПлюсДва(): Число Экспорт
            Возврат Модуль.Удвоить(2);
        КонецФункции
        """);

        var result = await new CompileHandler(new ProjectLoader(), new DocumentStore()).Handle(
            new CompileParams { Uri = TestUri.VscodeStyle(module) }, CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal("Модуль", result.Module);
        Assert.True(result.FromProject);
        Assert.Contains("Функция Удвоить(Х)", result.Code);
    }

    [Fact]
    public async Task External_Declaration_Has_No_Bsl()
    {
        using var d = new TempDir();
        d.Write("typedbsl.json", """
            { "version": 1, "name": "ls-compile", "modules": [
                { "file": "Модуль.tbsl", "name": "Модуль", "kind": "server-common" },
                { "file": "extern/Легаси.d.tbsl", "name": "Легаси", "external": true }
            ] }
            """);
        d.Write("Модуль.tbsl", """
        Функция Удвоить(Х: Число): Число Экспорт
            Возврат Х * 2;
        КонецФункции
        """);
        var declaration = d.Write("extern/Легаси.d.tbsl", """
        Функция ЛегасиФункция(А: Число): Число Экспорт
        КонецФункции
        """);

        var result = await CompileAsync(new ProjectLoader(), new DocumentStore(), declaration);

        Assert.Empty(result.Errors);
        Assert.True(result.FromProject);
        Assert.Equal("", result.Code);
    }
}
