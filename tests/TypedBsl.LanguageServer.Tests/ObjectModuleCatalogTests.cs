using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.LanguageServer;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// P-15: <c>object-module</c> — не только у обработки. Модуль объекта
/// справочника (<c>config-path: Catalog.Товары</c>,
/// <c>Catalogs/Товары/Ext/ObjectModule.bsl</c>): <c>ЭтотОбъект</c> и результат
/// <c>Справочники.Товары.Создать()</c> — <c>СправочникОбъект.Товары</c>,
/// экспортные методы модуля и реквизиты из выгрузки видны в редакторе
/// (completion, диагностики, F12) — как у модуля объекта обработки.
/// </summary>
public class ObjectModuleCatalogTests
{
    private const string ConfigXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <Configuration uuid="00000000-0000-0000-0000-000000000000">
                <Properties><Name>Goods</Name></Properties>
                <ChildObjects/>
            </Configuration>
        </MetaDataObject>
        """;

    private const string CatalogXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <Catalog uuid="11111111-2222-3333-4444-555555555555">
                <Properties><Name>Товары</Name></Properties>
                <ChildObjects>
                    <Attribute uuid="11111111-0000-0000-0000-000000000001">
                        <Properties>
                            <Name>Артикул</Name>
                            <Type><v8:Type>xs:string</v8:Type></Type>
                        </Properties>
                    </Attribute>
                </ChildObjects>
            </Catalog>
        </MetaDataObject>
        """;

    private const string ObjectModuleSource = """
        Перем Кэш: Число;

        Процедура Заполнить(Артикул: Строка) Экспорт
            Кэш = СтрДлина(Артикул);
        КонецПроцедуры
        """;

    /// <summary>Проект: справочник <c>Товары</c> (модуль объекта + метаданные)
    /// и открываемый модуль-фасад <c>Фасад</c>.</summary>
    private sealed class Project : IDisposable
    {
        public string Dir { get; }
        public string ModulePath { get; }
        public string ObjectModulePath { get; }
        public string Source { get; }

        public Project(string source)
        {
            Dir = Path.Combine(Path.GetTempPath(), "ls_objcat_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(Dir, "md", "Catalogs"));
            File.WriteAllText(Path.Combine(Dir, "typedbsl.json"), """
            { "version": 1, "name": "goods", "metadata": "md", "modules": [
                { "file": "Товары.tbsl", "name": "МодульОбъектаТоваров", "kind": "object-module",
                  "config-path": "Catalog.Товары" },
                { "file": "Фасад.tbsl", "name": "Фасад", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(Dir, "md", "Configuration.xml"), ConfigXml);
            File.WriteAllText(Path.Combine(Dir, "md", "Catalogs", "Товары.xml"), CatalogXml);
            File.WriteAllText(Path.Combine(Dir, "Товары.tbsl"), ObjectModuleSource);
            ObjectModulePath = Path.GetFullPath(Path.Combine(Dir, "Товары.tbsl"));
            Source = source;
            ModulePath = Path.GetFullPath(Path.Combine(Dir, "Фасад.tbsl"));
            File.WriteAllText(ModulePath, source);
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Completion_On_Catalog_Object_Lists_Module_Method_And_Attribute()
    {
        using var project = new Project("""
        Функция Ф(): СправочникОбъект.Товары
            Об = Справочники.Товары.СоздатьЭлемент();
            Об.
            Возврат Об;
        КонецФункции
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source);

        // "    Об." — курсор после точки (LSP 2, 7).
        var list = await h.CompletionAtAsync(2, 7);
        var labels = list.Items?.Select(i => i.Label).ToList() ?? new List<string>();

        Assert.Contains("Заполнить", labels);
        // Реквизит из выгрузки — на том же типе (`СправочникОбъект.Товары`).
        Assert.Contains("Артикул", labels);
    }

    [Fact]
    public async Task Diagnostics_Are_Empty_For_Exported_Catalog_ObjectModule_Method_Call()
    {
        using var project = new Project("""
        Процедура Тест()
            Об = Справочники.Товары.СоздатьЭлемент();
            Об.Заполнить("A");
        КонецПроцедуры
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        var doc = h.Open(project.Source);

        var provider = h.Cache.GetOrCreate(h.Uri, doc, h.Loader.GetProject(h.Uri));
        var diagnostics = DiagnosticsHandler.MergeDiagnostics(doc, provider);

        Assert.DoesNotContain(diagnostics, d => d.Message.Contains("не имеет метода"));
    }

    [Fact]
    public async Task Definition_On_Catalog_ObjectModule_Method_Jumps_To_ObjectModule_File()
    {
        using var project = new Project("""
        Процедура Тест()
            Об = Справочники.Товары.СоздатьЭлемент();
            Об.Заполнить("A");
        КонецПроцедуры
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source);

        // «Заполнить» в `    Об.Заполнить("A")` — LSP 2, 7.
        var links = await h.DefinitionAtAsync(2, 7);
        IReadOnlyList<Location> locations = links is null
            ? Array.Empty<Location>()
            : links.Where(l => l.IsLocation).Select(l => l.Location!).ToList();
        var location = Assert.Single(locations);

        Assert.Equal(project.ObjectModulePath, location.Uri.ToUri().LocalPath);
        Assert.Equal(2, location.Range.Start.Line);
        Assert.Equal(10, location.Range.Start.Character);
    }
}
