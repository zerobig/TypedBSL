using System.Collections.Concurrent;
using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Metadata;

public sealed record MetadataAttribute(string Name, Type Type);

public sealed record MetadataTabularSection(
    string Name,
    IReadOnlyList<MetadataAttribute> Columns);

/// <summary>
/// Метод шаблона URL HTTP-сервиса (<c>URLTemplate/ChildObjects/Method</c>):
/// имя, HTTP-метод (<c>GET</c>, <c>POST</c>, …) и обработчик — имя метода
/// модуля сервиса, который платформа вызывает по URL.
/// </summary>
public sealed record MetadataUrlMethod(string Name, string HttpMethod, string Handler);

/// <summary>
/// Шаблон URL HTTP-сервиса (<c>ChildObjects/URLTemplate</c>): имя, шаблон
/// (<c>Properties/Template</c>, например <c>/package/{name}</c>) и его методы.
/// </summary>
public sealed record MetadataUrlTemplate(
    string Name,
    string Template,
    IReadOnlyList<MetadataUrlMethod> Methods);

/// <param name="Uuid">
/// <c>uuid</c> объекта из файла выгрузки Designer (PKG-7b). Нужен, чтобы при
/// слиянии вкладов отличать «тот же объект» от «чужое имя»: потребитель уже мог
/// загрузить прошлую сборку пакета в Конфигуратор и выгрузить обратно — тогда
/// (вид, имя) совпадает и uuid тот же. <c>null</c> — uuid в XML не указан
/// (рукописная выгрузка, вклад без него): объект считается другим.
/// </param>
/// <param name="File">
/// Файл объекта относительно корня выгрузки/вклада, POSIX-вид
/// (<c>Catalogs/Справочник.ЗдНастройки.xml</c>). Нужен тем, кто показывает
/// состав вклада (<c>typedbsl metadata list</c>, панель «Проект» в VS Code):
/// откуда объект и что открыть. <c>null</c> — путь неизвестен (объект собран
/// вручную, не из файла).
/// </param>
/// <param name="ValueType">
/// Тип значения объекта-значения (<c>Constant</c>, <c>SessionParameter</c>) из
/// <c>Properties/Type</c>. <c>null</c> — вид не объект-значение либо тип в XML
/// не указан («Любое»).
/// </param>
/// <param name="UrlTemplates">
/// Шаблоны URL HTTP-сервиса (<c>ChildObjects/URLTemplate</c>) с их методами.
/// <c>null</c> — вид не HTTP-сервис либо шаблонов нет.
/// </param>
public sealed record MetadataEntity(
    string Kind,
    string Name,
    IReadOnlyList<MetadataAttribute> Attributes,
    IReadOnlyList<string> EnumValues,
    IReadOnlyList<MetadataTabularSection>? TabularSections = null,
    IReadOnlyList<MetadataAttribute>? Dimensions = null,
    IReadOnlyList<MetadataAttribute>? Resources = null,
    string? Uuid = null,
    string? File = null,
    Type? ValueType = null,
    IReadOnlyList<MetadataUrlTemplate>? UrlTemplates = null)
{
    public IReadOnlyList<MetadataTabularSection> TabularSectionsOrEmpty
        => TabularSections ?? Array.Empty<MetadataTabularSection>();

    public IReadOnlyList<MetadataAttribute> DimensionsOrEmpty
        => Dimensions ?? Array.Empty<MetadataAttribute>();

    public IReadOnlyList<MetadataAttribute> ResourcesOrEmpty
        => Resources ?? Array.Empty<MetadataAttribute>();

    public IReadOnlyList<MetadataUrlTemplate> UrlTemplatesOrEmpty
        => UrlTemplates ?? Array.Empty<MetadataUrlTemplate>();
}

