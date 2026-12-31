using TypedBsl.LanguageServer;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// P2-16c: корень <c>Метаданные</c> типизирован по видам, поэтому после
/// <c>Метаданные.Справочники.</c> подсказываются имена справочников конфигурации
/// (из выгрузки метаданных) и методы платформенной коллекции.
/// </summary>
public class MetadataRootLspTests
{
    private const string ConfigXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <Configuration uuid="00000000-0000-0000-0000-000000000000">
                <Properties><Name>Test</Name></Properties>
                <ChildObjects/>
            </Configuration>
        </MetaDataObject>
        """;

    private const string CatalogNomenclatureXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <Catalog uuid="11111111-1111-1111-1111-111111111111">
                <Properties><Name>Номенклатура</Name></Properties>
                <ChildObjects/>
            </Catalog>
        </MetaDataObject>
        """;

    private const string DocumentOrderXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <Document uuid="66666666-6666-6666-6666-666666666666">
                <Properties><Name>ЗаказКлиента</Name></Properties>
                <ChildObjects/>
            </Document>
        </MetaDataObject>
        """;

    /// <summary>Проект с выгрузкой метаданных: справочник <c>Номенклатура</c>,
    /// документ <c>ЗаказКлиента</c> и открываемый модуль <c>Test.tbsl</c>.</summary>
    private sealed class Project : IDisposable
    {
        public string Dir { get; }
        public string ModulePath { get; }
        public string Source { get; }

        public Project(string source)
        {
            Dir = Path.Combine(Path.GetTempPath(), "ls_mdroot_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(Dir, "md", "Catalogs"));
            Directory.CreateDirectory(Path.Combine(Dir, "md", "Documents"));
            File.WriteAllText(Path.Combine(Dir, "typedbsl.json"), """
            { "version": 1, "name": "mdroot", "metadata": "md", "modules": [
                { "file": "Test.tbsl", "name": "Test", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(Dir, "md", "Configuration.xml"), ConfigXml);
            File.WriteAllText(
                Path.Combine(Dir, "md", "Catalogs", "Номенклатура.xml"), CatalogNomenclatureXml);
            File.WriteAllText(
                Path.Combine(Dir, "md", "Documents", "ЗаказКлиента.xml"), DocumentOrderXml);
            Source = source;
            ModulePath = Path.GetFullPath(Path.Combine(Dir, "Test.tbsl"));
            File.WriteAllText(ModulePath, source);
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Completion_After_Metadata_Catalogs_Lists_Catalog_Names()
    {
        using var project = new Project("""
        Процедура Тест()
            Х = Метаданные.Справочники.
        КонецПроцедуры
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source);

        // `    Х = Метаданные.Справочники.` — курсор после точки (LSP 1, 31).
        var list = await h.CompletionAtAsync(1, 31);
        var labels = list.Items?.Select(i => i.Label).ToList() ?? new List<string>();

        Assert.Contains("Номенклатура", labels);
        // Методы самой коллекции — тоже на месте.
        Assert.Contains("Найти", labels);
        // Чужой вид в коллекции справочников не подсказывается.
        Assert.DoesNotContain("ЗаказКлиента", labels);
    }

    [Fact]
    public async Task Hover_Shows_Specialized_Collection_And_Entity_Types()
    {
        using var project = new Project("""
        Процедура Тест()
            Инфо = Метаданные.Справочники.Номенклатура;
        КонецПроцедуры
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source);

        // Строка 1 — `    Инфо = Метаданные.Справочники.Номенклатура;`:
        // `Справочники` — col 25, `Номенклатура` — col 38.
        var collection = (await h.HoverAtAsync(1, 25)).Markdown();
        Assert.NotNull(collection);
        Assert.Contains("КоллекцияОбъектовМетаданных<ОбъектМетаданных.Справочник>", collection);

        var entity = (await h.HoverAtAsync(1, 38)).Markdown();
        Assert.NotNull(entity);
        Assert.Contains("ОбъектМетаданных.Справочник", entity);
    }
}
