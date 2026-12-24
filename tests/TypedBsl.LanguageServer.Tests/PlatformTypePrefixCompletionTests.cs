using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Completion type-префиксов: <c>СправочникСсылка.</c>, <c>ДокументОбъект.</c> и т.п.
/// в type-аннотации → имена сущностей из метаданных (Configuration.xml).
/// </summary>
public class PlatformTypePrefixCompletionTests
{
    private static KnownPlatformNames WithMetadata()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ls_meta_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        var config = Path.Combine(dir, "Configuration.xml");
        File.WriteAllText(config, """
            <?xml version="1.0" encoding="UTF-8"?>
            <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
              <Configuration uuid="00000000-0000-0000-0000-000000000000">
                <ChildObjects>
                  <Catalog>Номенклатура</Catalog>
                  <Catalog>Сотрудники</Catalog>
                  <Document>Заказ</Document>
                  <Enum>Статусы</Enum>
                  <ChartOfCalculationTypes>Начисления</ChartOfCalculationTypes>
                  <AccountingRegister>Хозрасчетный</AccountingRegister>
                  <CalculationRegister>РасчетыСотрудников</CalculationRegister>
                  <DefinedType>ПрисоединенныйФайл</DefinedType>
                  <DataProcessor>ЗагрузкаДанных</DataProcessor>
                  <Report>Продажи</Report>
                </ChildObjects>
              </Configuration>
            </MetaDataObject>
            """);
        var known = new KnownPlatformNames();
        known.EnsureInitialized(dir);
        return known;
    }

    private static IReadOnlyList<string> Labels(CompletionList? list)
        => list?.Items?.Select(i => i.Label).ToList() ?? new List<string>();

    [Fact]
    public async Task Completion_After_СправочникСсылка_Returns_Catalog_Names()
    {
        var h = new LspTestHarness(knownNames: WithMetadata());
        h.Open("""
        Функция F()
            Б: СправочникСсылка.
        КонецФункции
        """);
        // "    Б: СправочникСсылка." — 4 spaces, Б(4) :(5) sp(6) СправочникСсылка(7..22) .(23).
        var list = await h.CompletionAtAsync(1, 24);
        var labels = Labels(list);
        Assert.Contains("Номенклатура", labels);
        Assert.Contains("Сотрудники", labels);
        Assert.DoesNotContain("Заказ", labels);
    }

    [Fact]
    public async Task Completion_After_СправочникОбъект_Returns_Catalog_Names()
    {
        var h = new LspTestHarness(knownNames: WithMetadata());
        h.Open("""
        Функция F()
            Б: СправочникОбъект.
        КонецФункции
        """);
        // "    Б: СправочникОбъект." — .(23), cursor (24).
        var list = await h.CompletionAtAsync(1, 24);
        var labels = Labels(list);
        Assert.Contains("Номенклатура", labels);
        Assert.Contains("Сотрудники", labels);
    }

    [Fact]
    public async Task Completion_After_ДокументСсылка_Returns_Document_Names()
    {
        var h = new LspTestHarness(knownNames: WithMetadata());
        h.Open("""
        Функция F()
            Б: ДокументСсылка.
        КонецФункции
        """);
        // "    Б: ДокументСсылка." — ДокументСсылка(7..20) .(21), cursor (22).
        var list = await h.CompletionAtAsync(1, 22);
        var labels = Labels(list);
        Assert.Contains("Заказ", labels);
        Assert.DoesNotContain("Номенклатура", labels);
    }

    [Fact]
    public async Task Completion_After_ПеречислениеСсылка_Returns_Enum_Names()
    {
        var h = new LspTestHarness(knownNames: WithMetadata());
        h.Open("""
        Функция F()
            Б: ПеречислениеСсылка.
        КонецФункции
        """);
        // "    Б: ПеречислениеСсылка." — ПеречислениеСсылка(7..24) .(25), cursor (26).
        var list = await h.CompletionAtAsync(1, 26);
        var labels = Labels(list);
        Assert.Contains("Статусы", labels);
        Assert.DoesNotContain("Номенклатура", labels);
    }

    [Fact]
    public async Task Completion_After_ПланВидовРасчетаСсылка_Returns_Plan_Names()
    {
        var h = new LspTestHarness(knownNames: WithMetadata());
        h.Open("""
        Функция F()
            Б: ПланВидовРасчетаСсылка.
        КонецФункции
        """);
        // "    Б: ПланВидовРасчетаСсылка." — префикс(7..28) .(29), cursor (30).
        var list = await h.CompletionAtAsync(1, 30);
        var labels = Labels(list);
        Assert.Contains("Начисления", labels);
        Assert.DoesNotContain("Номенклатура", labels);
    }

    [Fact]
    public async Task Completion_After_РегистрБухгалтерииМенеджер_Returns_Register_Names()
    {
        var h = new LspTestHarness(knownNames: WithMetadata());
        h.Open("""
        Функция F()
            Б: РегистрБухгалтерииМенеджер.
        КонецФункции
        """);
        // "    Б: РегистрБухгалтерииМенеджер." — префикс(7..32) .(33), cursor (34).
        var list = await h.CompletionAtAsync(1, 34);
        var labels = Labels(list);
        Assert.Contains("Хозрасчетный", labels);
        Assert.DoesNotContain("Номенклатура", labels);
    }

    [Fact]
    public async Task Completion_After_РегистрРасчетаНаборЗаписей_Returns_Register_Names()
    {
        var h = new LspTestHarness(knownNames: WithMetadata());
        h.Open("""
        Функция F()
            Б: РегистрРасчетаНаборЗаписей.
        КонецФункции
        """);
        // "    Б: РегистрРасчетаНаборЗаписей." — префикс(7..32) .(33), cursor (34).
        var list = await h.CompletionAtAsync(1, 34);
        var labels = Labels(list);
        Assert.Contains("РасчетыСотрудников", labels);
        Assert.DoesNotContain("Номенклатура", labels);
    }

    [Fact]
    public async Task Completion_After_ОбработкаОбъект_Returns_DataProcessor_Names()
    {
        var h = new LspTestHarness(knownNames: WithMetadata());
        h.Open("""
        Функция F()
            Б: ОбработкаОбъект.
        КонецФункции
        """);
        // "    Б: ОбработкаОбъект." — префикс(7..21) .(22), cursor (23).
        var list = await h.CompletionAtAsync(1, 23);
        var labels = Labels(list);
        Assert.Contains("ЗагрузкаДанных", labels);
        Assert.DoesNotContain("Номенклатура", labels);
        Assert.DoesNotContain("Продажи", labels);
    }

    [Fact]
    public async Task Completion_After_ОтчетОбъект_Returns_Report_Names()
    {
        var h = new LspTestHarness(knownNames: WithMetadata());
        h.Open("""
        Функция F()
            Б: ОтчетОбъект.
        КонецФункции
        """);
        // "    Б: ОтчетОбъект." — префикс(7..17) .(18), cursor (19).
        var list = await h.CompletionAtAsync(1, 19);
        var labels = Labels(list);
        Assert.Contains("Продажи", labels);
        Assert.DoesNotContain("Номенклатура", labels);
        Assert.DoesNotContain("ЗагрузкаДанных", labels);
    }

    [Fact]
    public async Task Completion_After_ОпределяемыйТип_Returns_DefinedType_Names()
    {
        var h = new LspTestHarness(knownNames: WithMetadata());
        h.Open("""
        Функция F()
            Б: ОпределяемыйТип.
        КонецФункции
        """);
        // "    Б: ОпределяемыйТип." — префикс(7..21) .(22), cursor (23).
        var list = await h.CompletionAtAsync(1, 23);
        var labels = Labels(list);
        Assert.Contains("ПрисоединенныйФайл", labels);
        Assert.DoesNotContain("Номенклатура", labels);
        Assert.DoesNotContain("Статусы", labels);
    }

    [Fact]
    public async Task Completion_After_ОбъектМетаданных_Returns_Kinds()
    {
        // Виды объектов метаданных — статический список платформы
        // (platform-types.json), метаданные проекта не нужны.
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            Б: ОбъектМетаданных.
        КонецФункции
        """);
        // "    Б: ОбъектМетаданных." — префикс(7..22) .(23), cursor (24).
        var list = await h.CompletionAtAsync(1, 24);
        var labels = Labels(list);
        Assert.Contains("Справочник", labels);
        Assert.Contains("Документ", labels);
        Assert.DoesNotContain(labels, l => l.Contains(':'));

        var catalog = list.Items!.First(i => i.Label == "Справочник");
        Assert.Equal(CompletionItemKind.Field, catalog.Kind);
        Assert.Equal("ОбъектМетаданных.Справочник", catalog.Detail);
    }
}