/// <summary>
/// Индекс метаданных из выгрузки конфигурации: Designer (Configuration.xml + папки видов
/// Catalogs, Documents, Enums, ..., DataProcessors, Reports — см. <see cref="MetadataKind"/>)
/// или EDT (<see cref="MetadataEdtLoader"/>, P5-21) — индекс у обоих форматов один.
/// Хранит реквизиты и значения перечислений. Используется для обогащения
/// wildcard-PlatformType из <see cref="Platform.PlatformTypeFactory"/>.
///
/// Без метаданных wildcard PlatformType имеет HasUnknownFields: true (любое поле
/// разрешено). С метаданными — HasUnknownFields: false (typos дают Error).
/// </summary>
public sealed class MetadataIndex
{
    private readonly Dictionary<string, MetadataEntity> _byKindName = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, PlatformType> _enrichedCache = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Определяемые типы: имя → список строковых имён подтипов (union).</summary>
    private readonly Dictionary<string, IReadOnlyList<string>> _definedTypes =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Имена объектов конфигурации по виду (<c>CommonPicture</c>, <c>StyleItem</c>) —
    /// из <c>Configuration.xml → ChildObjects</c>. Собственных файлов метаданных у них нет,
    /// а нужны они как имена значений «библиотек значений» глобального контекста:
    /// общие картинки → <c>БиблиотекаКартинок</c>, элементы стиля → <c>ЦветаСтиля</c>,
    /// <c>ШрифтыСтиля</c>, <c>РамкиСтиля</c>.
    /// </summary>
    private readonly Dictionary<string, HashSet<string>> _configurationNames =
        new(StringComparer.OrdinalIgnoreCase);

    public IReadOnlyDictionary<string, MetadataEntity> Entities => _byKindName;

    public void Add(MetadataEntity entity)
        => _byKindName[$"{entity.Kind}.{entity.Name}"] = entity;

    public IReadOnlyCollection<string> GetCatalogNames() => GetNames("Catalog");
    public IReadOnlyCollection<string> GetDocumentNames() => GetNames("Document");
    public IReadOnlyCollection<string> GetEnumNames() => GetNames("Enum");

    /// <summary>
    /// P2-16c: имена объектов конфигурации данного вида (<c>Catalog</c>, <c>Document</c>, ...) —
    /// для completion <c>Метаданные.Справочники.|</c>. Пусто — таких объектов нет.
    /// </summary>
    public IReadOnlyCollection<string> GetEntityNames(string kind) => GetNames(kind);

    /// <summary>
    /// P2-16c: есть ли в выгрузке объект данного вида с таким именем
    /// (<c>HasEntity("Catalog", "Номенклатура")</c>) — проверка имени в
    /// <c>Метаданные.Справочники.Номенклатура</c>.
    /// </summary>
    public bool HasEntity(string kind, string name)
        => _byKindName.ContainsKey($"{kind}.{name}");

    /// <summary>Регистрирует имя объекта конфигурации (<c>CommonPicture</c>, <c>StyleItem</c>).</summary>
    public void AddConfigurationName(string kind, string name)
    {
        if (string.IsNullOrWhiteSpace(kind) || string.IsNullOrWhiteSpace(name)) return;
        if (!_configurationNames.TryGetValue(kind, out var set))
            _configurationNames[kind] = set =
                new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        set.Add(name);
    }

    /// <summary>
    /// Имена объектов конфигурации данного вида. Пусто — таких объектов в конфигурации
    /// нет либо <c>Configuration.xml</c> не разобран.
    /// </summary>
    public IReadOnlyCollection<string> GetConfigurationNames(string kind)
        => _configurationNames.TryGetValue(kind, out var set)
            ? (IReadOnlyCollection<string>)set.ToArray()
            : Array.Empty<string>();

    /// <summary>Имена определяемых типов (для completion <c>ОпределяемыйТип.</c>).</summary>
    public IReadOnlyCollection<string> GetDefinedTypeNames() => _definedTypes.Keys.ToArray();

    /// <summary>Регистрирует определяемый тип (имя + подтипы).</summary>
    public void AddDefinedType(string name, IReadOnlyList<string> subtypes)
        => _definedTypes[name] = subtypes;

