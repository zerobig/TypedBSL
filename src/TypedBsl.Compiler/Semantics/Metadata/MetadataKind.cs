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
/// <item><see cref="Genitive"/> — название вида в родительном падеже для
/// диагностик («в модуле объекта <b>справочника</b>»).</item>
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
    bool HasTabularSections,
    string Genitive)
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
            "<Имя справочника>", _refFamilies, HasTabularSections: true, Genitive: "справочника"),
        new("Document", "Documents", "Документы", "Документ",
            "<Имя документа>", _refFamilies, HasTabularSections: true, Genitive: "документа"),
        new("Enum", "Enums", "Перечисления", "Перечисление",
            "<Имя перечисления>", _enumFamilies, HasTabularSections: false, Genitive: "перечисления"),
        new("ChartOfCharacteristicTypes", "ChartsOfCharacteristicTypes",
            "ПланыВидовХарактеристик", "ПланВидовХарактеристик",
            "<Имя плана видов характеристик>", _refFamiliesWithoutSelection, HasTabularSections: true,
            Genitive: "плана видов характеристик"),
        new("ChartOfAccounts", "ChartsOfAccounts", "ПланыСчетов", "ПланСчетов",
            "<Имя плана счетов>", _refFamilies, HasTabularSections: true, Genitive: "плана счетов"),
        new("ChartOfCalculationTypes", "ChartsOfCalculationTypes", "ПланыВидовРасчета", "ПланВидовРасчета",
            "<Имя плана видов расчета>", _refFamiliesWithoutSelection, HasTabularSections: true,
            Genitive: "плана видов расчета"),
        new("ExchangePlan", "ExchangePlans", "ПланыОбмена", "ПланОбмена",
            "<Имя плана обмена>", _refFamilies, HasTabularSections: true, Genitive: "плана обмена"),
        new("DataProcessor", "DataProcessors", "Обработки", "Обработка",
            "<Имя обработки>", _objectFamilies, HasTabularSections: true, Genitive: "обработки"),
        new("Report", "Reports", "Отчеты", "Отчет",
            "<Имя отчета>", _objectFamilies, HasTabularSections: true, Genitive: "отчета"),
        new("BusinessProcess", "BusinessProcesses", "БизнесПроцессы", "БизнесПроцесс",
            "<Имя бизнес-процесса>", _refFamilies, HasTabularSections: true, Genitive: "бизнес-процесса"),
        new("Task", "Tasks", "Задачи", "Задача",
            "<Имя задачи>", _refFamilies, HasTabularSections: true, Genitive: "задачи"),
        new("InformationRegister", "InformationRegisters", "РегистрыСведений", "РегистрСведений",
            "<Имя регистра сведений>", _registerFamilies, HasTabularSections: false,
            Genitive: "регистра сведений"),
        new("AccumulationRegister", "AccumulationRegisters", "РегистрыНакопления", "РегистрНакопления",
            "<Имя регистра накопления>", _registerFamilies, HasTabularSections: false,
            Genitive: "регистра накопления"),
    };

    /// <summary>Префиксы всех платформенных типов вида (<c>СправочникСсылка</c>, <c>ОбработкаМенеджер</c>, ...).</summary>
    public IEnumerable<string> TypePrefixes => FamilySuffixes.Select(s => Prefix + s);

    /// <summary>
    /// Префикс типа объекта 1С (<c>СправочникОбъект</c>) — <c>null</c>, если у вида
    /// не бывает модуля объекта (перечисление). Тот же тип — неявный <c>ЭтотОбъект</c>
    /// в модуле объекта (<c>kind: object-module</c>).
    /// </summary>
    public string? ObjectTypePrefix => HasObjectModule ? Prefix + "Объект" : null;

    /// <summary>
    /// Префикс типа менеджера (<c>СправочникМенеджер</c>) — <c>null</c>, если у вида
    /// нет менеджера. Тип менеджера описывает модуль менеджера
    /// (<c>kind: manager-module</c>): <c>Справочники.Товары.МойМетод()</c>.
    /// </summary>
    public string? ManagerTypePrefix => HasManagerModule ? Prefix + "Менеджер" : null;

    /// <summary>Есть ли у вида семейство <c>Объект</c> (модуль объекта).</summary>
    public bool HasObjectModule => FamilySuffixes.Contains("Объект");

    /// <summary>Есть ли у вида семейство <c>Менеджер</c> (модуль менеджера).</summary>
    public bool HasManagerModule => FamilySuffixes.Contains("Менеджер");

    /// <summary>Вид по XML-тегу объекта (<c>DataProcessor</c>, <c>Catalog</c>).</summary>
    public static MetadataKind? ByKind(string kind)
        => All.FirstOrDefault(k => k.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase));

    /// <summary>Вид по корню-коллекции (<c>Обработки</c> → DataProcessor).</summary>
    public static MetadataKind? ByRoot(string root)
        => All.FirstOrDefault(k => k.Root.Equals(root, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Вид по сегменту пути объекта конфигурации (<c>config-path</c> манифеста):
    /// принимаются XML-тег (<c>Document</c>), префикс вида (<c>Документ</c>) и
    /// корень-коллекция (<c>Документы</c>) — как удобнее автору модуля.
    /// <c>null</c> — сегмент видом метаданных не является.
    /// </summary>
    public static MetadataKind? ByConfigPathSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment)) return null;
        var trimmed = segment.Trim();
        return ByKind(trimmed) ?? ByRoot(trimmed)
            ?? All.FirstOrDefault(k => k.Prefix.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
    }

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
