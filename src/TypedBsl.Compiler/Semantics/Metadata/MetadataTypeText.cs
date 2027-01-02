namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Допустимая длина строки — <c>&lt;v8:AllowedLength&gt;</c> выгрузки Designer.
/// </summary>
public enum MetadataAllowedLength
{
    /// <summary>Переменная длина (по умолчанию): <c>Строка(50)</c>.</summary>
    Variable,

    /// <summary>Фиксированная длина: <c>Строка(50, Фиксированная)</c>.</summary>
    Fixed,
}

/// <summary>
/// Допустимый знак числа — <c>&lt;v8:AllowedSign&gt;</c> выгрузки Designer.
/// </summary>
public enum MetadataAllowedSign
{
    /// <summary>Любой знак (по умолчанию): <c>Число(10,2)</c>.</summary>
    Any,

    /// <summary>Только неотрицательные: <c>Число(10,2, Неотрицательное)</c>.</summary>
    NonNegative,
}

/// <summary>
/// Состав даты — <c>&lt;v8:DateFractions&gt;</c> выгрузки Designer.
/// </summary>
public enum MetadataDateFractions
{
    /// <summary>Только дата: <c>Дата(Дата)</c>.</summary>
    Date,

    /// <summary>Дата и время (по умолчанию): <c>Дата</c>.</summary>
    DateTime,

    /// <summary>Только время: <c>Дата(Время)</c>.</summary>
    Time,
}

/// <summary>
/// Одна часть типа реквизита в нотации выгрузки Designer (PKG-7h):
/// <c>xs:string</c> с квалификатором длины, <c>xs:decimal</c> с точностью и
/// дробной частью, <c>xs:dateTime</c> с составом даты, <c>cfg:CatalogRef.Товары</c> —
/// ссылка на объект. Несколько частей в типе — union (<c>&lt;v8:Type&gt;</c> на
/// каждую).
/// </summary>
/// <param name="XmlType">Строка <c>&lt;v8:Type&gt;</c>: <c>xs:…</c>, <c>cfg:…</c>, <c>v8:…</c>.</param>
/// <param name="Length">Длина строки (<c>Строка(200)</c>), <c>null</c> — не ограничена.</param>
/// <param name="Precision">Разрядность числа (<c>Число(10,2)</c> → <c>10</c>).</param>
/// <param name="Scale">Дробная часть числа (<c>Число(10,2)</c> → <c>2</c>).</param>
/// <param name="AllowedLength">Допустимая длина строки (<c>Строка(50, Фиксированная)</c>).</param>
/// <param name="AllowedSign">Допустимый знак числа (<c>Число(10,2, Неотрицательное)</c>).</param>
/// <param name="DateFractions">Состав даты (<c>Дата(Время)</c>); по умолчанию — дата и время.</param>
public sealed record MetadataTypeEntry(
    string XmlType,
    int? Length = null,
    int? Precision = null,
    int? Scale = null,
    MetadataAllowedLength AllowedLength = MetadataAllowedLength.Variable,
    MetadataAllowedSign AllowedSign = MetadataAllowedSign.Any,
    MetadataDateFractions DateFractions = MetadataDateFractions.DateTime);

/// <summary>
/// Чем ограничен примитивный тип в скобках: <c>Строка(200)</c> — длиной,
/// <c>Число(10,2)</c> — разрядностью и дробной частью, <c>Дата(Время)</c> —
/// составом даты; <see cref="None"/> — аргументов у типа не бывает. Из значения
/// растёт и разбор текста, и набор полей в диалоге выбора типа.
/// </summary>
public enum MetadataTypeQualifier
{
    /// <summary>Квалификатора нет: <c>Булево</c>, ссылка на объект.</summary>
    None,

    /// <summary>Длина и допустимая длина строки: <c>Строка(200, Фиксированная)</c>.</summary>
    Length,

    /// <summary>Разрядность, дробная часть и допустимый знак: <c>Число(10,2, Неотрицательное)</c>.</summary>
    Precision,

    /// <summary>Состав даты: <c>Дата(Дата)</c>, <c>Дата(Время)</c>, <c>Дата(ДатаВремя)</c>.</summary>
    Date,
}

/// <summary>
/// Примитивный тип реквизита — строка таблицы, из которой растут и разбор
/// текста (<see cref="MetadataTypeText.TryParse"/>), и диалог выбора типа
/// (<see cref="MetadataTypeChoices.Groups"/>). Новый примитив добавляется одной
/// строкой: разбор и подсказка видят его вместе.
/// </summary>
/// <param name="Name">Имя в синтаксисе TypedBSL (<c>Строка</c>) — оно же в диалоге.</param>
/// <param name="XmlType">Нотация выгрузки Designer (<c>xs:string</c>); пусто — «Любое».</param>
/// <param name="Qualifier">Какой квалификатор тип принимает в скобках.</param>
/// <param name="Aliases">Английские имена (<c>String</c>) — тоже принимаются.</param>
public sealed record MetadataPrimitiveType(
    string Name,
    string XmlType,
    MetadataTypeQualifier Qualifier = MetadataTypeQualifier.None,
    IReadOnlyList<string>? Aliases = null);

