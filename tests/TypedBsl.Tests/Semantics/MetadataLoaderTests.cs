using System.Xml.Linq;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Metadata;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class Semantic_MetadataLoaderTests
{
    [Fact]
    public void MapTypeElement_String()
    {
        var xml = XDocument.Parse("""
            <Type xmlns:v8="http://v8.1c.ru/8.1/data/core">
                <v8:Type>xs:string</v8:Type>
            </Type>
            """);
        var t = MetadataTypeMapper.MapTypeElement(xml.Root);
        Assert.Equal("Строка", t.ToString());
    }

    [Fact]
    public void MapTypeElement_CatalogRef()
    {
        var xml = XDocument.Parse("""
            <Type xmlns:v8="http://v8.1c.ru/8.1/data/core">
                <v8:Type>cfg:CatalogRef.Партнеры</v8:Type>
            </Type>
            """);
        var t = MetadataTypeMapper.MapTypeElement(xml.Root);
        Assert.IsType<NamedType>(t);
        Assert.Equal("СправочникСсылка.Партнеры", ((NamedType)t).QualifiedName);
    }

    [Fact]
    public void MapTypeElement_Multiple_ReturnsUnion()
    {
        var xml = XDocument.Parse("""
            <Type xmlns:v8="http://v8.1c.ru/8.1/data/core">
                <v8:Type>xs:string</v8:Type>
                <v8:Type>xs:decimal</v8:Type>
            </Type>
            """);
        var t = MetadataTypeMapper.MapTypeElement(xml.Root);
        Assert.IsType<UnionType>(t);
    }

    [Fact]
    public void Enrich_CatalogRef_AddsCustomAttributes()
    {
        var index = new MetadataIndex();
        index.Add(new MetadataEntity("Catalog", "Номенклатура",
            new[] { new MetadataAttribute("Артикул", TypedBsl.Compiler.Semantics.Types.Type.String) },
            Array.Empty<string>()));

        var wildcard = new PlatformType("СправочникСсылка.Номенклатура",
            new[] { new RecordField("Наименование", TypedBsl.Compiler.Semantics.Types.Type.String) },
            new Dictionary<string, FunctionType>(),
            HasUnknownFields: true);

        var enriched = index.Enrich("СправочникСсылка.Номенклатура", wildcard);
        Assert.NotNull(enriched);
        Assert.False(enriched!.HasUnknownFields);
        Assert.Contains(enriched.Fields, f => f.Name == "Наименование");  // wildcard
        Assert.Contains(enriched.Fields, f => f.Name == "Артикул");       // custom
    }

    [Fact]
    public void Enrich_Enum_AddsValuesAsFields()
    {
        var index = new MetadataIndex();
        index.Add(new MetadataEntity("Enum", "Статусы",
            Array.Empty<MetadataAttribute>(),
            new[] { "Активен", "Закрыт" }));

        var wildcard = new PlatformType("ПеречислениеМенеджер.Статусы",
            Array.Empty<RecordField>(),
            new Dictionary<string, FunctionType>(),
            HasUnknownFields: true);

        var enriched = index.Enrich("ПеречислениеМенеджер.Статусы", wildcard);
        Assert.NotNull(enriched);
        Assert.False(enriched!.HasUnknownFields);
        Assert.Contains(enriched.Fields, f => f.Name == "Активен");
        Assert.Contains(enriched.Fields, f => f.Name == "Закрыт");
    }

    // P2-14a: реквизит метаданных с определяемым типом (cfg:DefinedType.X)
    // разворачивается в union подтипов через индекс метаданных.
    [Fact]
    public void MapTypeElement_DefinedType_ResolvesViaIndex()
    {
        var index = new MetadataIndex();
        index.AddDefinedType("ПрисоединенныйФайл", new[] { "Строка", "Число" });

        var xml = XDocument.Parse("""
            <Type xmlns:v8="http://v8.1c.ru/8.1/data/core">
                <v8:Type>cfg:DefinedType.ПрисоединенныйФайл</v8:Type>
            </Type>
            """);
        var t = MetadataTypeMapper.MapTypeElement(xml.Root, index);

        Assert.IsType<UnionType>(t);
        var union = (UnionType)t;
        Assert.Contains(union.Alternatives, a => a is PrimitiveType { Kind: PrimitiveKind.String });
        Assert.Contains(union.Alternatives, a => a is PrimitiveType { Kind: PrimitiveKind.Number });
    }

    // Без индекса (или если определяемый тип не найден) — «Любое», без ошибок.
    [Fact]
    public void MapTypeElement_DefinedType_WithoutIndex_IsUnknown()
    {
        var xml = XDocument.Parse("""
            <Type xmlns:v8="http://v8.1c.ru/8.1/data/core">
                <v8:Type>cfg:DefinedType.ПрисоединенныйФайл</v8:Type>
            </Type>
            """);

        Assert.IsType<UnknownType>(MetadataTypeMapper.MapTypeElement(xml.Root));
        Assert.IsType<UnknownType>(MetadataTypeMapper.MapTypeElement(xml.Root, new MetadataIndex()));
    }

    [Fact]
    public void ResolveDefinedType_ReturnsUnionOfSubtypes()
    {
        var index = new MetadataIndex();
        index.AddDefinedType("ПрисоединенныйФайл",
            new[] { "Строка", "СправочникСсылка.ПрисоединенныеФайлы" });

        var t = index.ResolveDefinedType("ОпределяемыйТип.ПрисоединенныйФайл");
        Assert.IsType<UnionType>(t);
        var union = (UnionType)t;
        Assert.Contains(union.Alternatives,
            a => a is PrimitiveType { Kind: PrimitiveKind.String });
        Assert.Contains(union.Alternatives,
            a => a is PlatformType p && p.Name == "СправочникСсылка.ПрисоединенныеФайлы");
    }

    [Fact]
    public void ResolveDefinedType_NestedAndUnknownSubtype()
    {
        var index = new MetadataIndex();
        index.AddDefinedType("A", new[] { "Число", "ОпределяемыйТип.B" });
        index.AddDefinedType("B", new[] { "Строка" });

        var t = index.ResolveDefinedType("ОпределяемыйТип.A");
        Assert.IsType<UnionType>(t);
        var union = (UnionType)t;
        Assert.Contains(union.Alternatives, a => a is PrimitiveType { Kind: PrimitiveKind.Number });
        Assert.Contains(union.Alternatives, a => a is PrimitiveType { Kind: PrimitiveKind.String });
    }

    [Fact]
    public void ResolveDefinedType_Unknown_ReturnsNull()
    {
        var index = new MetadataIndex();
        Assert.Null(index.ResolveDefinedType("ОпределяемыйТип.НетТакого"));
    }

    [Fact]
    public void LoadDefinedTypes_FromProject()
    {
        var dir = Path.Combine(Path.GetTempPath(), "dttest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Configuration.xml"),
                "<MetaDataObject xmlns=\"http://v8.1c.ru/8.3/MDClasses\"><Configuration/></MetaDataObject>");
            Directory.CreateDirectory(Path.Combine(dir, "DefinedTypes"));
            File.WriteAllText(Path.Combine(dir, "DefinedTypes", "ПрисоединенныйФайл.xml"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                                xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
                    <DefinedType uuid="dddd1111-2222-3333-4444-555555555555">
                        <Properties>
                            <Name>ПрисоединенныйФайл</Name>
                            <Type>
                                <v8:Type>cfg:CatalogRef.ЗапросКоммерческогоПредложенияОтКлиентаПрисоединенныеФайлы</v8:Type>
                                <v8:Type>cfg:CatalogRef.ОтчетКомиссионераПрисоединенныеФайлы</v8:Type>
                            </Type>
                        </Properties>
                    </DefinedType>
                </MetaDataObject>
                """);

            var index = MetadataLoader.LoadFromProject(dir);
            Assert.NotNull(index);
            var t = index!.ResolveDefinedType("ОпределяемыйТип.ПрисоединенныйФайл");
            Assert.IsType<UnionType>(t);
            var union = (UnionType)t;
            Assert.Contains(union.Alternatives,
                a => a is NamedType n
                  && n.QualifiedName == "СправочникСсылка.ЗапросКоммерческогоПредложенияОтКлиентаПрисоединенныеФайлы");
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Load_ConfigurationNames_CommonPicture_And_StyleItem()
    {
        // `Configuration.xml → ChildObjects`: общие картинки и элементы стиля
        // собственных файлов метаданных не имеют — читаем имена прямо из
        // Configuration.xml (значения `БиблиотекаКартинок`, `ЦветаСтиля`, ...).
        var dir = Path.Combine(Path.GetTempPath(), "cntest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Configuration.xml"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
                    <Configuration uuid="00000000-0000-0000-0000-000000000000">
                        <Properties><Name>Test</Name></Properties>
                        <ChildObjects>
                            <CommonPicture>AppStore</CommonPicture>
                            <CommonPicture>BCGЗвезда</CommonPicture>
                            <StyleItem>ЦветФона</StyleItem>
                            <Catalog>Номенклатура</Catalog>
                        </ChildObjects>
                    </Configuration>
                </MetaDataObject>
                """);

            var index = MetadataLoader.LoadFromProject(dir);
            Assert.NotNull(index);
            var pictures = index!.GetConfigurationNames("CommonPicture");
            Assert.Equal(2, pictures.Count);
            Assert.Contains("AppStore", pictures);
            Assert.Contains("BCGЗвезда", pictures);
            Assert.Contains("ЦветФона", index.GetConfigurationNames("StyleItem"));
            // Каталоги берутся из Catalogs/*.xml, а не из списка имён Configuration.xml.
            Assert.Empty(index.GetConfigurationNames("Catalog"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Load_DataProcessor_And_Report_AttributesAndTabularSections()
    {
        // Папки выгрузки Designer читаются по таблице MetadataKind: DataProcessors →
        // Обработки, Reports → Отчеты. Реквизиты и ТЧ обрабатываются тем же
        // обобщённым кодом, что и у справочников/документов.
        var dir = Path.Combine(Path.GetTempPath(), "dptest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Configuration.xml"),
                "<MetaDataObject xmlns=\"http://v8.1c.ru/8.3/MDClasses\"><Configuration/></MetaDataObject>");
            Directory.CreateDirectory(Path.Combine(dir, "DataProcessors"));
            File.WriteAllText(Path.Combine(dir, "DataProcessors", "ЗагрузкаДанных.xml"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                                xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
                    <DataProcessor uuid="eeee0000-0000-0000-0000-000000000001">
                        <Properties><Name>ЗагрузкаДанных</Name></Properties>
                        <ChildObjects>
                            <Attribute uuid="eeee0000-0000-0000-0000-000000000002">
                                <Properties>
                                    <Name>Источник</Name>
                                    <Type><v8:Type>xs:string</v8:Type></Type>
                                </Properties>
                            </Attribute>
                            <TabularSection uuid="eeee0000-0000-0000-0000-000000000003">
                                <Properties><Name>Параметры</Name></Properties>
                                <ChildObjects>
                                    <Attribute uuid="eeee0000-0000-0000-0000-000000000004">
                                        <Properties>
                                            <Name>Имя</Name>
                                            <Type><v8:Type>xs:string</v8:Type></Type>
                                        </Properties>
                                    </Attribute>
                                </ChildObjects>
                            </TabularSection>
                        </ChildObjects>
                    </DataProcessor>
                </MetaDataObject>
                """);
            Directory.CreateDirectory(Path.Combine(dir, "Reports"));
            File.WriteAllText(Path.Combine(dir, "Reports", "Продажи.xml"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                                xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
                    <Report uuid="ffff0000-0000-0000-0000-000000000001">
                        <Properties><Name>Продажи</Name></Properties>
                        <ChildObjects>
                            <Attribute uuid="ffff0000-0000-0000-0000-000000000002">
                                <Properties>
                                    <Name>Регион</Name>
                                    <Type><v8:Type>xs:string</v8:Type></Type>
                                </Properties>
                            </Attribute>
                        </ChildObjects>
                    </Report>
                </MetaDataObject>
                """);

            var index = MetadataLoader.LoadFromProject(dir);
            Assert.NotNull(index);
            Assert.Contains("DataProcessor.ЗагрузкаДанных", index!.Entities.Keys);
            Assert.Contains("Report.Продажи", index.Entities.Keys);

            // Объект обработки: реквизит + табличная часть как inline TableType.
            var dp = index.Enrich("ОбработкаОбъект.ЗагрузкаДанных", Wildcard("ОбработкаОбъект.ЗагрузкаДанных"));
            Assert.NotNull(dp);
            Assert.False(dp!.HasUnknownFields);
            Assert.Contains(dp.Fields, f => f.Name == "Источник");
            Assert.Contains(dp.Fields, f => f.Name == "Параметры" && f.Type is TableType);

            // Отдельный тип ТЧ: колонки из metadata.
            var ts = index.Enrich("ОбработкаТабличнаяЧасть.ЗагрузкаДанных.Параметры",
                Wildcard("ОбработкаТабличнаяЧасть.ЗагрузкаДанных.Параметры"));
            Assert.NotNull(ts);
            Assert.False(ts!.HasUnknownFields);
            Assert.Contains(ts.Fields, f => f.Name == "Имя");

            // Объект отчёта.
            var report = index.Enrich("ОтчетОбъект.Продажи", Wildcard("ОтчетОбъект.Продажи"));
            Assert.NotNull(report);
            Assert.Contains(report!.Fields, f => f.Name == "Регион");

            // Ссылки/выборки у обработок и отчётов в 1С нет — не обогащаем.
            Assert.Null(index.Enrich("ОбработкаСсылка.ЗагрузкаДанных", Wildcard("x")));
            Assert.Null(index.Enrich("ОтчетВыборка.Продажи", Wildcard("x")));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }

        static PlatformType Wildcard(string name) => new(
            name, Array.Empty<RecordField>(),
            new Dictionary<string, FunctionType>(), HasUnknownFields: true);
    }

}