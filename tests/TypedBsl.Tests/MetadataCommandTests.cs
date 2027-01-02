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

    // ───────────── правка существующего объекта ─────────────

    [Fact]
    public void AddAttribute_To_Existing_Object_Prints_Element()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (code, stdout, stderr) = env.Run(
            "add", "attribute", "catalog.ЗдНастройки", "Повторов", "--type", "Число(3,0)");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains("Добавлено: Attribute.Повторов у Catalog.ЗдНастройки", stdout);
    }

    [Fact]
    public void AddAttribute_Repeated_Reports_Already_Exists()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");
        env.Run("add", "attribute", "catalog.ЗдНастройки", "Повторов", "--type", "Число(3,0)");

        var (code, stdout, _) = env.Run(
            "add", "attribute", "catalog.ЗдНастройки", "Повторов", "--type", "Число(3,0)");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("Уже есть: Attribute.Повторов", stdout);
    }

    [Fact]
    public void AddTabularSection_And_TsAttribute_Build_Section_With_Columns()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (sectionCode, sectionOut, _) = env.Run(
            "add", "tabular-section", "catalog.ЗдНастройки", "Товары",
            "--attr", "Номенклатура: Строка(100)");
        var (columnCode, columnOut, _) = env.Run(
            "add", "ts-attribute", "catalog.ЗдНастройки", "Товары", "Количество", "--type", "Число(10,2)");

        Assert.Equal(MetadataCommand.ExitOk, sectionCode);
        Assert.Contains("Добавлено: TabularSection.Товары", sectionOut);
        Assert.Equal(MetadataCommand.ExitOk, columnCode);
        Assert.Contains("Добавлено: TabularSection.Товары.Количество", columnOut);
    }

    [Fact]
    public void AddAttribute_Without_Object_Qualifier_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run("add", "attribute", "ЗдНастройки", "Повторов", "--type", "Число(3,0)");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("catalog.ЗдНастройки", stderr);
    }

    [Fact]
    public void AddAttribute_Without_Type_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (code, _, stderr) = env.Run("add", "attribute", "catalog.ЗдНастройки", "Повторов");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("--type", stderr);
    }

    [Fact]
    public void AddAttribute_For_Missing_Object_Is_Error_With_Hint()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run(
            "add", "attribute", "catalog.ЗдНастройки", "Повторов", "--type", "Число(3,0)");

        Assert.Equal(MetadataCommand.ExitError, code);
        Assert.Contains("не найден", stderr);
    }

    [Fact]
    public void Remove_Deletes_Object_And_Prints_Path()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (code, stdout, stderr) = env.Run("remove", "catalog", "ЗдНастройки");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains("Удалён Catalog.ЗдНастройки → metadata/Catalogs/Справочник.ЗдНастройки.xml", stdout);
        Assert.False(File.Exists(
            Path.Combine(env.Project, "metadata", "Catalogs", "Справочник.ЗдНастройки.xml")));
    }

    [Fact]
    public void Remove_Requires_Kind_And_Name()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run("remove", "catalog");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("remove", stderr);
    }

    [Fact]
    public void Add_Constant_Takes_Value_Type_And_Prints_It()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, stdout, stderr) = env.Run(
            "add", "constant", "ЗдАдресСервиса", "--type", "Строка(200)");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains(
            "Создан Constant.ЗдАдресСервиса → metadata/Constants/Константа.ЗдАдресСервиса.xml", stdout);
        Assert.Contains("Тип значения: Строка(200)", stdout);
    }

    [Fact]
    public void Add_Session_Parameter_Accepts_Kebab_Kind_Name()
    {
        // Виды в плане команд — kebab-case (`session-parameter`), как
        // `information-register`; дефис в имени вида не значим.
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, stdout, _) = env.Run(
            "add", "session-parameter", "ЗдРежим", "--type", "Строка(50)");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("Создан SessionParameter.ЗдРежим", stdout);
    }

    [Fact]
    public void Add_Http_Service_Needs_No_Type_And_No_Attributes()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, stdout, _) = env.Run("add", "http-service", "ЗдAPI");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("Создан HTTPService.ЗдAPI", stdout);
    }

    [Fact]
    public void Add_Constant_Without_Type_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run("add", "constant", "ЗдАдресСервиса");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("--type", stderr);
    }

    [Fact]
    public void Add_Type_For_Catalog_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run("add", "catalog", "ЗдНастройки", "--type", "Строка(200)");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("--attr", stderr);
    }

    [Fact]
    public void Add_Attribute_For_Constant_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run(
            "add", "constant", "ЗдАдресСервиса", "--type", "Строка(200)", "--attr", "Адрес: Строка(200)");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("нет реквизитов", stderr);
    }

    /// <summary>
    /// Реквизит у перечисления и HTTP-сервиса — ошибка аргументов, а не «готово»:
    /// состав вида берётся из таблицы <c>MetadataKind</c>, а не из списка видов
    /// рядом с командой.
    /// </summary>
    [Fact]
    public void Add_Attribute_For_Enum_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run("add", "enum", "Зд_ВидыОбработки", "--attr", "X: Строка");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("нет реквизитов", stderr);
        Assert.Contains("значения перечисления", stderr);
        Assert.Empty(Directory.GetFiles(env.Project, "*.xml", SearchOption.AllDirectories));
    }

    [Fact]
    public void List_Shows_Dimensions_And_Resources_Of_Register()
    {
        // Состав регистра сведений — измерения, ресурсы и реквизиты. Без первых
        // двух регистр в `list` выглядел пустым, хотя платформа читает его именно
        // из Dimensions/Resources; табличных частей у регистра не бывает.
        using var env = new Env();
        env.Manifest("""{ "version": 3, "name": "zod-1c", "provides": { "metadata": "metadata" }, "modules": [] }""");
        var dir = Path.Combine(env.Project, "metadata", "InformationRegisters");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "РегистрСведений.ЗдКурсы.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
              <InformationRegister uuid="c4006927-5eba-5986-a9f8-47d8fe7398c5">
                <Properties>
                  <Name>ЗдКурсы</Name>
                </Properties>
                <ChildObjects>
                  <Dimension uuid="0d98b8c8-1604-5b52-bc5e-183a4f28c215">
                    <Properties>
                      <Name>Валюта</Name>
                      <Type><v8:Type>xs:string</v8:Type></Type>
                    </Properties>
                  </Dimension>
                  <Resource uuid="0d98b8c8-1604-5b52-bc5e-183a4f28c216">
                    <Properties>
                      <Name>Курс</Name>
                      <Type><v8:Type>xs:decimal</v8:Type></Type>
                    </Properties>
                  </Resource>
                  <Attribute uuid="0d98b8c8-1604-5b52-bc5e-183a4f28c217">
                    <Properties>
                      <Name>Комментарий</Name>
                      <Type><v8:Type>xs:string</v8:Type></Type>
                    </Properties>
                  </Attribute>
                </ChildObjects>
              </InformationRegister>
            </MetaDataObject>
            """);

        var (code, stdout, stderr) = env.Run("list");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains("Измерения: Валюта", stdout);
        Assert.Contains("Ресурсы: Курс", stdout);
        Assert.Contains("Реквизиты: Комментарий", stdout);
        Assert.DoesNotContain("Табличная часть", stdout);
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

    // ───────────── состав перечисления: значения ─────────────

    /// <summary>
    /// Значение перечисления у существующего перечисления — та же подкоманда
    /// состава, что <c>add dimension</c> у регистра: имя аргументом, типа нет.
    /// </summary>
    [Fact]
    public void Add_Enum_Value_To_Existing_Enum_Prints_Element()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "enum", "Зд_ВидыОбработки", "--value", "Чтение");

        var (code, stdout, stderr) = env.Run(
            "add", "enum-value", "enum.Зд_ВидыОбработки", "Запись");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains(
            "Добавлено: EnumValue.Запись у Enum.Зд_ВидыОбработки → " +
            "metadata/Enums/Перечисление.Зд_ВидыОбработки.xml", stdout);
    }

    [Fact]
    public void Remove_Enum_Value_From_Enum_Prints_Element()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "enum", "Зд_ВидыОбработки", "--value", "Чтение", "--value", "Запись");

        var (code, stdout, stderr) = env.Run(
            "remove", "enum-value", "enum.Зд_ВидыОбработки", "Чтение");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains("Удалено: EnumValue.Чтение у Enum.Зд_ВидыОбработки", stdout);
    }

    /// <summary>У значения перечисления нет типа — <c>--type</c> не принимается.</summary>
    [Fact]
    public void Add_Enum_Value_With_Type_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "enum", "Зд_ВидыОбработки", "--value", "Чтение");

        var (code, _, stderr) = env.Run(
            "add", "enum-value", "enum.Зд_ВидыОбработки", "Запись", "--type", "Строка(10)");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("у значения перечисления нет типа", stderr);
    }

    /// <summary>
    /// Значения перечисления у справочника — ошибка выполнения (код 1): аргументы
    /// верны, отказал состав вида.
    /// </summary>
    [Fact]
    public void Add_Enum_Value_For_Catalog_Is_Runtime_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (code, _, stderr) = env.Run(
            "add", "enum-value", "catalog.ЗдНастройки", "Чтение");

        Assert.Equal(MetadataCommand.ExitError, code);
        Assert.Contains("не бывает значений перечисления", stderr);
        Assert.Contains("Его состав: реквизиты, табличные части", stderr);
    }

    // ───────────── состав регистра: измерения и ресурсы ─────────────

    /// <summary>
    /// Регистр создаётся сразу с составом: измерения — ключ записи, ресурсы — то,
    /// что регистр накапливает. Флаги повторяемые, как <c>--attr</c>.
    /// </summary>
    [Fact]
    public void Add_Register_With_Dimensions_And_Resources_Prints_Them()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, stdout, stderr) = env.Run(
            "add", "information-register", "ЗдКурсы",
            "--dimension", "Валюта: Строка(3)", "--dimension", "Организация: Строка(100)",
            "--resource", "Курс: Число(15,4)");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains(
            "Создан InformationRegister.ЗдКурсы → metadata/InformationRegisters/РегистрСведений.ЗдКурсы.xml",
            stdout);
        Assert.Contains("Измерения: Валюта: Строка(3), Организация: Строка(100)", stdout);
        Assert.Contains("Ресурсы: Курс: Число(15,4)", stdout);
    }

    [Fact]
    public void Add_Dimension_To_Existing_Register_Prints_Element()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "information-register", "ЗдКурсы", "--resource", "Курс: Число(15,2)");

        var (code, stdout, stderr) = env.Run(
            "add", "dimension", "information-register.ЗдКурсы", "Валюта", "--type", "Строка(3)");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains(
            "Добавлено: Dimension.Валюта у InformationRegister.ЗдКурсы → " +
            "metadata/InformationRegisters/РегистрСведений.ЗдКурсы.xml", stdout);
    }

    [Fact]
    public void Add_Resource_To_Existing_Register_Prints_Element()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "information-register", "ЗдКурсы", "--dimension", "Валюта: Строка(3)");

        var (code, stdout, stderr) = env.Run(
            "add", "resource", "information-register.ЗдКурсы", "Курс", "--type", "Число(15,4)");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains("Добавлено: Resource.Курс у InformationRegister.ЗдКурсы", stdout);
    }

    [Fact]
    public void Add_Dimension_Without_Type_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "information-register", "ЗдКурсы");

        var (code, _, stderr) = env.Run(
            "add", "dimension", "information-register.ЗдКурсы", "Валюта");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("укажите тип измерения", stderr);
    }

    /// <summary>
    /// Флаг <c>--dimension</c> у вида без измерений — ошибка аргументов (код 2),
    /// файл не создаётся: спрашивать нечего.
    /// </summary>
    [Fact]
    public void Add_Dimension_Flag_For_Catalog_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);

        var (code, _, stderr) = env.Run(
            "add", "catalog", "ЗдНастройки", "--dimension", "Валюта: Строка(3)");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("у вида Справочник нет измерений", stderr);
        Assert.Contains("--dimension не применяется", stderr);
        Assert.Empty(Directory.GetFiles(env.Project, "*.xml", SearchOption.AllDirectories));
    }

    /// <summary>
    /// Подкоманда <c>add dimension</c> у справочника — ошибка выполнения (код 1):
    /// аргументы верны, отказал состав вида.
    /// </summary>
    [Fact]
    public void Add_Dimension_Subcommand_For_Catalog_Is_Runtime_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (code, _, stderr) = env.Run(
            "add", "dimension", "catalog.ЗдНастройки", "Валюта", "--type", "Строка(3)");

        Assert.Equal(MetadataCommand.ExitError, code);
        Assert.Contains("не бывает измерений", stderr);
        Assert.Contains("Его состав: реквизиты, табличные части", stderr);
    }

    // ───────────── ошибки аргументов (код 2) ─────────────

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
    public void List_Shows_Tabular_Sections_And_Value_Type()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");
        env.Run("add", "tabular-section", "catalog.ЗдНастройки", "Товары",
            "--attr", "Номенклатура: Строка(100)");
        env.Run("add", "constant", "ЗдАдресСервиса", "--type", "Строка(200)");

        var (code, stdout, _) = env.Run("list");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("Табличная часть Товары: Номенклатура: Строка", stdout);
        Assert.Contains("Тип значения: Строка", stdout);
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

    // ───────────── set-type ─────────────

    [Fact]
    public void SetType_Changes_Attribute_And_Value_Type()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки", "--attr", "Повторов: Число(3,0)");
        env.Run("add", "constant", "ЗдАдресСервиса", "--type", "Строка(200)");

        var (attrCode, attrOut, attrErr) = env.Run(
            "set-type", "catalog.ЗдНастройки", "Повторов", "--type", "Число(5,0)");
        var (valueCode, valueOut, _) = env.Run(
            "set-type", "constant.ЗдАдресСервиса", "--type", "Строка(500)");

        Assert.Equal(MetadataCommand.ExitOk, attrCode);
        Assert.Equal("", attrErr);
        Assert.Contains("Тип изменён: Attribute.Повторов у Catalog.ЗдНастройки", attrOut);
        Assert.Equal(MetadataCommand.ExitOk, valueCode);
        Assert.Contains("Тип изменён: ValueType у Constant.ЗдАдресСервиса", valueOut);
    }

    [Fact]
    public void SetType_Repeated_Reports_Same_Type()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки", "--attr", "Повторов: Число(3,0)");
        env.Run("set-type", "catalog.ЗдНастройки", "Повторов", "--type", "Число(5,0)");

        var (code, stdout, _) = env.Run(
            "set-type", "catalog.ЗдНастройки", "Повторов", "--type", "Число(5,0)");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("Тип уже такой: Attribute.Повторов", stdout);
    }

    [Fact]
    public void SetType_For_Tabular_Section_Attribute_Uses_Dotted_Path()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");
        env.Run("add", "tabular-section", "catalog.ЗдНастройки", "Товары",
            "--attr", "Количество: Число(10,2)");

        var (code, stdout, stderr) = env.Run(
            "set-type", "catalog.ЗдНастройки", "Товары.Количество", "--type", "Число(15,3)");

        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains("Тип изменён: TabularSection.Товары.Количество", stdout);
    }

    [Fact]
    public void SetType_Without_Type_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (code, _, stderr) = env.Run("set-type", "catalog.ЗдНастройки", "Повторов");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("укажите новый тип", stderr);
    }

    [Fact]
    public void SetType_Of_Value_For_Catalog_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (code, _, stderr) = env.Run("set-type", "catalog.ЗдНастройки", "--type", "Строка");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("нет типа значения", stderr);
    }

    [Fact]
    public void SetType_Of_Missing_Attribute_Is_Runtime_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки", "--attr", "Повторов: Число(3,0)");

        var (code, _, stderr) = env.Run(
            "set-type", "catalog.ЗдНастройки", "Повтор", "--type", "Число(5,0)");

        Assert.Equal(MetadataCommand.ExitError, code);
        Assert.Contains("нет реквизита 'Повтор'", stderr);
        Assert.Contains("Есть: Повторов", stderr);
    }

    // ───────────── set-type измерения и ресурса ─────────────

    /// <summary>
    /// У регистра одно имя может быть и измерением, и ресурсом, и реквизитом —
    /// что менять, говорит тег в пути: <c>dimension.X</c> / <c>resource.X</c>.
    /// </summary>
    [Fact]
    public void SetType_Of_Dimension_And_Resource_By_Tag()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "information-register", "ЗдКурсы",
            "--dimension", "Валюта: Строка(3)", "--resource", "Курс: Число(15,2)",
            "--attr", "Курс: Строка(50)");

        var (dimensionCode, dimensionOut, dimensionErr) = env.Run(
            "set-type", "information-register.ЗдКурсы", "dimension.Валюта", "--type", "Строка(10)");
        var (resourceCode, resourceOut, _) = env.Run(
            "set-type", "information-register.ЗдКурсы", "resource.Курс", "--type", "Число(15,4)");
        var (attributeCode, attributeOut, _) = env.Run(
            "set-type", "information-register.ЗдКурсы", "Курс", "--type", "Строка(100)");

        Assert.Equal(MetadataCommand.ExitOk, dimensionCode);
        Assert.Equal("", dimensionErr);
        Assert.Contains("Тип изменён: Dimension.Валюта у InformationRegister.ЗдКурсы", dimensionOut);
        Assert.Equal(MetadataCommand.ExitOk, resourceCode);
        Assert.Contains("Тип изменён: Resource.Курс у InformationRegister.ЗдКурсы", resourceOut);
        // Без тега — реквизит: ресурс с тем же именем не тронут.
        Assert.Equal(MetadataCommand.ExitOk, attributeCode);
        Assert.Contains("Тип изменён: Attribute.Курс у InformationRegister.ЗдКурсы", attributeOut);
    }

    [Fact]
    public void SetType_Of_Missing_Dimension_Is_Runtime_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "information-register", "ЗдКурсы", "--dimension", "Валюта: Строка(3)");

        var (code, _, stderr) = env.Run(
            "set-type", "information-register.ЗдКурсы", "dimension.Валют", "--type", "Строка(10)");

        Assert.Equal(MetadataCommand.ExitError, code);
        Assert.Contains("нет измерения 'Валют'", stderr);
        Assert.Contains("Есть: Валюта", stderr);
    }

    [Fact]
    public void SetType_Of_Dimension_For_Catalog_Is_Runtime_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (code, _, stderr) = env.Run(
            "set-type", "catalog.ЗдНастройки", "dimension.Валюта", "--type", "Строка(10)");

        Assert.Equal(MetadataCommand.ExitError, code);
        Assert.Contains("не бывает измерений", stderr);
    }

    // ───────────── remove dimension|resource ─────────────

    [Fact]
    public void Remove_Dimension_And_Resource_From_Register()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "information-register", "ЗдКурсы",
            "--dimension", "Валюта: Строка(3)", "--resource", "Курс: Число(15,2)");

        var (dimensionCode, dimensionOut, _) = env.Run(
            "remove", "dimension", "information-register.ЗдКурсы", "Валюта");
        var (resourceCode, resourceOut, _) = env.Run(
            "remove", "resource", "information-register.ЗдКурсы", "Курс");

        Assert.Equal(MetadataCommand.ExitOk, dimensionCode);
        Assert.Contains("Удалено: Dimension.Валюта у InformationRegister.ЗдКурсы", dimensionOut);
        Assert.Equal(MetadataCommand.ExitOk, resourceCode);
        Assert.Contains("Удалено: Resource.Курс у InformationRegister.ЗдКурсы", resourceOut);

        var (listCode, listOut, _) = env.Run("list");
        Assert.Equal(MetadataCommand.ExitOk, listCode);
        Assert.DoesNotContain("Измерения:", listOut);
        Assert.DoesNotContain("Ресурсы:", listOut);
    }

    [Fact]
    public void Remove_Dimension_Without_Name_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "information-register", "ЗдКурсы");

        var (code, _, stderr) = env.Run(
            "remove", "dimension", "information-register.ЗдКурсы");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("у remove dimension один аргумент после вида", stderr);
    }

    [Fact]
    public void Remove_Resource_Of_Missing_Is_Runtime_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "information-register", "ЗдКурсы");

        var (code, _, stderr) = env.Run(
            "remove", "resource", "information-register.ЗдКурсы", "Курс");

        Assert.Equal(MetadataCommand.ExitError, code);
        Assert.Contains("нет ресурса 'Курс'", stderr);
        Assert.Contains("Состав пуст", stderr);
    }

    // ───────────── remove attribute|tabular-section|ts-attribute ─────────────

    // ───────────── remove attribute|tabular-section|ts-attribute ─────────────

    [Fact]
    public void Remove_Attribute_And_Tabular_Section_From_Object()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки", "--attr", "Повторов: Число(3,0)");
        env.Run("add", "tabular-section", "catalog.ЗдНастройки", "Товары",
            "--attr", "Количество: Число(10,2)");

        var (attrCode, attrOut, _) = env.Run(
            "remove", "attribute", "catalog.ЗдНастройки", "Повторов");
        var (columnCode, columnOut, _) = env.Run(
            "remove", "ts-attribute", "catalog.ЗдНастройки", "Товары", "Количество");
        var (sectionCode, sectionOut, _) = env.Run(
            "remove", "tabular-section", "catalog.ЗдНастройки", "Товары");

        Assert.Equal(MetadataCommand.ExitOk, attrCode);
        Assert.Contains("Удалено: Attribute.Повторов", attrOut);
        Assert.Equal(MetadataCommand.ExitOk, columnCode);
        Assert.Contains("Удалено: TabularSection.Товары.Количество", columnOut);
        Assert.Equal(MetadataCommand.ExitOk, sectionCode);
        Assert.Contains("Удалено: TabularSection.Товары", sectionOut);
    }

    [Fact]
    public void Remove_Attribute_Of_Missing_Is_Runtime_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки");

        var (code, _, stderr) = env.Run(
            "remove", "attribute", "catalog.ЗдНастройки", "Повторов");

        Assert.Equal(MetadataCommand.ExitError, code);
        Assert.Contains("нет реквизита 'Повторов'", stderr);
        Assert.Contains("Состав пуст", stderr);
    }

    [Fact]
    public void Remove_Attribute_With_Flags_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "catalog", "ЗдНастройки", "--attr", "Повторов: Число(3,0)");

        var (code, _, stderr) = env.Run(
            "remove", "attribute", "catalog.ЗдНастройки", "Повторов", "--type", "Число");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("у remove нет флагов", stderr);
    }

    // ───────────── HTTP-сервис: шаблоны URL и их методы ─────────────

    [Fact]
    public void Add_Url_Template_And_Method_To_Http_Service()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "http-service", "ЗдAPI");

        var (code, stdout, stderr) = env.Run(
            "add", "url-template", "http-service.ЗдAPI", "Пакет", "--template", "/package/{name}");
        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Equal("", stderr);
        Assert.Contains("Добавлено: URLTemplate.Пакет у HTTPService.ЗдAPI", stdout);

        var (methodCode, methodOut, methodErr) = env.Run(
            "add", "url-method", "http-service.ЗдAPI", "Пакет", "Получить",
            "--http-method", "get", "--handler", "получитьПакет");
        Assert.Equal(MetadataCommand.ExitOk, methodCode);
        Assert.Equal("", methodErr);
        Assert.Contains("url-template.Пакет.Method.Получить", methodOut);

        // `metadata list` показывает состав сервиса — иначе добавленное не видно.
        var (listCode, listOut, _) = env.Run("list");
        Assert.Equal(MetadataCommand.ExitOk, listCode);
        Assert.Contains("Шаблон URL Пакет: /package/{name}", listOut);
        Assert.Contains("Метод Получить: GET → получитьПакет", listOut);
    }

    [Fact]
    public void Add_Url_Template_Without_Template_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "http-service", "ЗдAPI");

        var (code, _, stderr) = env.Run("add", "url-template", "http-service.ЗдAPI", "Пакет");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("--template", stderr);
    }

    [Fact]
    public void Add_Url_Method_Without_Http_Method_Is_Usage_Error()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "http-service", "ЗдAPI");
        env.Run("add", "url-template", "http-service.ЗдAPI", "Пакет", "--template", "/package/{name}");

        var (code, _, stderr) = env.Run(
            "add", "url-method", "http-service.ЗдAPI", "Пакет", "Получить", "--handler", "получитьПакет");

        Assert.Equal(MetadataCommand.ExitUsage, code);
        Assert.Contains("--http-method", stderr);
    }

    [Fact]
    public void Remove_Url_Method_And_Template()
    {
        using var env = new Env();
        env.Manifest(ManifestV3);
        env.Run("add", "http-service", "ЗдAPI");
        env.Run("add", "url-template", "http-service.ЗдAPI", "Пакет", "--template", "/package/{name}");
        env.Run(
            "add", "url-method", "http-service.ЗдAPI", "Пакет", "Получить",
            "--http-method", "GET", "--handler", "получитьПакет");

        var (methodCode, methodOut, _) = env.Run(
            "remove", "url-method", "http-service.ЗдAPI", "Пакет", "Получить");
        Assert.Equal(MetadataCommand.ExitOk, methodCode);
        Assert.Contains("Удалено: url-template.Пакет.Method.Получить", methodOut);

        var (code, stdout, _) = env.Run("remove", "url-template", "http-service.ЗдAPI", "Пакет");
        Assert.Equal(MetadataCommand.ExitOk, code);
        Assert.Contains("Удалено: URLTemplate.Пакет", stdout);
    }
}
