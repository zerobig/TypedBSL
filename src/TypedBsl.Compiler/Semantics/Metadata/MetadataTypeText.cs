namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Одна часть типа реквизита в нотации выгрузки Designer (PKG-7h):
/// <c>xs:string</c> с квалификатором длины, <c>xs:decimal</c> с точностью и
/// дробной частью, <c>cfg:CatalogRef.Товары</c> — ссылка на объект.
/// Несколько частей в типе — union (<c>&lt;v8:Type&gt;</c> на каждую).
/// </summary>
/// <param name="XmlType">Строка <c>&lt;v8:Type&gt;</c>: <c>xs:…</c>, <c>cfg:…</c>, <c>v8:…</c>.</param>
/// <param name="Length">Длина строки (<c>Строка(200)</c>), <c>null</c> — не ограничена.</param>
/// <param name="Precision">Разрядность числа (<c>Число(10,2)</c> → <c>10</c>).</param>
/// <param name="Scale">Дробная часть числа (<c>Число(10,2)</c> → <c>2</c>).</param>
public sealed record MetadataTypeEntry(
    string XmlType,
    int? Length = null,
    int? Precision = null,
    int? Scale = null);

/// <summary>
/// Текст типа реквизита → нотация Designer (PKG-7h): обратная сторона
/// <see cref="MetadataTypeMapper"/>, нужна скаффолдеру
/// (<see cref="Compilation.Project.MetadataScaffolder"/>), чтобы автор писал тип
/// как в коде TypedBSL, а не как в XML.
///
/// Понимает:
///   Строка, Строка(200)           → xs:string (+ StringQualifiers/Length);
///   Число, Число(10), Число(10,2) → xs:decimal (+ NumberQualifiers);
///   Булево                        → xs:boolean;
///   Дата                          → xs:dateTime;
///   ХранилищеЗначения             → v8:ValueStorage;
///   УникальныйИдентификатор       → v8:UUID;
///   СправочникСсылка.Товары       → cfg:CatalogRef.Товары (и остальные ссылки);
///   Строка(50) | Неопределено     → union (части через «|»);
///   Неопределено / Любое          → частей нет → пустой &lt;Type/&gt; («Любое»).
///
/// Английские имена (<c>String</c>, <c>Number</c>, <c>Boolean</c>, <c>Date</c>)
/// тоже принимаются: тот, кто пишет <c>СправочникСсылка</c>, может написать и
/// <c>String</c> — отказ по такому поводу был бы вредным формализмом.
/// </summary>
public static class MetadataTypeText
{
    /// <summary>
    /// Разбирает текст типа. <c>true</c> — разобрано (в т.ч. пустой список частей
    /// для «Любое»), <c>false</c> — текст не тип, причина в <paramref name="error"/>.
    /// </summary>
    public static bool TryParse(
        string? text, out IReadOnlyList<MetadataTypeEntry> entries, out string? error)
    {
        entries = Array.Empty<MetadataTypeEntry>();
        error = null;

        if (string.IsNullOrWhiteSpace(text))
            return true; // «Любое»: <Type/> без <v8:Type>

        var result = new List<MetadataTypeEntry>();
        foreach (var raw in text.Split('|'))
        {
            var part = raw.Trim();
            if (part.Length == 0)
            {
                error = $"пустая часть типа в «{text.Trim()}» (лишняя «|»?).";
                return false;
            }

            if (!TryParsePart(part, out var entry))
            {
                error = $"тип «{part}» не распознан. Примеры: Строка, Строка(200), " +
                        "Число(10,2), Булево, Дата, СправочникСсылка.Товары, " +
                        "ХранилищеЗначения, УникальныйИдентификатор, Неопределено; " +
                        "union — через «|».";
                return false;
            }

            if (entry is not null) result.Add(entry);
        }

        entries = result;
        return true;
    }

