using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.LanguageServer;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// P-16: модуль менеджера (<c>manager-module</c>,
/// <c>Catalogs/&lt;Имя&gt;/Ext/ManagerModule.bsl</c>) в редакторе. Экспортные
/// методы модуля менеджера вливаются в тип <c>СправочникМенеджер.&lt;Имя&gt;</c>,
/// поэтому <c>Справочники.X.Метод()</c> виден в completion, signature help и
/// F12 — как методы модуля объекта на <c>&lt;Вид&gt;Объект.X</c>.
/// </summary>
public class ManagerModuleTests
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

    private const string ManagerModuleSource = """
        Функция ЦенаСНДС(Цена: Число, Скидка: Число = 0): Число Экспорт
            Возврат Цена * (1 + Скидка / 100);
        КонецФункции
        """;

    /// <summary>Проект: справочник <c>Товары</c> (модуль менеджера + метаданные)
    /// и открываемый модуль-фасад <c>Фасад</c>.</summary>
    private sealed class Project : IDisposable
    {
        public string Dir { get; }
        public string ModulePath { get; }
        public string ManagerModulePath { get; }
        public string Source { get; }

        public Project(string source)
        {
            Dir = Path.Combine(Path.GetTempPath(), "ls_mgr_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(Dir, "md", "Catalogs"));
            File.WriteAllText(Path.Combine(Dir, "typedbsl.json"), """
            { "version": 1, "name": "goods", "metadata": "md", "modules": [
                { "file": "Товары.tbsl", "name": "МодульТоваров", "kind": "manager-module",
                  "config-path": "Catalog.Товары" },
                { "file": "Фасад.tbsl", "name": "Фасад", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(Dir, "md", "Configuration.xml"), ConfigXml);
            File.WriteAllText(Path.Combine(Dir, "md", "Catalogs", "Товары.xml"), CatalogXml);
            File.WriteAllText(Path.Combine(Dir, "Товары.tbsl"), ManagerModuleSource);
            ManagerModulePath = Path.GetFullPath(Path.Combine(Dir, "Товары.tbsl"));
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
    public async Task Completion_Lists_Exported_ManagerModule_Method()
    {
        using var project = new Project("""
        Процедура Тест()
            Ц = Справочники.Товары.
        КонецПроцедуры
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source);

        // "    Ц = Справочники.Товары." — курсор после точки (LSP 1, 27).
        var list = await h.CompletionAtAsync(1, 27);
        var labels = list.Items?.Select(i => i.Label).ToList() ?? new List<string>();

        Assert.Contains("ЦенаСНДС", labels);
        // Платформенный метод менеджера — на том же типе.
        Assert.Contains("СоздатьЭлемент", labels);
    }

    [Fact]
    public async Task Signature_Help_Shows_ManagerModule_Method_Params()
    {
        using var project = new Project("""
        Процедура Тест()
            Ц = Справочники.Товары.ЦенаСНДС()
        КонецПроцедуры
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source);

        // "    Ц = Справочники.Товары.ЦенаСНДС(" — "(" на 34, курсор внутри (LSP 1, 35).
        var sig = await h.SignatureHelpAtAsync(1, 35);

        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("ЦенаСНДС", signature!.Label);
        Assert.Contains("Цена: Число", signature.Label);
        Assert.Contains("Скидка: Число", signature.Label);
    }

    [Fact]
    public async Task Diagnostics_Are_Empty_For_Exported_ManagerModule_Method_Call()
    {
        using var project = new Project("""
        Функция Цена(Стоимость: Число): Число
            Возврат Справочники.Товары.ЦенаСНДС(Стоимость);
        КонецФункции
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        var doc = h.Open(project.Source);

        var provider = h.Cache.GetOrCreate(h.Uri, doc, h.Loader.GetProject(h.Uri));
        var diagnostics = DiagnosticsHandler.MergeDiagnostics(doc, provider);

        Assert.DoesNotContain(diagnostics, d => d.Message.Contains("не имеет метода"));
    }

    private static IReadOnlyList<Location> Locations(LocationOrLocationLinks? links)
        => links is null
            ? Array.Empty<Location>()
            : links.Where(l => l.IsLocation).Select(l => l.Location!).ToList();

    [Fact]
    public async Task Definition_On_ManagerModule_Method_Jumps_To_ManagerModule_File()
    {
        using var project = new Project("""
        Процедура Тест()
            Ц = Справочники.Товары.ЦенаСНДС(100);
        КонецПроцедуры
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source);

        // «ЦенаСНДС» в `Справочники.Товары.ЦенаСНДС(100)` — LSP 1, 27.
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(1, 27)));

        Assert.Equal(project.ManagerModulePath, location.Uri.ToUri().LocalPath);
        Assert.Equal(0, location.Range.Start.Line);
        Assert.Equal(8, location.Range.Start.Character);
    }

    [Fact]
    public async Task Completion_After_Procedure_Keyword_Lists_Manager_Events()
    {
        // P2-7g/P-16: события — у типа модуля (`СправочникМенеджер.Товары`),
        // а не у объекта: `ОбработкаПолученияФормы` есть только у менеджера.
        const string declLine = "Процедура О";
        using var project = new Project("");
        var h = new LspTestHarness(uri: new Uri(project.ManagerModulePath));
        h.Open($"{declLine}\nКонецПроцедуры\n", moduleName: "МодульТоваров");

        var list = await h.CompletionAtAsync(0, declLine.Length);
        var labels = list.Items?.Select(i => i.Label).ToList() ?? new List<string>();

        Assert.Contains("ОбработкаПолученияФормы", labels);
        Assert.DoesNotContain("ПередЗаписью", labels);
    }
}
