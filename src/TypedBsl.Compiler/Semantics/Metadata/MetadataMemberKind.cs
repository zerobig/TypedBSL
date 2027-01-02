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

    /// <summary>
    /// Реквизит табличной части (<c>TabularSection/ChildObjects/Attribute</c>):
    /// в составе вида его нет — он в составе табличной части, но правки у него
    /// те же (<c>add ts-attribute</c>), поэтому в таблице членов состава он есть.
    /// </summary>
    TabularSectionAttribute,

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

    /// <summary>
    /// Метод шаблона URL (<c>URLTemplate/ChildObjects/Method</c>): HTTP-метод и
    /// обработчик — имя метода модуля HTTP-сервиса. В составе вида его нет (он в
    /// составе шаблона), но правки у него свои, поэтому в таблице членов состава
    /// он есть — как реквизит табличной части.
    /// </summary>
    UrlTemplateMethod,
}

// ───────────── таблица членов состава ─────────────

/// <summary>
/// Что команды умеют делать с членом состава. Флаги, а не методы: «у значения
/// перечисления нет типа» и «шаблоны URL правятся руками» — это данные таблицы,
/// а не <c>if</c> в каждом слое.
/// </summary>
[Flags]
public enum MetadataMemberOps
{
    /// <summary>Ничего: элемент read-only для команд (шаблоны URL).</summary>
    None = 0,

    /// <summary>Добавить элемент в существующий объект (<c>metadata add &lt;код&gt;</c>).</summary>
    Add = 1,

    /// <summary>Удалить элемент (<c>metadata remove &lt;код&gt;</c>).</summary>
    Remove = 2,

    /// <summary>Сменить тип элемента (<c>metadata set-type</c>).</summary>
    SetType = 4,

    /// <summary>Всё, что умеют команды.</summary>
    Editable = Add | Remove | SetType,
}

/// <summary>
/// Одна строка таблицы членов состава: как элемент называется по-русски (для
/// сообщений, подсказок мастера и справки CLI), как он лежит в XML и что с ним
/// можно делать.
/// </summary>
/// <param name="Kind">Член состава.</param>
/// <param name="Tag">XML-тег в <c>ChildObjects</c> (<c>Attribute</c>, <c>Dimension</c>, <c>EnumValue</c>); пусто — элемент не в <c>ChildObjects</c> (тип значения).</param>
/// <param name="Code">Код для CLI и LSP: <c>attribute</c>, <c>ts-attribute</c>, <c>enum-value</c>, …</param>
/// <param name="Noun">Именительный падеж: «Измерение» — «Добавить измерение».</param>
/// <param name="GenitiveSingular">Родительный падеж: «измерения» — «Имя измерения X».</param>
/// <param name="GenitivePlural">Родительный множественного: «измерений» — «не бывает измерений».</param>
/// <param name="Title">Именительный множественного: «измерения» — «Его состав: измерения, ресурсы».</param>
/// <param name="Ops">Что умеют команды.</param>
/// <param name="HasType">У элемента есть <c>Properties/Type</c> (<c>--type</c>).</param>
public sealed record MetadataMemberDescriptor(
    MetadataMemberKind Kind,
    string Tag,
    string Code,
    string Noun,
    string GenitiveSingular,
    string GenitivePlural,
    string Title,
    MetadataMemberOps Ops,
    bool HasType = false)
{
    /// <summary>Элемент лежит в <c>ChildObjects</c> (иначе — в <c>Properties</c> самого объекта).</summary>
    public bool InChildObjects => Kind != MetadataMemberKind.ValueType;

    /// <summary>У элемента свои <c>ChildObjects</c>: табличная часть — колонки, шаблон URL — метод.</summary>
    public bool IsContainer => Kind is MetadataMemberKind.TabularSection or MetadataMemberKind.UrlTemplate;

    /// <summary>Можно добавить (<c>metadata add &lt;код&gt;</c>).</summary>
    public bool CanAdd => Ops.HasFlag(MetadataMemberOps.Add);

    /// <summary>Можно удалить (<c>metadata remove &lt;код&gt;</c>).</summary>
    public bool CanRemove => Ops.HasFlag(MetadataMemberOps.Remove);

    /// <summary>Можно сменить тип (<c>metadata set-type</c>).</summary>
    public bool CanSetType => Ops.HasFlag(MetadataMemberOps.SetType);

    /// <summary>Команды умеют с элементом хоть что-то (иначе он правится руками в XML).</summary>
    public bool Editable => Ops != MetadataMemberOps.None;
}