    /// <summary>Одна часть типа: имя + необязательные аргументы в скобках.</summary>
    private static bool TryParsePart(string part, out MetadataTypeEntry? entry)
    {
        entry = null;

        var open = part.IndexOf('(');
        var name = (open < 0 ? part : part[..open]).Trim();
        var args = open < 0 ? null : part[(open + 1)..].TrimEnd().TrimEnd(')').Trim();

        switch (name.ToLowerInvariant())
        {
            case "строка" or "string":
            {
                if (args is null)
                {
                    entry = new MetadataTypeEntry("xs:string");
                    return true;
                }
                if (!TryInt(args, out var length) || length <= 0) return false;
                entry = new MetadataTypeEntry("xs:string", Length: length);
                return true;
            }

            case "число" or "number":
            {
                if (args is null)
                {
                    entry = new MetadataTypeEntry("xs:decimal");
                    return true;
                }

                var parts = args.Split(',');
                if (parts.Length is < 1 or > 2) return false;
                if (!TryInt(parts[0], out var precision) || precision <= 0) return false;
                var scale = 0;
                if (parts.Length == 2 && (!TryInt(parts[1], out scale) || scale < 0 || scale > precision))
                    return false;

                entry = new MetadataTypeEntry("xs:decimal", Precision: precision, Scale: scale);
                return true;
            }

            case "булево" or "boolean":
                if (args is not null) return false;
                entry = new MetadataTypeEntry("xs:boolean");
                return true;

            case "дата" or "date":
                if (args is not null) return false;
                entry = new MetadataTypeEntry("xs:dateTime");
                return true;

            case "хранилищезначения" or "valuestorage":
                if (args is not null) return false;
                entry = new MetadataTypeEntry("v8:ValueStorage");
                return true;

            case "уникальныйидентификатор" or "uuid":
                if (args is not null) return false;
                entry = new MetadataTypeEntry("v8:UUID");
                return true;

            // «Любое»: в XML это пустой <Type/> — частей у union нет.
            case "неопределено" or "любое" or "any":
                if (args is not null) return false;
                entry = null;
                return true;
        }

        // Ссылки на объекты конфигурации: СправочникСсылка.Товары → cfg:CatalogRef.Товары.
        if (args is null)
        {
            var dot = part.IndexOf('.');
            if (dot > 0)
            {
                var prefix = part[..dot].Trim();
                var entity = part[(dot + 1)..].Trim();
                if (entity.Length == 0 || entity.Contains('.')) return false;
                if (!ReferenceTypes.TryGetValue(prefix, out var xmlPrefix)) return false;

                entry = new MetadataTypeEntry($"cfg:{xmlPrefix}.{entity}");
                return true;
            }
        }

        return false;
    }

    private static bool TryInt(string text, out int value)
        => int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// Префикс платформенного типа (как в коде TypedBSL) → префикс <c>cfg:*</c>
    /// выгрузки Designer. Обратное к таблице <see cref="MetadataTypeMapper"/>.
    /// </summary>
    private static readonly Dictionary<string, string> ReferenceTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        ["СправочникСсылка"] = "CatalogRef",
        ["СправочникОбъект"] = "CatalogObject",
        ["ДокументСсылка"] = "DocumentRef",
        ["ДокументОбъект"] = "DocumentObject",
        ["ПеречислениеСсылка"] = "EnumRef",
        ["ПланСчетовСсылка"] = "ChartOfAccountsRef",
        ["ПланСчетовОбъект"] = "ChartOfAccountsObject",
        ["ПланВидовХарактеристикСсылка"] = "ChartOfCharacteristicTypesRef",
        ["ПланВидовХарактеристикОбъект"] = "ChartOfCharacteristicTypesObject",
        ["ПланВидовРасчетаСсылка"] = "ChartOfCalculationTypesRef",
        ["ПланВидовРасчетаОбъект"] = "ChartOfCalculationTypesObject",
        ["ПланОбменаСсылка"] = "ExchangePlanRef",
        ["ПланОбменаОбъект"] = "ExchangePlanObject",
        ["БизнесПроцессСсылка"] = "BusinessProcessRef",
        ["БизнесПроцессОбъект"] = "BusinessProcessObject",
        ["ЗадачаСсылка"] = "TaskRef",
        ["ЗадачаОбъект"] = "TaskObject",
        ["ОбработкаОбъект"] = "DataProcessorObject",
        ["ОтчетОбъект"] = "ReportObject",
    };
}
