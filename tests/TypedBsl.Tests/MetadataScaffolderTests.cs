using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Metadata;
using Xunit;

/// <summary>
/// PKG-7h: сценарий автора вклада — <c>typedbsl metadata add</c> одной командой.
/// <see cref="MetadataScaffolder.Add"/> пишет XML объекта в папку вклада,
/// дописывает <c>provides.metadata</c> и <c>version: 3</c> в манифест, а
/// <c>uuid</c> делает детерминированным (иначе merge веток дал бы
/// <c>metadata-contribution-conflict</c> у потребителя).
/// </summary>
public class MetadataScaffolderTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-scaffold-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string ManifestPath => Path.Combine(Root, "typedbsl.json");

        public void Write(string relativePath, string content)
        {
            var full = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        public void Manifest(string json) => Write("typedbsl.json", json);

        public string Read(string relativePath) => File.ReadAllText(Path.Combine(Root, relativePath));

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static MetadataKind Catalog => MetadataKind.ByKind("Catalog")!;
    private static MetadataKind Enum => MetadataKind.ByKind("Enum")!;

    // ───────────── сценарий целиком ─────────────

    [Fact]
    public void Add_Creates_Xml_And_Declares_Contribution_In_Manifest()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 1, "name": "zod-1c", "modules": [] }""");

        var result = MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("АдресСервиса", "Строка(200)")]);

        Assert.True(result.Created);
        Assert.True(result.ManifestChanged);
        Assert.Equal("Catalog.ЗдНастройки", $"{result.Kind}.{result.Name}");
        Assert.Equal("metadata/Catalogs/Справочник.ЗдНастройки.xml", result.File);
        Assert.True(File.Exists(Path.Combine(p.Root, result.File)));

        var manifest = ProjectManifest.Load(p.ManifestPath);
        Assert.Equal(ProjectManifest.ProvidesVersion, manifest.Version);
        Assert.Equal("metadata", manifest.Provides?.Metadata);
    }

    [Fact]
    public void Generated_Object_Is_Read_By_Loader_With_Attributes_And_Uuid()
    {
        // То, что пишет скаффолдер, читает тот же загрузчик, что и выгрузку
        // Designer: иначе объект был бы «создан», но типов в коде не дал бы.
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [
                new MetadataAttributeRequest("АдресСервиса", "Строка(200)"),
                new MetadataAttributeRequest("Повторов", "Число(3,0)"),
            ]);

        var entities = MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata"));

        var entity = Assert.Single(entities);
        Assert.Equal("Catalog", entity.Kind);
        Assert.Equal("ЗдНастройки", entity.Name);
        Assert.NotNull(entity.Uuid);
        Assert.Equal(2, entity.Attributes.Count);
        Assert.Equal("АдресСервиса", entity.Attributes[0].Name);
        Assert.Equal("Строка", entity.Attributes[0].Type.ToString());
        Assert.Equal("Число", entity.Attributes[1].Type.ToString());
    }

    [Fact]
    public void Project_Sees_Contributed_Types_Without_Configuration_Export()
    {
        // Никакой выгрузки конфигурации: объект создан командой, а типы уже есть.
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("АдресСервиса", "Строка(200)")]);

        var ctx = new ProjectContext(false, p.Root);
        var load = new LoadProjectPass().Run(ctx);
        Assert.DoesNotContain(load.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        var metadata = new LoadMetadataPass().Run(ctx);
        Assert.Empty(metadata.Diagnostics);
        Assert.NotNull(ctx.Metadata);
        Assert.True(ctx.Metadata!.HasEntity("Catalog", "ЗдНастройки"));
        Assert.Equal("АдресСервиса",
            Assert.Single(ctx.Metadata.Entities["Catalog.ЗдНастройки"].Attributes).Name);
    }

    // ───────────── повторный вызов ─────────────

    [Fact]
    public void Add_Is_Idempotent_And_Does_Not_Touch_Existing_File()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var first = MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("АдресСервиса", "Строка(200)")]);

        var before = p.Read(first.File);
        var second = MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("ДругойРеквизит", "Булево")]);

        Assert.False(second.Created);
        Assert.Equal(first.Uuid, second.Uuid);
        Assert.Equal(before, p.Read(first.File)); // файл не переписан
        Assert.DoesNotContain("ДругойРеквизит", p.Read(first.File));
    }

    [Fact]
    public void Add_Keeps_Handwritten_Properties_Of_Existing_Object()
    {
        // Свойства, которых нет в команде, автор дописывает в XML руками —
        // повторный add не должен их стирать.
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var first = MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        var path = Path.Combine(p.Root, first.File);
        var xml = File.ReadAllText(path).Replace(
            "<Name>ЗдНастройки</Name>",
            "<Name>ЗдНастройки</Name><Hierarchical>true</Hierarchical>");
        File.WriteAllText(path, xml);

        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        Assert.Contains("<Hierarchical>true</Hierarchical>", File.ReadAllText(path));
    }

    // ───────────── uuid ─────────────

    [Fact]
    public void Uuid_Is_Deterministic_And_Independent_Of_Directory()
    {
        using var a = new TempProject();
        using var b = new TempProject();
        a.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        b.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var first = MetadataScaffolder.Add(a.ManifestPath, Catalog, "ЗдНастройки");
        var second = MetadataScaffolder.Add(b.ManifestPath, Catalog, "ЗдНастройки");

        Assert.Equal(first.Uuid, second.Uuid);
        Assert.True(Guid.TryParse(first.Uuid, out _));

        // Версия 5 (SHA-1 от имени пакета и объекта) — не случайный guid.
        Assert.Equal('5', first.Uuid[14]);
    }

    [Fact]
    public void Uuid_Depends_On_Package_And_Object_Name()
    {
        using var a = new TempProject();
        using var b = new TempProject();
        a.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        b.Manifest("""{ "version": 3, "name": "other-lib", "modules": [] }""");

        var first = MetadataScaffolder.Add(a.ManifestPath, Catalog, "ЗдНастройки");
        var sameNameOtherPackage = MetadataScaffolder.Add(b.ManifestPath, Catalog, "ЗдНастройки");
        var otherName = MetadataScaffolder.Add(a.ManifestPath, Catalog, "ЗдОтчёты");

        Assert.NotEqual(first.Uuid, sameNameOtherPackage.Uuid);
        Assert.NotEqual(first.Uuid, otherName.Uuid);
    }

    // ───────────── типы реквизитов ─────────────

    [Fact]
    public void Attribute_Types_Are_Written_In_Designer_Notation()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var result = MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [
                new MetadataAttributeRequest("АдресСервиса", "Строка(200)"),
                new MetadataAttributeRequest("Сумма", "Число(15,2)"),
                new MetadataAttributeRequest("Активна", "Булево"),
                new MetadataAttributeRequest("Товар", "СправочникСсылка.Товары"),
                new MetadataAttributeRequest("Смешанный", "Строка(50) | Неопределено"),
            ]);

        var xml = p.Read(result.File);

        Assert.Contains("<v8:Type>xs:string</v8:Type>", xml);
        Assert.Contains("<v8:Length>200</v8:Length>", xml);
        Assert.Contains("<v8:Type>xs:decimal</v8:Type>", xml);
        Assert.Contains("<v8:Digits>15</v8:Digits>", xml);
        Assert.Contains("<v8:FractionDigits>2</v8:FractionDigits>", xml);
        Assert.Contains("<v8:Type>xs:boolean</v8:Type>", xml);
        Assert.Contains("<v8:Type>cfg:CatalogRef.Товары</v8:Type>", xml);
    }

    [Fact]
    public void Union_Type_Is_Read_Back_As_Union()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("Значение", "Строка(50) | Число(10,2)")]);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));

        var attribute = Assert.Single(entity.Attributes);
        Assert.Equal("Строка | Число", attribute.Type.ToString());
    }

    [Fact]
    public void Attribute_Without_Type_Is_Any()
    {
        // Свойства без типа — «Любое» (пустой <Type/>), как в выгрузке Designer.
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("ЛюбойРеквизит")]);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));

        Assert.Equal("Любое", Assert.Single(entity.Attributes).Type.ToString());
    }

    // ───────────── перечисление ─────────────

    [Fact]
    public void Add_Enum_With_Values()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var result = MetadataScaffolder.Add(
            p.ManifestPath, Enum, "Зд_ВидыОбработки", enumValues: ["Чтение", "Запись"]);

        Assert.Equal("metadata/Enums/Перечисление.Зд_ВидыОбработки.xml", result.File);
        Assert.Equal(new[] { "Чтение", "Запись" }, result.EnumValues);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("Enum", entity.Kind);
        Assert.Equal(new[] { "Чтение", "Запись" }, entity.EnumValues);
    }

    // ───────────── ошибки ─────────────

    [Theory]
    [InlineData("1Справочник")]
    [InlineData("С пробелом")]
    [InlineData("Дефис-нельзя")]
    public void Add_Invalid_Name_Throws_And_Creates_Nothing(string name)
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var error = Assert.Throws<InvalidOperationException>(
            () => MetadataScaffolder.Add(p.ManifestPath, Catalog, name));

        Assert.Contains("Имя объекта", error.Message);
        Assert.False(Directory.Exists(Path.Combine(p.Root, "metadata")));
    }

    [Fact]
    public void Add_Unknown_Type_Throws_And_Does_Not_Create_Object()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var error = Assert.Throws<InvalidOperationException>(() => MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("АдресСервиса", "Строка(abc)")]));

        Assert.Contains("не распознан", error.Message);
        Assert.False(File.Exists(
            Path.Combine(p.Root, "metadata", "Catalogs", "Справочник.ЗдНастройки.xml")));
    }

    [Fact]
    public void Add_Duplicate_Attribute_Throws()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var error = Assert.Throws<InvalidOperationException>(() => MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [
                new MetadataAttributeRequest("АдресСервиса", "Строка(200)"),
                new MetadataAttributeRequest("адрессервиса", "Строка(100)"),
            ]));

        Assert.Contains("дважды", error.Message);
    }

    // ───────────── вклад, объявленный не в metadata ─────────────

    [Fact]
    public void Add_Uses_Contribution_Path_From_Manifest()
    {
        using var p = new TempProject();
        p.Manifest("""
        { "version": 3, "name": "zod-1c",
          "provides": { "metadata": "src/objects" },
          "modules": [] }
        """);

        var result = MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        Assert.True(result.Created);
        Assert.False(result.ManifestChanged); // вклад уже объявлен, версия та же
        Assert.Equal("src/objects/Catalogs/Справочник.ЗдНастройки.xml", result.File);
        Assert.True(File.Exists(Path.Combine(p.Root, "src/objects/Catalogs/Справочник.ЗдНастройки.xml")));
    }

    [Fact]
    public void Add_Creates_Manifest_When_Project_Has_None()
    {
        using var p = new TempProject();

        var result = MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        Assert.True(result.Created);
        Assert.True(File.Exists(p.ManifestPath));
        var manifest = ProjectManifest.Load(p.ManifestPath);
        Assert.Equal("metadata", manifest.Provides?.Metadata);
    }

    // ───────────── list ─────────────

    [Fact]
    public void List_Shows_Contribution_Content()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("АдресСервиса", "Строка(200)")]);

        var view = MetadataScaffolder.List(p.ManifestPath);

        Assert.Equal("metadata", view.DeclaredPath);
        Assert.True(view.Exists);
        var entity = Assert.Single(view.Entities);
        Assert.Equal("Catalog.ЗдНастройки", $"{entity.Kind}.{entity.Name}");
    }

    [Fact]
    public void List_Without_Declared_Contribution_Is_Empty_Not_Error()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 2, "name": "zod-1c", "modules": [] }""");

        var view = MetadataScaffolder.List(p.ManifestPath);

        Assert.Null(view.DeclaredPath);
        Assert.False(view.Exists);
        Assert.Empty(view.Entities);
    }

    [Fact]
    public void List_Without_Manifest_Throws()
    {
        using var p = new TempProject();

        var error = Assert.Throws<InvalidOperationException>(() => MetadataScaffolder.List(p.ManifestPath));

        Assert.Contains("Манифест не найден", error.Message);
    }
}
