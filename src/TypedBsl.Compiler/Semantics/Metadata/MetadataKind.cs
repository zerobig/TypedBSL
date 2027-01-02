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
/// <item><see cref="Members"/> — состав вида: что у него бывает в
/// <c>ChildObjects</c>/<c>Properties</c> (<see cref="MetadataMemberKind"/>).
/// Табличные части (<c>СправочникТабличнаяЧасть.X.Y</c>) есть у справочника, а
/// у регистра сведений их не бывает — зато есть измерения и ресурсы; у константы
/// не реквизиты, а тип значения (<c>Properties/Type</c>). Одним списком — без
/// отдельных флагов и без <c>Kind == "Enum"</c> по местам: из состава выводятся
/// проверки команд, действия мастера VS Code и DTO LSP.</item>
/// <item><see cref="Genitive"/> — название вида в родительном падеже для
/// диагностик («в модуле объекта <b>справочника</b>»).</item>
/// <item><see cref="Plural"/> — ветка дерева метаданных с пробелами, как в
/// Конфигураторе («Регистры сведений», «HTTP-сервисы»): <see cref="Root"/> — имя
/// коллекции BSL без пробелов, в дереве оно читается плохо.</item>
/// <item><see cref="Title"/> — имя вида в именительном падеже для интерфейса
/// («Регистр сведений», «HTTP-сервис»): им подписан объект в дереве и в списке
/// видов мастера. <see cref="Prefix"/> для этого не годится — он склеен без
/// пробелов, потому что из него собираются имена платформенных типов.</item>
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
    IReadOnlyList<MetadataMemberKind> Members,
    string Genitive,
    string Plural,
    string Title)
{
    private static readonly string[] _refFamilies =
        { "Ссылка", "Объект", "Менеджер", "Выборка" };

    private static readonly string[] _refFamiliesWithoutSelection =
        { "Ссылка", "Объект", "Менеджер" };

    private static readonly string[] _enumFamilies = { "Ссылка", "Менеджер" };

    private static readonly string[] _objectFamilies = { "Объект", "Менеджер" };

    private static readonly string[] _registerFamilies =
        { "Менеджер", "НаборЗаписей", "КлючЗаписи" };

    /// <summary>
    /// Семейства константы: менеджер (<c>Константы.X</c> →
    /// <c>КонстантаМенеджер.&lt;Имя константы&gt;</c>) есть, а ссылки/объекта/выборки
    /// у константы не бывает — она не ссылочный объект.
    /// </summary>
    private static readonly string[] _constantFamilies = { "Менеджер" };

    /// <summary>
    /// Семейств платформенных типов нет вовсе: вид не даёт типов языка
    /// (<c>HTTPСервисы.X</c> в BSL не существует), он нужен только как объект
    /// выгрузки/вклада. Пустой список, а не <c>null</c> — чтобы
    /// <see cref="FamilySuffixes"/> оставался неизменным.
    /// </summary>
    private static readonly string[] _noFamilies = Array.Empty<string>();

    // ── состав видов (MetadataMemberKind) ───────────────────────────────────
    //
    // Один список на вид — по выгрузке Designer: справочник, документ, план,
    // обработка и отчёт состоят из реквизитов и табличных частей; у регистра
    // сведений/накопления табличных частей не бывает, зато есть измерения и
    // ресурсы; перечисление — это значения; константа и параметр сеанса — тип
    // значения; у HTTP-сервиса — шаблоны URL.

    private static readonly MetadataMemberKind[] _attributesAndSections =
        { MetadataMemberKind.Attribute, MetadataMemberKind.TabularSection };

    private static readonly MetadataMemberKind[] _registerComposition =
        { MetadataMemberKind.Dimension, MetadataMemberKind.Resource, MetadataMemberKind.Attribute };

    private static readonly MetadataMemberKind[] _enumComposition =
        { MetadataMemberKind.EnumValue };

    private static readonly MetadataMemberKind[] _valueTypeComposition =
        { MetadataMemberKind.ValueType };

    private static readonly MetadataMemberKind[] _urlTemplateComposition =
        { MetadataMemberKind.UrlTemplate };

    /// <summary>Все виды, которые читает <see cref="MetadataLoader"/>.</summary>
    public static readonly IReadOnlyList<MetadataKind> All = new MetadataKind[]
    {
        new("Constant", "Constants", "Константы", "Константа",
            "<Имя константы>", _constantFamilies, _valueTypeComposition, "константы",
            "Константы", "Константа"),
        new("Catalog", "Catalogs", "Справочники", "Справочник",
            "<Имя справочника>", _refFamilies, _attributesAndSections, "справочника",
            "Справочники", "Справочник"),
        new("Document", "Documents", "Документы", "Документ",
            "<Имя документа>", _refFamilies, _attributesAndSections, "документа",
            "Документы", "Документ"),
        new("Enum", "Enums", "Перечисления", "Перечисление",
            "<Имя перечисления>", _enumFamilies, _enumComposition, "перечисления",
            "Перечисления", "Перечисление"),
        new("SessionParameter", "SessionParameters", "ПараметрыСеанса", "ПараметрСеанса",
            "<Имя параметра сеанса>", _noFamilies, _valueTypeComposition, "параметра сеанса",
            "Параметры сеанса", "Параметр сеанса"),
        new("ChartOfCharacteristicTypes", "ChartsOfCharacteristicTypes",
            "ПланыВидовХарактеристик", "ПланВидовХарактеристик",
            "<Имя плана видов характеристик>", _refFamiliesWithoutSelection, _attributesAndSections,
            "плана видов характеристик", "Планы видов характеристик", "План видов характеристик"),
        new("ChartOfAccounts", "ChartsOfAccounts", "ПланыСчетов", "ПланСчетов",
            "<Имя плана счетов>", _refFamilies, _attributesAndSections, "плана счетов",
            "Планы счетов", "План счетов"),
        new("ChartOfCalculationTypes", "ChartsOfCalculationTypes", "ПланыВидовРасчета", "ПланВидовРасчета",
            "<Имя плана видов расчета>", _refFamiliesWithoutSelection, _attributesAndSections,
            "плана видов расчета", "Планы видов расчета", "План видов расчета"),
        new("ExchangePlan", "ExchangePlans", "ПланыОбмена", "ПланОбмена",
            "<Имя плана обмена>", _refFamilies, _attributesAndSections, "плана обмена",
            "Планы обмена", "План обмена"),
        new("DataProcessor", "DataProcessors", "Обработки", "Обработка",
            "<Имя обработки>", _objectFamilies, _attributesAndSections, "обработки",
            "Обработки", "Обработка"),
        new("Report", "Reports", "Отчеты", "Отчет",
            "<Имя отчета>", _objectFamilies, _attributesAndSections, "отчета",
            "Отчеты", "Отчет"),
        new("BusinessProcess", "BusinessProcesses", "БизнесПроцессы", "БизнесПроцесс",
            "<Имя бизнес-процесса>", _refFamilies, _attributesAndSections, "бизнес-процесса",
            "Бизнес-процессы", "Бизнес-процесс"),
        new("Task", "Tasks", "Задачи", "Задача",
            "<Имя задачи>", _refFamilies, _attributesAndSections, "задачи",
            "Задачи", "Задача"),
        new("InformationRegister", "InformationRegisters", "РегистрыСведений", "РегистрСведений",
            "<Имя регистра сведений>", _registerFamilies, _registerComposition, "регистра сведений",
            "Регистры сведений", "Регистр сведений"),
        new("AccumulationRegister", "AccumulationRegisters", "РегистрыНакопления", "РегистрНакопления",
            "<Имя регистра накопления>", _registerFamilies, _registerComposition, "регистра накопления",
            "Регистры накопления", "Регистр накопления"),
        // HTTP-сервис — объект конфигурации без типов языка: в BSL нет коллекции
        // «HTTPСервисы», модуль сервиса вызывается платформой по URL. Вид нужен,
        // чтобы сервис можно было объявить во вкладе (и увидеть в `metadata list`
        // и в панели «Проект»), а не ради новых типов.
        new("HTTPService", "HTTPServices", "HTTPСервисы", "HTTPСервис",
            "<Имя HTTP-сервиса>", _noFamilies, _urlTemplateComposition, "HTTP-сервиса",
            "HTTP-сервисы", "HTTP-сервис"),

    };

    /// <summary>
    /// Порядок вида в дереве метаданных (индекс в <see cref="All"/>): как в
    /// Конфигураторе — константы и справочники выше регистров. Неизвестный вид
    /// (не из таблицы) — в конце.
    /// </summary>
    public static int OrderOf(string kind)
    {
        for (var i = 0; i < All.Count; i++)
            if (All[i].Kind.Equals(kind, StringComparison.OrdinalIgnoreCase)) return i;
        return All.Count;
    }

    /// <summary>Префиксы всех платформенных типов вида (<c>СправочникСсылка</c>, <c>ОбработкаМенеджер</c>, ...).</summary>
    public IEnumerable<string> TypePrefixes => FamilySuffixes.Select(s => Prefix + s);

    /// <summary>Бывает ли у вида такой элемент состава (<see cref="Members"/>).</summary>
    public bool Has(MetadataMemberKind member) => Members.Contains(member);

    /// <summary>У вида бывают реквизиты (<c>ChildObjects/Attribute</c>).</summary>
    public bool HasAttributes => Has(MetadataMemberKind.Attribute);

    /// <summary>
    /// У вида бывают табличные части (<c>СправочникТабличнаяЧасть.X.Y</c>). У регистров
    /// их не бывает: их состав — измерения, ресурсы и реквизиты.
    /// </summary>
    public bool HasTabularSections => Has(MetadataMemberKind.TabularSection);

    /// <summary>У вида бывают измерения регистра (<c>ChildObjects/Dimension</c>).</summary>
    public bool HasDimensions => Has(MetadataMemberKind.Dimension);

    /// <summary>У вида бывают ресурсы регистра (<c>ChildObjects/Resource</c>).</summary>
    public bool HasResources => Has(MetadataMemberKind.Resource);

    /// <summary>Состав вида — значения перечисления (<c>ChildObjects/EnumValue</c>).</summary>
    public bool HasEnumValues => Has(MetadataMemberKind.EnumValue);

    /// <summary>
    /// Вид-«объект-значение»: у него не реквизиты, а тип значения
    /// (<c>Properties/Type</c>) — константа, параметр сеанса.
    /// </summary>
    public bool HasValueType => Has(MetadataMemberKind.ValueType);

    /// <summary>У вида бывают шаблоны URL HTTP-сервиса (<c>ChildObjects/URLTemplate</c>).</summary>
    public bool HasUrlTemplates => Has(MetadataMemberKind.UrlTemplate);

    /// <summary>Состав вида строкой для человека: «реквизиты, измерения, ресурсы».</summary>
    public string Composition => MetadataMembers.Describe(Members);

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
    ///
    /// Понимает и kebab-case (<c>information-register</c>, <c>session-parameter</c>,
    /// <c>http-service</c>) — так виды записаны в плане команд
    /// (<c>docs/design/drafts/package-metadata.md</c> §10.2): дефисы и подчёркивания
    /// в имени вида не значимы.
    /// </summary>
    public static MetadataKind? ByConfigPathSegment(string segment)
    {
        if (string.IsNullOrWhiteSpace(segment)) return null;
        var trimmed = segment.Trim();
        var direct = ByKind(trimmed) ?? ByRoot(trimmed)
            ?? All.FirstOrDefault(k => k.Prefix.Equals(trimmed, StringComparison.OrdinalIgnoreCase));
        if (direct is not null) return direct;

        var compact = trimmed.Replace("-", string.Empty).Replace("_", string.Empty);
        if (compact.Length == 0) return null;
        return All.FirstOrDefault(
            k => k.Kind.Equals(compact, StringComparison.OrdinalIgnoreCase));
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
