using System.Collections.Concurrent;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Metadata;

namespace TypedBsl.Compiler.Semantics.Platform;

/// <summary>
/// Кэш платформенных типов 1С: <c>СправочникМенеджер.X</c>, <c>СправочникСсылка.X</c>,
/// <c>СправочникОбъект.X</c>, <c>СправочникВыборка.X</c>, <c>ДокументМенеджер.X</c>,
/// <c>ПеречислениеМенеджер.X</c> и др.
///
/// Строится **без метаданных** по конвенции 1С: <c>Справочники.X.НайтиПоКоду()</c>
/// → <c>СправочникСсылка.X | Неопределено</c>, <c>СправочникСсылка.X.Наименование</c>
/// → <c>Строка</c>. Пользовательские реквизиты и табличные части не известны —
/// это metadata-задача (P2-12).
///
/// Кэш — <see cref="ConcurrentDictionary{TKey,TValue}"/>. Для одного X
/// возвращается **один и тот же instance** <see cref="PlatformType"/> — это
/// критично для record-equality в <c>IsCompatible</c> (PlatformType использует
/// ref-equality на словарях полей/методов). Все cross-references внутри
/// платформенных типов — <c>NamedType</c> (без рекурсии в кэше),
/// разрешаются при member access через <c>SemanticAnalyzer</c>.
/// </summary>
public static class PlatformTypeFactory
{
    // Корни-коллекции глобального контекста (Справочники, Обработки, ...) и префиксы
    // платформенных типов (СправочникСсылка, ОбработкаМенеджер, ...) выводятся из
    // единой таблицы видов метаданных — см. MetadataKind.All.
    //
    // Корень — это менеджер вида (`Справочники.X` → `СправочникМенеджер.X`), поэтому
    // в набор попадают только виды с семейством «Менеджер»: у HTTP-сервиса и
    // параметра сеанса такого семейства нет (в BSL нет `HTTPСервисы.X`), и
    // придумывать им фиктивный менеджер нельзя.
    private static readonly HashSet<string> _managerRoots = new(
        MetadataKind.All.Where(k => k.HasManagerModule).Select(k => k.Root),
        StringComparer.OrdinalIgnoreCase);

    private static readonly HashSet<string> _refTypePrefixes = new(
        MetadataKind.All.SelectMany(k => k.TypePrefixes), StringComparer.OrdinalIgnoreCase);

    private static readonly ConcurrentDictionary<string, PlatformType> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static bool IsManagerRoot(string name) => _managerRoots.Contains(name);

    /// <summary><c>Справочники</c> → <c>Справочник</c>, <c>Обработки</c> → <c>Обработка</c>.</summary>
    public static string? ManagerRootCategory(string name)
        => MetadataKind.ByRoot(name) is { HasManagerModule: true } kind ? kind.Prefix : null;

    /// <summary><c>Справочники.X</c> → <c>PlatformType("СправочникМенеджер.X", methods)</c>.</summary>
    public static PlatformType? ResolveManager(string rootName, string entityName)
    {
        var category = ManagerRootCategory(rootName);
        if (category is null) return null;
        if (string.IsNullOrEmpty(entityName)) return null;
        if (!char.IsLetter(entityName[0]) && entityName[0] != '_') return null;

        var managerName = $"{category}Менеджер.{entityName}";
        return _cache.GetOrAdd(managerName, _ => BuildManager(category, entityName));
    }

    /// <summary>
    /// P-1/P-15: <c>&lt;Вид&gt;Объект.X</c> — объект 1С, тип неявной переменной
    /// <c>ЭтотОбъект</c> в модуле объекта (<c>ДокументОбъект.Заказ</c>,
    /// <c>СправочникОбъект.Товары</c>). Методы и реквизиты — из platform-types.json
    /// (плейсхолдер вида); пользовательские реквизиты/табличные части — через
    /// <c>HasUnknownFields</c>.
    ///
    /// <c>null</c> — у вида нет семейства <c>Объект</c> (перечисление) либо имя
    /// не годится в имя типа.
    /// </summary>
    public static PlatformType? ResolveObjectType(MetadataKind kind, string entityName)
    {
        if (!IsEntityName(entityName)) return null;
        if (kind.ObjectTypePrefix is not { } prefix) return null;
        return ResolvePlatformType($"{prefix}.{entityName}");
    }

