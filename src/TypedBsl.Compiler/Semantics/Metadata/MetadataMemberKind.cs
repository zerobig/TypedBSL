namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Что бывает в составе вида метаданных — из чего объект состоит в выгрузке
/// Designer.
///
/// Это данные, а не знание «в каждом месте своё»: вид описывает свой состав
/// списком (<see cref="MetadataKind.Members"/>), а из него выводятся проверки
/// команд («у регистра сведений не бывает табличных частей»), подсказки мастера
/// в VS Code (какие действия предложить) и DTO LSP
/// (<c>typedbsl/metadata/kinds</c>). Раньше это были отдельные флаги
/// <c>HasTabularSections</c>/<c>HasValueType</c> плюс <c>Kind == "Enum"</c> в
/// каждом месте — и они расходились: реквизит у перечисления и у HTTP-сервиса
/// принимался молча.
/// </summary>
public enum MetadataMemberKind
{
    /// <summary>Реквизит объекта (<c>ChildObjects/Attribute</c>).</summary>
    Attribute,

    /// <summary>Табличная часть объекта (<c>ChildObjects/TabularSection</c>) и её реквизиты.</summary>
    TabularSection,

    /// <summary>Измерение регистра (<c>ChildObjects/Dimension</c>).</summary>
    Dimension,

    /// <summary>Ресурс регистра (<c>ChildObjects/Resource</c>).</summary>
    Resource,

    /// <summary>Значение перечисления (<c>ChildObjects/EnumValue</c>).</summary>
    EnumValue,

    /// <summary>Тип значения объекта-значения (<c>Properties/Type</c>) — константа, параметр сеанса.</summary>
    ValueType,

    /// <summary>Шаблон URL HTTP-сервиса (<c>ChildObjects/URLTemplate</c>).</summary>
    UrlTemplate,
}

/// <summary>
/// Имена членов состава: для человека (сообщения команд, подсказки) и для
/// LSP/CLI (коды вида <c>tabular-section</c>).
/// </summary>
public static class MetadataMembers
{
    /// <summary>
    /// Код члена состава — тот же, что у подкоманд <c>metadata add|remove</c>:
    /// <c>attribute</c>, <c>tabular-section</c>, <c>enum-value</c>, <c>value-type</c>, …
    /// Им же размечен ответ <c>typedbsl/metadata/kinds</c>.
    /// </summary>
    public static string Code(MetadataMemberKind member) => member switch
    {
        MetadataMemberKind.Attribute => "attribute",
        MetadataMemberKind.TabularSection => "tabular-section",
        MetadataMemberKind.Dimension => "dimension",
        MetadataMemberKind.Resource => "resource",
        MetadataMemberKind.EnumValue => "enum-value",
        MetadataMemberKind.ValueType => "value-type",
        MetadataMemberKind.UrlTemplate => "url-template",
        _ => member.ToString(),
    };

    /// <summary>Именительный падеж множественного числа: «реквизиты», «измерения». Для «Его состав: …».</summary>
    public static string Title(MetadataMemberKind member) => member switch
    {
        MetadataMemberKind.Attribute => "реквизиты",
        MetadataMemberKind.TabularSection => "табличные части",
        MetadataMemberKind.Dimension => "измерения",
        MetadataMemberKind.Resource => "ресурсы",
        MetadataMemberKind.EnumValue => "значения перечисления",
        MetadataMemberKind.ValueType => "тип значения",
        MetadataMemberKind.UrlTemplate => "шаблоны URL",
        _ => member.ToString(),
    };

    /// <summary>Родительный падеж множественного числа: «реквизитов», «табличных частей». Для «не бывает …».</summary>
    public static string Genitive(MetadataMemberKind member) => member switch
    {
        MetadataMemberKind.Attribute => "реквизитов",
        MetadataMemberKind.TabularSection => "табличных частей",
        MetadataMemberKind.Dimension => "измерений",
        MetadataMemberKind.Resource => "ресурсов",
        MetadataMemberKind.EnumValue => "значений перечисления",
        MetadataMemberKind.ValueType => "типа значения",
        MetadataMemberKind.UrlTemplate => "шаблонов URL",
        _ => member.ToString(),
    };

    /// <summary>Состав вида одной строкой: «реквизиты, измерения, ресурсы».</summary>
    public static string Describe(IReadOnlyList<MetadataMemberKind> members)
        => members.Count == 0 ? "пусто" : string.Join(", ", members.Select(Title));
}
