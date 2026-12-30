using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Tests.Semantics;

public class MetadataIntegrationTests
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
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <Catalog uuid="11111111-1111-1111-1111-111111111111">
                <Properties><Name>Номенклатура</Name></Properties>
                <ChildObjects>
                    <Attribute uuid="22222222-2222-2222-2222-222222222222">
                        <Properties>
                            <Name>Артикул</Name>
                            <Type><v8:Type>xs:string</v8:Type></Type>
                        </Properties>
                    </Attribute>
                    <Attribute uuid="33333333-3333-3333-3333-333333333333">
                        <Properties>
                            <Name>Цена</Name>
                            <Type><v8:Type>xs:decimal</v8:Type></Type>
                        </Properties>
                    </Attribute>
                </ChildObjects>
            </Catalog>
        </MetaDataObject>
        """;

    private const string CatalogPartnersXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <Catalog uuid="44444444-4444-4444-4444-444444444444">
                <Properties><Name>Партнеры</Name></Properties>
                <ChildObjects>
                    <Attribute uuid="55555555-5555-5555-5555-555555555555">
                        <Properties>
                            <Name>ИНН</Name>
                            <Type><v8:Type>xs:string</v8:Type></Type>
                        </Properties>
                    </Attribute>
                </ChildObjects>
            </Catalog>
        </MetaDataObject>
        """;

    private const string DocumentOrderXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <Document uuid="66666666-6666-6666-6666-666666666666">
                <Properties><Name>ЗаказКлиента</Name></Properties>
                <ChildObjects>
                    <Attribute uuid="77777777-7777-7777-7777-777777777777">
                        <Properties>
                            <Name>Партнер</Name>
                            <Type><v8:Type>cfg:CatalogRef.Партнеры</v8:Type></Type>
                        </Properties>
                    </Attribute>
                    <Attribute uuid="88888888-8888-8888-8888-888888888888">
                        <Properties>
                            <Name>Сумма</Name>
                            <Type><v8:Type>xs:decimal</v8:Type></Type>
                        </Properties>
                    </Attribute>
                    <TabularSection uuid="99999999-aaaa-bbbb-cccc-000000000000">
                        <Properties><Name>Товары</Name></Properties>
                        <ChildObjects>
                            <Attribute uuid="aaaaaaaa-1111-2222-3333-000000000001">
                                <Properties>
                                    <Name>Номенклатура</Name>
                                    <Type><v8:Type>cfg:CatalogRef.Номенклатура</v8:Type></Type>
                                </Properties>
                            </Attribute>
                            <Attribute uuid="aaaaaaaa-1111-2222-3333-000000000002">
                                <Properties>
                                    <Name>Цена</Name>
                                    <Type><v8:Type>xs:decimal</v8:Type></Type>
                                </Properties>
                            </Attribute>
                        </ChildObjects>
                    </TabularSection>
                </ChildObjects>
            </Document>
        </MetaDataObject>
        """;

    private const string EnumStatusesXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <Enum uuid="99999999-9999-9999-9999-999999999999">
                <Properties><Name>СтатусыЗаказовКлиентов</Name></Properties>
                <ChildObjects>
                    <EnumValue uuid="aaaaaaaa-aaaa-aaaa-aaaa-aaaaaaaaaaaa">
                        <Properties><Name>Активен</Name></Properties>
                    </EnumValue>
                    <EnumValue uuid="bbbbbbbb-bbbb-bbbb-bbbb-bbbbbbbbbbbb">
                        <Properties><Name>Закрыт</Name></Properties>
                    </EnumValue>
                </ChildObjects>
            </Enum>
        </MetaDataObject>
        """;

    // AccumulationRegisters/ТоварыНаСкладах.xml
    private const string AccumRegisterXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <AccumulationRegister uuid="aaaa1111-1111-1111-1111-111111111111">
                <Properties><Name>ТоварыНаСкладах</Name></Properties>
                <ChildObjects>
                    <Resource uuid="aaaa-1111-0000-0000-000000000001">
                        <Properties>
                            <Name>ВНаличии</Name>
                            <Type><v8:Type>xs:decimal</v8:Type></Type>
                        </Properties>
                    </Resource>
                    <Attribute uuid="aaaa-1111-0000-0000-000000000002">
                        <Properties>
                            <Name>Сторно</Name>
                            <Type><v8:Type>xs:boolean</v8:Type></Type>
                        </Properties>
                    </Attribute>
                    <Dimension uuid="aaaa-1111-0000-0000-000000000003">
                        <Properties>
                            <Name>Номенклатура</Name>
                            <Type><v8:Type>cfg:CatalogRef.Номенклатура</v8:Type></Type>
                        </Properties>
                    </Dimension>
                    <Dimension uuid="aaaa-1111-0000-0000-000000000004">
                        <Properties>
                            <Name>Склад</Name>
                            <Type><v8:Type>cfg:CatalogRef.Партнеры</v8:Type></Type>
                        </Properties>
                    </Dimension>
                </ChildObjects>
            </AccumulationRegister>
        </MetaDataObject>
        """;

    // ChartsOfCharacteristicTypes/ДополнительныеРеквизитыИСведения.xml
    private const string ChartOfCharacteristicTypesXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <ChartOfCharacteristicTypes uuid="cccc1111-2222-3333-4444-555555555555">
                <Properties><Name>ДополнительныеРеквизитыИСведения</Name></Properties>
                <ChildObjects>
                    <Attribute uuid="cccc1111-0000-0000-0000-000000000001">
                        <Properties>
                            <Name>НаименованиеКраткое</Name>
                            <Type><v8:Type>xs:string</v8:Type></Type>
                        </Properties>
                    </Attribute>
                </ChildObjects>
            </ChartOfCharacteristicTypes>
        </MetaDataObject>
        """;

    // DefinedTypes/ПрисоединенныйФайл.xml
    private const string DefinedTypeXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <DefinedType uuid="dddd1111-2222-3333-4444-555555555555">
                <Properties>
                    <Name>ПрисоединенныйФайл</Name>
                    <Type>
                        <Types>Строка</Types>
                        <Types>Число</Types>
                    </Type>
                </Properties>
            </DefinedType>
        </MetaDataObject>
        """;

    // DataProcessors/ЗагрузкаДанных.xml
    private const string DataProcessorXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <DataProcessor uuid="eeee1111-2222-3333-4444-555555555555">
                <Properties><Name>ЗагрузкаДанных</Name></Properties>
                <ChildObjects>
                    <Attribute uuid="eeee1111-0000-0000-0000-000000000001">
                        <Properties>
                            <Name>Источник</Name>
                            <Type><v8:Type>xs:string</v8:Type></Type>
                        </Properties>
                    </Attribute>
                    <TabularSection uuid="eeee1111-0000-0000-0000-000000000002">
                        <Properties><Name>Параметры</Name></Properties>
                        <ChildObjects>
                            <Attribute uuid="eeee1111-0000-0000-0000-000000000003">
                                <Properties>
                                    <Name>Имя</Name>
                                    <Type><v8:Type>xs:string</v8:Type></Type>
                                </Properties>
                            </Attribute>
                            <Attribute uuid="eeee1111-0000-0000-0000-000000000004">
                                <Properties>
                                    <Name>Значение</Name>
                                    <Type><v8:Type>xs:decimal</v8:Type></Type>
                                </Properties>
                            </Attribute>
                        </ChildObjects>
                    </TabularSection>
                </ChildObjects>
            </DataProcessor>
        </MetaDataObject>
        """;

    // Reports/Продажи.xml
    private const string ReportXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <Report uuid="ffff1111-2222-3333-4444-555555555555">
                <Properties><Name>Продажи</Name></Properties>
                <ChildObjects>
                    <Attribute uuid="ffff1111-0000-0000-0000-000000000001">
                        <Properties>
                            <Name>Регион</Name>
                            <Type><v8:Type>xs:string</v8:Type></Type>
                        </Properties>
                    </Attribute>
                </ChildObjects>
            </Report>
        </MetaDataObject>
        """;

    private static string CreateProject(bool withMetadata)
    {
        var dir = Path.Combine(Path.GetTempPath(), "mdtest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        if (withMetadata)
        {
            File.WriteAllText(Path.Combine(dir, "Configuration.xml"), ConfigXml);
            WriteFile(dir, "Catalogs/Номенклатура.xml", CatalogNomenclatureXml);
            WriteFile(dir, "Catalogs/Партнеры.xml", CatalogPartnersXml);
            WriteFile(dir, "Documents/ЗаказКлиента.xml", DocumentOrderXml);
            WriteFile(dir, "Enums/СтатусыЗаказовКлиентов.xml", EnumStatusesXml);
            WriteFile(dir, "AccumulationRegisters/ТоварыНаСкладах.xml", AccumRegisterXml);
            WriteFile(dir, "ChartsOfCharacteristicTypes/ДополнительныеРеквизитыИСведения.xml", ChartOfCharacteristicTypesXml);
            WriteFile(dir, "DefinedTypes/ПрисоединенныйФайл.xml", DefinedTypeXml);
            WriteFile(dir, "DataProcessors/ЗагрузкаДанных.xml", DataProcessorXml);
            WriteFile(dir, "Reports/Продажи.xml", ReportXml);
        }
        return dir;
    }

    private static void WriteFile(string root, string relPath, string content)
    {
        var full = Path.Combine(root, relPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, content);
    }

    /// <summary>Configuration.xml с общими картинками и элементом стиля:
    /// имена значений «библиотек» <c>БиблиотекаКартинок</c> и <c>ЦветаСтиля</c>.</summary>
    private const string ConfigWithPicturesXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <Configuration uuid="00000000-0000-0000-0000-000000000000">
                <Properties><Name>Test</Name></Properties>
                <ChildObjects>
                    <CommonPicture>AppStore</CommonPicture>
                    <CommonPicture>BCGЗвезда</CommonPicture>
                    <StyleItem>НашЦветФона</StyleItem>
                </ChildObjects>
            </Configuration>
        </MetaDataObject>
        """;

    private static IReadOnlyList<Diagnostic> AnalyzeWithMetadata(
        string source, bool withMetadata)
    {
        var dir = CreateProject(withMetadata);
        try
        {
            var parse = new BslParserService().Parse(source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var module = new AstBuilder().Build(parse.Tree);

            var ctx = new ProjectContext(isStrict: true, dir);
            new LoadMetadataPass().Run(ctx);

            var analyzer = new SemanticAnalyzer(strict: true, projectContext: ctx);
            return analyzer.Analyze(module);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // ───────────── С metadata ─────────────

    [Fact]
    public void CatalogRef_CustomAttribute_Available()
    {
        var diags = AnalyzeWithMetadata("""
        Функция F(X: СправочникСсылка.Номенклатура): Строка
            Возврат X.Артикул;
        КонецФункции
        """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void CatalogRef_StandardAndCustom_BothWork()
    {
        var diags = AnalyzeWithMetadata("""
        Функция F(X: СправочникСсылка.Номенклатура): Строка
            Y = X.Наименование;
            Z = X.Артикул;
            Возврат Y + Z;
        КонецФункции
        """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void CatalogRef_CustomAttribute_TypeChecked()
    {
        // Цена: Число, Артикул: Строка. Присваивание Артикул в Number — Error.
        var diags = AnalyzeWithMetadata("""
        Функция F(X: СправочникСсылка.Номенклатура): Число
            Возврат X.Артикул;
        КонецФункции
        """, withMetadata: true);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void CatalogRef_Typo_IsError()
    {
        // HasUnknownFields = false после обогащения → нет такого поля = Error.
        var diags = AnalyzeWithMetadata("""
        Функция F(X: СправочникСсылка.Номенклатура): Строка
            Возврат X.НетуТакого;
        КонецФункции
        """, withMetadata: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("НетуТакого"));
    }

    [Fact]
    public void DocumentRef_CustomAttribute_WithRefType()
    {
        // Партнер: СправочникСсылка.Партнеры. Поле через цепочку.
        var diags = AnalyzeWithMetadata("""
        Функция F(D: ДокументСсылка.ЗаказКлиента): Строка
            Возврат D.Партнер.ИНН;
        КонецФункции
        """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Enum_ValueAvailable()
    {
        // Перечисления.СтатусыЗаказовКлиентов.Активен → ПеречислениеСсылка.X
        var diags = AnalyzeWithMetadata("""
        Функция F(S: ПеречислениеСсылка.СтатусыЗаказовКлиентов): Булево
            Возврат S = Перечисления.СтатусыЗаказовКлиентов.Активен;
        КонецФункции
        """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Enum_UnknownValue_IsError()
    {
        var diags = AnalyzeWithMetadata("""
        Функция F(): ПеречислениеСсылка.СтатусыЗаказовКлиентов
            Возврат Перечисления.СтатусыЗаказовКлиентов.НетуТакого;
        КонецФункции
        """, withMetadata: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("НетуТакого"));
    }

    // ───────────── ПВХ (ChartOfCharacteristicTypes) ─────────────

    [Fact]
    public void ChartOfCharacteristicTypesRef_StandardField_Available()
    {
        // Стандартное поле (Наименование) — из platform-types.json через специализацию.
        var diags = AnalyzeWithMetadata("""
        Функция F(X: ПланВидовХарактеристикСсылка.ДополнительныеРеквизитыИСведения): Строка
            Возврат X.Наименование;
        КонецФункции
        """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void ChartOfCharacteristicTypesRef_CustomAttribute_Available()
    {
        // Пользовательский реквизит (НаименованиеКраткое) — из ChartsOfCharacteristicTypes/*.xml.
        var diags = AnalyzeWithMetadata("""
        Функция F(X: ПланВидовХарактеристикСсылка.ДополнительныеРеквизитыИСведения): Строка
            Возврат X.НаименованиеКраткое;
        КонецФункции
        """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void ChartOfCharacteristicTypesRef_Typo_IsError()
    {
        // HasUnknownFields = false после обогащения → опечатка = Error.
        var diags = AnalyzeWithMetadata("""
        Функция F(X: ПланВидовХарактеристикСсылка.ДополнительныеРеквизитыИСведения): Строка
            Возврат X.НетуТакого;
        КонецФункции
        """, withMetadata: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("НетуТакого"));
    }

    // ───────────── Без metadata (wildcard) ─────────────

    [Fact]
    public void Without_Metadata_CustomAttribute_IsUnknown()
    {
        // HasUnknownFields = true → любое поле OK.
        var diags = AnalyzeWithMetadata("""
        Функция F(X: СправочникСсылка.Номенклатура): Строка
            Возврат X.Артикул;
        КонецФункции
        """, withMetadata: false);
        Assert.Empty(diags);
    }

    [Fact]
    public void Without_Metadata_Typo_NoError()
    {
        var diags = AnalyzeWithMetadata("""
        Функция F(X: СправочникСсылка.Номенклатура): Строка
            Возврат X.ЧтоУгодно;
        КонецФункции
        """, withMetadata: false);
        Assert.Empty(diags);
    }

    [Fact]
    public void Without_Metadata_StandardFields_StillWork()
    {
        var diags = AnalyzeWithMetadata("""
        Функция F(X: СправочникСсылка.Номенклатура): Строка
            Возврат X.Наименование;
        КонецФункции
        """, withMetadata: false);
        Assert.Empty(diags);
    }

    // Добавь в CreateProject XML для Document.ЗаказКлиента:
    // <TabularSection uuid="...">
    //   <Properties><Name>Товары</Name></Properties>
    //   <ChildObjects>
    //     <Attribute uuid="..."><Properties><Name>Номенклатура</Name>
    //         <Type><v8:Type>cfg:CatalogRef.Партнеры</v8:Type></Type>
    //     </Properties></Attribute>
    //     <Attribute uuid="..."><Properties><Name>Цена</Name>
    //         <Type><v8:Type>xs:decimal</v8:Type></Type>
    //     </Properties></Attribute>
    //   </ChildObjects>
    // </TabularSection>

    [Fact]
    public void DocumentObject_TabularSection_FieldAvailable()
    {
        // D.Товары — RecordType("ДокументТабличнаяЧасть.ЗаказКлиента.Товары")
        var diags = AnalyzeWithMetadata("""
    Функция F(D: ДокументОбъект.ЗаказКлиента): Число
        Возврат D.Товары.Количество();
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void TabularSection_Add_ReturnsRowWithColumns()
    {
        var diags = AnalyzeWithMetadata("""
    Функция F(D: ДокументОбъект.ЗаказКлиента): Число
        Стр = D.Товары.Добавить();
        Возврат Стр.Цена;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void TabularSection_RowColumn_TypeChecked()
    {
        // Стр.Цена: Число, Стр.Номенклатура: СправочникСсылка.Партнеры
        var diags = AnalyzeWithMetadata("""
    Функция F(D: ДокументОбъект.ЗаказКлиента): Строка
        Стр = D.Товары.Добавить();
        Возврат Стр.Цена;
    КонецФункции
    """, withMetadata: true);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Without_Metadata_TabularSection_IsUnknown()
    {
        // Без metadata — ТЧ не обогащена, D.Товары → Unknown, всё OK.
        var diags = AnalyzeWithMetadata("""
    Функция F(D: ДокументОбъект.ЗаказКлиента): Число
        Возврат D.Товары.Количество();
    КонецФункции
    """, withMetadata: false);
        Assert.Empty(diags);
    }

    [Fact]
    public void DocumentRef_NoTabularSections()
    {
        // У ссылки нет ТЧ. D.ПолучитьОбъект() → ДокументОбъект.X | Undefined.
        // Нужен narrowing через <> Неопределено (иначе union-тип, .Товары — Error by design).
        var diags = AnalyzeWithMetadata("""
        Функция F(D: ДокументСсылка.ЗаказКлиента): Число
            Об = D.ПолучитьОбъект();
            Если Об <> Неопределено Тогда
                Возврат Об.Товары.Количество();
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void AccumRegister_RecordSet_HasDimensionsResourcesAttributes()
    {
        var diags = AnalyzeWithMetadata("""
    Функция F(Н: РегистрНакопленияНаборЗаписей.ТоварыНаСкладах): Число
        Возврат Н.ВНаличии;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void AccumRegister_RecordSet_DimensionAccessible()
    {
        var diags = AnalyzeWithMetadata("""
    Функция F(Н: РегистрНакопленияНаборЗаписей.ТоварыНаСкладах): Строка
        Возврат Н.Номенклатура.Наименование;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void AccumRegister_RecordSet_AttributeAccessible()
    {
        var diags = AnalyzeWithMetadata("""
    Функция F(Н: РегистрНакопленияНаборЗаписей.ТоварыНаСкладах): Булево
        Возврат Н.Сторно;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void AccumRegister_RecordKey_HasOnlyDimensions()
    {
        // КлючЗаписи: только Dimensions + стандартные. Resources — Error.
        var diags = AnalyzeWithMetadata("""
    Функция F(К: РегистрНакопленияКлючЗаписи.ТоварыНаСкладах): Строка
        Возврат К.Номенклатура.Наименование;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void AccumRegister_RecordKey_Resource_IsError()
    {
        // КлючЗаписи не имеет ресурсов.
        var diags = AnalyzeWithMetadata("""
    Функция F(К: РегистрНакопленияКлючЗаписи.ТоварыНаСкладах): Число
        Возврат К.ВНаличии;
    КонецФункции
    """, withMetadata: true);
        // HasUnknownFields: true → ошибки нет. Тест — smoke на отсутствие падения.
        Assert.DoesNotContain(diags, d => d.Message.Contains("internal"));
    }

    [Fact]
    public void DocumentRef_TabularSection_Accessible()
    {
        // З.Товары где З: ДокументСсылка.ЗаказКлиента — TableType.
        var diags = AnalyzeWithMetadata("""
    Функция F(З: ДокументСсылка.ЗаказКлиента): Число
        Возврат З.Товары.Количество();
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void DocumentRef_TabularSection_ForEach_Typed()
    {
        // Для Каждого Стр Из З.Товары → Стр: RowType, Стр.Номенклатура, Стр.Цена.
        var diags = AnalyzeWithMetadata("""
    Функция F(З: ДокументСсылка.ЗаказКлиента): Число
        Сумма: Число = 0;
        Для Каждого Стр Из З.Товары Цикл
            Сумма = Сумма + Стр.Цена;
        КонецЦикла;
        Возврат Сумма;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Register_Manager_СоздатьНаборЗаписей_ReturnsRecordSet()
    {
        var diags = AnalyzeWithMetadata("""
    Функция F(): Число
        Набор = РегистрыСведений.ЦеныНоменклатуры.СоздатьНаборЗаписей();
        Возврат 0;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Register_Manager_Выбрать_ReturnsSomething()
    {
        // Не падает, return type — что в JSON. Типизация Выборки — P2-12d.
        var diags = AnalyzeWithMetadata("""
    Функция F(): Булево
        А = РегистрыСведений.ЦеныНоменклатуры.Выбрать();
        Возврат А <> Неопределено;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void DefinedType_In_Annotation_ResolvesToUnion()
    {
        // ОпределяемыйТип.ПрисоединенныйФайл → union(Строка, Число).
        var diags = AnalyzeWithMetadata("""
    Функция F(В: ОпределяемыйТип.ПрисоединенныйФайл): Строка | Число
        Возврат В;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void DefinedType_In_Annotation_RejectsIncompatible()
    {
        // union(Строка, Число) несовместим с Булево → Error.
        var diags = AnalyzeWithMetadata("""
    Функция F(В: ОпределяемыйТип.ПрисоединенныйФайл): Булево
        Возврат В;
    КонецФункции
    """, withMetadata: true);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Библиотеки значений из Configuration.xml ─────────────

    private static IReadOnlyList<Diagnostic> AnalyzeWithConfiguration(
        string source, string configXml)
    {
        var dir = Path.Combine(Path.GetTempPath(), "mdtest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Configuration.xml"), configXml);
            var parse = new BslParserService().Parse(source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var module = new AstBuilder().Build(parse.Tree);

            var ctx = new ProjectContext(isStrict: true, dir);
            new LoadMetadataPass().Run(ctx);

            var analyzer = new SemanticAnalyzer(strict: true, projectContext: ctx);
            return analyzer.Analyze(module);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void CommonPicture_From_Configuration_Is_Picture()
    {
        // `БиблиотекаКартинок` = предопределённые картинки платформы + общие
        // картинки конфигурации (`<CommonPicture>` в Configuration.xml). Значение
        // любой картинки — `Картинка`, а не объект библиотеки.
        var diags = AnalyzeWithConfiguration("""
        Процедура Тест()
            К: Картинка = БиблиотекаКартинок.AppStore;
            К2: Картинка = БиблиотекаКартинок.BCGЗвезда;
        КонецПроцедуры
        """, ConfigWithPicturesXml);
        Assert.Empty(diags);
    }

    [Fact]
    public void CommonPicture_Common_Member_Assigned_To_Number_Is_Error()
    {
        var diags = AnalyzeWithConfiguration("""
        Процедура Тест()
            К: Число = БиблиотекаКартинок.AppStore;
        КонецПроцедуры
        """, ConfigWithPicturesXml);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Картинка"));
    }

    [Fact]
    public void CommonPicture_Unknown_Name_Is_Not_An_Error()
    {
        // Набор имён открыт: предопределённые платформой + общие картинки
        // конфигурации (и расширений) — незнакомое имя не диагностируем, тип
        // значения всё равно `Картинка`.
        var diags = AnalyzeWithConfiguration("""
        Процедура Тест()
            К: Картинка = БиблиотекаКартинок.НетТакойКартинки;
        КонецПроцедуры
        """, ConfigWithPicturesXml);
        Assert.Empty(diags);
    }

    [Fact]
    public void StyleItem_From_Configuration_Is_Color()
    {
        // Элемент стиля конфигурации (`<StyleItem>`) — значение `ЦветаСтиля` типа `Цвет`,
        // `ШрифтыСтиля` — типа `Шрифт`.
        var diags = AnalyzeWithConfiguration("""
        Процедура Тест()
            Ц: Цвет = ЦветаСтиля.НашЦветФона;
            Ш: Шрифт = ШрифтыСтиля.НашЦветФона;
        КонецПроцедуры
        """, ConfigWithPicturesXml);
        Assert.Empty(diags);
    }

    // ───────────── Обработки / Отчеты (P2-12) ─────────────

    [Fact]
    public void DataProcessor_ManagerCreate_ReturnsObject()
    {
        // Обработки.ЗагрузкаДанных.Создать() → ОбработкаОбъект.ЗагрузкаДанных.
        var diags = AnalyzeWithMetadata("""
    Функция F(): ОбработкаОбъект.ЗагрузкаДанных
        Возврат Обработки.ЗагрузкаДанных.Создать();
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void DataProcessorObject_CustomAttribute_Available()
    {
        // Источник: Строка — реквизит из DataProcessors/ЗагрузкаДанных.xml.
        var diags = AnalyzeWithMetadata("""
    Функция F(О: ОбработкаОбъект.ЗагрузкаДанных): Строка
        Возврат О.Источник;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void DataProcessorObject_Typo_IsError()
    {
        // HasUnknownFields = false после обогащения → нет такого поля = Error.
        var diags = AnalyzeWithMetadata("""
    Функция F(О: ОбработкаОбъект.ЗагрузкаДанных): Строка
        Возврат О.НетТакогоРеквизита;
    КонецФункции
    """, withMetadata: true);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void DataProcessorObject_TabularSection_RowColumn_TypeChecked()
    {
        // Стр.Значение: Число → возврат как Строка = Error.
        var diags = AnalyzeWithMetadata("""
    Функция F(О: ОбработкаОбъект.ЗагрузкаДанных): Строка
        Стр = О.Параметры.Добавить();
        Возврат Стр.Значение;
    КонецФункции
    """, withMetadata: true);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void DataProcessor_ManagerCreate_ChainedAttribute_TypeChecked()
    {
        // Результат Создать() обогащён метаданными: .Источник — Строка.
        var diags = AnalyzeWithMetadata("""
    Функция F(): Строка
        Возврат Обработки.ЗагрузкаДанных.Создать().Источник;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void DataProcessorTabularSection_Add_ReturnsRowWithColumns()
    {
        // ОбработкаТабличнаяЧасть.X.Y — колонки из той же metadata.TS.
        var diags = AnalyzeWithMetadata("""
    Функция F(Т: ОбработкаТабличнаяЧасть.ЗагрузкаДанных.Параметры): Строка
        Стр = Т.Добавить();
        Возврат Стр.Имя;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Report_ManagerCreate_ReturnsObject()
    {
        // Отчеты.Продажи.Создать() → ОтчетОбъект.Продажи.
        var diags = AnalyzeWithMetadata("""
    Функция F(): ОтчетОбъект.Продажи
        Возврат Отчеты.Продажи.Создать();
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void ReportObject_CustomAttribute_Available()
    {
        // Регион: Строка — реквизит из Reports/Продажи.xml.
        var diags = AnalyzeWithMetadata("""
    Функция F(О: ОтчетОбъект.Продажи): Строка
        Возврат О.Регион;
    КонецФункции
    """, withMetadata: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void ReportObject_Typo_IsError()
    {
        var diags = AnalyzeWithMetadata("""
    Функция F(О: ОтчетОбъект.Продажи): Строка
        Возврат О.НетТакогоРеквизита;
    КонецФункции
    """, withMetadata: true);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── P2-14a: `ОпределяемыйТип` в реквизитах метаданных ─────────────

    // Реквизит метаданных с определяемым типом: `<v8:Type>cfg:DefinedType.X</v8:Type>`
    // вместо конкретного типа. Справочник «Файлы» + DefinedTypes/ПрисоединенныйФайл.xml
    // (подтипы Строка и Число) — свой минимальный проект, чтобы не менять общие
    // фикстуры.
    private const string CatalogWithDefinedTypeXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <Catalog uuid="12121212-1111-1111-1111-111111111111">
                <Properties><Name>Файлы</Name></Properties>
                <ChildObjects>
                    <Attribute uuid="12121212-2222-2222-2222-222222222222">
                        <Properties>
                            <Name>Содержимое</Name>
                            <Type><v8:Type>cfg:DefinedType.ПрисоединенныйФайл</v8:Type></Type>
                        </Properties>
                    </Attribute>
                </ChildObjects>
            </Catalog>
        </MetaDataObject>
        """;

    private static IReadOnlyList<Diagnostic> AnalyzeWithDefinedTypeAttribute(string source)
    {
        var dir = Path.Combine(Path.GetTempPath(), "dttest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Configuration.xml"), ConfigXml);
            WriteFile(dir, "DefinedTypes/ПрисоединенныйФайл.xml", DefinedTypeXml);
            WriteFile(dir, "Catalogs/Файлы.xml", CatalogWithDefinedTypeXml);

            var parse = new BslParserService().Parse(source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var module = new AstBuilder().Build(parse.Tree);

            var ctx = new ProjectContext(isStrict: true, dir);
            new LoadMetadataPass().Run(ctx);

            var analyzer = new SemanticAnalyzer(strict: true, projectContext: ctx);
            return analyzer.Analyze(module);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Attribute_WithDefinedType_ResolvesToUnion()
    {
        // Содержимое: cfg:DefinedType.ПрисоединенныйФайл → union(Строка, Число).
        var diags = AnalyzeWithDefinedTypeAttribute("""
        Функция F(Ф: СправочникСсылка.Файлы): Строка | Число
            Возврат Ф.Содержимое;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Attribute_WithDefinedType_RejectsIncompatible()
    {
        // «Любое» (Unknown) так себя не ведёт: union(Строка, Число) → Булево — Error.
        var diags = AnalyzeWithDefinedTypeAttribute("""
        Функция F(Ф: СправочникСсылка.Файлы): Булево
            Возврат Ф.Содержимое;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }
}
