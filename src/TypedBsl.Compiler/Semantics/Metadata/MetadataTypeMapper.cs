using System.Xml.Linq;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Преобразование <c>&lt;v8:Type&gt;xs:string&lt;/v8:Type&gt;</c> в <see cref="Type"/>.
/// Несколько <c>&lt;v8:Type&gt;</c> в <c>&lt;Type&gt;</c> → union.
/// Пустой <c>&lt;Type&gt;</c> → <see cref="Type.Unknown"/> ("Любое").
/// </summary>
public static class MetadataTypeMapper
{
    private const string V8Ns = "http://v8.1c.ru/8.1/data/core";
    private const string CfgNs = "http://v8.1c.ru/8.1/data/enterprise/current-config";

    /// <summary>
    /// Парсит &lt;Type&gt; (может содержать несколько &lt;v8:Type&gt;).
    /// <paramref name="index"/> нужен для P2-14a: подтип-ссылка
    /// <c>cfg:DefinedType.X</c> в реквизитах метаданных разворачивается в union
    /// подтипов определяемого типа; без индекса (или если тип не найден) — «Любое».
    /// </summary>
    public static Type MapTypeElement(XElement? typeElement, MetadataIndex? index = null)
    {
        if (typeElement is null) return Type.Unknown;

        var v8 = XNamespace.Get(V8Ns);
        var types = typeElement.Elements(v8 + "Type").ToList();
        if (types.Count == 0) return Type.Unknown;

        if (types.Count == 1) return MapSingle(types[0].Value, index);

        var alts = types.Select(t => MapSingle(t.Value, index)).ToArray();
        return UnionType.Normalize(alts);
    }

    private static Type MapSingle(string typeName, MetadataIndex? index = null)
    {
        if (string.IsNullOrEmpty(typeName)) return Type.Unknown;

        // xs:* — XML Schema (примитивы 1С).
        if (typeName.StartsWith("xs:", StringComparison.Ordinal))
        {
            return typeName switch
            {
                "xs:string" or "xs:anyURI" => Type.String,
                "xs:boolean" => Type.Boolean,
                "xs:dateTime" or "xs:date" or "xs:time" => Type.Date,
                "xs:decimal" or "xs:integer" or "xs:int" or "xs:long" or "xs:double" or "xs:float" => Type.Number,
                _ => Type.Unknown,
            };
        }

        // v8:* — платформенные составные типы.
        if (typeName.StartsWith("v8:", StringComparison.Ordinal))
        {
            return typeName switch
            {
                "v8:ValueStorage" => new NamedType("ХранилищеЗначения"),
                "v8:UUID" => new NamedType("УникальныйИдентификатор"),
                _ => Type.Unknown,
            };
        }

        // cfg:* — ссылки на объекты конфигурации.
        if (typeName.StartsWith("cfg:", StringComparison.Ordinal))
        {
            var rest = typeName["cfg:".Length..];

            // P2-14a: реквизит метаданных с определяемым типом —
            // `<v8:Type>cfg:DefinedType.ПрисоединенныйФайл</v8:Type>` →
            // union подтипов из DefinedTypes/*.xml (через индекс метаданных).
            // Тип не найден (или индекса нет) — «Любое» (permissive).
            if (rest.StartsWith("DefinedType.", StringComparison.OrdinalIgnoreCase))
            {
                var dtName = rest["DefinedType.".Length..];
                return index?.ResolveDefinedType("ОпределяемыйТип." + dtName) ?? Type.Unknown;
            }

            return rest switch
            {
                var r when r.StartsWith("CatalogRef.") => new NamedType($"СправочникСсылка.{r["CatalogRef.".Length..]}"),
                var r when r.StartsWith("CatalogObject.") => new NamedType($"СправочникОбъект.{r["CatalogObject.".Length..]}"),
                var r when r.StartsWith("DocumentRef.") => new NamedType($"ДокументСсылка.{r["DocumentRef.".Length..]}"),
                var r when r.StartsWith("DocumentObject.") => new NamedType($"ДокументОбъект.{r["DocumentObject.".Length..]}"),
                var r when r.StartsWith("EnumRef.") => new NamedType($"ПеречислениеСсылка.{r["EnumRef.".Length..]}"),
                var r when r.StartsWith("ChartOfAccountsRef.") => new NamedType($"ПланСчетовСсылка.{r["ChartOfAccountsRef.".Length..]}"),
                var r when r.StartsWith("ChartOfCharacteristicTypesRef.") => new NamedType($"ПланВидовХарактеристикСсылка.{r["ChartOfCharacteristicTypesRef.".Length..]}"),
                var r when r.StartsWith("ChartOfCharacteristicTypesObject.") => new NamedType($"ПланВидовХарактеристикОбъект.{r["ChartOfCharacteristicTypesObject.".Length..]}"),
                var r when r.StartsWith("ChartOfAccountsObject.") => new NamedType($"ПланСчетовОбъект.{r["ChartOfAccountsObject.".Length..]}"),
                var r when r.StartsWith("ChartOfCalculationTypesRef.") => new NamedType($"ПланВидовРасчетаСсылка.{r["ChartOfCalculationTypesRef.".Length..]}"),
                var r when r.StartsWith("ChartOfCalculationTypesObject.") => new NamedType($"ПланВидовРасчетаОбъект.{r["ChartOfCalculationTypesObject.".Length..]}"),
                var r when r.StartsWith("ExchangePlanRef.") => new NamedType($"ПланОбменаСсылка.{r["ExchangePlanRef.".Length..]}"),
                var r when r.StartsWith("ExchangePlanObject.") => new NamedType($"ПланОбменаОбъект.{r["ExchangePlanObject.".Length..]}"),
                var r when r.StartsWith("DataProcessorObject.") => new NamedType($"ОбработкаОбъект.{r["DataProcessorObject.".Length..]}"),
                var r when r.StartsWith("ReportObject.") => new NamedType($"ОтчетОбъект.{r["ReportObject.".Length..]}"),
                var r when r.StartsWith("BusinessProcessRef.") => new NamedType($"БизнесПроцессСсылка.{r["BusinessProcessRef.".Length..]}"),
                var r when r.StartsWith("BusinessProcessObject.") => new NamedType($"БизнесПроцессОбъект.{r["BusinessProcessObject.".Length..]}"),
                var r when r.StartsWith("TaskRef.") => new NamedType($"ЗадачаСсылка.{r["TaskRef.".Length..]}"),
                var r when r.StartsWith("TaskObject.") => new NamedType($"ЗадачаОбъект.{r["TaskObject.".Length..]}"),
                _ => Type.Unknown,
            };
        }

        return Type.Unknown;
    }

    /// <summary>
    /// Маппинг имени типа из определяемого типа (DefinedType): <c>cfg:CatalogRef.X</c>,
    /// <c>v8:ValueStorage</c>, <c>xs:string</c>, либо простое имя (<c>Строка</c>,
    /// <c>СправочникСсылка.X</c>). <c>cfg:*</c>/<c>v8:*</c>/<c>xs:*</c> — через
    /// <see cref="MapSingle"/>; простые имена — через <see cref="TypeConversion.FromName"/>.
    /// </summary>
    public static Type MapTypeName(string typeName)
    {
        if (string.IsNullOrEmpty(typeName)) return Type.Unknown;
        var mapped = MapSingle(typeName);
        if (mapped is not UnknownType) return mapped;
        return TypeConversion.FromName(typeName);
    }
}