    /// <summary>
    /// P-16: <c>&lt;Вид&gt;Менеджер.X</c> — менеджер 1С, тип, в который вливаются
    /// <c>Экспорт</c>-методы модуля менеджера (<c>СправочникМенеджер.Товары</c>).
    /// Тот же тип, что у <c>Справочники.Товары</c>, — поэтому вызов
    /// <c>Справочники.Товары.МойМетод()</c> типизируется без модуля объекта.
    ///
    /// <c>null</c> — у вида нет менеджера либо имя не годится в имя типа.
    /// </summary>
    public static PlatformType? ResolveManagerType(MetadataKind kind, string entityName)
    {
        if (!IsEntityName(entityName)) return null;
        if (kind.ManagerTypePrefix is not { } prefix) return null;
        return ResolvePlatformType($"{prefix}.{entityName}");
    }

    /// <summary>
    /// P-1 (обратная совместимость v0.8.0-beta): <c>ОбработкаОбъект.X</c>.
    /// Синоним <c>ResolveObjectType(MetadataKind.ByKind("DataProcessor")!, ...)</c>.
    /// </summary>
    public static PlatformType? ResolveDataProcessorObject(string entityName)
        => ResolveObjectType(MetadataKind.ByKind("DataProcessor")!, entityName);

    /// <summary>Годится ли имя сущности в имя платформенного типа (<c>СправочникСсылка.X</c>).</summary>
    private static bool IsEntityName(string entityName)
        => !string.IsNullOrEmpty(entityName)
            && (char.IsLetter(entityName[0]) || entityName[0] == '_');

    /// <summary>
    /// <c>"СправочникСсылка.X"</c> → <c>PlatformType</c>. <c>null</c> — не
    /// <c>&lt;Prefix&gt;.X</c> или prefix не из списка.
    /// </summary>
    public static PlatformType? ResolvePlatformType(string qualifiedName)
    {
        var dot = qualifiedName.IndexOf('.');
        if (dot <= 0 || dot == qualifiedName.Length - 1) return null;

        var prefix = qualifiedName[..dot];
        var rest = qualifiedName[(dot + 1)..];
        if (string.IsNullOrEmpty(rest)) return null;
        if (!IsPlatformPrefix(prefix)) return null;

        // ТЧ: "<Вид>ТабличнаяЧасть.X.Y" — 2 точки, последний сегмент Y. Вид
        // определяется таблицей (MetadataKind), поэтому ТЧ работают для всех видов,
        // у которых они бывают: справочник, документ, обработка, отчет, ...
        if (MetadataKind.ByTabularSectionPrefix(prefix) is { } tsKind)
        {
            var lastDot = rest.LastIndexOf('.');
            if (lastDot <= 0) return null;
            // rest = "X.Y" → entityName = "X", tsName = "Y"
            return _cache.GetOrAdd(qualifiedName, _ =>
                BuildTabularSection(tsKind, rest[..lastDot], rest[(lastDot + 1)..]));
        }

        // Обычный: "СправочникСсылка.X" — 1 точка.
        return _cache.GetOrAdd(qualifiedName, _ => BuildPlatformType(prefix, rest));
    }

    public static bool IsPlatformRefType(string name)
    {
        var dot = name.IndexOf('.');
        return dot > 0 && IsPlatformPrefix(name[..dot]);
    }

    /// <summary>
    /// <c>СправочникМенеджер.X</c> iterable → <c>СправочникСсылка.X</c> — и так же для
    /// всех видов, у которых менеджер перечисляет ссылки (семейство <c>Ссылка</c>).
    /// </summary>
    public static Type? ElementTypeOfManager(string managerName)
    {
        var dot = managerName.IndexOf('.');
        if (dot <= 0) return null;
        var managerPrefix = managerName[..dot];
        if (MetadataKind.ByTypePrefix(managerPrefix, out var family) is not { } kind
            || family != "Менеджер"
            || !kind.FamilySuffixes.Contains("Ссылка"))
            return null;
        return ResolvePlatformType($"{kind.Prefix}Ссылка.{managerName[(dot + 1)..]}");
    }