    /// <summary>
    /// Резолвит определяемый тип в union подтипов. Принимает как qualified
    /// <c>ОпределяемыйТип.X</c>, так и голое <c>X</c>. <c>null</c> — имя не
    /// является определяемым типом (или не найден в метаданных).
    ///
    /// Вложенные <c>ОпределяемыйТип.Y</c> разворачиваются рекурсивно; циклы
    /// разрываются (повторное имя резолвится в <see cref="NamedType"/>, чтобы
    /// не зациклиться).
    /// </summary>
    public Type? ResolveDefinedType(string qualifiedName)
    {
        var name = qualifiedName;
        var dot = qualifiedName.IndexOf('.');
        if (dot >= 0)
        {
            if (!qualifiedName[..dot].Equals("ОпределяемыйТип", StringComparison.OrdinalIgnoreCase))
                return null;
            name = qualifiedName[(dot + 1)..];
        }
        return ResolveDefinedTypeCore(name, new HashSet<string>(StringComparer.OrdinalIgnoreCase));
    }

    private Type? ResolveDefinedTypeCore(string name, HashSet<string> visiting)
    {
        if (!_definedTypes.TryGetValue(name, out var subtypes)) return null;
        if (!visiting.Add(name)) return new NamedType($"ОпределяемыйТип.{name}");

        var alts = new List<Type>();
        foreach (var sub in subtypes)
        {
            if (sub.StartsWith("ОпределяемыйТип.", StringComparison.OrdinalIgnoreCase))
            {
                var inner = sub["ОпределяемыйТип.".Length..];
                alts.Add(ResolveDefinedTypeCore(inner, visiting) ?? new NamedType(sub));
            }
            else
            {
                alts.Add(MetadataTypeMapper.MapTypeName(sub));
            }
        }
        visiting.Remove(name);
        if (alts.Count == 0) return null;   // пустой defined type — не резолвим
        return UnionType.Normalize(alts);
    }

    private IReadOnlyCollection<string> GetNames(string kind)
        => _byKindName.Values
            .Where(e => e.Kind.Equals(kind, StringComparison.OrdinalIgnoreCase))
            .Select(e => e.Name)
            .ToList();

    /// <summary>
    /// Обогащает wildcard-PlatformType (СправочникСсылка.X и т.п.) реквизитами
    /// из метаданных. <c>null</c> — тип не платформенный или X не в метаданных.
    ///
    /// <see cref="PlatformType.HasUnknownFields"/> = false после обогащения
    /// (полный список реквизитов известен). Typos в именах полей → Error.
    /// </summary>
    public PlatformType? Enrich(string qualifiedName, PlatformType wildcard)
    {
        if (_enrichedCache.TryGetValue(qualifiedName, out var cached)) return cached;

        var dot = qualifiedName.IndexOf('.');
        if (dot <= 0) return null;
        var prefix = qualifiedName[..dot];
        var entityName = qualifiedName[(dot + 1)..];

        // P2-12c: регистры — НаборЗаписей (D+R+A) и КлючЗаписи (D).
        // КлючЗаписи — Dimensions + стандартные Period/Recorder если есть.
        // НаборЗаписей — Dimensions + Resources + Attributes + стандартные
        // Period/Recorder/Active/LineNumber.
        // Остальные (Менеджер, Выборка, Список) — оставляем wildcard из PlatformTypeFactory.
        if (IsRegisterRecordSet(prefix) || IsRegisterRecordKey(prefix))
        {
            var (regKind, isKey) = ParseRegisterPrefix(prefix, entityName);
            if (regKind is null) return null;

            // entityName для record-типов = "X" (без .Товары).
            if (!_byKindName.TryGetValue($"{regKind}.{entityName}", out var reg)) return null;

            var fields = new List<RecordField>();

            // Стандартные поля набора записей.
            // Периодичность: у AccumulationRegister Period всегда; у InformationRegister
            // зависит от InformationRegisterPeriodicity — не парсим в MVP, HasUnknownFields = true
            // для всего, что не знаем.
            // Для КлючЗаписи — Period (если есть) + Dimensions.

            // Dimensions (всегда).
            foreach (var d in reg.DimensionsOrEmpty)
                fields.Add(new RecordField(d.Name, d.Type));

            if (!isKey)
            {
                // Resources + Attributes (только для НаборЗаписей).
                foreach (var r in reg.ResourcesOrEmpty)
                    fields.Add(new RecordField(r.Name, r.Type));
                foreach (var a in reg.Attributes)
                    fields.Add(new RecordField(a.Name, a.Type));
            }

            // HasUnknownFields: true — стандартные поля (Period, Recorder, Active,
            // LineNumber) не парсим, они могут быть. Typos не ловятся, но и ложных
            // ошибок нет. MVP.
            var rgResult = wildcard with
            {
                Fields = fields,
                HasUnknownFields = true,
            };
            _enrichedCache[qualifiedName] = rgResult;
            return rgResult;
        }

        // P2-12c: менеджер регистра — база из PlatformTypeRegistry +
        // entity-specific создатели. PlatformTypeRegistry.Load уже завершён
        // к моменту Enrich (вызывается из SemanticAnalyzer после Load),
        // рекурсии нет.
        if (prefix is "РегистрСведенийМенеджер" or "РегистрНакопленияМенеджер")
        {
            var regKind = prefix == "РегистрСведенийМенеджер" ? "РегистрСведений" : "РегистрНакопления";
            if (!_byKindName.TryGetValue($"{regKind}.{entityName}", out _)) return null;

            var methods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);
            var fields = new List<RecordField>();

            if (PlatformTypeRegistry.TryGet($"{regKind}Менеджер", out var baseType))
            {
                foreach (var (name, m) in baseType.Methods)
                    methods[name] = m.Type;
                foreach (var (name, t) in baseType.Properties)
                    fields.Add(new RecordField(name, TypeConversion.FromName(t)));
            }

            // Entity-specific создатели (возвращают NamedType, разворачиваются
            // повторным Enrich через EnrichWithMetadata).
            methods["СоздатьНаборЗаписей"] = new FunctionType(
                Array.Empty<Type>(),
                new NamedType($"{regKind}НаборЗаписей.{entityName}"));
            methods["СоздатьКлючЗаписи"] = new FunctionType(
                Array.Empty<Type>(),
                new NamedType($"{regKind}КлючЗаписи.{entityName}"));

            var regResult = new PlatformType(
                $"{prefix}.{entityName}",
                fields,
                methods,
                HasUnknownFields: true);
            _enrichedCache[qualifiedName] = regResult;
            return regResult;
        }