/// <summary>
/// Текст типа реквизита → нотация Designer (PKG-7h): обратная сторона
/// <see cref="MetadataTypeMapper"/>, нужна скаффолдеру
/// (<see cref="Compilation.Project.MetadataScaffolder"/>), чтобы автор писал тип
/// как в коде TypedBSL, а не как в XML.
///
/// Понимает:
///   Строка, Строка(200)           → xs:string (+ StringQualifiers/Length);
///   Строка(50, Фиксированная)     → xs:string (+ AllowedLength=Fixed);
///   Число, Число(10), Число(10,2) → xs:decimal (+ NumberQualifiers);
///   Число(10,2, Неотрицательное)  → xs:decimal (+ AllowedSign=NonNegative);
///   Булево                        → xs:boolean;
///   Дата                          → xs:dateTime (состав даты — дата и время);
///   Дата(Дата), Дата(Время)       → xs:dateTime (+ DateQualifiers/DateFractions);
///   ХранилищеЗначения             → v8:ValueStorage;
///   УникальныйИдентификатор       → v8:UUID;
///   СправочникСсылка.Товары       → cfg:CatalogRef.Товары (и остальные ссылки);
///   Строка(50) | Неопределено     → union (части через «|»);
///   Неопределено / Любое          → частей нет → пустой &lt;Type/&gt; («Любое»).
///
/// Квалификаторы — позиционные, как в Конфигураторе: у строки длина и затем
/// допустимая длина, у числа разрядность, дробная часть и допустимый знак, у
/// даты состав даты. Значения принимаются и по-русски, и по-английски
/// (<c>Fixed</c>, <c>NonNegative</c>, <c>DateTime</c>) — как и имена примитивов.
///
/// Английские имена (<c>String</c>, <c>Number</c>, <c>Boolean</c>, <c>Date</c>)
/// тоже принимаются: тот, кто пишет <c>СправочникСсылка</c>, может написать и
/// <c>String</c> — отказ по такому поводу был бы вредным формализмом.
/// </summary>
public static class MetadataTypeText
{
    /// <summary>
    /// Примитивные типы — таблица, из которой растут и разбор текста, и диалог
    /// выбора типа в мастере (<see cref="MetadataTypeChoices.Groups"/>).
    /// «Неопределено» (пустой <see cref="MetadataPrimitiveType.XmlType"/>) —
    /// синоним «Любое»: в XML это <c>&lt;Type/&gt;</c> без частей.
    /// </summary>
    public static readonly IReadOnlyList<MetadataPrimitiveType> Primitives =
        new MetadataPrimitiveType[]
        {
            new("Булево", "xs:boolean", Aliases: new[] { "Boolean" }),
            new("Дата", "xs:dateTime", MetadataTypeQualifier.Date, new[] { "Date" }),
            new("Строка", "xs:string", MetadataTypeQualifier.Length, new[] { "String" }),
            new("Число", "xs:decimal", MetadataTypeQualifier.Precision, new[] { "Number" }),
            new("ХранилищеЗначения", "v8:ValueStorage", Aliases: new[] { "ValueStorage" }),
            new("УникальныйИдентификатор", "v8:UUID", Aliases: new[] { "UUID" }),
            new("Неопределено", string.Empty, Aliases: new[] { "Любое", "Any" }),
        };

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
                        "Строка(50, Фиксированная), Число(10,2), " +
                        "Число(10,2, Неотрицательное), Булево, Дата, Дата(Дата), " +
                        "СправочникСсылка.Товары, ХранилищеЗначения, " +
                        "УникальныйИдентификатор, Неопределено; union — через «|».";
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

        // Примитивы — по таблице Primitives: разбор и подсказка мастера
        // читают одни и те же строки.
        var primitive = Primitives.FirstOrDefault(p => Matches(p, name));
        if (primitive is not null) return TryParsePrimitive(primitive, args, out entry);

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

