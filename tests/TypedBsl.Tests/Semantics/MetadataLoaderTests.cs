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
        Assert.Equal("String", t.ToString());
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

}