namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Вид объекта метаданных конфигурации 1С: одна строка таблицы описывает всё, что
/// нужно конвейеру, чтобы связать выгрузку Designer с платформенными типами.
///
/// <list type="bullet">
/// <item><see cref="Kind"/> — XML-тег объекта (он же <c>MetadataEntity.Kind</c>):
/// <c>Catalog</c>, <c>DataProcessor</c>, ...</item>
/// <item><see cref="Folder"/> — папка выгрузки Designer: <c>Catalogs</c>,
/// <c>DataProcessors</c>, ...</item>
/// <item><see cref="Root"/> — корень-коллекция глобального контекста: <c>Справочники</c>,
/// <c>Обработки</c>, ... (см. <c>PlatformTypeFactory.IsManagerRoot</c>).</item>
/// <item><see cref="Prefix"/> — префикс платформенных типов: <c>Справочник</c>,
/// <c>Обработка</c>, ...; из него собираются <c>СправочникСсылка</c>,
/// <c>ОбработкаОбъект</c>, <c>ОбработкаТабличнаяЧасть</c> и т.п.</item>
/// <item><see cref="Placeholder"/> — плейсхолдер сущности в platform-types.json
/// (<c>&lt;Имя обработки&gt;</c>) — специализация шаблонного типа фабрики.</item>
/// <item><see cref="FamilySuffixes"/> — какие семейства типов у вида есть: у справочника
/// это <c>Ссылка</c>/<c>Объект</c>/<c>Менеджер</c>/<c>Выборка</c>, у обработки —
/// только <c>Объект</c>/<c>Менеджер</c>, у регистра — <c>Менеджер</c>/<c>НаборЗаписей</c>/
/// <c>КлючЗаписи</c>. Поэтому это список, а не флаг «есть ссылка».</item>
/// <item><see cref="HasTabularSections"/> — у вида бывают табличные части
/// (<c>СправочникТабличнаяЧасть.X.Y</c>).</item>
/// </list>
///
/// Таблица — единственный источник правды: из неё выводятся корни-менеджеры, префиксы
/// платформенных типов, плейсхолдеры и папки, которые читает <see cref="MetadataLoader"/>.
/// </summary>
public sealed record MetadataKind(
    string Kind,
    string Folder,
    string Root,
    string Prefix,
    string Placeholder,
    IReadOnlyList<string> FamilySuffixes,
    bool HasTabularSections)
{
    private static readonly string[] _refFamilies =
        { "Ссылка", "Объект", "Менеджер", "Выборка" };

    private static readonly string[] _refFamiliesWithoutSelection =
        { "Ссылка", "Объект", "Менеджер" };

    private static readonly string[] _enumFamilies = { "Ссылка", "Менеджер" };

    private static readonly string[] _objectFamilies = { "Объект", "Менеджер" };

    private static readonly string[] _registerFamilies =
        { "Менеджер", "НаборЗаписей", "КлючЗаписи" };

    /// <summary>Все виды, которые читает <see cref="MetadataLoader"/>.</summary>
    public static readonly IReadOnlyList<MetadataKind> All = new MetadataKind[]
    {
        new("Catalog", "Catalogs", "Справочники", "Справочник",
            "<Имя справочника>", _refFamilies, HasTabularSections: true),
        new("Document", "Documents", "Документы", "Документ",
            "<Имя документа>", _refFamilies, HasTabularSections: true),
        new("Enum", "Enums", "Перечисления", "Перечисление",
            "<Имя перечисления>", _enumFamilies, HasTabularSections: false),
        new("ChartOfCharacteristicTypes", "ChartsOfCharacteristicTypes",
            "ПланыВидовХарактеристик", "ПланВидовХарактеристик",
            "<Имя плана видов характеристик>", _refFamiliesWithoutSelection, HasTabularSections: true),
        new("ChartOfAccounts", "ChartsOfAccounts", "ПланыСчетов", "ПланСчетов",
            "<Имя плана счетов>", _refFamilies, HasTabularSections: true),
        new("ChartOfCalculationTypes", "ChartsOfCalculationTypes", "ПланыВидовРасчета", "ПланВидовРасчета",
            "<Имя плана видов расчета>", _refFamiliesWithoutSelection, HasTabularSections: true),
        new("ExchangePlan", "ExchangePlans", "ПланыОбмена", "ПланОбмена",
            "<Имя плана обмена>", _refFamilies, HasTabularSections: true),
        new("DataProcessor", "DataProcessors", "Обработки", "Обработка",
            "<Имя обработки>", _objectFamilies, HasTabularSections: true),
        new("Report", "Reports", "Отчеты", "Отчет",
            "<Имя отчета>", _objectFamilies, HasTabularSections: true),
        new("BusinessProcess", "BusinessProcesses", "БизнесПроцессы", "БизнесПроцесс",
            "<Имя бизнес-процесса>", _refFamilies, HasTabularSections: true),
        new("Task", "Tasks", "Задачи", "Задача",
            "<Имя задачи>", _refFamilies, HasTabularSections: true),
        new("InformationRegister", "InformationRegisters", "РегистрыСведений", "РегистрСведений",
            "<Имя регистра сведений>", _registerFamilies, HasTabularSections: false),
        new("AccumulationRegister", "AccumulationRegisters", "РегистрыНакопления", "РегистрНакопления",
            "<Имя регистра накопления>", _registerFamilies, HasTabularSections: false),
    };

    /// <summary>Префиксы всех платформенных типов вида (<c>СправочникСсылка</c>, <c>ОбработкаМенеджер</c>, ...).</summary>
    public IEnumerable<string> TypePrefixes => FamilySuffixes.Select(s => Prefix + s);

    /// <summary>Вид по XML-тегу объекта (<c>DataProcessor</c>, <c>Catalog</c>).</summary>
    public static MetadataKind? ByKind(string kind)
        => All.FirstOrDefault(k => k.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));

    /// <summary>Вид по корню-коллекции (<c>Обработки</c> → DataProcessor).</summary>
    public static MetadataKind? ByRoot(string root)
        => All.FirstOrDefault(k => k.Root.Equals(root, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Вид по префиксу платформенного типа: <c>ОбработкаМенеджер</c> → DataProcessor,
    /// <paramref name="family"/> = <c>Менеджер</c>. <c>null</c> — префикс не платформенный.
    /// </summary>
    public static MetadataKind? ByTypePrefix(string typePrefix, out string family)
    {
        foreach (var kind in All)
        {
            if (!typePrefix.StartsWith(kind.Prefix, StringComparison.OrdinalIgnoreCase)) continue;
            var suffix = typePrefix[kind.Prefix.Length..];
            var matched = kind.FamilySuffixes.FirstOrDefault(
                s => s.Equals(suffix, StringComparison.OrdinalIgnoreCase));
            if (matched is not null)
            {
                family = matched;
                return kind;
            }
        }
        family = string.Empty;
        return null;
    }

    /// <summary>
    /// Вид по префиксу типа табличной части: <c>ОбработкаТабличнаяЧасть</c> → DataProcessor.
    /// <c>null</c> — префикс не табличная часть (или у вида их не бывает).
    /// </summary>
    public static MetadataKind? ByTabularSectionPrefix(string typePrefix)
        => All.FirstOrDefault(k => k.HasTabularSections
            && typePrefix.Equals(k.Prefix + "ТабличнаяЧасть", StringComparison.OrdinalIgnoreCase));
}
