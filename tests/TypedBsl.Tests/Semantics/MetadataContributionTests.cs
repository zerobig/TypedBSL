using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Metadata;
using Xunit;

/// <summary>
/// PKG-7b: вклад метаданных (<c>provides.metadata</c>) — объекты, которые проект
/// (пакет) приносит в конфигурацию потребителя, и их слияние с выгрузкой
/// (<see cref="MetadataLoader.LoadMerged"/>). Вклад — раскладка выгрузки
/// Designer без <c>Configuration.xml</c> (<c>Catalogs/*.xml</c>, …).
/// </summary>
public class MetadataContributionTests
{
    /// <summary>Каталог выгрузки/вклада во временной папке.</summary>
    private sealed class TempDir : IDisposable
    {
        public string Root { get; }

        public TempDir()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-contrib-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public void Write(string relativePath, string content)
        {
            var full = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private const string ConfigurationXml =
        "<MetaDataObject xmlns=\"http://v8.1c.ru/8.3/MDClasses\"><Configuration/></MetaDataObject>";

    /// <summary>Файл справочника для папки Catalogs: имя, uuid и реквизиты (имя → тип xs).</summary>
    private static string Catalog(string name, string? uuid, params (string Name, string XsType)[] attributes)
    {
        var uuidAttr = uuid is null ? "" : $" uuid=\"{uuid}\"";
        var attrs = string.Concat(attributes.Select(a => $$"""
                            <Attribute uuid="00000000-0000-0000-0000-00000000000{{a.Name.Length % 10}}">
                                <Properties>
                                    <Name>{{a.Name}}</Name>
                                    <Type><v8:Type>{{a.XsType}}</v8:Type></Type>
                                </Properties>
                            </Attribute>
                """));
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                            xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
                <Catalog{uuidAttr}>
                    <Properties><Name>{name}</Name></Properties>
                    <ChildObjects>{attrs}
                    </ChildObjects>
                </Catalog>
            </MetaDataObject>
            """;
    }

    private static MetadataContribution Contribution(string directory, string origin = "Вклад пакета zod-1c 0.6.0")
        => new(directory, "metadata", origin);

    // ───────────── загрузка вклада ─────────────

    [Fact]
    public void Contribution_Only_Without_Export_Loads_Objects()
    {
        // У потребителя выгрузки нет вовсе (тестовый проект), а пакет приносит
        // объекты — индекс должен собраться из одного вклада.
        using var export = new TempDir();
        using var package = new TempDir();
        package.Write("metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "11111111-1111-1111-1111-111111111111"));

        var result = MetadataLoader.LoadMerged(
            export.Root, new[] { Contribution(package.Root + "/metadata") });

        Assert.Empty(result.Diagnostics);
        Assert.NotNull(result.Index);
        Assert.True(result.Index!.HasEntity("Catalog", "Zod_Схема"));
    }

    [Fact]
    public void Contribution_Adds_Objects_To_Export()
    {
        using var export = new TempDir();
        export.Write("Configuration.xml", ConfigurationXml);
        export.Write("Catalogs/Справочник.Товары.xml",
            Catalog("Товары", "22222222-2222-2222-2222-222222222222", ("Артикул", "xs:string")));
        using var package = new TempDir();
        package.Write("metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "33333333-3333-3333-3333-333333333333"));

        var result = MetadataLoader.LoadMerged(
            export.Root, new[] { Contribution(package.Root + "/metadata") });

        Assert.Empty(result.Diagnostics);
        Assert.True(result.Index!.HasEntity("Catalog", "Товары"));      // из выгрузки
        Assert.True(result.Index.HasEntity("Catalog", "Zod_Схема"));    // из вклада
    }

    [Fact]
    public void Contribution_Attributes_Use_Export_As_Resolver()
    {
        // Реквизит вклада ссылается на справочник выгрузки: тип разворачивается
        // по индексу потребителя (иначе это был бы неизвестный тип).
        using var export = new TempDir();
        export.Write("Configuration.xml", ConfigurationXml);
        export.Write("Catalogs/Справочник.Товары.xml",
            Catalog("Товары", "22222222-2222-2222-2222-222222222222", ("Артикул", "xs:string")));
        using var package = new TempDir();
        package.Write("metadata/Catalogs/Справочник.Zod_Схема.xml", """
            <?xml version="1.0" encoding="UTF-8"?>
            <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                            xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
                <Catalog uuid="33333333-3333-3333-3333-333333333333">
                    <Properties><Name>Zod_Схема</Name></Properties>
                    <ChildObjects>
                        <Attribute uuid="33333333-3333-3333-3333-333333333334">
                            <Properties>
                                <Name>Товар</Name>
                                <Type><v8:Type>cfg:CatalogRef.Товары</v8:Type></Type>
                            </Properties>
                        </Attribute>
                    </ChildObjects>
                </Catalog>
            </MetaDataObject>
            """);

        var result = MetadataLoader.LoadMerged(
            export.Root, new[] { Contribution(package.Root + "/metadata") });

        Assert.Empty(result.Diagnostics);
        var attribute = Assert.Single(result.Index!.Entities["Catalog.Zod_Схема"].Attributes);
        Assert.Equal("Товар", attribute.Name);
        Assert.Equal("СправочникСсылка.Товары", attribute.Type.ToString());
    }

    [Fact]
    public void Contribution_Ignores_ConfigurationXml_And_Foreign_Files()
    {
        // Вклад — только папки видов: Configuration.xml и посторонние файлы
        // (README, .bsl) объектами не считаются.
        using var export = new TempDir();
        using var package = new TempDir();
        package.Write("metadata/Configuration.xml", ConfigurationXml);
        package.Write("metadata/README.md", "не XML");

        var result = MetadataLoader.LoadMerged(
            export.Root, new[] { Contribution(package.Root + "/metadata") });

        Assert.Null(result.Index);
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.MetadataContributionEmpty, warning.Code);
    }

    // ───────────── слияние ─────────────

    [Fact]
    public void Same_Name_Same_Uuid_Contribution_Wins_Silently()
    {
        // Потребитель уже выгрузил прошлую сборку пакета в Конфигуратор —
        // (вид, имя, uuid) совпали: это тот же объект, вклад новее.
        const string uuid = "44444444-4444-4444-4444-444444444444";
        using var export = new TempDir();
        export.Write("Configuration.xml", ConfigurationXml);
        export.Write("Catalogs/Справочник.Zod_Схема.xml", Catalog("Zod_Схема", uuid, ("Старое", "xs:string")));
        using var package = new TempDir();
        package.Write("metadata/Catalogs/Справочник.Zod_Схема.xml", Catalog("Zod_Схема", uuid, ("Новое", "xs:string")));

        var result = MetadataLoader.LoadMerged(
            export.Root, new[] { Contribution(package.Root + "/metadata") });

        Assert.Empty(result.Diagnostics);
        var attributes = result.Index!.Entities["Catalog.Zod_Схема"].Attributes;
        Assert.Equal("Новое", Assert.Single(attributes).Name);
    }

    [Fact]
    public void Same_Name_Different_Uuid_Is_Conflict()
    {
        // Имена объектов конфигурации глобальны: чужой объект с тем же именем —
        // ошибка с указанием обеих сторон, а не тихая перезапись.
        using var export = new TempDir();
        export.Write("Configuration.xml", ConfigurationXml);
        export.Write("Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "55555555-5555-5555-5555-555555555555", ("Артикул", "xs:string")));
        using var package = new TempDir();
        package.Write("metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "66666666-6666-6666-6666-666666666666", ("КодZod", "xs:string")));

        var result = MetadataLoader.LoadMerged(
            export.Root, new[] { Contribution(package.Root + "/metadata") });

        var error = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.MetadataContributionConflict, error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Catalog.Zod_Схема", error.Message);
        Assert.Contains("Выгрузка конфигурации", error.Message);
        Assert.Contains("Вклад пакета zod-1c 0.6.0", error.Message);
        Assert.Contains("55555555-5555-5555-5555-555555555555", error.Message);
        Assert.Contains("66666666-6666-6666-6666-666666666666", error.Message);
        // В индексе остаётся объект выгрузки — конфликт не перетирает его молча.
        Assert.Equal("Артикул", Assert.Single(result.Index!.Entities["Catalog.Zod_Схема"].Attributes).Name);
    }

    [Fact]
    public void Missing_Uuid_Is_Conflict()
    {
        // uuid нет хотя бы у одной стороны — «тот же объект» не доказать.
        using var export = new TempDir();
        export.Write("Configuration.xml", ConfigurationXml);
        export.Write("Catalogs/Справочник.Zod_Схема.xml", Catalog("Zod_Схема", null, ("Артикул", "xs:string")));
        using var package = new TempDir();
        package.Write("metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "77777777-7777-7777-7777-777777777777", ("КодZod", "xs:string")));

        var result = MetadataLoader.LoadMerged(
            export.Root, new[] { Contribution(package.Root + "/metadata") });

        var error = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.MetadataContributionConflict, error.Code);
        Assert.Contains("не указан", error.Message);
    }

    [Fact]
    public void Later_Contribution_With_Same_Uuid_Wins()
    {
        // Два пакета (или свой вклад и пакет) дают один и тот же объект с тем же
        // uuid — побеждает последний: порядок вкладов детерминирован (свой, потом
        // пакеты в порядке зависимостей).
        const string uuid = "88888888-8888-8888-8888-888888888888";
        using var export = new TempDir();
        using var first = new TempDir();
        first.Write("metadata/Catalogs/Справочник.Zod_Схема.xml", Catalog("Zod_Схема", uuid, ("Первое", "xs:string")));
        using var second = new TempDir();
        second.Write("metadata/Catalogs/Справочник.Zod_Схема.xml", Catalog("Zod_Схема", uuid, ("Второе", "xs:string")));

        var result = MetadataLoader.LoadMerged(export.Root, new[]
        {
            Contribution(first.Root + "/metadata", "Вклад пакета a 1.0.0"),
            Contribution(second.Root + "/metadata", "Вклад пакета b 1.0.0"),
        });

        Assert.Empty(result.Diagnostics);
        Assert.Equal("Второе", Assert.Single(result.Index!.Entities["Catalog.Zod_Схема"].Attributes).Name);
    }

    [Fact]
    public void Two_Contributions_Same_Name_Different_Uuid_Is_Conflict()
    {
        // Два пакета принесли объект с одним (вид, имя), но разными uuid: имена
        // объектов конфигурации глобальны — ошибка с указанием обеих сторон, а
        // не тихая перезапись. В индексе остаётся объект первого вклада (порядок
        // зависимостей детерминирован).
        using var export = new TempDir();
        using var first = new TempDir();
        first.Write("metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "11111111-1111-1111-1111-111111111111", ("ОтПервого", "xs:string")));
        using var second = new TempDir();
        second.Write("metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "22222222-2222-2222-2222-222222222222", ("ОтВторого", "xs:string")));

        var result = MetadataLoader.LoadMerged(export.Root, new[]
        {
            Contribution(first.Root + "/metadata", "Вклад пакета a 1.0.0"),
            Contribution(second.Root + "/metadata", "Вклад пакета b 1.0.0"),
        });

        var error = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.MetadataContributionConflict, error.Code);
        Assert.Equal(DiagnosticSeverity.Error, error.Severity);
        Assert.Contains("Catalog.Zod_Схема", error.Message);
        Assert.Contains("Вклад пакета a 1.0.0", error.Message);
        Assert.Contains("Вклад пакета b 1.0.0", error.Message);
        Assert.Contains("11111111-1111-1111-1111-111111111111", error.Message);
        Assert.Contains("22222222-2222-2222-2222-222222222222", error.Message);
        Assert.Equal("ОтПервого", Assert.Single(result.Index!.Entities["Catalog.Zod_Схема"].Attributes).Name);
    }

    [Fact]
    public void Empty_Contribution_Is_Warning()
    {
        using var export = new TempDir();
        export.Write("Configuration.xml", ConfigurationXml);
        using var package = new TempDir();
        Directory.CreateDirectory(Path.Combine(package.Root, "metadata", "Catalogs"));

        var result = MetadataLoader.LoadMerged(
            export.Root, new[] { Contribution(package.Root + "/metadata") });

        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.MetadataContributionEmpty, warning.Code);
        Assert.Equal(DiagnosticSeverity.Warning, warning.Severity);
        Assert.Contains("Вклад пакета zod-1c 0.6.0", warning.Message);
        Assert.Contains("Catalogs", warning.Message);   // подсказка, каких папок ждём
        Assert.NotNull(result.Index);                   // выгрузка потребителя на месте
    }

    [Fact]
    public void Missing_Contribution_Folder_Is_Warning_Not_Crash()
    {
        // Путь вклада проверяет LoadProjectPass (Error); сюда такой вклад не
        // попадает. Но если папку удалили между проходами — не падаем.
        using var export = new TempDir();
        using var package = new TempDir();

        var result = MetadataLoader.LoadMerged(export.Root,
            new[] { Contribution(Path.Combine(package.Root, "нет-такой-папки")) });

        Assert.Null(result.Index);
        Assert.Equal(DiagnosticCodes.MetadataContributionEmpty, Assert.Single(result.Diagnostics).Code);
    }
}
