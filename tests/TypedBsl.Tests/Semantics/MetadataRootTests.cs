using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Platform;
using Xunit;

namespace TypedBsl.Tests.Semantics;

/// <summary>
/// P2-16c: корень <c>Метаданные</c> типизирован по видам. В справке 1С все
/// коллекции корня (<c>Справочники</c>, <c>Документы</c>, ...) — один тип
/// <c>КоллекцияОбъектовМетаданных</c> с элементами всех видов сразу, поэтому
/// <c>Метаданные.Справочники.Номенклатура</c> не типизировалось. Вид известен
/// по имени корня-коллекции (<c>MetadataKind.Root</c>), поэтому коллекция
/// специализируется видом (<c>MetadataCollectionType</c>), а её элемент —
/// <c>ОбъектМетаданных.&lt;Вид&gt;</c>.
/// </summary>
public class MetadataRootTests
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

    private const string ConstantXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <Constant uuid="77777777-7777-7777-7777-777777777777">
                <Properties>
                    <Name>ЗдАдресСервиса</Name>
                    <Type><v8:Type>xs:string</v8:Type></Type>
                </Properties>
            </Constant>
        </MetaDataObject>
        """;

    private static string CreateProject(bool withMetadata)
    {
        var dir = Path.Combine(Path.GetTempPath(), "mdroot_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (withMetadata)
        {
            File.WriteAllText(Path.Combine(dir, "Configuration.xml"), ConfigXml);
            WriteFile(dir, "Catalogs/Номенклатура.xml", CatalogNomenclatureXml);
            WriteFile(dir, "Documents/ЗаказКлиента.xml", DocumentOrderXml);
            WriteFile(dir, "Constants/Константа.ЗдАдресСервиса.xml", ConstantXml);
        }
        return dir;
    }

    private static void WriteFile(string root, string relPath, string content)
    {
        var full = Path.Combine(root, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    private static IReadOnlyList<Diagnostic> Analyze(
        string source, bool withMetadata = true, bool strict = true)
    {
        var dir = CreateProject(withMetadata);
        try
        {
            var parse = new BslParserService().Parse(source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var module = new AstBuilder().Build(parse.Tree);

            var ctx = new ProjectContext(isStrict: strict, dir);
            new LoadMetadataPass().Run(ctx);

            var analyzer = new SemanticAnalyzer(strict: strict, projectContext: ctx);
            return analyzer.Analyze(module);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // ───────────── Цепочка Метаданные.<Коллекция>.<Объект> ─────────────

    [Fact]
    public void Metadata_Catalog_Entity_Has_Catalog_Kind_Type()
    {
        // `Метаданные.Справочники.Номенклатура` — объект метаданных вида Справочник
        // (раньше — «Любое»/union из 30+ видов, прочитать члены было нельзя).
        var diags = Analyze("""
        Процедура Тест()
            М: ОбъектМетаданных.Справочник = Метаданные.Справочники.Номенклатура;
            Имя: Строка = М.Имя;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Metadata_Document_Entity_Has_Document_Kind_Type()
    {
        var diags = Analyze("""
        Процедура Тест()
            М: ОбъектМетаданных.Документ = Метаданные.Документы.ЗаказКлиента;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Metadata_Collection_Kind_Is_Not_Interchangeable()
    {
        // Вид известен по имени коллекции: справочник не документ.
        var diags = Analyze("""
        Процедура Тест()
            М: ОбъектМетаданных.Справочник = Метаданные.Документы.ЗаказКлиента;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Metadata_Collection_Is_Compatible_With_Platform_Collection()
    {
        // В рантайме это одна и та же КоллекцияОбъектовМетаданных — gradual
        // в обе стороны, как ТаблицаЗначений<T> ↔ ТаблицаЗначений.
        var diags = Analyze("""
        Процедура Тест()
            Коллекция: КоллекцияОбъектовМетаданных = Метаданные.Справочники;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Методы/индекс/обход коллекции ─────────────

    [Fact]
    public void Metadata_Collection_Count_Is_Number()
    {
        var diags = Analyze("""
        Процедура Тест()
            Н: Число = Метаданные.Справочники.Количество();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Metadata_Collection_Get_Returns_Kind_Element()
    {
        // В справке `Получить(Число)` отдаёт union всех видов; у коллекции
        // одного вида результат — её элемент.
        var diags = Analyze("""
        Процедура Тест()
            М: ОбъектМетаданных.Справочник = Метаданные.Справочники.Получить(0);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Metadata_Collection_Find_Returns_Kind_Element()
    {
        var diags = Analyze("""
        Процедура Тест()
            М: ОбъектМетаданных.Документ = Метаданные.Документы.Найти("ЗаказКлиента");
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Metadata_Collection_Index_Returns_Kind_Element()
    {
        var diags = Analyze("""
        Процедура Тест()
            М: ОбъектМетаданных.Справочник = Метаданные.Справочники[0];
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Metadata_Collection_ForEach_Element_Is_Kind()
    {
        var diags = Analyze("""
        Процедура Тест()
            Для Каждого М Из Метаданные.Справочники Цикл
                Имя: Строка = М.Имя;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Диагностика опечаток ─────────────

    [Fact]
    public void Metadata_Unknown_Entity_Is_Error()
    {
        // С выгрузкой состав коллекции закрыт: нет такого справочника — опечатка.
        var diags = Analyze("""
        Процедура Тест()
            Х = Метаданные.Справочники.Номенклатура2;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("нет справочника 'Номенклатура2'"));
    }

    [Fact]
    public void Metadata_Unknown_Entity_Is_Silent_Without_Export()
    {
        // Без выгрузки метаданных состав коллекции неизвестен — молчим
        // (как для wildcard-реквизитов, P2-12).
        var diags = Analyze("""
        Процедура Тест()
            Х = Метаданные.Справочники.НеведомыйСправочник;
        КонецПроцедуры
        """, withMetadata: false);
        Assert.Empty(diags);
    }

    [Fact]
    public void Metadata_Unknown_Collection_Is_Error()
    {
        // Состав корня закрыт справкой 1С: `Справочник` вместо `Справочники`.
        var diags = Analyze("""
        Процедура Тест()
            Х = Метаданные.Справочник;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("нет коллекции 'Справочник'"));
    }

    // ───────────── константа: менеджер и коллекция Метаданные ─────────────

    [Fact]
    public void Metadata_Constant_Entity_Has_Constant_Kind_Type()
    {
        // Константа читается из выгрузки как объект-значение (Properties/Type),
        // поэтому `Метаданные.Константы.X` — ОбъектМетаданных.Константа.
        var diags = Analyze("""
        Процедура Тест()
            М: ОбъектМетаданных.Константа = Метаданные.Константы.ЗдАдресСервиса;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Constant_Manager_Root_Is_Typed()
    {
        // `Константы.X` — менеджер константы (КонстантаМенеджер.<Имя константы>):
        // до появления вида Constant корень не был известен и вызов не типизировался.
        var diags = Analyze("""
        Процедура Тест()
            Значение = Константы.ЗдАдресСервиса.Получить();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Http_Services_And_Session_Parameters_Are_Not_Manager_Roots()
    {
        // Вид в выгрузке — не повод придумывать тип языка: коллекции `HTTPСервисы`
        // в BSL нет, а `ПараметрыСеанса` — свойство глобального контекста, а не
        // менеджер вида.
        Assert.False(PlatformTypeFactory.IsManagerRoot("HTTPСервисы"));
        Assert.False(PlatformTypeFactory.IsManagerRoot("ПараметрыСеанса"));
        Assert.True(PlatformTypeFactory.IsManagerRoot("Константы"));
    }
}