    /// <summary>Имя примитива — русское либо английский алиас (<c>String</c>).</summary>
    private static bool Matches(MetadataPrimitiveType primitive, string name)
        => primitive.Name.Equals(name, StringComparison.OrdinalIgnoreCase)
           || (primitive.Aliases?.Any(a => a.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? false);

    /// <summary>
    /// Примитив по таблице <see cref="Primitives"/>: аргументы в скобках
    /// разбираются по <see cref="MetadataPrimitiveType.Qualifier"/>.
    /// </summary>
    private static bool TryParsePrimitive(
        MetadataPrimitiveType primitive, string? args, out MetadataTypeEntry? entry)
    {
        entry = null;

        // «Любое»: в XML это пустой <Type/> — частей у union нет.
        if (primitive.XmlType.Length == 0) return args is null;

        switch (primitive.Qualifier)
        {
            // Строка(50) — переменная длина; Строка(50, Фиксированная) — фиксированная.
            // Длина обязательна: фиксированная длина без длины смысла не имеет.
            case MetadataTypeQualifier.Length:
            {
                if (args is null)
                {
                    entry = new MetadataTypeEntry(primitive.XmlType);
                    return true;
                }

                var parts = args.Split(',');
                if (parts.Length is < 1 or > 2) return false;
                if (!TryInt(parts[0], out var length) || length <= 0) return false;

                var allowedLength = MetadataAllowedLength.Variable;
                if (parts.Length == 2 && !TryAllowedLength(parts[1], out allowedLength)) return false;

                entry = new MetadataTypeEntry(
                    primitive.XmlType, Length: length, AllowedLength: allowedLength);
                return true;
            }

            // Число(10), Число(10,2), Число(10,2, Неотрицательное).
            case MetadataTypeQualifier.Precision:
            {
                if (args is null)
                {
                    entry = new MetadataTypeEntry(primitive.XmlType);
                    return true;
                }

                var parts = args.Split(',');
                if (parts.Length is < 1 or > 3) return false;
                if (!TryInt(parts[0], out var precision) || precision <= 0) return false;

                var scale = 0;
                if (parts.Length >= 2 && (!TryInt(parts[1], out scale) || scale < 0 || scale > precision))
                    return false;

                var allowedSign = MetadataAllowedSign.Any;
                if (parts.Length == 3 && !TryAllowedSign(parts[2], out allowedSign)) return false;

                entry = new MetadataTypeEntry(
                    primitive.XmlType, Precision: precision, Scale: scale, AllowedSign: allowedSign);
                return true;
            }

            // Дата — дата и время; Дата(Дата), Дата(Время), Дата(ДатаВремя) — состав даты.
            case MetadataTypeQualifier.Date:
            {
                if (args is null)
                {
                    entry = new MetadataTypeEntry(primitive.XmlType);
                    return true;
                }
                if (!TryDateFractions(args, out var fractions)) return false;
                entry = new MetadataTypeEntry(primitive.XmlType, DateFractions: fractions);
                return true;
            }

            default:
                if (args is not null) return false;
                entry = new MetadataTypeEntry(primitive.XmlType);
                return true;
        }
    }

    /// <summary>Допустимая длина строки: <c>Переменная</c> | <c>Фиксированная</c> (и англ.).</summary>
    private static bool TryAllowedLength(string text, out MetadataAllowedLength value)
    {
        var name = text.Trim();
        if (name.Equals("Переменная", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Variable", StringComparison.OrdinalIgnoreCase))
        {
            value = MetadataAllowedLength.Variable;
            return true;
        }
        if (name.Equals("Фиксированная", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Fixed", StringComparison.OrdinalIgnoreCase))
        {
            value = MetadataAllowedLength.Fixed;
            return true;
        }
        value = MetadataAllowedLength.Variable;
        return false;
    }

    /// <summary>Допустимый знак числа: <c>Любой</c> | <c>Неотрицательное</c> (и англ.).</summary>
    private static bool TryAllowedSign(string text, out MetadataAllowedSign value)
    {
        var name = text.Trim();
        if (name.Equals("Любой", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Any", StringComparison.OrdinalIgnoreCase))
        {
            value = MetadataAllowedSign.Any;
            return true;
        }
        // «Неотрицательный» — как значение перечисления ДопустимыйЗнак в 1С.
        if (name.Equals("Неотрицательное", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Неотрицательный", StringComparison.OrdinalIgnoreCase)
            || name.Equals("NonNegative", StringComparison.OrdinalIgnoreCase))
        {
            value = MetadataAllowedSign.NonNegative;
            return true;
        }
        value = MetadataAllowedSign.Any;
        return false;
    }

    /// <summary>Состав даты: <c>Дата</c> | <c>ДатаВремя</c> | <c>Время</c> (и англ.).</summary>
    private static bool TryDateFractions(string text, out MetadataDateFractions value)
    {
        var name = text.Trim();
        if (name.Equals("Дата", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Date", StringComparison.OrdinalIgnoreCase))
        {
            value = MetadataDateFractions.Date;
            return true;
        }
        if (name.Equals("ДатаВремя", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Дата и время", StringComparison.OrdinalIgnoreCase)
            || name.Equals("DateTime", StringComparison.OrdinalIgnoreCase))
        {
            value = MetadataDateFractions.DateTime;
            return true;
        }
        if (name.Equals("Время", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Time", StringComparison.OrdinalIgnoreCase))
        {
            value = MetadataDateFractions.Time;
            return true;
        }
        value = MetadataDateFractions.DateTime;
        return false;
    }

    private static bool TryInt(string text, out int value)
        => int.TryParse(text.Trim(), System.Globalization.NumberStyles.Integer,
            System.Globalization.CultureInfo.InvariantCulture, out value);

    /// <summary>
    /// Префикс платформенного типа (как в коде TypedBSL) → префикс <c>cfg:*</c>
    /// выгрузки Designer. Обратное к таблице <see cref="MetadataTypeMapper"/>.
    /// Читается снаружи (поиск ссылок в XML — <see cref="MetadataReferences"/>),
    /// чтобы таблица префиксов была одна.
    /// </summary>
    public static IReadOnlyDictionary<string, string> ReferenceTypePrefixes => ReferenceTypes;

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