    /// <summary>Платформенный ли префикс: тип вида (<c>СправочникСсылка</c>) или его ТЧ.</summary>
    private static bool IsPlatformPrefix(string prefix)
        => _refTypePrefixes.Contains(prefix)
            || MetadataKind.ByTabularSectionPrefix(prefix) is not null;

    // ───────────── builders ─────────────

    private static PlatformType BuildManager(string category, string entityName)
        => BuildFromRegistry($"{category}Менеджер", entityName);

    private static PlatformType BuildPlatformType(string prefix, string entityName)
        => BuildFromRegistry(prefix, entityName);

    private static PlatformType EmptyPlatform(string name)
        => new(name, Array.Empty<RecordField>(),
            new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase),
            HasUnknownFields: true);

    // ───────────── специализация из справочника (platform-types.json) ─────────────

    /// <summary>
    /// Методы, возвращающие в 1С «пустую ссылку» (а не Неопределено) —
    /// в системе типов это <c>T | Неопределено</c>. В схеме v3 эти методы уже
    /// приходят с union'ом (<c>СправочникСсылка.X | Неопределено</c>), список —
    /// страховка для остальных: дописываем «Неопределено», если его нет.
    /// </summary>
    private static readonly HashSet<string> NullableReturnMethods =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "НайтиПоКоду", "НайтиПоНаименованию", "НайтиПоРеквизиту", "НайтиПоНомеру",
            "ПолучитьОбъект",
        };

    /// <summary>
    /// Специализирует шаблонный контекст (<c>СправочникСсылка.&lt;Имя справочника&gt;</c>)
    /// под сущность <c>X</c>: плейсхолдер берётся из имени контекста (в реестре
    /// шаблон лежит под базой имени), члены уже без префиксов.
    /// </summary>
    private static PlatformType BuildFromRegistry(string baseTypeName, string entityName)
    {
        var fullName = $"{baseTypeName}.{entityName}";
        if (!PlatformTypeRegistry.TryGet(baseTypeName, out var info) || info.Placeholder is null)
            return EmptyPlatform(fullName);

        var placeholder = info.Placeholder;
        var fields = SpecializeProperties(info, entityName, placeholder);
        var (methods, methodInfo) = SpecializeMethods(info, entityName, placeholder);
        return new PlatformType(fullName, fields, methods, HasUnknownFields: true, MethodInfo: methodInfo);
    }

    private static List<RecordField> SpecializeProperties(
        PlatformTypeInfo info, string entityName, string placeholder)
    {
        var fields = new List<RecordField>();
        foreach (var (key, typeName) in info.Properties)
        {
            // Wildcard-ключи (<Имя реквизита>, <Имя предопределенного элемента>, ...) — пропускаем.
            if (key.Length == 0 || key.Contains('<')) continue;
            fields.Add(new RecordField(
                key,
                ResolveSpecializedType(SpecializeTypeName(typeName, entityName, placeholder))));
        }
        return fields;
    }

    private static (Dictionary<string, FunctionType> Methods, Dictionary<string, PlatformMethod> MethodInfo)
        SpecializeMethods(PlatformTypeInfo info, string entityName, string placeholder)
    {
        var methods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);
        var methodInfo = new Dictionary<string, PlatformMethod>(StringComparer.OrdinalIgnoreCase);
        foreach (var (fullMethodName, method) in info.Methods)
        {
            var shortName = fullMethodName;
            if (shortName.Length == 0 || shortName.Contains('<')) continue;

            var ps = method.Params
                .Select(p =>
                {
                    var tn = SpecializeTypeName(p.TypeName, entityName, placeholder);
                    return p with { TypeName = tn, Type = ResolveSpecializedType(tn) };
                })
                .ToArray();
            var retName = SpecializeTypeName(method.ReturnTypeName, entityName, placeholder);
            if (NullableReturnMethods.Contains(shortName) && !retName.Contains('|'))
                retName += " | Неопределено";

            var retType = ResolveSpecializedType(retName);
            var fnType = new FunctionType(
                ps.Select(p => p.Type).ToArray(), retType,
                PlatformParameters.CountTrailingOptional(ps));
            methods[shortName] = fnType;
            methodInfo[shortName] = new PlatformMethod(
                shortName, method.NameEn, fnType, ps, retName, retType,
                BuildSignature(shortName, ps, retName))
            {
                Signatures = SpecializeSignatures(method.Signatures, shortName, entityName, placeholder, retName),
            };
        }
        return (methods, methodInfo);
    }

    /// <summary>
    /// Варианты перегруженной сигнатуры (P2-7h) с подставленной сущностью:
    /// <c>СправочникМенеджер.&lt;Имя справочника&gt;</c> → <c>СправочникМенеджер.Товары</c>.
    /// </summary>
    private static IReadOnlyList<PlatformSignature> SpecializeSignatures(
        IReadOnlyList<PlatformSignature> source, string shortName,
        string entityName, string placeholder, string retName)
    {
        if (source.Count == 0) return Array.Empty<PlatformSignature>();

        var result = new List<PlatformSignature>(source.Count);
        foreach (var sig in source)
        {
            var ps = sig.Params
                .Select(p =>
                {
                    var tn = SpecializeTypeName(p.TypeName, entityName, placeholder);
                    return p with { TypeName = tn, Type = ResolveSpecializedType(tn) };
                })
                .ToArray();
            result.Add(new PlatformSignature(
                sig.Name, ps, BuildSignature(shortName, ps, retName)));
        }
        return result;
    }

    private static string BuildSignature(
        string name, IReadOnlyList<PlatformParameter> ps, string returnTypeName)
    {
        var parts = ps
            .Where(p => !p.IsVariadic)
            .Select(p =>
            {
                var s = $"{p.Name}: {p.TypeName}";
                if (p.IsOptional)
                    s += " = " + (p.Default ?? "Неопределено");
                return s;
            });
        return $"{name}({string.Join(", ", parts)}): {returnTypeName}";
    }

    /// <summary>
    /// Заменяет плейсхолдер сущности (<c>&lt;Имя справочника&gt;</c>) на конкретное
    /// имя: <c>СправочникСсылка.&lt;Имя справочника&gt;</c> → <c>СправочникСсылка.X</c>.
    /// </summary>
    private static string SpecializeTypeName(string typeName, string entityName, string placeholder)
        => typeName.Replace(placeholder, entityName);

    /// <summary>
    /// Резолвит специализированное имя типа. Self-refs (<c>СправочникСсылка.X</c>)
    /// → <see cref="NamedType"/> (лениво, без рекурсии в кэш фабрики); примитивы и
    /// union — через <see cref="TypeConversion.FromName"/>.
    /// </summary>
    private static Type ResolveSpecializedType(string specializedTypeName)
    {
        if (specializedTypeName.Contains('|'))
        {
            var parts = specializedTypeName.Split('|')
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .Select(ResolveSpecializedType)
                .ToArray();
            return parts.Length == 0 ? Type.Unknown : UnionType.Normalize(parts);
        }

        var dot = specializedTypeName.IndexOf('.');
        if (dot > 0 && IsPlatformPrefix(specializedTypeName[..dot]))
            return new NamedType(specializedTypeName);

        return TypeConversion.FromName(specializedTypeName);
    }

    // ───────────── helpers ─────────────

    private static PlatformType BuildTabularSection(
        MetadataKind kind, string entityName, string tsName)
    {
        // Стандартные методы табличной части — из справочника (platform-overrides.json).
        // Колонки (Fields) — из metadata (P2-12b, MetadataIndex.Enrich); без metadata — wildcard.
        var rowType = new NamedType($"{kind.Prefix}ТабличнаяЧастьСтрока.{entityName}.{tsName}");

        var methods = TabularSectionSpec.GetMethods(rowType);

        return new PlatformType($"{kind.Prefix}ТабличнаяЧасть.{entityName}.{tsName}",
            Array.Empty<RecordField>(), methods, HasUnknownFields: true);
    }

}