        // ПеречислениеМенеджер.X — значения как fields.
        if (prefix.Equals("ПеречислениеМенеджер", StringComparison.OrdinalIgnoreCase))
        {
            if (!_byKindName.TryGetValue($"Enum.{entityName}", out var enumEntity))
                return null;
            var enumFields = enumEntity.EnumValues
                .Select(v => new RecordField(v, new NamedType($"ПеречислениеСсылка.{entityName}")))
                .ToList();
            var enumEnriched = wildcard with
            {
                Fields = enumFields,
                HasUnknownFields = false,
            };
            _enrichedCache[qualifiedName] = enumEnriched;
            return enumEnriched;
        }

        // Менеджеры (СправочникМенеджер, ДокументМенеджер) — только методы.
        // ПеречислениеСсылка — только Ссылка+Представление (wildcard).
        // Не обогащаем.

        // ТЧ: "<Вид>ТабличнаяЧасть.X.Y" — fields из metadata.TS[Y].Columns.
        // Вид и префикс — из таблицы MetadataKind, поэтому ТЧ работают для всех
        // видов, у которых они бывают (справочник, документ, обработка, отчет, ...).
        if (MetadataKind.ByTabularSectionPrefix(prefix) is { } tsKind)
        {
            var lastDot = entityName.LastIndexOf('.');
            if (lastDot <= 0) return null;
            var ownerName = entityName[..lastDot];
            var tsName = entityName[(lastDot + 1)..];
            if (!_byKindName.TryGetValue($"{tsKind.Kind}.{ownerName}", out var owner)) return null;
            var ts = owner.TabularSectionsOrEmpty.FirstOrDefault(
                t => t.Name.Equals(tsName, StringComparison.OrdinalIgnoreCase));
            if (ts is null) return null;

            var tsFields = ts.Columns
                .Select(c => new RecordField(c.Name, c.Type))
                .ToList();
            var tsResult = wildcard with { Fields = tsFields, HasUnknownFields = false };
            _enrichedCache[qualifiedName] = tsResult;
            return tsResult;
        }

