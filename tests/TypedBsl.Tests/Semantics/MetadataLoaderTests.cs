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

    // ───────── P5-21: выгрузка EDT (.mdo) ─────────

    private static PlatformType EdtWildcard(string name) => new(
        name, Array.Empty<RecordField>(),
        new Dictionary<string, FunctionType>(), HasUnknownFields: true);

    /// <summary>Каталог EDT: реквизиты, ТЧ, стандартные реквизиты (пропускаются), форма.</summary>
    [Fact]
    public void LoadEdt_Catalog_Attributes_TabularSections_StandardAttributesSkipped()
    {
        var root = Path.Combine(Path.GetTempPath(), "edttest_" + Guid.NewGuid().ToString("N"));
        var src = Path.Combine(root, "src");
        try
        {
            Directory.CreateDirectory(Path.Combine(src, "Configuration"));
            Directory.CreateDirectory(Path.Combine(src, "Catalogs", "Номенклатура", "Forms", "ФормаЭлемента"));

            File.WriteAllText(Path.Combine(src, "Configuration", "Configuration.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:Configuration xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass">
                    <name>Тест</name>
                </mdclass:Configuration>
                """);
            File.WriteAllText(Path.Combine(src, "Catalogs", "Номенклатура", "Номенклатура.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:Catalog xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="c1">
                    <producedTypes>
                        <objectType typeId="1" valueTypeId="2"/>
                    </producedTypes>
                    <name>Номенклатура</name>
                    <attributes uuid="a1">
                        <name>Артикул</name>
                        <type>
                            <types>String</types>
                            <stringQualifiers>
                                <length>50</length>
                            </stringQualifiers>
                        </type>
                    </attributes>
                    <attributes uuid="a2">
                        <name>Производитель</name>
                        <type>
                            <types>CatalogRef.Производители</types>
                        </type>
                    </attributes>
                    <standardAttributes uuid="s1">
                        <name>Ref</name>
                        <type><types>CatalogRef.Номенклатура</types></type>
                    </standardAttributes>
                    <standardAttributes uuid="s2">
                        <name>Description</name>
                        <type><types>String</types></type>
                    </standardAttributes>
                    <tabularSections uuid="t1">
                        <producedTypes>
                            <objectType typeId="3" valueTypeId="4"/>
                        </producedTypes>
                        <name>Штрихкоды</name>
                        <attributes uuid="a3">
                            <name>Штрихкод</name>
                            <type><types>String</types></type>
                        </attributes>
                    </tabularSections>
                </mdclass:Catalog>
                """);
            // Форма лежит глубже папки объекта и метаданными не является.
            File.WriteAllText(
                Path.Combine(src, "Catalogs", "Номенклатура", "Forms", "ФормаЭлемента", "ФормаЭлемента.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:Form xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass">
                    <name>ФормаЭлемента</name>
                </mdclass:Form>
                """);

            var index = MetadataLoader.LoadFromProject(root);
            Assert.NotNull(index);
            Assert.Contains("Catalog.Номенклатура", index!.Entities.Keys);
            Assert.DoesNotContain("Form.ФормаЭлемента", index.Entities.Keys);

            var entity = index.Entities["Catalog.Номенклатура"];
            Assert.Equal(new[] { "Артикул", "Производитель" },
                entity.Attributes.Select(a => a.Name));
            // Стандартные реквизиты (Ref, Description) в модель реквизитов не входят.
            Assert.DoesNotContain(entity.Attributes, a => a.Name is "Ref" or "Description");
            Assert.Equal("Строка", entity.Attributes[0].Type.ToString());
            Assert.Equal("СправочникСсылка.Производители",
                Assert.IsType<NamedType>(entity.Attributes[1].Type).QualifiedName);

            var ts = Assert.Single(entity.TabularSectionsOrEmpty);
            Assert.Equal("Штрихкоды", ts.Name);
            Assert.Equal("Штрихкод", Assert.Single(ts.Columns).Name);

            // Дальше по конвейеру формат выгрузки не виден: платформенный тип
            // обогащается реквизитами, ТЧ — inline TableType.
            var enriched = index.Enrich("СправочникСсылка.Номенклатура",
                EdtWildcard("СправочникСсылка.Номенклатура"));
            Assert.NotNull(enriched);
            Assert.False(enriched!.HasUnknownFields);
            Assert.Contains(enriched.Fields, f => f.Name == "Артикул");
            Assert.Contains(enriched.Fields, f => f.Name == "Производитель");
            Assert.Contains(enriched.Fields, f => f.Name == "Штрихкоды" && f.Type is TableType);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    /// <summary>Перечисление, регистр, определяемый тип и имена «библиотек значений».</summary>
    [Fact]
    public void LoadEdt_Enum_Register_DefinedType_ConfigurationNames()
    {
        var root = Path.Combine(Path.GetTempPath(), "edttest_" + Guid.NewGuid().ToString("N"));
        var src = Path.Combine(root, "src");
        try
        {
            void Write(string relativePath, string content)
            {
                var full = Path.Combine(src, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, content);
            }

            Write(Path.Combine("Configuration", "Configuration.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:Configuration xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass">
                    <name>Тест</name>
                </mdclass:Configuration>
                """);
            Write(Path.Combine("Enums", "СтатусыЗаказов", "СтатусыЗаказов.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:Enum xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="e0">
                    <name>СтатусыЗаказов</name>
                    <enumValues uuid="e1"><name>Активен</name></enumValues>
                    <enumValues uuid="e2"><name>Закрыт</name></enumValues>
                </mdclass:Enum>
                """);
            Write(Path.Combine("InformationRegisters", "ЦеныНоменклатуры", "ЦеныНоменклатуры.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:InformationRegister xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="r0">
                    <producedTypes>
                        <recordSetType typeId="1" valueTypeId="2"/>
                    </producedTypes>
                    <name>ЦеныНоменклатуры</name>
                    <dimensions uuid="r1">
                        <name>Номенклатура</name>
                        <type><types>CatalogRef.Номенклатура</types></type>
                    </dimensions>
                    <resources uuid="r2">
                        <name>Цена</name>
                        <type>
                            <types>Number</types>
                            <numberQualifiers>
                                <precision>15</precision>
                            </numberQualifiers>
                        </type>
                    </resources>
                    <attributes uuid="r3">
                        <name>Комментарий</name>
                        <type><types>String</types></type>
                    </attributes>
                </mdclass:InformationRegister>
                """);
            Write(Path.Combine("DefinedTypes", "ПрисоединенныйФайл", "ПрисоединенныйФайл.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:DefinedType xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="d0">
                    <name>ПрисоединенныйФайл</name>
                    <type>
                        <types>String</types>
                        <types>CatalogRef.Файлы</types>
                    </type>
                </mdclass:DefinedType>
                """);
            Write(Path.Combine("Catalogs", "Файлы", "Файлы.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:Catalog xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="c0">
                    <name>Файлы</name>
                    <attributes uuid="c1">
                        <name>Данные</name>
                        <type><types>DefinedType.ПрисоединенныйФайл</types></type>
                    </attributes>
                </mdclass:Catalog>
                """);
            Write(Path.Combine("CommonPictures", "AppStore", "AppStore.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:CommonPicture xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="p0">
                    <name>AppStore</name>
                </mdclass:CommonPicture>
                """);
            Write(Path.Combine("StyleItems", "ЦветФона", "ЦветФона.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:StyleItem xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="si0">
                    <name>ЦветФона</name>
                </mdclass:StyleItem>
                """);
            // Чужой вид в папке вида (mdclass не совпал) — пропускается.
            Write(Path.Combine("Catalogs", "Чужой", "Чужой.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:Document xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="x0">
                    <name>Чужой</name>
                </mdclass:Document>
                """);

            var index = MetadataLoader.LoadFromProject(root);
            Assert.NotNull(index);
            Assert.Contains("Catalog.Файлы", index!.Entities.Keys);
            Assert.DoesNotContain("Catalog.Чужой", index.Entities.Keys);
            Assert.DoesNotContain("Document.Чужой", index.Entities.Keys);

            // Перечисление: значения из enumValues (в Designer — ChildObjects/EnumValue).
            Assert.Equal(new[] { "Активен", "Закрыт" },
                index.Entities["Enum.СтатусыЗаказов"].EnumValues);
            var enumManager = index.Enrich("ПеречислениеМенеджер.СтатусыЗаказов",
                EdtWildcard("ПеречислениеМенеджер.СтатусыЗаказов"));
            Assert.NotNull(enumManager);
            Assert.Contains(enumManager!.Fields, f => f.Name == "Активен");

            // Регистр: измерения, ресурсы, реквизиты.
            var register = index.Entities["InformationRegister.ЦеныНоменклатуры"];
            var dimension = Assert.Single(register.DimensionsOrEmpty);
            Assert.Equal("Номенклатура", dimension.Name);
            Assert.Equal("СправочникСсылка.Номенклатура",
                Assert.IsType<NamedType>(dimension.Type).QualifiedName);
            var resource = Assert.Single(register.ResourcesOrEmpty);
            Assert.Equal("Цена", resource.Name);
            Assert.IsType<PrimitiveType>(resource.Type);
            Assert.Equal("Комментарий", Assert.Single(register.Attributes).Name);

            // Определяемый тип разворачивается в union подтипов (как cfg:DefinedType.X).
            Assert.Contains("ПрисоединенныйФайл", index.GetDefinedTypeNames());
            var data = Assert.Single(index.Entities["Catalog.Файлы"].Attributes);
            Assert.Equal("Данные", data.Name);
            var union = Assert.IsType<UnionType>(data.Type);
            Assert.Contains(union.Alternatives, a => a is PrimitiveType { Kind: PrimitiveKind.String });
            Assert.Contains(union.Alternatives,
                a => a is NamedType { QualifiedName: "СправочникСсылка.Файлы" });

            // Имена «библиотек значений»: в EDT — папками объектов.
            Assert.Contains("AppStore", index.GetConfigurationNames("CommonPicture"));
            Assert.Contains("ЦветФона", index.GetConfigurationNames("StyleItem"));

            // Walk-up: корень проекта, сама папка src и вложенная папка модуля.
            Assert.NotNull(MetadataLoader.LoadFromProject(src));
            Assert.NotNull(MetadataLoader.LoadFromProject(Path.Combine(src, "Catalogs", "Файлы")));
            Assert.Equal(src, MetadataEdtLoader.FindSourceRoot(root));
            Assert.Equal(src, MetadataEdtLoader.FindSourceRoot(Path.Combine(src, "Catalogs")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    /// <summary>EDT-токены типов → типы системы типов.</summary>
    [Fact]
    public void MapEdtType_Simple_Cfg_Union_Unknown()
    {
        static XElement TypeEl(string inner) => XDocument.Parse($"<type>{inner}</type>").Root!;

        // Простые типы.
        Assert.Equal("Строка", MetadataTypeMapper.MapEdtTypeElement(TypeEl("<types>String</types>")).ToString());
        Assert.Equal("Число", MetadataTypeMapper.MapEdtTypeElement(TypeEl("<types>Number</types>")).ToString());
        Assert.Equal("Булево", MetadataTypeMapper.MapEdtTypeElement(TypeEl("<types>Boolean</types>")).ToString());
        Assert.Equal("Дата", MetadataTypeMapper.MapEdtTypeElement(TypeEl("<types>Date</types>")).ToString());

        // Ссылки на объекты конфигурации.
        Assert.Equal("СправочникСсылка.Номенклатура",
            Assert.IsType<NamedType>(
                MetadataTypeMapper.MapEdtTypeElement(TypeEl("<types>CatalogRef.Номенклатура</types>"))).QualifiedName);
        Assert.Equal("ПеречислениеСсылка.Статусы",
            Assert.IsType<NamedType>(
                MetadataTypeMapper.MapEdtTypeElement(TypeEl("<types>EnumRef.Статусы</types>"))).QualifiedName);

        // Менеджеры и наборы записей: в cfg:-ветке MapSingle их нет — мапятся отдельно.
        Assert.Equal("СправочникМенеджер.Номенклатура",
            MetadataTypeMapper.EdtTokenToDesigner("CatalogManager.Номенклатура"));
        Assert.Equal("РегистрСведенийНаборЗаписей.Цены",
            MetadataTypeMapper.EdtTokenToDesigner("InformationRegisterRecordSet.Цены"));
        Assert.Equal("СправочникМенеджер.Номенклатура",
            Assert.IsType<PlatformType>(
                MetadataTypeMapper.MapEdtTypeElement(TypeEl("<types>CatalogManager.Номенклатура</types>"))).Name);

        // Несколько <types> → union.
        Assert.IsType<UnionType>(
            MetadataTypeMapper.MapEdtTypeElement(TypeEl("<types>String</types><types>Number</types>")));

        // Пустой <type> и неизвестный токен → «Любое».
        Assert.IsType<UnknownType>(MetadataTypeMapper.MapEdtTypeElement(TypeEl("")));
        Assert.IsType<UnknownType>(MetadataTypeMapper.MapEdtTypeElement(null));
        Assert.IsType<UnknownType>(
            MetadataTypeMapper.MapEdtTypeElement(TypeEl("<types>Characteristic.ПВХ</types>")));
        Assert.IsType<UnknownType>(
            MetadataTypeMapper.MapEdtTypeElement(TypeEl("<types>AnyRef</types>")));
    }
}