/// <summary>
/// Таблица членов состава и имена операций над ними: единственный источник
/// правды для CLI (<c>metadata add|remove &lt;код&gt;</c>), LSP-действий
/// (<c>add-enum-value</c>, <c>remove-enum-value</c>, …) и мастера VS Code.
/// Отдельный член состава описывается одной строкой <see cref="All"/> —
/// подкоманда, действие и подсказка появляются у всех слоёв сразу.
/// </summary>
public static class MetadataMembers
{
    /// <summary>Таблица членов состава: одна строка на элемент.</summary>
    public static readonly IReadOnlyList<MetadataMemberDescriptor> All = new MetadataMemberDescriptor[]
    {
        new(MetadataMemberKind.Attribute, "Attribute", "attribute", "Реквизит",
            "реквизита", "реквизитов", "реквизиты", MetadataMemberOps.Editable, HasType: true),
        new(MetadataMemberKind.TabularSection, "TabularSection", "tabular-section", "Табличная часть",
            "табличной части", "табличных частей", "табличные части",
            MetadataMemberOps.Add | MetadataMemberOps.Remove),
        new(MetadataMemberKind.TabularSectionAttribute, "Attribute", "ts-attribute",
            "Реквизит табличной части", "реквизита табличной части", "реквизитов табличной части",
            "реквизиты табличной части", MetadataMemberOps.Editable, HasType: true),
        new(MetadataMemberKind.Dimension, "Dimension", "dimension", "Измерение",
            "измерения", "измерений", "измерения", MetadataMemberOps.Editable, HasType: true),
        new(MetadataMemberKind.Resource, "Resource", "resource", "Ресурс",
            "ресурса", "ресурсов", "ресурсы", MetadataMemberOps.Editable, HasType: true),
        // У значения перечисления нет типа: имя и есть значение — поэтому Add и
        // Remove, без SetType.
        new(MetadataMemberKind.EnumValue, "EnumValue", "enum-value", "Значение перечисления",
            "значения перечисления", "значений перечисления", "значения перечисления",
            MetadataMemberOps.Add | MetadataMemberOps.Remove),
        // Тип значения — не элемент ChildObjects, а Properties/Type самого
        // объекта: добавить или удалить его нельзя, можно только сменить.
        new(MetadataMemberKind.ValueType, "", "value-type", "Тип значения",
            "типа значения", "типа значения", "тип значения", MetadataMemberOps.SetType, HasType: true),
        // Шаблон URL HTTP-сервиса: имя и шаблон (<c>Properties/Template</c>) —
        // типа у него нет, поэтому Add и Remove без SetType.
        new(MetadataMemberKind.UrlTemplate, "URLTemplate", "url-template", "Шаблон URL",
            "шаблона URL", "шаблонов URL", "шаблоны URL",
            MetadataMemberOps.Add | MetadataMemberOps.Remove),
        // Метод шаблона URL: имя, HTTP-метод и обработчик; в составе вида его нет
        // (он в составе шаблона), как реквизит у табличной части.
        new(MetadataMemberKind.UrlTemplateMethod, "Method", "url-method", "Метод шаблона URL",
            "метода шаблона URL", "методов шаблона URL", "методы шаблонов URL",
            MetadataMemberOps.Add | MetadataMemberOps.Remove),
    };

    /// <summary>Строка таблицы для члена состава.</summary>
    public static MetadataMemberDescriptor Of(MetadataMemberKind member)
        => All.First(d => d.Kind == member);

