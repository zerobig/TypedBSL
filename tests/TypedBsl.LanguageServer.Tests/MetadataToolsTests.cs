using System.Text.Json;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.LanguageServer;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Кастомные запросы мастера «TypedBSL: добавить объект метаданных» (PKG-7h):
/// <c>typedbsl/metadata/kinds</c> (список видов для QuickPick) и
/// <c>typedbsl/metadata/add</c> (тот же <see cref="MetadataScaffolder"/>, что у
/// <c>typedbsl metadata add</c>), плюс состав вклада в
/// <c>typedbsl/projects/list</c> (группа «Метаданные вклада» в панели «Проект»).
/// </summary>
public class MetadataToolsTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string version = "2")
        {
            Root = Path.Combine(Path.GetTempPath(), "ls-metadata-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            File.WriteAllText(ManifestPath,
                $$"""{ "version": {{version}}, "name": "zod-1c", "modules": [] }""");
        }

        public string ContributionFile(string relative)
            => Path.Combine(Root, "metadata", relative.Replace('/', Path.DirectorySeparatorChar));

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    // ───────────── typedbsl/metadata/kinds ─────────────

    [Fact]
    public async Task Kinds_Lists_Every_Metadata_Kind_With_Russian_Title()
    {
        var handler = new MetadataKindsHandler();

        var result = await handler.Handle(new MetadataKindsParams(), CancellationToken.None);

        Assert.Equal(MetadataKind.All.Count, result.Kinds.Count);
        var catalog = Assert.Single(result.Kinds, k => k.Kind == "Catalog");
        Assert.Equal("Справочник", catalog.Title);
        Assert.Equal("Catalogs", catalog.Folder);
        // Состав вида — списком кодов: у справочника реквизиты и табличные части.
        Assert.Equal(new[] { "attribute", "tabular-section" }, catalog.Members);
        Assert.Equal(new[] { "attribute", "tabular-section" }, catalog.Editable);

        // Перечисление: состав — значения (мастер спрашивает их, а не реквизиты).
        var @enum = Assert.Single(result.Kinds, k => k.Kind == "Enum");
        Assert.Equal(new[] { "enum-value" }, @enum.Members);
        Assert.Equal(new[] { "enum-value" }, @enum.Editable);
    }

    [Fact]
    public async Task Kinds_Describe_Composition_By_Kind_And_Mark_Editable_Part()
    {
        // Константа и параметр сеанса — «объекты-значения» (мастер спрашивает
        // тип значения, а не реквизиты); HTTP-сервис — вид без типов языка;
        // у регистра сведений табличных частей не бывает, зато есть измерения
        // и ресурсы — все три части состава мастера и правятся.
        var handler = new MetadataKindsHandler();

        var result = await handler.Handle(new MetadataKindsParams(), CancellationToken.None);

        var constant = Assert.Single(result.Kinds, k => k.Kind == "Constant");
        Assert.Equal("Константа", constant.Title);
        Assert.Equal(new[] { "value-type" }, constant.Members);
        Assert.Equal(new[] { "value-type" }, constant.Editable);

        var session = Assert.Single(result.Kinds, k => k.Kind == "SessionParameter");
        Assert.Equal("Параметр сеанса", session.Title);
        Assert.Equal(new[] { "value-type" }, session.Members);

        var http = Assert.Single(result.Kinds, k => k.Kind == "HTTPService");
        Assert.Equal("HTTP-сервис", http.Title);
        Assert.Equal(new[] { "url-template" }, http.Members);
        Assert.Equal(new[] { "url-template" }, http.Editable);

        var register = Assert.Single(result.Kinds, k => k.Kind == "InformationRegister");
        Assert.Equal("Регистр сведений", register.Title);
        Assert.Equal(new[] { "dimension", "resource", "attribute" }, register.Members);
        Assert.Equal(new[] { "dimension", "resource", "attribute" }, register.Editable);
        Assert.DoesNotContain("tabular-section", register.Members);
    }

    // ───────────── typedbsl/metadata/add ─────────────

    [Fact]
    public async Task Add_Creates_Object_With_Attributes_And_Deterministic_Uuid()
    {
        using var p = new TempProject();
        var handler = new MetadataAddHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath,
            Kind = "Catalog",
            Name = "ЗдНастройки",
            Attributes = new List<MetadataAttributeParams>
            {
                new() { Name = "АдресСервиса", Type = "Строка(200)" },
            },
        }, CancellationToken.None);

        Assert.True(result.Ok, result.Error);
        Assert.True(result.Created);
        Assert.Equal("Catalog", result.Kind);
        Assert.Equal("ЗдНастройки", result.Name);
        Assert.Equal(new[] { "АдресСервиса" }, result.Attributes);
        // uuid детерминированный: тот же, что посчитал бы CLI для этого пакета.
        Assert.Equal(MetadataUuid.Entity("zod-1c", "Catalog", "ЗдНастройки"), result.Uuid);
        Assert.Equal("metadata/Catalogs/Справочник.ЗдНастройки.xml", result.File);
        Assert.True(File.Exists(result.FullPath));
        Assert.Equal(p.ContributionFile("Catalogs/Справочник.ЗдНастройки.xml"), result.FullPath);

        // Манифест дописан командой: provides.metadata и версия формата.
        Assert.True(result.ManifestChanged);
        var manifest = File.ReadAllText(p.ManifestPath);
        Assert.Contains("\"metadata\": \"metadata\"", manifest);
        Assert.Contains("\"version\": 3", manifest);
    }

    [Fact]
    public async Task Add_Repeated_Keeps_Hand_Edited_File()
    {
        using var p = new TempProject();
        var handler = new MetadataAddHandler(new ProjectLoader());
        var first = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Catalog", Name = "ЗдНастройки",
        }, CancellationToken.None);
        Assert.True(first.Created);

        // Автор дописал в XML своё свойство — повторный add его не затирает.
        var xml = File.ReadAllText(first.FullPath);
        var edited = xml.Replace("<Name>ЗдНастройки</Name>", "<Name>ЗдНастройки</Name><!-- ручная правка -->");
        File.WriteAllText(first.FullPath, edited);

        var second = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Catalog", Name = "ЗдНастройки",
        }, CancellationToken.None);

        Assert.True(second.Ok, second.Error);
        Assert.False(second.Created);
        Assert.Equal(first.Uuid, second.Uuid);
        Assert.Equal(edited, File.ReadAllText(first.FullPath));
    }

    [Fact]
    public async Task Add_Accepts_Russian_Kind_Name()
    {
        using var p = new TempProject();
        var handler = new MetadataAddHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Справочник", Name = "ЗдНастройки",
        }, CancellationToken.None);

        Assert.True(result.Ok, result.Error);
        Assert.Equal("Catalog", result.Kind);
        Assert.True(File.Exists(result.FullPath));
    }

    [Fact]
    public async Task Add_Enum_With_Values_Writes_Values()
    {
        using var p = new TempProject();
        var handler = new MetadataAddHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath,
            Kind = "Enum",
            Name = "Зд_ВидыОбработки",
            Values = new List<string> { "Чтение", "Запись" },
        }, CancellationToken.None);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(new[] { "Чтение", "Запись" }, result.Values);
        Assert.Equal("metadata/Enums/Перечисление.Зд_ВидыОбработки.xml", result.File);
        Assert.Contains("Чтение", File.ReadAllText(result.FullPath));
    }

    /// <summary>
    /// Регистр создаётся сразу с измерениями и ресурсами; ответ возвращает имена
    /// созданных членов состава (как и <c>Attributes</c>) — мастер показывает их
    /// в уведомлении, не перечитывая файл.
    /// </summary>
    [Fact]
    public async Task Add_Register_With_Dimensions_And_Resources_Echoes_Them()
    {
        using var p = new TempProject();
        var handler = new MetadataAddHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath,
            Kind = "InformationRegister",
            Name = "ЗдКурсы",
            Dimensions = new List<MetadataAttributeParams>
            {
                new() { Name = "Валюта", Type = "Строка(3)" },
            },
            Resources = new List<MetadataAttributeParams>
            {
                new() { Name = "Курс", Type = "Число(15,4)" },
            },
        }, CancellationToken.None);

        Assert.True(result.Ok, result.Error);
        Assert.Equal(new[] { "Валюта" }, result.Dimensions);
        Assert.Equal(new[] { "Курс" }, result.Resources);
        Assert.Equal("metadata/InformationRegisters/РегистрСведений.ЗдКурсы.xml", result.File);

        var xml = File.ReadAllText(result.FullPath);
        Assert.Contains("<Dimension uuid=", xml);
        Assert.Contains("<Resource uuid=", xml);
    }

    [Fact]
    public async Task Add_Dimension_For_Catalog_Is_Error_With_Composition()
    {
        using var p = new TempProject();
        var handler = new MetadataAddHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath,
            Kind = "Catalog",
            Name = "ЗдНастройки",
            Dimensions = new List<MetadataAttributeParams>
            {
                new() { Name = "Валюта", Type = "Строка(3)" },
            },
        }, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("не бывает измерений", result.Error!);
        Assert.Contains("Его состав: реквизиты, табличные части", result.Error!);
    }

    /// <summary>
    /// Регистр без измерений и ресурсов — тоже законный ответ: пустые списки, а
    /// не <c>null</c>, чтобы клиент не проверял поле на null.
    /// </summary>
    [Fact]
    public async Task Add_Register_Without_Members_Returns_Empty_Lists()
    {
        using var p = new TempProject();
        var handler = new MetadataAddHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "InformationRegister", Name = "ЗдКурсы",
        }, CancellationToken.None);

        Assert.True(result.Ok, result.Error);
        Assert.Empty(result.Dimensions);
        Assert.Empty(result.Resources);
    }

    // ───────────── ошибки ввода: ответ с текстом, а не исключение ─────────────

    [Fact]
    public async Task Add_Unknown_Kind_Is_Error_With_Available_Kinds()
    {
        using var p = new TempProject();
        var handler = new MetadataAddHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "spravochnik", Name = "ЗдНастройки",
        }, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("неизвестный вид 'spravochnik'", result.Error);
        Assert.Contains("Catalog", result.Error);
        // Ничего не записано: ни файла вклада, ни правки манифеста.
        Assert.False(Directory.Exists(Path.Combine(p.Root, "metadata")));
        Assert.DoesNotContain("provides", File.ReadAllText(p.ManifestPath));
    }

    [Fact]
    public async Task Add_Unrecognized_Attribute_Type_Is_Error()
    {
        using var p = new TempProject();
        var handler = new MetadataAddHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath,
            Kind = "Catalog",
            Name = "ЗдНастройки",
            Attributes = new List<MetadataAttributeParams>
            {
                new() { Name = "АдресСервиса", Type = "СправочникСсылка." },
            },
        }, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("АдресСервиса", result.Error);
    }

    [Fact]
    public async Task Add_Values_For_Non_Enum_Is_Error()
    {
        using var p = new TempProject();
        var handler = new MetadataAddHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath,
            Kind = "Catalog",
            Name = "ЗдНастройки",
            Values = new List<string> { "Чтение" },
        }, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("перечислени", result.Error);
    }

    [Fact]
    public async Task Add_Without_Manifest_Is_Error()
    {
        var handler = new MetadataAddHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataAddParams
        {
            Manifest = "", Kind = "Catalog", Name = "ЗдНастройки",
        }, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("манифест", (result.Error ?? string.Empty).ToLowerInvariant());
    }

    // ───────────── состав вклада в панели «Проект» ─────────────

    [Fact]
    public async Task ProjectsList_Shows_Contribution_Objects()
    {
        using var p = new TempProject();
        var added = await new MetadataAddHandler(new ProjectLoader()).Handle(
            new MetadataAddParams
            {
                Manifest = p.ManifestPath,
                Kind = "Catalog",
                Name = "ЗдНастройки",
                Attributes = new List<MetadataAttributeParams>
                {
                    new() { Name = "АдресСервиса", Type = "Строка(200)" },
                },
            }, CancellationToken.None);
        Assert.True(added.Ok, added.Error);

        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());
        var list = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { p.ManifestPath } },
            CancellationToken.None);

        var project = Assert.Single(list.Projects);
        Assert.Equal("metadata", project.MetadataContribution);
        var entity = Assert.Single(project.Metadata);
        Assert.Equal("Catalog", entity.Kind);
        Assert.Equal("Справочник", entity.Title);
        Assert.Equal("ЗдНастройки", entity.Name);
        Assert.Equal(added.Uuid, entity.Uuid);
        Assert.Equal(added.FullPath, entity.File);
        var attribute = Assert.Single(entity.Attributes);
        Assert.StartsWith("АдресСервиса: Строка", attribute);
    }

    [Fact]
    public async Task ProjectsList_Without_Contribution_Has_No_Metadata_Group()
    {
        using var p = new TempProject();
        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());

        var list = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { p.ManifestPath } },
            CancellationToken.None);

        var project = Assert.Single(list.Projects);
        Assert.Null(project.MetadataContribution);
        Assert.Empty(project.Metadata);
    }

    // ───────────── typedbsl/metadata/edit ─────────────

    [Fact]
    public async Task Edit_Adds_Attribute_To_Existing_Object()
    {
        using var p = new TempProject();
        var add = new MetadataAddHandler(new ProjectLoader());
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Catalog", Name = "ЗдНастройки",
        }, CancellationToken.None);

        var edit = new MetadataEditHandler(new ProjectLoader());
        var result = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-attribute",
            Kind = "Catalog", Object = "ЗдНастройки", Name = "Повторов", Type = "Число(3,0)",
        }, CancellationToken.None);

        Assert.True(result.Ok, result.Error);
        Assert.True(result.Changed);
        Assert.Equal("Attribute.Повторов", result.Element);
        Assert.Equal("metadata/Catalogs/Справочник.ЗдНастройки.xml", result.File);
        Assert.Contains("Повторов", File.ReadAllText(result.FullPath));

        // Повторное добавление того же реквизита — не ошибка и не дубль.
        var second = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-attribute",
            Kind = "Catalog", Object = "ЗдНастройки", Name = "Повторов", Type = "Число(3,0)",
        }, CancellationToken.None);
        Assert.True(second.Ok, second.Error);
        Assert.False(second.Changed);
    }

    [Fact]
    public async Task Edit_Adds_TabularSection_With_Columns_And_Removes_Object()
    {
        using var p = new TempProject();
        var add = new MetadataAddHandler(new ProjectLoader());
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Catalog", Name = "ЗдНастройки",
        }, CancellationToken.None);

        var edit = new MetadataEditHandler(new ProjectLoader());
        var section = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-tabular-section",
            Kind = "Catalog", Object = "ЗдНастройки", Name = "Товары",
            Attributes = new List<MetadataAttributeParams>
            {
                new() { Name = "Номенклатура", Type = "Строка(100)" },
            },
        }, CancellationToken.None);
        Assert.True(section.Ok, section.Error);
        Assert.Equal("TabularSection.Товары", section.Element);
        Assert.Contains("Номенклатура", File.ReadAllText(section.FullPath));

        var removed = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "remove",
            Kind = "Catalog", Object = "ЗдНастройки",
        }, CancellationToken.None);
        Assert.True(removed.Ok, removed.Error);
        Assert.Equal("Object", removed.Element);
        Assert.False(File.Exists(removed.FullPath));
    }

    [Fact]
    public async Task Edit_Unknown_Action_And_Missing_Object_Fail_With_Text()
    {
        using var p = new TempProject();
        var edit = new MetadataEditHandler(new ProjectLoader());

        var unknown = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "rename",
            Kind = "Catalog", Object = "ЗдНастройки",
        }, CancellationToken.None);
        Assert.False(unknown.Ok);
        Assert.Contains("неизвестное действие", unknown.Error!);

        var missing = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-attribute",
            Kind = "Catalog", Object = "ЗдНастройки", Name = "Повторов", Type = "Число(3,0)",
        }, CancellationToken.None);
        Assert.False(missing.Ok);
        Assert.Contains("не найден", missing.Error!);
    }

    [Fact]
    public async Task Edit_Constant_Add_Attribute_Fails_With_Text()
    {
        using var p = new TempProject();
        var add = new MetadataAddHandler(new ProjectLoader());
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Constant", Name = "ЗдАдресСервиса", Type = "Строка(200)",
        }, CancellationToken.None);

        var edit = new MetadataEditHandler(new ProjectLoader());
        var result = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-attribute",
            Kind = "Constant", Object = "ЗдАдресСервиса", Name = "X", Type = "Строка",
        }, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("не бывает реквизитов", result.Error!);
    }

    [Fact]
    public async Task Edit_Sets_Type_And_Removes_Members()
    {
        using var p = new TempProject();
        var add = new MetadataAddHandler(new ProjectLoader());
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Catalog", Name = "ЗдНастройки",
            Attributes = new List<MetadataAttributeParams>
            {
                new() { Name = "Повторов", Type = "Число(3,0)" },
            },
        }, CancellationToken.None);
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Constant", Name = "ЗдАдресСервиса", Type = "Строка(200)",
        }, CancellationToken.None);

        var edit = new MetadataEditHandler(new ProjectLoader());
        var section = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-tabular-section",
            Kind = "Catalog", Object = "ЗдНастройки", Name = "Товары",
            Attributes = new List<MetadataAttributeParams>
            {
                new() { Name = "Количество", Type = "Число(10,2)" },
            },
        }, CancellationToken.None);
        Assert.True(section.Ok, section.Error);

        // Смена типа: реквизит объекта, реквизит ТЧ и тип значения константы.
        var attribute = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "set-attribute-type",
            Kind = "Catalog", Object = "ЗдНастройки", Name = "Повторов", Type = "Число(5,0)",
        }, CancellationToken.None);
        Assert.True(attribute.Ok, attribute.Error);
        Assert.True(attribute.Changed);
        Assert.Equal("Attribute.Повторов", attribute.Element);

        var column = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "set-ts-attribute-type",
            Kind = "Catalog", Object = "ЗдНастройки", TabularSection = "Товары",
            Name = "Количество", Type = "Число(15,3)",
        }, CancellationToken.None);
        Assert.True(column.Ok, column.Error);
        Assert.Equal("TabularSection.Товары.Количество", column.Element);

        var value = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "set-value-type",
            Kind = "Constant", Object = "ЗдАдресСервиса", Type = "Строка(500)",
        }, CancellationToken.None);
        Assert.True(value.Ok, value.Error);
        Assert.Equal("ValueType", value.Element);

        Assert.Contains("<v8:Digits>15</v8:Digits>", File.ReadAllText(attribute.FullPath));
        Assert.Contains("<v8:Length>500</v8:Length>", File.ReadAllText(value.FullPath));

        // Удаление из состава: колонка, ТЧ, реквизит.
        var removedColumn = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "remove-ts-attribute",
            Kind = "Catalog", Object = "ЗдНастройки", TabularSection = "Товары", Name = "Количество",
        }, CancellationToken.None);
        Assert.True(removedColumn.Ok, removedColumn.Error);
        Assert.Equal("TabularSection.Товары.Количество", removedColumn.Element);

        var removedSection = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "remove-tabular-section",
            Kind = "Catalog", Object = "ЗдНастройки", Name = "Товары",
        }, CancellationToken.None);
        Assert.True(removedSection.Ok, removedSection.Error);

        var removedAttribute = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "remove-attribute",
            Kind = "Catalog", Object = "ЗдНастройки", Name = "Повторов",
        }, CancellationToken.None);
        Assert.True(removedAttribute.Ok, removedAttribute.Error);

        var final = File.ReadAllText(removedAttribute.FullPath);
        Assert.DoesNotContain("Повторов", final);
        Assert.DoesNotContain("TabularSection", final);
    }

    /// <summary>
    /// Измерения и ресурсы правятся теми же действиями, что и реквизиты:
    /// добавить, сменить тип, удалить. У регистра одно имя может быть и
    /// измерением, и ресурсом — действия разделены тегом состава.
    /// </summary>
    [Fact]
    public async Task Edit_Adds_Sets_Type_And_Removes_Dimensions_And_Resources()
    {
        using var p = new TempProject();
        var add = new MetadataAddHandler(new ProjectLoader());
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "InformationRegister", Name = "ЗдКурсы",
            Dimensions = new List<MetadataAttributeParams>
            {
                new() { Name = "Валюта", Type = "Строка(3)" },
            },
        }, CancellationToken.None);

        var edit = new MetadataEditHandler(new ProjectLoader());

        var resource = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-resource",
            Kind = "InformationRegister", Object = "ЗдКурсы", Name = "Курс", Type = "Число(15,2)",
        }, CancellationToken.None);
        Assert.True(resource.Ok, resource.Error);
        Assert.True(resource.Changed);
        Assert.Equal("Resource.Курс", resource.Element);

        var dimension = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-dimension",
            Kind = "InformationRegister", Object = "ЗдКурсы", Name = "Организация", Type = "Строка(100)",
        }, CancellationToken.None);
        Assert.True(dimension.Ok, dimension.Error);
        Assert.Equal("Dimension.Организация", dimension.Element);

        var dimensionType = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "set-dimension-type",
            Kind = "InformationRegister", Object = "ЗдКурсы", Name = "Валюта", Type = "Строка(10)",
        }, CancellationToken.None);
        Assert.True(dimensionType.Ok, dimensionType.Error);
        Assert.True(dimensionType.Changed);
        Assert.Equal("Dimension.Валюта", dimensionType.Element);

        var resourceType = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "set-resource-type",
            Kind = "InformationRegister", Object = "ЗдКурсы", Name = "Курс", Type = "Число(15,4)",
        }, CancellationToken.None);
        Assert.True(resourceType.Ok, resourceType.Error);
        Assert.Equal("Resource.Курс", resourceType.Element);

        var xml = File.ReadAllText(resourceType.FullPath);
        Assert.Contains("<v8:Length>10</v8:Length>", xml);
        Assert.Contains("<v8:FractionDigits>4</v8:FractionDigits>", xml);

        var removedDimension = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "remove-dimension",
            Kind = "InformationRegister", Object = "ЗдКурсы", Name = "Организация",
        }, CancellationToken.None);
        Assert.True(removedDimension.Ok, removedDimension.Error);
        Assert.Equal("Dimension.Организация", removedDimension.Element);

        var removedResource = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "remove-resource",
            Kind = "InformationRegister", Object = "ЗдКурсы", Name = "Курс",
        }, CancellationToken.None);
        Assert.True(removedResource.Ok, removedResource.Error);

        var final = File.ReadAllText(removedResource.FullPath);
        // Ищем по имени члена состава: «Курс» есть и в имени объекта «ЗдКурсы».
        Assert.DoesNotContain("<Name>Организация</Name>", final);
        Assert.DoesNotContain("<Name>Курс</Name>", final);
        // Измерение «Валюта» на месте — чужие члены состава не задеты.
        Assert.Contains("<Name>Валюта</Name>", final);
    }

    /// <summary>
    /// Значения перечисления правятся теми же действиями состава, что измерения и
    /// ресурсы: <c>add-enum-value</c>, <c>remove-enum-value</c>. Действия называет
    /// таблица членов состава — отдельной ветки на значение перечисления нет.
    /// </summary>
    [Fact]
    public async Task Edit_Adds_And_Removes_Enum_Values()
    {
        using var p = new TempProject();
        var add = new MetadataAddHandler(new ProjectLoader());
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Enum", Name = "Зд_ВидыОбработки",
            Values = new List<string> { "Чтение" },
        }, CancellationToken.None);

        var edit = new MetadataEditHandler(new ProjectLoader());
        var added = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-enum-value",
            Kind = "Enum", Object = "Зд_ВидыОбработки", Name = "Запись",
        }, CancellationToken.None);
        Assert.True(added.Ok, added.Error);
        Assert.True(added.Changed);
        Assert.Equal("EnumValue.Запись", added.Element);

        var xml = File.ReadAllText(added.FullPath);
        Assert.Contains("<Name>Чтение</Name>", xml);
        Assert.Contains("<Name>Запись</Name>", xml);

        var removed = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "remove-enum-value",
            Kind = "Enum", Object = "Зд_ВидыОбработки", Name = "Чтение",
        }, CancellationToken.None);
        Assert.True(removed.Ok, removed.Error);
        Assert.Equal("EnumValue.Чтение", removed.Element);
        var after = File.ReadAllText(removed.FullPath);
        Assert.DoesNotContain("<Name>Чтение</Name>", after);
        Assert.Contains("<Name>Запись</Name>", after);
    }

    /// <summary>
    /// Шаблон URL и его метод правятся теми же действиями, что и остальной
    /// состав: <c>add-url-template</c> (шаблон адреса — поле <c>template</c>) и
    /// <c>add-url-method</c> (контейнер — <c>urlTemplate</c>, плюс
    /// <c>httpMethod</c> и <c>handler</c>). Удаление — обратными действиями.
    /// </summary>
    [Fact]
    public async Task Edit_Adds_And_Removes_Url_Template_And_Method()
    {
        using var p = new TempProject();
        var add = new MetadataAddHandler(new ProjectLoader());
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "HTTPService", Name = "ЗдAPI",
        }, CancellationToken.None);

        var edit = new MetadataEditHandler(new ProjectLoader());
        var template = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-url-template",
            Kind = "HTTPService", Object = "ЗдAPI", Name = "Пакет",
            Template = "/package/{name}",
        }, CancellationToken.None);
        Assert.True(template.Ok, template.Error);
        Assert.True(template.Changed);
        Assert.Equal("URLTemplate.Пакет", template.Element);
        Assert.Contains("<Template>/package/{name}</Template>", File.ReadAllText(template.FullPath));

        var method = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-url-method",
            Kind = "HTTPService", Object = "ЗдAPI", Name = "Получить",
            UrlTemplate = "Пакет", HttpMethod = "GET", Handler = "получитьПакет",
        }, CancellationToken.None);
        Assert.True(method.Ok, method.Error);
        Assert.Equal("url-template.Пакет.Method.Получить", method.Element);
        var xml = File.ReadAllText(method.FullPath);
        Assert.Contains("<HTTPMethod>GET</HTTPMethod>", xml);
        Assert.Contains("<Handler>получитьПакет</Handler>", xml);

        var removed = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "remove-url-template",
            Kind = "HTTPService", Object = "ЗдAPI", Name = "Пакет",
        }, CancellationToken.None);
        Assert.True(removed.Ok, removed.Error);
        Assert.DoesNotContain("URLTemplate", File.ReadAllText(removed.FullPath));
    }

    /// <summary>
    /// Действия вида (<c>actions</c>) выводятся из таблицы членов состава: у
    /// перечисления — добавить и удалить значение, у константы — только сменить
    /// тип, у HTTP-сервиса — добавить и удалить шаблон URL.
    /// </summary>
    [Fact]
    public async Task Kinds_Actions_Follow_Member_Table()
    {
        var handler = new MetadataKindsHandler();

        var result = await handler.Handle(new MetadataKindsParams(), CancellationToken.None);

        var @enum = Assert.Single(result.Kinds, k => k.Kind == "Enum");
        Assert.Equal(new[] { "add-enum-value", "remove-enum-value" }, @enum.Actions);

        var constant = Assert.Single(result.Kinds, k => k.Kind == "Constant");
        Assert.Equal(new[] { "set-value-type" }, constant.Actions);

        var http = Assert.Single(result.Kinds, k => k.Kind == "HTTPService");
        Assert.Equal(new[] { "add-url-template", "remove-url-template" }, http.Actions);

        var catalog = Assert.Single(result.Kinds, k => k.Kind == "Catalog");
        Assert.Equal(new[]
        {
            "add-attribute", "remove-attribute", "set-attribute-type",
            "add-tabular-section", "remove-tabular-section",
        }, catalog.Actions);

        var register = Assert.Single(result.Kinds, k => k.Kind == "InformationRegister");
        Assert.Equal(new[]
        {
            "add-dimension", "remove-dimension", "set-dimension-type",
            "add-resource", "remove-resource", "set-resource-type",
            "add-attribute", "remove-attribute", "set-attribute-type",
        }, register.Actions);
    }

    [Fact]
    public async Task Edit_Dimension_For_Catalog_Fails_With_Text()
    {
        using var p = new TempProject();
        var add = new MetadataAddHandler(new ProjectLoader());
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Catalog", Name = "ЗдНастройки",
        }, CancellationToken.None);

        var edit = new MetadataEditHandler(new ProjectLoader());
        var result = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-dimension",
            Kind = "Catalog", Object = "ЗдНастройки", Name = "Валюта", Type = "Строка(3)",
        }, CancellationToken.None);

        Assert.False(result.Ok);
        Assert.Contains("не бывает измерений", result.Error!);
    }

    [Fact]
    public async Task ProjectsList_Shows_Tabular_Sections_And_Value_Type()
    {
        using var p = new TempProject();
        var add = new MetadataAddHandler(new ProjectLoader());
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Catalog", Name = "ЗдНастройки",
        }, CancellationToken.None);
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Constant", Name = "ЗдАдресСервиса", Type = "Строка(200)",
        }, CancellationToken.None);
        var edit = new MetadataEditHandler(new ProjectLoader());
        var section = await edit.Handle(new MetadataEditParams
        {
            Manifest = p.ManifestPath, Action = "add-tabular-section",
            Kind = "Catalog", Object = "ЗдНастройки", Name = "Товары",
            Attributes = new List<MetadataAttributeParams>
            {
                new() { Name = "Количество", Type = "Число(10,2)" },
            },
        }, CancellationToken.None);
        Assert.True(section.Ok, section.Error);

        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());
        var list = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { p.ManifestPath } },
            CancellationToken.None);

        var project = Assert.Single(list.Projects);
        var catalog = Assert.Single(project.Metadata, m => m.Kind == "Catalog");
        var ts = Assert.Single(catalog.TabularSections);
        Assert.Equal("Товары", ts.Name);
        Assert.StartsWith("Количество: Число", Assert.Single(ts.Columns));
        Assert.Null(catalog.ValueType);

        var constant = Assert.Single(project.Metadata, m => m.Kind == "Constant");
        Assert.Equal("Строка", constant.ValueType);
        Assert.Empty(constant.TabularSections);
    }

    [Fact]
    public async Task ProjectsList_Shows_Dimensions_And_Resources_Of_Register()
    {
        // Состав регистра сведений — измерения, ресурсы и реквизиты. Командами
        // они пока не правятся, но панель «Проект» показывает состав целиком:
        // иначе регистр выглядит пустым, а табличных частей у него не бывает.
        using var p = new TempProject("3");
        File.WriteAllText(p.ManifestPath,
            """{ "version": 3, "name": "zod-1c", "provides": { "metadata": "metadata" }, "modules": [] }""");
        var file = p.ContributionFile("InformationRegisters/РегистрСведений.ЗдКурсы.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """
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

        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());
        var list = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { p.ManifestPath } },
            CancellationToken.None);

        var register = Assert.Single(
            Assert.Single(list.Projects).Metadata, m => m.Kind == "InformationRegister");
        Assert.Equal("Регистр сведений", register.Title);
        // Ветка дерева — как в Конфигураторе: с пробелами, а не «РегистрыСведений».
        Assert.Equal("Регистры сведений", register.Group);
        Assert.StartsWith("Валюта: Строка", Assert.Single(register.Dimensions));
        Assert.StartsWith("Курс: Число", Assert.Single(register.Resources));
        Assert.StartsWith("Комментарий: Строка", Assert.Single(register.Attributes));
        Assert.Empty(register.TabularSections);
    }

    [Fact]
    public async Task ProjectsList_Shows_Url_Templates_And_Methods_Of_Http_Service()
    {
        // Шаблон URL и его метод — состав HTTP-сервиса: панель «Проект» показывает
        // их веткой «Шаблоны URL», а мастер правки — для удаления.
        using var p = new TempProject("3");
        File.WriteAllText(p.ManifestPath,
            """{ "version": 3, "name": "zod-1c", "provides": { "metadata": "metadata" }, "modules": [] }""");
        var file = p.ContributionFile("HTTPServices/HTTPСервис.ЗдAPI.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, """
            <?xml version="1.0" encoding="UTF-8"?>
            <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
              <HTTPService uuid="c4006927-5eba-5986-a9f8-47d8fe7398c5">
                <Properties>
                  <Name>ЗдAPI</Name>
                </Properties>
                <ChildObjects>
                  <URLTemplate uuid="0d98b8c8-1604-5b52-bc5e-183a4f28c215">
                    <Properties>
                      <Name>Пакет</Name>
                      <Template>/package/{name}</Template>
                    </Properties>
                    <ChildObjects>
                      <Method uuid="0d98b8c8-1604-5b52-bc5e-183a4f28c216">
                        <Properties>
                          <Name>Получить</Name>
                          <HTTPMethod>GET</HTTPMethod>
                          <Handler>получитьПакет</Handler>
                        </Properties>
                      </Method>
                    </ChildObjects>
                  </URLTemplate>
                </ChildObjects>
              </HTTPService>
            </MetaDataObject>
            """);

        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());
        var list = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { p.ManifestPath } },
            CancellationToken.None);

        var service = Assert.Single(
            Assert.Single(list.Projects).Metadata, m => m.Kind == "HTTPService");
        var template = Assert.Single(service.UrlTemplates);
        Assert.Equal("Пакет", template.Name);
        Assert.Equal("/package/{name}", template.Template);
        var method = Assert.Single(template.Methods);
        Assert.Equal("Получить", method.Name);
        Assert.Equal("GET", method.HttpMethod);
        Assert.Equal("получитьПакет", method.Handler);
    }

    /// <summary>
    /// Порядок объектов в ответе — порядок дерева Конфигуратора (таблица видов):
    /// константы, справочники, документы, … регистры. Панель «Проект» группирует
    /// объекты по <c>Group</c> в этом же порядке, поэтому сортировать их ей не надо.
    /// </summary>
    [Fact]
    public async Task ProjectsList_Orders_Objects_As_Configurator_Tree()
    {
        using var p = new TempProject();
        var add = new MetadataAddHandler(new ProjectLoader());
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "InformationRegister", Name = "ЗдКурсы",
        }, CancellationToken.None);
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Catalog", Name = "ЗдНастройки",
        }, CancellationToken.None);
        await add.Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Constant", Name = "ЗдАдресСервиса", Type = "Строка(200)",
        }, CancellationToken.None);

        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());
        var list = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { p.ManifestPath } },
            CancellationToken.None);

        var kinds = Assert.Single(list.Projects).Metadata.Select(m => m.Kind).ToList();
        Assert.Equal(new[] { "Constant", "Catalog", "InformationRegister" }, kinds);
        Assert.Equal(new[] { "Константы", "Справочники", "Регистры сведений" },
            Assert.Single(list.Projects).Metadata.Select(m => m.Group));
    }

    // ───────────── контракт с расширением VS Code ─────────────

    /// <summary>
    /// Команда мастера в расширении и её запросы не разъехались с сервером:
    /// одни и те же имена методов LSP (`typedbsl/metadata/add`,
    /// `typedbsl/metadata/kinds`) и зарегистрированная в <c>package.json</c>
    /// команда. Ловит переименование в C# без правки TypeScript (и наоборот).
    /// </summary>
    [Fact]
    public void Extension_Command_Uses_The_Same_Requests()
    {
        var extension = Path.Combine(RepoRoot(), "vscode-extension");
        var command = File.ReadAllText(Path.Combine(extension, "src", "metadataAdd.ts"));
        var editCommand = File.ReadAllText(Path.Combine(extension, "src", "metadataEdit.ts"));
        var activation = File.ReadAllText(Path.Combine(extension, "src", "extension.ts"));
        var manifest = File.ReadAllText(Path.Combine(extension, "package.json"));

        Assert.Contains("'typedbsl/metadata/add'", command);
        Assert.Contains("'typedbsl/metadata/kinds'", command);
        Assert.Contains("'typedbsl.addMetadata'", command);
        Assert.Contains("'typedbsl/metadata/edit'", editCommand);
        Assert.Contains("'typedbsl.editMetadata'", editCommand);
        // Тип реквизита выбирается диалогом: оба мастера зовут `pickType`
        // (`metadataType.ts`), а список типов и проверка ввода — запросы сервера.
        var typeDialog = File.ReadAllText(Path.Combine(extension, "src", "metadataType.ts"));
        Assert.Contains("'typedbsl/metadata/types'", typeDialog);
        Assert.Contains("'typedbsl/metadata/check-type'", typeDialog);
        // Форма — вебвью-вкладка (модальных окон с полями в API VS Code нет):
        // дерево типов и поля квалификаторов рисуются по схеме сервера, а не
        // по зашитому в TypeScript списку.
        var typeView = File.ReadAllText(Path.Combine(extension, "src", "metadataTypeView.ts"));
        Assert.Contains("createWebviewPanel", typeView);
        Assert.Contains("acquireVsCodeApi", typeView);
        Assert.Contains("qualifiers", typeView);
        Assert.Contains("showTypePicker", typeDialog);
        Assert.Contains("pickType(", command);
        Assert.Contains("pickType(", editCommand);
        // Действия правки — те же имена, что в MetadataEditHandler: они в таблице
        // мастера (MEMBER_UI) и разбираются сервером по таблице членов состава.
        foreach (var action in new[]
                 {
                     "add-attribute", "add-dimension", "add-resource", "add-tabular-section",
                     "add-ts-attribute", "add-enum-value",
                     "add-url-template", "add-url-method",
                     "set-attribute-type", "set-dimension-type", "set-resource-type",
                     "set-ts-attribute-type", "set-value-type",
                     "remove-attribute", "remove-dimension", "remove-resource",
                     "remove-tabular-section", "remove-ts-attribute", "remove-enum-value",
                     "remove-url-template", "remove-url-method", "remove",
                 })
        {
            Assert.Contains($"'{action}'", editCommand);
        }
        // Состав вида мастер берёт из typedbsl/metadata/kinds — поля DTO те же
        // (списки кодов, а не флаги «есть ТЧ»: у регистра сведений её не бывает).
        Assert.Contains("editable", command);
        Assert.Contains("members", command);
        Assert.Contains("editable", editCommand);
        // Состав объекта мастер правки берёт из typedbsl/projects/list.
        Assert.Contains("tabularSections", editCommand);
        // Шаблоны URL HTTP-сервиса — тоже состав объекта (ветка «Шаблоны URL»).
        Assert.Contains("urlTemplates", editCommand);
        // Измерения и ресурсы регистра — те же списки строк «Имя: Тип».
        Assert.Contains("dimensions", editCommand);
        Assert.Contains("resources", editCommand);
        Assert.Contains("dimensions", command);
        Assert.Contains("resources", command);
        Assert.Contains("registerMetadataAdd(", activation);
        Assert.Contains("registerMetadataEdit(", activation);
        Assert.Contains("\"typedbsl.addMetadata\"", manifest);
        Assert.Contains("\"typedbsl.editMetadata\"", manifest);
    }

    /// <summary>
    /// Панель «Проект» следует за файлами метаданных: сохранение XML — не
    /// <c>didSave</c> модуля и не <c>typedbsl.json</c>, а правят их и вовсе не из
    /// VS Code (выгрузка Конфигуратора, git, EDT). Без своего watcher'а дерево
    /// показывало старое имя объекта, пока в проекте не сохранишь модуль.
    /// </summary>
    [Fact]
    public void Project_Tree_Follows_Metadata_Files()
    {
        var extensionDir = Path.Combine(RepoRoot(), "vscode-extension", "src");
        var activation = File.ReadAllText(Path.Combine(extensionDir, "extension.ts"));
        var tree = File.ReadAllText(Path.Combine(extensionDir, "projectTree.ts"));

        // Watcher по XML (Designer) и MDO (EDT) — в activate, один на окно.
        Assert.Contains("createFileSystemWatcher('**/*.{xml,mdo}')", activation);
        // Изменения файлов метаданных уходят серверу тем же каналом, что и
        // манифест: `workspace/didChangeWatchedFiles` — перечитать проект.
        Assert.Contains("workspace/didChangeWatchedFiles", activation);
        // Дерево перестраивается по событиям этого watcher'а, а не только по
        // сохранению модуля.
        Assert.Contains("metadataWatcher.onDidCreate", tree);
        Assert.Contains("metadataWatcher.onDidChange", tree);
        Assert.Contains("metadataWatcher.onDidDelete", tree);
        // Пачка событий (правка в редакторе) схлопывается в один refresh, и
        // только внутри проектов окна: случайные xml дерево не дёргают.
        Assert.Contains("belongsToProject", tree);
        Assert.Contains("debounce", tree);
    }

    /// <summary>
    /// Каждая команда из <c>contributes.commands</c> сама активирует расширение:
    /// <c>activationEvents</c> задан явно, поэтому VS Code не подставляет
    /// <c>onCommand:*</c> автоматически — и команда из палитры в окне без
    /// <c>typedbsl.json</c> и открытых <c>.tbsl</c> отвечала
    /// «command 'typedbsl.addMetadata' not found». Заодно сторож против
    /// забытой регистрации в <c>activate()</c>: манифест VS Code читает всегда,
    /// поэтому новая команда попадает в палитру, даже если её никто не
    /// зарегистрировал.
    /// </summary>
    [Fact]
    public void Every_Contributed_Command_Activates_The_Extension()
    {
        using var manifest = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepoRoot(), "vscode-extension", "package.json")));
        var root = manifest.RootElement;

        var events = root.GetProperty("activationEvents").EnumerateArray()
            .Select(e => e.GetString() ?? string.Empty).ToList();
        Assert.NotEmpty(events);

        var commands = root.GetProperty("contributes").GetProperty("commands").EnumerateArray()
            .Select(c => c.GetProperty("command").GetString() ?? string.Empty).ToList();
        Assert.NotEmpty(commands);

        var missing = commands.Where(c => !events.Contains("onCommand:" + c)).ToList();
        Assert.True(missing.Count == 0,
            "Нет onCommand в activationEvents: " + string.Join(", ", missing));
    }

    // ───────────── typedbsl/metadata/types ─────────────

    /// <summary>
    /// Список типов для диалога мастера: примитивы из таблицы
    /// <see cref="MetadataTypeText.Primitives"/> (с квалификатором — «Строка»
    /// спросит длину) и ссылки на объекты вклада: созданный справочник
    /// появляется в списке как <c>СправочникСсылка.ЗдНастройки</c>.
    /// </summary>
    [Fact]
    public async Task Types_List_Primitives_And_Contribution_References()
    {
        using var p = new TempProject();
        await new MetadataAddHandler(new ProjectLoader()).Handle(new MetadataAddParams
        {
            Manifest = p.ManifestPath, Kind = "Catalog", Name = "ЗдНастройки",
        }, CancellationToken.None);

        var handler = new MetadataTypesHandler(new ProjectLoader());
        var result = await handler.Handle(
            new MetadataTypesParams { Manifest = p.ManifestPath }, CancellationToken.None);

        var primitives = Assert.Single(
            result.Groups, g => g.Title == MetadataTypeChoices.PrimitivesTitle);
        Assert.Equal("length",
            Assert.Single(primitives.Types, t => t.Text == "Строка").Qualifier);
        Assert.Equal("precision",
            Assert.Single(primitives.Types, t => t.Text == "Число").Qualifier);
        Assert.Equal("date",
            Assert.Single(primitives.Types, t => t.Text == "Дата").Qualifier);
        Assert.Null(Assert.Single(primitives.Types, t => t.Text == "Булево").Qualifier);
        Assert.DoesNotContain(primitives.Types, t => t.Text == "Неопределено");

        var catalogs = Assert.Single(result.Groups, g => g.Title == "Справочники");
        var reference = Assert.Single(catalogs.Types);
        Assert.Equal("СправочникСсылка.ЗдНастройки", reference.Text);
        Assert.Null(reference.Qualifier);
    }

    /// <summary>
    /// Без манифеста (проект не загружен) список не пустой: примитивы есть
    /// всегда, ссылки — только когда известен индекс метаданных.
    /// </summary>
    [Fact]
    public async Task Types_Without_Manifest_Are_Primitives_Only()
    {
        var handler = new MetadataTypesHandler(new ProjectLoader());

        var result = await handler.Handle(new MetadataTypesParams(), CancellationToken.None);

        var primitives = Assert.Single(result.Groups);
        Assert.Equal(MetadataTypeChoices.PrimitivesTitle, primitives.Title);
    }

    /// <summary>
    /// Схема полей квалификаторов едет вместе со списком типов: форма рисует
    /// поля по ней (длина и допустимая длина у строки, разрядность, дробная
    /// часть и знак у числа, состав даты у даты), а не знает их заранее.
    /// </summary>
    [Fact]
    public async Task Types_Carry_Qualifier_Fields()
    {
        var handler = new MetadataTypesHandler(new ProjectLoader());
        var result = await handler.Handle(new MetadataTypesParams(), CancellationToken.None);

        Assert.Equal(new[] { "length", "precision", "date" },
            result.Qualifiers.Select(q => q.Code));

        var length = Assert.Single(result.Qualifiers, q => q.Code == "length");
        Assert.Equal(new[] { "length", "allowedLength" }, length.Fields.Select(f => f.Id));
        Assert.Equal("Длина", length.Fields[0].Title);
        Assert.Equal("integer", length.Fields[0].Kind);
        Assert.Equal("choice", length.Fields[1].Kind);
        Assert.Equal(new[] { "Переменная", "Фиксированная" },
            length.Fields[1].Options!.Select(o => o.Value));
        Assert.Equal("Переменная", length.Fields[1].Default);

        var precision = Assert.Single(result.Qualifiers, q => q.Code == "precision");
        Assert.Equal(new[] { "digits", "scale", "allowedSign" },
            precision.Fields.Select(f => f.Id));
        Assert.Equal(38, precision.Fields[0].Max);
        Assert.Equal(new[] { "Любой", "Неотрицательное" },
            precision.Fields[2].Options!.Select(o => o.Value));

        var date = Assert.Single(result.Qualifiers, q => q.Code == "date");
        var fractions = Assert.Single(date.Fields);
        Assert.Equal("Состав даты", fractions.Title);
        Assert.Equal(new[] { "Дата", "ДатаВремя", "Время" },
            fractions.Options!.Select(o => o.Value));
        Assert.Equal(new[] { "Дата", "Дата и время", "Время" },
            fractions.Options!.Select(o => o.Title));
        Assert.Equal("ДатаВремя", fractions.Default);
    }

    // ───────────── typedbsl/metadata/check-type ─────────────

    /// <summary>
    /// Проверка поля «ввести вручную» — тот же разбор, что у скаффолдера:
    /// «Строка(200) | Булево» принимается, «СправочникСсылка.» отвергается с
    /// причиной, пустое поле — «Любое» (обязательность решает мастер).
    /// </summary>
    [Fact]
    public async Task CheckType_Reports_Error_For_Unrecognized_Type()
    {
        var handler = new MetadataTypeCheckHandler();

        var ok = await handler.Handle(
            new MetadataTypeCheckParams { Text = "Строка(200) | Булево" }, CancellationToken.None);
        Assert.True(ok.Ok, ok.Error);
        Assert.Null(ok.Error);

        var bad = await handler.Handle(
            new MetadataTypeCheckParams { Text = "СправочникСсылка." }, CancellationToken.None);
        Assert.False(bad.Ok);
        Assert.Contains("не распознан", bad.Error);

        var empty = await handler.Handle(
            new MetadataTypeCheckParams { Text = "" }, CancellationToken.None);
        Assert.True(empty.Ok);
    }

    /// <summary>
    /// Обработчики запросов мастера зарегистрированы в сервере (<c>Program.cs</c>):
    /// метод, объявленный атрибутом <c>[Method]</c>, но не попавший в
    /// <c>WithHandler</c>, в редакторе отвечает «Method not found» — мастер
    /// молчит, а тесты обработчиков при этом зелёные.
    /// </summary>
    [Fact]
    public void Server_Registers_Metadata_Handlers()
    {
        var program = File.ReadAllText(
            Path.Combine(RepoRoot(), "src", "TypedBsl.LanguageServer", "Program.cs"));

        foreach (var handler in new[]
                 {
                     nameof(MetadataKindsHandler), nameof(MetadataAddHandler),
                     nameof(MetadataEditHandler), nameof(MetadataTypesHandler),
                     nameof(MetadataTypeCheckHandler),
                 })
        {
            Assert.Contains($".WithHandler<{handler}>()", program);
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "vscode-extension", "package.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            "Корень репозитория не найден (искали vscode-extension/package.json) " +
            $"от '{AppContext.BaseDirectory}'.");
    }
}
