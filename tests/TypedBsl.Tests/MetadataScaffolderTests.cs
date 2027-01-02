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
    public void Attribute_Qualifiers_Follow_Configurator_Notation()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var result = MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [
                new MetadataAttributeRequest("КодФикс", "Строка(50, Фиксированная)"),
                new MetadataAttributeRequest("Количество", "Число(10,2, Неотрицательное)"),
                new MetadataAttributeRequest("День", "Дата(Дата)"),
                new MetadataAttributeRequest("Момент", "Дата"),
            ]);

        var xml = p.Read(result.File);

        // Строка: допустимая длина — отдельный элемент v8:AllowedLength.
        Assert.Contains("<v8:Length>50</v8:Length>", xml);
        Assert.Contains("<v8:AllowedLength>Fixed</v8:AllowedLength>", xml);
        // Число: допустимый знак — v8:AllowedSign.
        Assert.Contains("<v8:AllowedSign>NonNegative</v8:AllowedSign>", xml);
        // Дата: состав даты пишется, только когда он не «дата и время»
        // (у «Момент» — голый xs:dateTime, как у выгрузки по умолчанию).
        Assert.Contains("<v8:DateFractions>Date</v8:DateFractions>", xml);
        Assert.Equal(1, xml.Split("<v8:DateQualifiers>").Length - 1);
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

    // ───────────── объекты-значения и HTTP-сервис ─────────────

    [Fact]
    public void Add_Constant_Writes_Value_Type_And_Is_Read_By_Loader()
    {
        // Константа — не реквизиты, а тип значения: XML тот же, что читает
        // загрузчик выгрузки (Properties/Type), поэтому `typedbsl metadata list`
        // и сборка видят её без Конфигуратора.
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var result = MetadataScaffolder.Add(
            p.ManifestPath, MetadataKind.ByKind("Constant")!, "ЗдАдресСервиса",
            valueType: "Строка(200)");

        Assert.True(result.Created);
        Assert.Equal("Constant.ЗдАдресСервиса", $"{result.Kind}.{result.Name}");
        Assert.Equal("metadata/Constants/Константа.ЗдАдресСервиса.xml", result.File);
        Assert.Equal("Строка(200)", result.ValueType);

        var xml = p.Read(result.File);
        Assert.Contains("xs:string", xml);
        Assert.DoesNotContain("ChildObjects", xml);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("Constant", entity.Kind);
        Assert.Empty(entity.Attributes);
        Assert.Equal("Строка", entity.ValueType!.ToString());
    }

    [Fact]
    public void Add_Session_Parameter_Writes_Value_Type()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var result = MetadataScaffolder.Add(
            p.ManifestPath, MetadataKind.ByKind("SessionParameter")!, "ЗдРежим",
            valueType: "Число(2,0)");

        Assert.Equal("metadata/SessionParameters/ПараметрСеанса.ЗдРежим.xml", result.File);
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("SessionParameter", entity.Kind);
        Assert.Equal("Число", entity.ValueType!.ToString());
    }

    [Fact]
    public void Add_Http_Service_Creates_Object_Without_Value_Type()
    {
        // У HTTP-сервиса нет ни реквизитов, ни типа значения: файл объявляет
        // объект, шаблоны URL автор дописывает в XML (платформа их и читает).
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var result = MetadataScaffolder.Add(
            p.ManifestPath, MetadataKind.ByKind("HTTPService")!, "ЗдAPI");

        Assert.True(result.Created);
        Assert.Equal("metadata/HTTPServices/HTTPСервис.ЗдAPI.xml", result.File);
        Assert.Null(result.ValueType);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("HTTPService", entity.Kind);
        Assert.Null(entity.ValueType);
    }

    [Fact]
    public void Add_Value_Object_Without_Type_Throws_And_Creates_Nothing()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.Add(p.ManifestPath, MetadataKind.ByKind("Constant")!, "ЗдАдресСервиса"));

        Assert.Contains("--type", error.Message);
        Assert.False(Directory.Exists(Path.Combine(p.Root, "metadata")));
    }

    [Fact]
    public void Add_Value_Type_Is_Rejected_For_Catalog()
    {
        // --type — не синоним --attr: у справочника тип значения не бывает.
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки", valueType: "Строка(200)"));

        Assert.Contains("--attr", error.Message);
    }

    [Fact]
    public void Add_Attribute_Is_Rejected_For_Constant()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.Add(
                p.ManifestPath, MetadataKind.ByKind("Constant")!, "ЗдАдресСервиса",
                [new MetadataAttributeRequest("Адрес", "Строка(200)")], valueType: "Строка(200)"));

        Assert.Contains("не бывает реквизитов", error.Message);
    }

    /// <summary>
    /// Реквизит у вида, у которого его не бывает, — ошибка, а не «готово»:
    /// раньше у перечисления он молча пропадал (писатель знает только значения),
    /// а у HTTP-сервиса попадал в XML невалидным <c>&lt;Attribute&gt;</c>.
    /// </summary>
    [Fact]
    public void Add_Attribute_Is_Rejected_For_Enum_And_HttpService()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var enumError = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.Add(
                p.ManifestPath, Enum, "Зд_ВидыОбработки",
                [new MetadataAttributeRequest("X", "Строка")], enumValues: ["Чтение"]));

        Assert.Contains("не бывает реквизитов", enumError.Message);
        Assert.Contains("Его состав: значения перечисления", enumError.Message);
        Assert.False(File.Exists(
            Path.Combine(p.Root, "metadata", "Enums", "Перечисление.Зд_ВидыОбработки.xml")));

        var httpError = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.Add(
                p.ManifestPath, MetadataKind.ByKind("HTTPService")!, "ЗдAPI",
                [new MetadataAttributeRequest("X", "Строка")]));

        Assert.Contains("не бывает реквизитов", httpError.Message);
        Assert.Contains("шаблоны URL", httpError.Message);
        Assert.False(File.Exists(
            Path.Combine(p.Root, "metadata", "HTTPServices", "HTTPСервис.ЗдAPI.xml")));
    }

    [Fact]
    public void Add_Enum_Values_Are_Rejected_For_Catalog()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки", enumValues: ["Чтение"]));

        Assert.Contains("не бывает значений перечисления", error.Message);
        Assert.Contains("Его состав: реквизиты, табличные части", error.Message);
    }

    /// <summary>
    /// Состав регистра сведений: реквизит добавляется, табличная часть — нет
    /// (у регистра её не бывает), а отказ называет состав вида.
    /// </summary>
    [Fact]
    public void Register_Accepts_Attribute_And_Rejects_Tabular_Section()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;
        MetadataScaffolder.Add(p.ManifestPath, register, "ЗдКурсы");

        var added = MetadataScaffolder.AddAttribute(
            p.ManifestPath, register, "ЗдКурсы",
            new MetadataAttributeRequest("Комментарий", "Строка(100)"));
        Assert.True(added.Changed);

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddTabularSection(p.ManifestPath, register, "ЗдКурсы", "Товары"));

        Assert.Contains("не бывает табличных частей", error.Message);
        Assert.Contains("Его состав: измерения, ресурсы, реквизиты", error.Message);
    }

    // ───────────── состав регистра: измерения и ресурсы ─────────────

    /// <summary>
    /// Измерения и ресурсы регистра пишутся теми же тегами, что и в выгрузке
    /// Designer (<c>Dimension</c>, <c>Resource</c>), и идут в <c>ChildObjects</c>
    /// раньше реквизитов — как в Конфигураторе показан состав регистра.
    /// </summary>
    [Fact]
    public void Add_Register_With_Dimensions_And_Resources_Is_Read_By_Loader()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;

        var result = MetadataScaffolder.Add(
            p.ManifestPath, register, "ЗдКурсы",
            attributes: [new MetadataAttributeRequest("Комментарий", "Строка(100)")],
            dimensions: [new MetadataAttributeRequest("Валюта", "Строка(50)")],
            resources: [new MetadataAttributeRequest("Курс", "Число(15,2)")]);

        Assert.True(result.Created);
        Assert.Equal(["Валюта"], result.Dimensions!);
        Assert.Equal(["Курс"], result.Resources!);

        // Файл читается загрузчиком: без этого вклад был бы не виден проекту.
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("Валюта", Assert.Single(entity.DimensionsOrEmpty).Name);
        Assert.Equal("Курс", Assert.Single(entity.ResourcesOrEmpty).Name);
        Assert.Equal("Комментарий", Assert.Single(entity.Attributes).Name);

        var xml = p.Read("metadata/InformationRegisters/РегистрСведений.ЗдКурсы.xml");
        Assert.Contains("<Dimension uuid=", xml);
        Assert.Contains("<Resource uuid=", xml);
        Assert.True(xml.IndexOf("<Dimension ", StringComparison.Ordinal)
            < xml.IndexOf("<Resource ", StringComparison.Ordinal));
        Assert.True(xml.IndexOf("<Resource ", StringComparison.Ordinal)
            < xml.IndexOf("<Attribute ", StringComparison.Ordinal));
    }

    [Fact]
    public void Add_Duplicate_Dimension_Throws()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;

        var error = Assert.Throws<InvalidOperationException>(() => MetadataScaffolder.Add(
            p.ManifestPath, register, "ЗдКурсы",
            dimensions: [new MetadataAttributeRequest("Валюта", "Строка(50)"),
                         new MetadataAttributeRequest("Валюта", "Строка(50)")]));

        Assert.Contains("Измерение 'Валюта' у объекта 'ЗдКурсы' объявлено дважды", error.Message);
        Assert.False(Directory.Exists(Path.Combine(p.Root, "metadata")));
    }

    /// <summary>
    /// Измерений у справочника не бывает — отказ на этапе проверки состава, до
    /// создания файла, и с составом вида в тексте.
    /// </summary>
    [Fact]
    public void Add_Dimensions_For_Catalog_Throws_With_Composition()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var error = Assert.Throws<InvalidOperationException>(() => MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            dimensions: [new MetadataAttributeRequest("Валюта", "Строка(50)")]));

        Assert.Contains("не бывает измерений", error.Message);
        Assert.Contains("Его состав: реквизиты, табличные части", error.Message);
        Assert.False(Directory.Exists(Path.Combine(p.Root, "metadata")));
    }

    [Fact]
    public void AddDimension_Appends_Dimension_To_Existing_Register()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;
        MetadataScaffolder.Add(p.ManifestPath, register, "ЗдКурсы",
            resources: [new MetadataAttributeRequest("Курс", "Число(15,2)")]);

        var result = MetadataScaffolder.AddDimension(
            p.ManifestPath, register, "ЗдКурсы", new MetadataAttributeRequest("Валюта", "Строка(50)"));

        Assert.True(result.Changed);
        Assert.Equal("Dimension.Валюта", result.Element);
        Assert.Equal("metadata/InformationRegisters/РегистрСведений.ЗдКурсы.xml", result.File);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("Валюта", Assert.Single(entity.DimensionsOrEmpty).Name);
        Assert.Equal("Курс", Assert.Single(entity.ResourcesOrEmpty).Name);

        // То же измерение ещё раз — не дубль и не ошибка.
        var second = MetadataScaffolder.AddDimension(
            p.ManifestPath, register, "ЗдКурсы", new MetadataAttributeRequest("Валюта", "Строка(50)"));
        Assert.False(second.Changed);
    }

    [Fact]
    public void AddResource_Appends_Resource_To_Existing_Register()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;
        MetadataScaffolder.Add(p.ManifestPath, register, "ЗдКурсы",
            dimensions: [new MetadataAttributeRequest("Валюта", "Строка(50)")]);

        var result = MetadataScaffolder.AddResource(
            p.ManifestPath, register, "ЗдКурсы", new MetadataAttributeRequest("Курс", "Число(15,2)"));

        Assert.True(result.Changed);
        Assert.Equal("Resource.Курс", result.Element);
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("Курс", Assert.Single(entity.ResourcesOrEmpty).Name);
        Assert.Equal("Валюта", Assert.Single(entity.DimensionsOrEmpty).Name);
    }

    [Fact]
    public void AddDimension_For_Catalog_Throws_With_Composition()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        var error = Assert.Throws<InvalidOperationException>(() => MetadataScaffolder.AddDimension(
            p.ManifestPath, Catalog, "ЗдНастройки", new MetadataAttributeRequest("Валюта", "Строка(50)")));

        Assert.Contains("не бывает измерений", error.Message);
        Assert.Contains("Его состав: реквизиты, табличные части", error.Message);
    }

    // ───────────── правка существующего объекта: реквизиты ─────────────

    [Fact]
    public void AddAttribute_Appends_Attribute_To_Existing_Object()
    {
        // Справочник создан одной командой, реквизит дописан другой: файл
        // меняется точечно, реквизиты, созданные раньше, остаются.
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(
            p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("АдресСервиса", "Строка(200)")]);

        var result = MetadataScaffolder.AddAttribute(
            p.ManifestPath, Catalog, "ЗдНастройки",
            new MetadataAttributeRequest("Повторов", "Число(3,0)"));

        Assert.True(result.Changed);
        Assert.Equal("Attribute.Повторов", result.Element);
        Assert.Equal("metadata/Catalogs/Справочник.ЗдНастройки.xml", result.File);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal(["АдресСервиса", "Повторов"], entity.Attributes.Select(a => a.Name).ToArray());
        Assert.Equal("Число", entity.Attributes[1].Type.ToString());
    }

    [Fact]
    public void AddAttribute_Twice_Is_Not_Error_And_Does_Not_Duplicate()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");
        MetadataScaffolder.AddAttribute(
            p.ManifestPath, Catalog, "ЗдНастройки", new MetadataAttributeRequest("Повторов", "Число(3,0)"));
        var before = p.Read("metadata/Catalogs/Справочник.ЗдНастройки.xml");

        var second = MetadataScaffolder.AddAttribute(
            p.ManifestPath, Catalog, "ЗдНастройки", new MetadataAttributeRequest("Повторов", "Число(3,0)"));

        Assert.False(second.Changed);
        Assert.Equal(before, p.Read("metadata/Catalogs/Справочник.ЗдНастройки.xml"));
    }

    [Fact]
    public void AddAttribute_Keeps_Handwritten_Properties()
    {
        // Правка точечная: то, что автор дописал в XML руками, не теряется —
        // в отличие от перезаписи файла по MetadataObjectSpec.
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");
        var path = Path.Combine(p.Root, "metadata/Catalogs/Справочник.ЗдНастройки.xml");
        File.WriteAllText(path, File.ReadAllText(path).Replace(
            "<Name>ЗдНастройки</Name>", "<Name>ЗдНастройки</Name><Hierarchical>true</Hierarchical>"));

        MetadataScaffolder.AddAttribute(
            p.ManifestPath, Catalog, "ЗдНастройки", new MetadataAttributeRequest("Повторов", "Число(3,0)"));

        var xml = File.ReadAllText(path);
        Assert.Contains("<Hierarchical>true</Hierarchical>", xml);
        Assert.Contains("Повторов", xml);
    }

    [Fact]
    public void AddAttribute_For_Missing_Object_Throws_With_Hint()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddAttribute(
                p.ManifestPath, Catalog, "ЗдНастройки", new MetadataAttributeRequest("Повторов", "Число(3,0)")));

        Assert.Contains("не найден", error.Message);
        Assert.Contains("metadata add catalog ЗдНастройки", error.Message);
    }

    [Fact]
    public void AddAttribute_For_Enum_And_Constant_Throws()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Enum, "Зд_ВидыОбработки", enumValues: ["Чтение"]);
        MetadataScaffolder.Add(
            p.ManifestPath, MetadataKind.ByKind("Constant")!, "ЗдАдресСервиса", valueType: "Строка(200)");

        var enumError = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddAttribute(
                p.ManifestPath, Enum, "Зд_ВидыОбработки", new MetadataAttributeRequest("X", "Строка")));
        Assert.Contains("значения", enumError.Message);

        var constantError = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddAttribute(
                p.ManifestPath, MetadataKind.ByKind("Constant")!, "ЗдАдресСервиса",
                new MetadataAttributeRequest("X", "Строка")));
        Assert.Contains("не бывает реквизитов", constantError.Message);
    }

    // ───────────── правка существующего объекта: табличные части ─────────────

    [Fact]
    public void AddTabularSection_With_Columns_Is_Read_By_Loader()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        var result = MetadataScaffolder.AddTabularSection(
            p.ManifestPath, Catalog, "ЗдНастройки", "Товары",
            [new MetadataAttributeRequest("Номенклатура", "Строка(100)")]);

        Assert.True(result.Changed);
        Assert.Equal("TabularSection.Товары", result.Element);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        var ts = Assert.Single(entity.TabularSectionsOrEmpty);
        Assert.Equal("Товары", ts.Name);
        Assert.Equal("Номенклатура", Assert.Single(ts.Columns).Name);
    }

    [Fact]
    public void AddTabularSectionAttribute_Appends_Column_To_Existing_Section()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");
        MetadataScaffolder.AddTabularSection(p.ManifestPath, Catalog, "ЗдНастройки", "Товары");

        var result = MetadataScaffolder.AddTabularSectionAttribute(
            p.ManifestPath, Catalog, "ЗдНастройки", "Товары",
            new MetadataAttributeRequest("Количество", "Число(10,2)"));

        Assert.True(result.Changed);
        Assert.Equal("TabularSection.Товары.Количество", result.Element);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        var ts = Assert.Single(entity.TabularSectionsOrEmpty);
        Assert.Equal("Количество", Assert.Single(ts.Columns).Name);
    }

    [Fact]
    public void AddTabularSectionAttribute_For_Missing_Section_Throws_With_Hint()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddTabularSectionAttribute(
                p.ManifestPath, Catalog, "ЗдНастройки", "Товары",
                new MetadataAttributeRequest("Количество", "Число(10,2)")));

        Assert.Contains("нет табличной части 'Товары'", error.Message);
        Assert.Contains("add tabular-section", error.Message);
    }

    [Fact]
    public void AddTabularSection_For_View_Without_Sections_Throws()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Enum, "Зд_ВидыОбработки");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddTabularSection(p.ManifestPath, Enum, "Зд_ВидыОбработки", "Товары"));

        Assert.Contains("не бывает табличных частей", error.Message);
        // Отказ называет состав вида: у перечисления это значения.
        Assert.Contains("Его состав: значения перечисления", error.Message);
    }

    // ───────────── HTTP-сервис: шаблоны URL и их методы ─────────────

    [Fact]
    public void AddUrlTemplate_Writes_Template_And_Is_Read_By_Loader()
    {
        // Шаблон URL — то, по чему платформа находит обработчик: без шаблона
        // адреса сервис объявлен впустую.
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var http = MetadataKind.ByKind("HTTPService")!;
        MetadataScaffolder.Add(p.ManifestPath, http, "ЗдAPI");

        var result = MetadataScaffolder.AddMember(
            p.ManifestPath, http, "ЗдAPI", MetadataMemberKind.UrlTemplate, "Пакет",
            template: "package/{name}");

        Assert.True(result.Changed);
        Assert.Equal("URLTemplate.Пакет", result.Element);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        var template = Assert.Single(entity.UrlTemplatesOrEmpty);
        Assert.Equal("Пакет", template.Name);
        // Ведущий «/» дописывается: в Конфигураторе шаблон пишется как «/package/{name}».
        Assert.Equal("/package/{name}", template.Template);
        Assert.Empty(template.Methods);
    }

    [Fact]
    public void AddUrlTemplateMethod_Appends_Method_To_Existing_Template()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var http = MetadataKind.ByKind("HTTPService")!;
        MetadataScaffolder.Add(p.ManifestPath, http, "ЗдAPI");
        MetadataScaffolder.AddUrlTemplate(p.ManifestPath, http, "ЗдAPI", "Пакет", "/package/{name}");

        var result = MetadataScaffolder.AddUrlTemplateMethod(
            p.ManifestPath, http, "ЗдAPI", "Пакет", "Получить", "get", "получитьПакет");

        Assert.True(result.Changed);
        Assert.Equal("url-template.Пакет.Method.Получить", result.Element);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        var method = Assert.Single(Assert.Single(entity.UrlTemplatesOrEmpty).Methods);
        Assert.Equal("Получить", method.Name);
        Assert.Equal("GET", method.HttpMethod);   // регистр приведён к платформенному
        Assert.Equal("получитьПакет", method.Handler);
    }

    [Fact]
    public void AddUrlTemplate_Twice_Is_Not_Error_And_Does_Not_Duplicate()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var http = MetadataKind.ByKind("HTTPService")!;
        MetadataScaffolder.Add(p.ManifestPath, http, "ЗдAPI");

        MetadataScaffolder.AddUrlTemplate(p.ManifestPath, http, "ЗдAPI", "Пакет", "/package/{name}");
        var second = MetadataScaffolder.AddUrlTemplate(
            p.ManifestPath, http, "ЗдAPI", "Пакет", "/другой/{name}");

        Assert.False(second.Changed);
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("/package/{name}", Assert.Single(entity.UrlTemplatesOrEmpty).Template);
    }

    [Fact]
    public void AddUrlTemplate_Without_Template_Throws()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var http = MetadataKind.ByKind("HTTPService")!;
        MetadataScaffolder.Add(p.ManifestPath, http, "ЗдAPI");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddUrlTemplate(p.ManifestPath, http, "ЗдAPI", "Пакет", "  "));

        Assert.Contains("--template", error.Message);
    }

    [Fact]
    public void AddUrlTemplate_For_Catalog_Throws_With_Composition()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddUrlTemplate(
                p.ManifestPath, Catalog, "ЗдНастройки", "Пакет", "/package/{name}"));

        Assert.Contains("не бывает шаблонов URL", error.Message);
        Assert.Contains("Его состав: реквизиты, табличные части", error.Message);
    }

    [Fact]
    public void AddUrlTemplateMethod_With_Unknown_HttpMethod_Throws()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var http = MetadataKind.ByKind("HTTPService")!;
        MetadataScaffolder.Add(p.ManifestPath, http, "ЗдAPI");
        MetadataScaffolder.AddUrlTemplate(p.ManifestPath, http, "ЗдAPI", "Пакет", "/package/{name}");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddUrlTemplateMethod(
                p.ManifestPath, http, "ЗдAPI", "Пакет", "Получить", "GTE", "получитьПакет"));

        Assert.Contains("GTE", error.Message);
        Assert.Contains("GET", error.Message);
    }

    [Fact]
    public void AddUrlTemplateMethod_For_Missing_Template_Throws_With_Hint()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var http = MetadataKind.ByKind("HTTPService")!;
        MetadataScaffolder.Add(p.ManifestPath, http, "ЗдAPI");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddUrlTemplateMethod(
                p.ManifestPath, http, "ЗдAPI", "Пакет", "Получить", "GET", "получитьПакет"));

        Assert.Contains("нет шаблона URL 'Пакет'", error.Message);
        Assert.Contains("add url-template", error.Message);
    }

    [Fact]
    public void RemoveUrlTemplate_And_Method_Are_Removed_From_Xml()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var http = MetadataKind.ByKind("HTTPService")!;
        MetadataScaffolder.Add(p.ManifestPath, http, "ЗдAPI");
        MetadataScaffolder.AddUrlTemplate(p.ManifestPath, http, "ЗдAPI", "Пакет", "/package/{name}");
        MetadataScaffolder.AddUrlTemplateMethod(
            p.ManifestPath, http, "ЗдAPI", "Пакет", "Получить", "GET", "получитьПакет");

        var method = MetadataScaffolder.RemoveUrlTemplateMethod(
            p.ManifestPath, http, "ЗдAPI", "Пакет", "Получить");
        Assert.Equal(MetadataEditOperation.Removed, method.Operation);

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Empty(Assert.Single(entity.UrlTemplatesOrEmpty).Methods);

        MetadataScaffolder.RemoveUrlTemplate(p.ManifestPath, http, "ЗдAPI", "Пакет");
        entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Empty(entity.UrlTemplatesOrEmpty);
    }

    // ───────────── удаление объекта ─────────────

    [Fact]
    public void Remove_Deletes_Object_File_And_Empty_Folder()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        var result = MetadataScaffolder.Remove(p.ManifestPath, Catalog, "ЗдНастройки");

        Assert.True(result.Changed);
        Assert.Equal("Object", result.Element);
        Assert.Equal("metadata/Catalogs/Справочник.ЗдНастройки.xml", result.File);
        Assert.False(File.Exists(Path.Combine(p.Root, result.File)));
        Assert.False(Directory.Exists(Path.Combine(p.Root, "metadata", "Catalogs")));
        Assert.Empty(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
    }

    [Fact]
    public void Remove_Keeps_Other_Objects_And_Manifest()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдОтчёты");

        MetadataScaffolder.Remove(p.ManifestPath, Catalog, "ЗдНастройки");

        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("ЗдОтчёты", entity.Name);
        Assert.Equal("metadata", ProjectManifest.Load(p.ManifestPath).Provides?.Metadata);
    }

    [Fact]
    public void Remove_Missing_Object_Throws()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.Remove(p.ManifestPath, Catalog, "ЗдНастройки"));

        Assert.Contains("не найден", error.Message);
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

    // ───────────── удаление из состава ─────────────

    [Fact]
    public void RemoveAttribute_Deletes_Only_That_Attribute()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("АдресСервиса", "Строка(200)"),
             new MetadataAttributeRequest("Повторов", "Число(3,0)")]);

        var result = MetadataScaffolder.RemoveAttribute(p.ManifestPath, Catalog, "ЗдНастройки", "Повторов");

        Assert.True(result.Changed);
        Assert.Equal("Attribute.Повторов", result.Element);
        Assert.Equal(MetadataEditOperation.Removed, result.Operation);
        // Остаётся именно тот реквизит, который не назван.
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("АдресСервиса", Assert.Single(entity.Attributes).Name);
    }

    [Fact]
    public void RemoveAttribute_Of_Last_One_Drops_Empty_ChildObjects()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("АдресСервиса", "Строка(200)")]);

        MetadataScaffolder.RemoveAttribute(p.ManifestPath, Catalog, "ЗдНастройки", "АдресСервиса");

        var xml = p.Read("metadata/Catalogs/Справочник.ЗдНастройки.xml");
        Assert.DoesNotContain("ChildObjects", xml);
        Assert.Empty(Assert.Single(
            MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata"))).Attributes);
    }

    [Fact]
    public void RemoveAttribute_Of_Missing_Lists_Available()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("АдресСервиса", "Строка(200)")]);

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.RemoveAttribute(p.ManifestPath, Catalog, "ЗдНастройки", "АресСервиса"));

        Assert.Contains("нет реквизита 'АресСервиса'", error.Message);
        Assert.Contains("Есть: АдресСервиса", error.Message);
    }

    [Fact]
    public void RemoveTabularSection_Deletes_Section_With_Columns()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("АдресСервиса", "Строка(200)")]);
        MetadataScaffolder.AddTabularSection(p.ManifestPath, Catalog, "ЗдНастройки", "Товары",
            [new MetadataAttributeRequest("Номенклатура", "Строка(100)")]);

        var result = MetadataScaffolder.RemoveTabularSection(p.ManifestPath, Catalog, "ЗдНастройки", "Товары");

        Assert.Equal("TabularSection.Товары", result.Element);
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Empty(entity.TabularSectionsOrEmpty);
        Assert.Equal("АдресСервиса", Assert.Single(entity.Attributes).Name);
    }

    [Fact]
    public void RemoveTabularSectionAttribute_Keeps_Section_And_Other_Columns()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");
        MetadataScaffolder.AddTabularSection(p.ManifestPath, Catalog, "ЗдНастройки", "Товары",
            [new MetadataAttributeRequest("Номенклатура", "Строка(100)"),
             new MetadataAttributeRequest("Количество", "Число(10,2)")]);

        var result = MetadataScaffolder.RemoveTabularSectionAttribute(
            p.ManifestPath, Catalog, "ЗдНастройки", "Товары", "Количество");

        Assert.Equal("TabularSection.Товары.Количество", result.Element);
        var ts = Assert.Single(Assert.Single(
            MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata"))).TabularSectionsOrEmpty);
        Assert.Equal("Номенклатура", Assert.Single(ts.Columns).Name);
    }

    [Fact]
    public void RemoveDimension_Deletes_Only_Dimension()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;
        MetadataScaffolder.Add(p.ManifestPath, register, "ЗдКурсы",
            dimensions: [new MetadataAttributeRequest("Валюта", "Строка(50)"),
                         new MetadataAttributeRequest("Организация", "Строка(100)")],
            resources: [new MetadataAttributeRequest("Курс", "Число(15,2)")]);

        var result = MetadataScaffolder.RemoveDimension(p.ManifestPath, register, "ЗдКурсы", "Валюта");

        Assert.True(result.Changed);
        Assert.Equal("Dimension.Валюта", result.Element);
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("Организация", Assert.Single(entity.DimensionsOrEmpty).Name);
        Assert.Equal("Курс", Assert.Single(entity.ResourcesOrEmpty).Name);
    }

    [Fact]
    public void RemoveDimension_Of_Missing_Lists_Available()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;
        MetadataScaffolder.Add(p.ManifestPath, register, "ЗдКурсы",
            dimensions: [new MetadataAttributeRequest("Валюта", "Строка(50)")]);

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.RemoveDimension(p.ManifestPath, register, "ЗдКурсы", "Валют"));

        Assert.Contains("нет измерения 'Валют'", error.Message);
        Assert.Contains("Есть: Валюта", error.Message);
    }

    [Fact]
    public void RemoveResource_Deletes_Only_Resource()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;
        MetadataScaffolder.Add(p.ManifestPath, register, "ЗдКурсы",
            dimensions: [new MetadataAttributeRequest("Валюта", "Строка(50)")],
            resources: [new MetadataAttributeRequest("Курс", "Число(15,2)"),
                        new MetadataAttributeRequest("Кратность", "Число(10,0)")]);

        var result = MetadataScaffolder.RemoveResource(p.ManifestPath, register, "ЗдКурсы", "Курс");

        Assert.True(result.Changed);
        Assert.Equal("Resource.Курс", result.Element);
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal("Кратность", Assert.Single(entity.ResourcesOrEmpty).Name);
        Assert.Equal("Валюта", Assert.Single(entity.DimensionsOrEmpty).Name);
    }

    [Fact]
    public void RemoveResource_For_Catalog_Throws_With_Composition()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.RemoveResource(p.ManifestPath, Catalog, "ЗдНастройки", "Курс"));

        Assert.Contains("не бывает ресурсов", error.Message);
        Assert.Contains("Его состав: реквизиты, табличные части", error.Message);
    }

    // ───────────── смена типа ─────────────

    [Fact]
    public void SetAttributeType_Changes_Type_And_Keeps_Uuid()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("Повторов", "Число(3,0)")]);
        var path = Path.Combine(p.Root, "metadata/Catalogs/Справочник.ЗдНастройки.xml");
        var uuidBefore = AttributeUuid(File.ReadAllText(path));

        var result = MetadataScaffolder.SetAttributeType(
            p.ManifestPath, Catalog, "ЗдНастройки", "Повторов", "Строка(50)");

        Assert.True(result.Changed);
        Assert.Equal(MetadataEditOperation.TypeChanged, result.Operation);
        Assert.Equal("Attribute.Повторов", result.Element);

        var after = File.ReadAllText(path);
        Assert.Contains("<v8:Type>xs:string</v8:Type>", after);
        Assert.Contains("<v8:Length>50</v8:Length>", after);
        // uuid реквизита тот же: у платформы это тот же реквизит, а не новый.
        Assert.Equal(uuidBefore, AttributeUuid(after));
        Assert.Equal("Строка",
            Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata"))).Attributes[0].Type.ToString());

        // Тот же тип ещё раз — файл не тронут.
        var second = MetadataScaffolder.SetAttributeType(
            p.ManifestPath, Catalog, "ЗдНастройки", "Повторов", "Строка(50)");
        Assert.False(second.Changed);
        Assert.Equal(after, File.ReadAllText(path));
    }

    [Fact]
    public void SetAttributeType_Keeps_Handwritten_Properties()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("Повторов", "Число(3,0)")]);
        var path = Path.Combine(p.Root, "metadata/Catalogs/Справочник.ЗдНастройки.xml");
        File.WriteAllText(path, File.ReadAllText(path).Replace(
            "<Name>Повторов</Name>", "<Name>Повторов</Name><ToolTip>Сколько раз повторить</ToolTip>"));

        MetadataScaffolder.SetAttributeType(p.ManifestPath, Catalog, "ЗдНастройки", "Повторов", "Число(5,0)");

        var xml = File.ReadAllText(path);
        Assert.Contains("<ToolTip>Сколько раз повторить</ToolTip>", xml);
        Assert.Contains("<v8:Digits>5</v8:Digits>", xml);
        Assert.DoesNotContain("<v8:Digits>3</v8:Digits>", xml);
    }

    [Fact]
    public void SetAttributeType_Of_Missing_Attribute_Throws_With_List()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки",
            [new MetadataAttributeRequest("Повторов", "Число(3,0)")]);

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.SetAttributeType(
                p.ManifestPath, Catalog, "ЗдНастройки", "Повтор", "Число(5,0)"));

        Assert.Contains("нет реквизита 'Повтор'", error.Message);
        Assert.Contains("Есть: Повторов", error.Message);
    }

    [Fact]
    public void SetTabularSectionAttributeType_Changes_Column_Type()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");
        MetadataScaffolder.AddTabularSection(p.ManifestPath, Catalog, "ЗдНастройки", "Товары",
            [new MetadataAttributeRequest("Количество", "Число(10,2)")]);

        var result = MetadataScaffolder.SetTabularSectionAttributeType(
            p.ManifestPath, Catalog, "ЗдНастройки", "Товары", "Количество", "Число(15,3)");

        Assert.Equal("TabularSection.Товары.Количество", result.Element);
        var xml = p.Read("metadata/Catalogs/Справочник.ЗдНастройки.xml");
        Assert.Contains("<v8:Digits>15</v8:Digits>", xml);
        Assert.Contains("<v8:FractionDigits>3</v8:FractionDigits>", xml);
    }

    [Fact]
    public void SetValueType_Changes_Constant_Type()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var constant = MetadataKind.ByKind("Constant")!;
        MetadataScaffolder.Add(p.ManifestPath, constant, "ЗдАдресСервиса", valueType: "Строка(200)");

        var result = MetadataScaffolder.SetValueType(p.ManifestPath, constant, "ЗдАдресСервиса", "Строка(500)");

        Assert.True(result.Changed);
        Assert.Equal("ValueType", result.Element);
        Assert.Equal("Строка", Assert.Single(
            MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata"))).ValueType!.ToString());
        Assert.Contains("<v8:Length>500</v8:Length>",
            p.Read("metadata/Constants/Константа.ЗдАдресСервиса.xml"));
    }

    [Fact]
    public void SetValueType_For_Catalog_Throws_With_Hint()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.SetValueType(p.ManifestPath, Catalog, "ЗдНастройки", "Строка"));

        Assert.Contains("не бывает типа значения", error.Message);
        Assert.Contains("set-type catalog.ЗдНастройки", error.Message);
    }

    [Fact]
    public void SetDimensionType_Changes_Type_And_Keeps_Uuid()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;
        MetadataScaffolder.Add(p.ManifestPath, register, "ЗдКурсы",
            dimensions: [new MetadataAttributeRequest("Валюта", "Строка(50)")]);
        var path = Path.Combine(p.Root, "metadata/InformationRegisters/РегистрСведений.ЗдКурсы.xml");
        var uuidBefore = MemberUuid(File.ReadAllText(path), "Dimension");

        var result = MetadataScaffolder.SetDimensionType(
            p.ManifestPath, register, "ЗдКурсы", "Валюта", "Строка(100)");

        Assert.True(result.Changed);
        Assert.Equal(MetadataEditOperation.TypeChanged, result.Operation);
        Assert.Equal("Dimension.Валюта", result.Element);

        var after = File.ReadAllText(path);
        Assert.Contains("<v8:Length>100</v8:Length>", after);
        // uuid измерения тот же: для платформы это то же измерение.
        Assert.Equal(uuidBefore, MemberUuid(after, "Dimension"));
        Assert.Equal("Строка", Assert.Single(
            MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata"))).DimensionsOrEmpty[0].Type.ToString());
    }

    [Fact]
    public void SetResourceType_Changes_Type()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;
        MetadataScaffolder.Add(p.ManifestPath, register, "ЗдКурсы",
            dimensions: [new MetadataAttributeRequest("Валюта", "Строка(50)")],
            resources: [new MetadataAttributeRequest("Курс", "Число(15,2)")]);

        var result = MetadataScaffolder.SetResourceType(
            p.ManifestPath, register, "ЗдКурсы", "Курс", "Число(15,4)");

        Assert.True(result.Changed);
        Assert.Equal("Resource.Курс", result.Element);
        var after = p.Read("metadata/InformationRegisters/РегистрСведений.ЗдКурсы.xml");
        Assert.Contains("<v8:Digits>15</v8:Digits>", after);
        Assert.Contains("<v8:FractionDigits>4</v8:FractionDigits>", after);
        Assert.Equal("Число", Assert.Single(
            MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata"))).ResourcesOrEmpty[0].Type.ToString());
    }

    [Fact]
    public void SetResourceType_Of_Missing_Resource_Throws_With_List()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;
        MetadataScaffolder.Add(p.ManifestPath, register, "ЗдКурсы",
            resources: [new MetadataAttributeRequest("Курс", "Число(15,2)")]);

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.SetResourceType(p.ManifestPath, register, "ЗдКурсы", "КурсВалюты", "Число(15,4)"));

        Assert.Contains("нет ресурса 'КурсВалюты'", error.Message);
        Assert.Contains("Есть: Курс", error.Message);
    }

    /// <summary>
    /// Измерение и реквизит с одним именем — разные члены состава, и uuid у них
    /// разные: <c>MetadataUuid.Child</c> считается от тега, а не от имени.
    /// </summary>
    [Fact]
    public void Dimension_And_Attribute_With_Same_Name_Have_Different_Uuids()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        var register = MetadataKind.ByKind("InformationRegister")!;
        MetadataScaffolder.Add(p.ManifestPath, register, "ЗдКурсы",
            attributes: [new MetadataAttributeRequest("Валюта", "Строка(50)")],
            dimensions: [new MetadataAttributeRequest("Валюта", "Строка(50)")]);

        var xml = p.Read("metadata/InformationRegisters/РегистрСведений.ЗдКурсы.xml");
        var dimensionUuid = MemberUuid(xml, "Dimension");
        var attributeUuid = MemberUuid(xml, "Attribute");

        Assert.NotEqual("", dimensionUuid);
        Assert.NotEqual("", attributeUuid);
        Assert.NotEqual(dimensionUuid, attributeUuid);
    }

    // ───────────── значения перечисления (состав перечисления) ─────────────

    /// <summary>
    /// Значение перечисления дописывается в готовое перечисление тем же
    /// элементом, что и при создании объекта: <c>add enum --value</c> и
    /// <c>add enum-value</c> дают один и тот же XML (и тот же uuid значения).
    /// </summary>
    [Fact]
    public void AddEnumValue_Appends_Value_And_Is_Read_By_Loader()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Enum, "Зд_ВидыОбработки", enumValues: ["Чтение"]);

        var result = MetadataScaffolder.AddEnumValue(
            p.ManifestPath, Enum, "Зд_ВидыОбработки", "Запись");

        Assert.True(result.Changed);
        Assert.Equal("EnumValue.Запись", result.Element);
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal(new[] { "Чтение", "Запись" }, entity.EnumValues);

        // uuid значения — тот же, что дал бы `add enum --value Запись`:
        // MetadataUuid.Child(uuid перечисления, имя значения).
        var xml = p.Read("metadata/Enums/Перечисление.Зд_ВидыОбработки.xml");
        Assert.Contains("<Name>Запись</Name>", xml);
        var valueUuid = MetadataUuid.Child(MemberUuid(xml, "Enum")!, "Запись");
        Assert.Contains($"<EnumValue uuid=\"{valueUuid}\"", xml);
    }

    [Fact]
    public void AddEnumValue_Twice_Is_Not_Error_And_Does_Not_Duplicate()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Enum, "Зд_ВидыОбработки", enumValues: ["Чтение"]);

        var result = MetadataScaffolder.AddEnumValue(
            p.ManifestPath, Enum, "Зд_ВидыОбработки", "Чтение");

        Assert.False(result.Changed);
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal(new[] { "Чтение" }, entity.EnumValues);
    }

    [Fact]
    public void RemoveEnumValue_Deletes_Only_That_Value()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Enum, "Зд_ВидыОбработки",
            enumValues: ["Чтение", "Запись"]);

        var result = MetadataScaffolder.RemoveEnumValue(p.ManifestPath, Enum, "Зд_ВидыОбработки", "Чтение");

        Assert.Equal(MetadataEditOperation.Removed, result.Operation);
        Assert.Equal("EnumValue.Чтение", result.Element);
        var entity = Assert.Single(MetadataLoader.ReadContribution(Path.Combine(p.Root, "metadata")));
        Assert.Equal(new[] { "Запись" }, entity.EnumValues);
    }

    [Fact]
    public void AddEnumValue_For_Catalog_Throws_With_Composition()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Catalog, "ЗдНастройки");

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.AddEnumValue(p.ManifestPath, Catalog, "ЗдНастройки", "Чтение"));

        Assert.Contains("не бывает значений перечисления", error.Message);
        Assert.Contains("Его состав: реквизиты, табличные части", error.Message);
    }

    /// <summary>
    /// У значения перечисления нет типа: <c>set-type</c> по нему — ошибка с
    /// объяснением, а не молчаливая запись пустого <c>Properties/Type</c>.
    /// </summary>
    [Fact]
    public void SetMemberType_Of_EnumValue_Throws_No_Type()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Enum, "Зд_ВидыОбработки", enumValues: ["Чтение"]);

        var error = Assert.Throws<InvalidOperationException>(() => MetadataScaffolder.SetMemberType(
            p.ManifestPath, Enum, "Зд_ВидыОбработки", MetadataMemberKind.EnumValue, "Чтение", "Строка(10)"));

        Assert.Contains("нет типа", error.Message);
        Assert.Contains("Тип есть у: реквизиты", error.Message);
    }

    [Fact]
    public void RemoveEnumValue_Of_Missing_Lists_Available()
    {
        using var p = new TempProject();
        p.Manifest("""{ "version": 3, "name": "zod-1c", "modules": [] }""");
        MetadataScaffolder.Add(p.ManifestPath, Enum, "Зд_ВидыОбработки", enumValues: ["Чтение"]);

        var error = Assert.Throws<InvalidOperationException>(() =>
            MetadataScaffolder.RemoveEnumValue(p.ManifestPath, Enum, "Зд_ВидыОбработки", "Запись"));

        Assert.Contains("нет значения перечисления 'Запись'", error.Message);
        Assert.Contains("Есть: Чтение", error.Message);
    }

    /// <summary><c>uuid</c> реквизита из XML вклада — для проверки, что смена типа его не меняет.</summary>
    private static string? AttributeUuid(string xml) => MemberUuid(xml, "Attribute");

    /// <summary><c>uuid</c> члена состава с указанным тегом (<c>Attribute</c>, <c>Dimension</c>, …).</summary>
    private static string MemberUuid(string xml, string tag)
        => System.Text.RegularExpressions.Regex.Match(xml, $"<{tag} uuid=\"([^\"]+)\"")
            .Groups[1].Value;
}