    /// <summary>Член состава по коду (<c>enum-value</c> → <see cref="MetadataMemberKind.EnumValue"/>); <c>null</c> — кода нет.</summary>
    public static MetadataMemberDescriptor? ByCode(string code)
        => All.FirstOrDefault(d => d.Code.Equals(code, StringComparison.OrdinalIgnoreCase));

    /// <summary>Код члена состава — тот же, что у подкоманд <c>metadata add|remove</c>.</summary>
    public static string Code(MetadataMemberKind member) => Of(member).Code;

    /// <summary>Именительный падеж множественного числа: «реквизиты», «измерения». Для «Его состав: …».</summary>
    public static string Title(MetadataMemberKind member) => Of(member).Title;

    /// <summary>Родительный падеж множественного числа: «реквизитов», «табличных частей». Для «не бывает …».</summary>
    public static string Genitive(MetadataMemberKind member) => Of(member).GenitivePlural;

    /// <summary>
    /// Имя операции (LSP-действие) над членом состава: <c>add-enum-value</c>,
    /// <c>remove-attribute</c>, <c>set-dimension-type</c>, <c>set-value-type</c>.
    /// Имена те же в <c>typedbsl/metadata/edit</c> и в мастере VS Code.
    /// </summary>
    public static string Action(MetadataMemberOps op, MetadataMemberKind member)
    {
        var descriptor = Of(member);
        return op switch
        {
            MetadataMemberOps.Add => $"add-{descriptor.Code}",
            MetadataMemberOps.Remove => $"remove-{descriptor.Code}",
            // Код типа значения уже кончается на «-type»: set-value-type, а не
            // set-value-type-type.
            MetadataMemberOps.SetType => descriptor.Code.EndsWith("-type")
                ? $"set-{descriptor.Code}"
                : $"set-{descriptor.Code}-type",
            _ => throw new ArgumentOutOfRangeException(
                nameof(op), op, "У члена состава нет такой операции."),
        };
    }

    /// <summary>Все имена операций — для сообщения «неизвестное действие» и для проверок.</summary>
    public static IEnumerable<string> AllActions()
        => All.SelectMany(descriptor => Operations
            .Where(op => descriptor.Ops.HasFlag(op))
            .Select(op => Action(op, descriptor.Kind)));

    /// <summary>
    /// Операции, доступные для вида: из его состава
    /// (<see cref="MetadataKind.Members"/>) и таблицы членов. Мастер VS Code и
    /// <c>typedbsl/metadata/kinds</c> показывают ровно этот список.
    /// </summary>
    public static IEnumerable<string> Actions(MetadataKind kind)
        => kind.Members.SelectMany(member => Operations
            .Where(op => Of(member).Ops.HasFlag(op))
            .Select(op => Action(op, member)));

    /// <summary>
    /// Разбирает имя операции (<c>remove-enum-value</c>) на операцию и член
    /// состава. <c>false</c> — имя не из таблицы (например <c>remove</c> —
    /// удаление объекта целиком).
    /// </summary>
    public static bool TryParseAction(
        string action, out MetadataMemberOps op, out MetadataMemberKind member)
    {
        foreach (var descriptor in All)
        {
            foreach (var candidate in Operations)
            {
                if (!descriptor.Ops.HasFlag(candidate)) continue;
                if (!Action(candidate, descriptor.Kind).Equals(action, StringComparison.OrdinalIgnoreCase))
                    continue;

                op = candidate;
                member = descriptor.Kind;
                return true;
            }
        }

        op = MetadataMemberOps.None;
        member = default;
        return false;
    }

    /// <summary>Операции в порядке таблицы: добавить, удалить, сменить тип.</summary>
    private static readonly MetadataMemberOps[] Operations =
    {
        MetadataMemberOps.Add, MetadataMemberOps.Remove, MetadataMemberOps.SetType,
    };

    /// <summary>Состав вида одной строкой: «реквизиты, измерения, ресурсы».</summary>
    public static string Describe(IReadOnlyList<MetadataMemberKind> members)
        => members.Count == 0 ? "пусто" : string.Join(", ", members.Select(Title));
}
