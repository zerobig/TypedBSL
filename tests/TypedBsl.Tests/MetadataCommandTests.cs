using TypedBsl.Cli;
using Xunit;

/// <summary>
/// Контракт команды <c>typedbsl metadata</c> (PKG-7h): разбор аргументов, коды
/// выхода (0 — успех, 1 — ошибка, 2 — ошибка аргументов) и текст подсказок.
/// Работа с файлами проверяется в <see cref="MetadataScaffolderTests"/>, здесь —
/// то, что видит человек в терминале.
/// </summary>
public class MetadataCommandTests
{
    private sealed class Env : IDisposable
    {
        public string Project { get; }

        public Env()
        {
            Project = Path.Combine(Path.GetTempPath(), "typedbsl-cli-meta-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Project);
        }

        public (int Code, string Out, string Err) Run(params string[] args)
        {
            var all = new List<string>(args) { "--project", Project };
            var stdout = new StringWriter();
            var stderr = new StringWriter();
            var code = MetadataCommand.Execute(all.ToArray(), stdout, stderr);
            return (code, stdout.ToString().Replace("\r\n", "\n"), stderr.ToString().Replace("\r\n", "\n"));
        }

        public void Manifest(string json)
            => File.WriteAllText(Path.Combine(Project, "typedbsl.json"), json);

        public void Dispose()
        {
            try { Directory.Delete(Project, recursive: true); } catch { }
        }
    }

    private const string ManifestV3 = """{ "version": 3, "name": "zod-1c", "modules": [] }""";

    [Fact]
    public void Add_Creates_Object_And_Prints_What_Happened()
    {
        using var env = new Env();
        env.Manifest("""{ "version": 2, "name": "zod-1c", "modules": [] }""");

        var (code, stdout, stderr) = env.Run(
            "add", "catalog", "ЗдНастройки", "--attr", "АдресСервиса: Строка(200)");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains("Создан Catalog.ЗдНастройки → metadata/Catalogs/Справочник.ЗдНастройки.xml", stdout);
        Assert.Contains("Реквизиты: АдресСервиса: Строка(200)", stdout);
        Assert.Contains("provides.metadata = \"metadata\"", stdout);
        // Подсказка «что дальше» ведёт на существующую команду сборки проекта.
        Assert.Contains("typedbsl --project typedbsl.json --out-dir out", stdout);
        Assert.True(File.Exists(
            Path.Combine(env.Project, "metadata", "Catalogs", "Справочник.ЗдНастройки.xml")));
    }

    [Fact]
    public void Add_Accepts_Russian_Kind_Name()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, stdout, _) = env.Run("add", "Справочник", "ЗдНастройки");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("Создан Catalog.ЗдНастройки", stdout);
    }

    [Fact]
    public void Add_Repeated_Reports_Already_Exists()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (code, stdout, _) = env.Run("add", "catalog", "ЗдНастройки");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("уже есть во вкладе", stdout);
        Assert.Contains("файл не изменён", stdout);
    }

    [Fact]
    public void Add_Enum_With_Values_Prints_Values()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, stdout, _) = env.Run(
            "add", "enum", "Зд_ВидыОбработки", "--value", "Чтение", "--value", "Запись");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("Значения: Чтение, Запись", stdout);
    }

    // ───────────── ошибки аргументов (код 2) ─────────────

    [Fact]
    public void Add_Without_Name_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run("add", "catalog");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("укажите вид и имя объекта", stderr);
    }

    [Fact]
    public void Add_Unknown_Kind_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run("add", "spravochnik", "ЗдНастройки");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("неизвестный вид 'spravochnik'", stderr);
    }

    [Fact]
    public void Value_Is_Rejected_For_Non_Enum()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run("add", "catalog", "ЗдНастройки", "--value", "Чтение");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("--value применимо только к перечислению", stderr);
    }

    [Fact]
    public void Unknown_Verb_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run("del");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("неизвестная команда 'del'", stderr);
    }

    [Fact]
    public void Help_Is_Printed_With_Zero_Exit_Code()
    {
        using var env = new Env();

        var (code, stdout, _) = env.Run("--help");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("typedbsl metadata", stdout);
        Assert.Contains("add <вид> <Имя>", stdout);
    }

    // ───────────── ошибки выполнения (код 1) ─────────────

    [Fact]
    public void Add_Unknown_Attribute_Type_Is_Runtime_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run(
            "add", "catalog", "ЗдНастройки", "--attr", "АдресСервиса: Строка(abc)");

        Assert.Equal(MetadataCommand.ExitError, code);
        Assert.Contains("не распознан", stderr);
    }

    [Fact]
    public void List_Without_Manifest_Is_Runtime_Error()
    {
        using var env = new Env();

        var (code, _, stderr) = env.Run("list");

        Assert.Equal(MetadataCommand.ExitError, code);
        Assert.Contains("Манифест не найден", stderr);
    }

    // ───────────── list ─────────────

    [Fact]
    public void List_Shows_Objects_Of_Contribution()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки", "--attr", "АдресСервиса: Строка(200)");

        var (code, stdout, _) = env.Run("list");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("Вклад метаданных: metadata (объектов: 1)", stdout);
        Assert.Contains("Catalog.ЗдНастройки", stdout);
        Assert.Contains("Реквизиты: АдресСервиса: Строка", stdout);
        // Файл объекта в выводе: видно, что править руками.
        Assert.Contains("metadata/Catalogs/Справочник.ЗдНастройки.xml", stdout);
    }

    [Fact]
    public void List_Without_Declared_Contribution_Explains_How_To_Start()
    {
        using var env = new Env();
        env.Manifest("""{ "version": 2, "name": "zod-1c", "modules": [] }""");

        var (code, stdout, _) = env.Run("list");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("не объявлен", stdout);
        Assert.Contains("typedbsl metadata add catalog", stdout);
    }
}