        // Объект/Ссылка/Выборка вида: реквизиты + табличные части (inline TableType).
        // Вид без реквизитов (перечисление) обогащать нечем — его значения разбирает
        // ветка ПеречислениеМенеджер выше. Менеджеры остаются wildcard из
        // PlatformTypeFactory.
        if (MetadataKind.ByTypePrefix(prefix, out var family) is not { } kind
            || !kind.HasAttributes
            || family is not ("Объект" or "Ссылка" or "Выборка"))
            return null;

        if (!_byKindName.TryGetValue($"{kind.Kind}.{entityName}", out var entity)) return null;

        var merged = new List<RecordField>(wildcard.Fields);
        foreach (var attr in entity.Attributes)
        {
            if (merged.Any(f => f.Name.Equals(attr.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            merged.Add(new RecordField(attr.Name, attr.Type));
        }

        // P2-12b: ТЧ как inline TableType в Fields объекта — и ссылки/выборки тоже
        // (`Ссылка.X.Товары` на сервере это неявный запрос с тем же TableType; на клиенте
        // runtime error, но это ограничение контекста исполнения, а не типов).
        // RowType — стандартное НомерСтроки + колонки ТЧ.
        foreach (var ts in entity.TabularSectionsOrEmpty)
        {
            if (merged.Any(f => f.Name.Equals(ts.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            var tsType = BuildTabularSectionType(kind.Prefix, entityName, ts);
            merged.Add(new RecordField(ts.Name, tsType));
        }

        var result = wildcard with
        {
            Fields = merged,
            HasUnknownFields = false,
        };
        _enrichedCache[qualifiedName] = result;
        return result;
    }

    private static bool IsRegisterRecordSet(string prefix)
    => prefix.Equals("РегистрСведенийНаборЗаписей", StringComparison.OrdinalIgnoreCase)
    || prefix.Equals("РегистрНакопленияНаборЗаписей", StringComparison.OrdinalIgnoreCase);

    private static bool IsRegisterRecordKey(string prefix)
        => prefix.Equals("РегистрСведенийКлючЗаписи", StringComparison.OrdinalIgnoreCase)
        || prefix.Equals("РегистрНакопленияКлючЗаписи", StringComparison.OrdinalIgnoreCase);

    private static (string? Kind, bool IsKey) ParseRegisterPrefix(string prefix, string entityName)
    {
        var isKey = prefix.EndsWith("КлючЗаписи", StringComparison.OrdinalIgnoreCase);
        var isSet = prefix.EndsWith("НаборЗаписей", StringComparison.OrdinalIgnoreCase);
        if (!isKey && !isSet) return (null, false);

        var kind = prefix.StartsWith("РегистрСведений", StringComparison.OrdinalIgnoreCase)
            ? "InformationRegister"
            : "AccumulationRegister";
        return (kind, isKey);
    }

    /// <summary>
    /// P2-12b: TableType + RowType для табличной части.
    /// <paramref name="kindPrefix"/> — "Документ" / "Справочник" (для имён).
    /// RowType.Name = "ДокументТабличнаяЧастьСтрока.X.TS" (стандарт 1С).
    /// TableType.Name = "ДокументТабличнаяЧасть.X.TS".
    /// </summary>
    private static TableType BuildTabularSectionType(
        string kindPrefix, string entityName, MetadataTabularSection ts)
    {
        var tsColumns = ts.Columns
            .Select(c => new RecordField(c.Name, c.Type))
            .ToList();

        // Стандартное поле строки (НомерСтроки) — из справочника ТЧ.
        var rowFields = new List<RecordField>(
            TabularSectionSpec.GetRowStandardFields());
        rowFields.AddRange(tsColumns);

        var rowType = new PlatformType(
            $"{kindPrefix}ТабличнаяЧастьСтрока.{entityName}.{ts.Name}",
            rowFields,
            new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase),
            HasUnknownFields: false);

        // Стандартные методы ТЧ (Добавить, Количество, ...) — из справочника ТЧ.
        var tsMethods = TabularSectionSpec.GetMethods(rowType);

        return new TableType(
            $"{kindPrefix}ТабличнаяЧасть.{entityName}.{ts.Name}",
            tsColumns,
            tsMethods,
            rowType);
    }
}
