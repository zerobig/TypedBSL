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
        // и ресурсы — их команды пока не правят, поэтому в editable только реквизит.
        var handler = new MetadataKindsHandler();

        var result = await handler.Handle(new MetadataKindsParams(), CancellationToken.None);

        var constant = Assert.Single(result.Kinds, k => k.Kind == "Constant");
        Assert.Equal("Константа", constant.Title);
        Assert.Equal(new[] { "value-type" }, constant.Members);
        Assert.Equal(new[] { "value-type" }, constant.Editable);

        var session = Assert.Single(result.Kinds, k => k.Kind == "SessionParameter");
        Assert.Equal(new[] { "value-type" }, session.Members);

        var http = Assert.Single(result.Kinds, k => k.Kind == "HTTPService");
        Assert.Equal("HTTPСервис", http.Title);
        Assert.Equal(new[] { "url-template" }, http.Members);
        Assert.Empty(http.Editable);

        var register = Assert.Single(result.Kinds, k => k.Kind == "InformationRegister");
        Assert.Equal(new[] { "dimension", "resource", "attribute" }, register.Members);
        Assert.Equal(new[] { "attribute" }, register.Editable);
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
        Assert.StartsWith("Валюта: Строка", Assert.Single(register.Dimensions));
        Assert.StartsWith("Курс: Число", Assert.Single(register.Resources));
        Assert.StartsWith("Комментарий: Строка", Assert.Single(register.Attributes));
        Assert.Empty(register.TabularSections);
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
        // Действия правки — те же имена, что в MetadataEditHandler.
        foreach (var action in new[]
                 {
                     "add-attribute", "add-tabular-section", "add-ts-attribute",
                     "set-attribute-type", "set-ts-attribute-type", "set-value-type",
                     "remove-attribute", "remove-tabular-section", "remove-ts-attribute", "remove",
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
        Assert.Contains("registerMetadataAdd(", activation);
        Assert.Contains("registerMetadataEdit(", activation);
        Assert.Contains("\"typedbsl.addMetadata\"", manifest);
        Assert.Contains("\"typedbsl.editMetadata\"", manifest);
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
