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

    // ───────── EDT (1C:Enterprise Development Tools) ─────────
    //
    // P5-21: в выгрузке EDT тип записан «голым» токеном — без префиксов xs:/v8:/cfg:,
    // которые в Designer разделяют пространства типов:
    //   <type><types>CatalogRef.Номенклатура</types></type>
    //   <type><types>String</types><stringQualifiers>…</stringQualifiers></type>
    // Токен переводится в нотацию Designer (<see cref="EdtTokenToDesigner"/>) и дальше
    // разбирается тем же кодом, что и Designer-типы, — формат выгрузки не виден
    // остальному конвейеру.

    /// <summary>Простые EDT-токены (без «.Имя») → нотация Designer.</summary>
    private static readonly Dictionary<string, string> EdtSimpleTypes = new(StringComparer.Ordinal)
    {
        ["String"] = "xs:string",
        ["Number"] = "xs:decimal",
        ["Boolean"] = "xs:boolean",
        ["Date"] = "xs:dateTime",
        ["ValueStorage"] = "v8:ValueStorage",
        ["UUID"] = "v8:UUID",
        // «Ссылка на любой объект» — в системе типов = «Любое» (см. MapNamed).
        ["AnyRef"] = "Любое",
        ["TypeDescription"] = "ОписаниеТипов",
        ["ValueTable"] = "ТаблицаЗначений",
        ["ValueList"] = "СписокЗначений",
        ["ValueTree"] = "ДеревоЗначений",
        ["FixedStructure"] = "ФиксированнаяСтруктура",
        ["FixedArray"] = "ФиксированныйМассив",
        ["FixedMap"] = "ФиксированноеСоответствие",
        ["StandardPeriod"] = "СтандартныйПериод",
        ["Chart"] = "Диаграмма",
        ["ConstantsSet"] = "КонстантыНабор",
    };

    /// <summary>
    /// Префиксы EDT, совпадающие с <c>cfg:</c>-веткой <see cref="MapSingle"/>
    /// (<c>CatalogRef.X</c> → <c>cfg:CatalogRef.X</c>).
    /// </summary>
    private static readonly HashSet<string> EdtCfgPrefixes = new(StringComparer.Ordinal)
    {
        "CatalogRef", "CatalogObject",
        "DocumentRef", "DocumentObject", "EnumRef",
        "ChartOfAccountsRef", "ChartOfAccountsObject",
        "ChartOfCharacteristicTypesRef", "ChartOfCharacteristicTypesObject",
        "ChartOfCalculationTypesRef", "ChartOfCalculationTypesObject",
        "ExchangePlanRef", "ExchangePlanObject",
        "DataProcessorObject", "ReportObject",
        "BusinessProcessRef", "BusinessProcessObject",
        "TaskRef", "TaskObject",
    };

    /// <summary>
    /// Префиксы EDT, которых нет в <c>cfg:</c>-ветке <see cref="MapSingle"/>:
    /// менеджеры, выборки, списки, наборы записей — имена те же, что у платформенных
    /// типов (<c>CatalogManager.X</c> → <c>СправочникМенеджер.X</c>).
    /// </summary>
    private static readonly Dictionary<string, string> EdtRenamedPrefixes = new(StringComparer.Ordinal)
    {
        ["CatalogManager"] = "СправочникМенеджер",
        ["CatalogSelection"] = "СправочникВыборка",
        ["CatalogList"] = "СправочникСписок",
        ["DocumentManager"] = "ДокументМенеджер",
        ["DocumentSelection"] = "ДокументВыборка",
        ["DocumentList"] = "ДокументСписок",
        ["EnumManager"] = "ПеречислениеМенеджер",
        ["EnumList"] = "ПеречислениеСписок",
        ["ChartOfCharacteristicTypesManager"] = "ПланВидовХарактеристикМенеджер",
        ["ChartOfCharacteristicTypesSelection"] = "ПланВидовХарактеристикВыборка",
        ["ChartOfAccountsManager"] = "ПланСчетовМенеджер",
        ["ChartOfAccountsSelection"] = "ПланСчетовВыборка",
        ["ChartOfCalculationTypesManager"] = "ПланВидовРасчетаМенеджер",
        ["ExchangePlanManager"] = "ПланОбменаМенеджер",
        ["ExchangePlanSelection"] = "ПланОбменаВыборка",
        ["BusinessProcessManager"] = "БизнесПроцессМенеджер",
        ["BusinessProcessSelection"] = "БизнесПроцессВыборка",
        ["TaskManager"] = "ЗадачаМенеджер",
        ["TaskSelection"] = "ЗадачаВыборка",
        ["DataProcessorManager"] = "ОбработкаМенеджер",
        ["ReportManager"] = "ОтчетМенеджер",
        ["ConstantValueManager"] = "КонстантаМенеджерЗначения",
        ["InformationRegisterManager"] = "РегистрСведенийМенеджер",
        ["InformationRegisterSelection"] = "РегистрСведенийВыборка",
        ["InformationRegisterList"] = "РегистрСведенийСписок",
        ["InformationRegisterRecordSet"] = "РегистрСведенийНаборЗаписей",
        ["InformationRegisterRecordKey"] = "РегистрСведенийКлючЗаписи",
        ["AccumulationRegisterManager"] = "РегистрНакопленияМенеджер",
        ["AccumulationRegisterSelection"] = "РегистрНакопленияВыборка",
        ["AccumulationRegisterRecordSet"] = "РегистрНакопленияНаборЗаписей",
        ["AccumulationRegisterRecordKey"] = "РегистрНакопленияКлючЗаписи",
        ["AccountingRegisterManager"] = "РегистрБухгалтерииМенеджер",
        ["AccountingRegisterRecordSet"] = "РегистрБухгалтерииНаборЗаписей",
        ["AccountingRegisterRecordKey"] = "РегистрБухгалтерииКлючЗаписи",
        ["CalculationRegisterManager"] = "РегистрРасчетаМенеджер",
        ["CalculationRegisterRecordSet"] = "РегистрРасчетаНаборЗаписей",
        ["CalculationRegisterRecordKey"] = "РегистрРасчетаКлючЗаписи",
        ["RecalculationManager"] = "ПерерасчетМенеджер",
        ["RecalculationRecordSet"] = "ПерерасчетНаборЗаписей",
        ["SequenceRecordSet"] = "ПоследовательностьНаборЗаписей",
    };

    /// <summary>
    /// Тип реквизита из выгрузки EDT:
    /// <c>&lt;type&gt;&lt;types&gt;CatalogRef.X&lt;/types&gt;…&lt;/type&gt;</c>.
    /// Несколько <c>&lt;types&gt;</c> → union; пустой <c>&lt;type&gt;</c> → «Любое».
    /// <paramref name="index"/> нужен для <c>DefinedType.X</c> — он разворачивается
    /// в union подтипов (как <c>cfg:DefinedType.X</c> в Designer).
    /// </summary>
    public static Type MapEdtTypeElement(XElement? typeElement, MetadataIndex? index = null)
    {
        if (typeElement is null) return Type.Unknown;

        var tokens = typeElement.Elements()
            .Where(e => e.Name.LocalName.Equals("types", StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Value.Trim())
            .Where(v => v.Length > 0)
            .ToList();
        if (tokens.Count == 0) return Type.Unknown;

        if (tokens.Count == 1) return MapEdtTypeName(tokens[0], index);
        return UnionType.Normalize(tokens.Select(t => MapEdtTypeName(t, index)).ToArray());
    }

    /// <summary>
    /// Тип по EDT-токену: <c>CatalogRef.Номенклатура</c> →
    /// <c>СправочникСсылка.Номенклатура</c>, <c>String</c> → <c>Строка</c>,
    /// <c>DefinedType.X</c> → union подтипов из индекса.
    /// Неизвестный токен (например, <c>Characteristic.X</c> — данные ПВХ) → «Любое».
    /// </summary>
    public static Type MapEdtTypeName(string token, MetadataIndex? index = null)
    {
        var designer = EdtTokenToDesigner(token);
        if (designer is null) return Type.Unknown;

        // Определяемый тип разворачивается только через индекс: MapSingle ждёт
        // префикс cfg:, а подтипы определяемых типов хранятся в виде
        // «ОпределяемыйТип.Y» (см. MetadataIndex.ResolveDefinedTypeCore).
        if (designer.StartsWith("ОпределяемыйТип.", StringComparison.OrdinalIgnoreCase))
            return index?.ResolveDefinedType(designer) ?? Type.Unknown;

        return MapTypeName(designer);
    }

    /// <summary>
    /// EDT-токен типа → нотация выгрузки Designer: <c>CatalogRef.X</c> →
    /// <c>cfg:CatalogRef.X</c>, <c>String</c> → <c>xs:string</c>,
    /// <c>ValueStorage</c> → <c>v8:ValueStorage</c>, <c>DefinedType.X</c> →
    /// <c>ОпределяемыйТип.X</c>, <c>CatalogManager.X</c> → <c>СправочникМенеджер.X</c>.
    /// <c>null</c> — токен не отображается (тип станет «Любое»).
    /// </summary>
    public static string? EdtTokenToDesigner(string? token)
    {
        if (string.IsNullOrWhiteSpace(token)) return null;
        var value = token.Trim();

        if (EdtSimpleTypes.TryGetValue(value, out var simple)) return simple;

        var dot = value.IndexOf('.');
        if (dot <= 0) return null;
        var prefix = value[..dot];
        var rest = value[(dot + 1)..];
        if (rest.Length == 0) return null;

        if (prefix.Equals("DefinedType", StringComparison.Ordinal)) return "ОпределяемыйТип." + rest;
        if (EdtCfgPrefixes.Contains(prefix)) return "cfg:" + value;
        if (EdtRenamedPrefixes.TryGetValue(prefix, out var renamed)) return renamed + "." + rest;
        return null;
    }
}
