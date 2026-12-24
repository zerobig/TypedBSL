using System.Collections.Concurrent;
using TypedBsl.Compiler.Semantics.Analysis;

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
    private static readonly HashSet<string> _managerRoots = new(StringComparer.OrdinalIgnoreCase)
    {
        "Справочники", "Документы", "Перечисления",
        "ПланыСчетов", "ПланыВидовХарактеристик",
        "РегистрыСведений", "РегистрыНакопления",
        "БизнесПроцессы", "Задачи",
    };

    private static readonly string[] _refTypePrefixes =
    {
        "СправочникСсылка", "СправочникОбъект", "СправочникМенеджер", "СправочникВыборка",
        "ДокументСсылка", "ДокументОбъект", "ДокументМенеджер", "ДокументВыборка",
        "ПеречислениеСсылка", "ПеречислениеМенеджер",
        "ПланСчетовСсылка", "ПланСчетовОбъект", "ПланСчетовМенеджер",
        "ПланВидовХарактеристикСсылка", "ПланВидовХарактеристикОбъект", "ПланВидовХарактеристикМенеджер",
        "РегистрСведенийМенеджер", "РегистрСведенийНаборЗаписей", "РегистрСведенийКлючЗаписи",
        "РегистрНакопленияМенеджер", "РегистрНакопленияНаборЗаписей", "РегистрНакопленияКлючЗаписи",
        "ОбработкаОбъект",
        "БизнесПроцессСсылка", "БизнесПроцессОбъект", "БизнесПроцессМенеджер",
        "ЗадачаСсылка", "ЗадачаОбъект", "ЗадачаМенеджер",
    };

    private static readonly ConcurrentDictionary<string, PlatformType> _cache =
        new(StringComparer.OrdinalIgnoreCase);

    public static bool IsManagerRoot(string name) => _managerRoots.Contains(name);

    public static string? ManagerRootCategory(string name) => name.ToLowerInvariant() switch
    {
        "справочники" => "Справочник",
        "документы" => "Документ",
        "перечисления" => "Перечисление",
        "планысчетов" => "ПланСчетов",
        "планывидовхарактеристик" => "ПланВидовХарактеристик",
        "регистрысведений" => "РегистрСведений",
        "регистрынакопления" => "РегистрНакопления",
        "бизнеспроцессы" => "БизнесПроцесс",
        "задачи" => "Задача",
        _ => null,
    };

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
    /// P-1: <c>ОбработкаОбъект.X</c> — объект обработки, тип неявной переменной
    /// <c>ЭтотОбъект</c> в модуле объекта. Методы и реквизиты — из
    /// platform-types.json (плейсхолдер <c>&lt;Имя обработки&gt;</c>);
    /// пользовательские реквизиты/табличные части — через <c>HasUnknownFields</c>.
    /// </summary>
    public static PlatformType? ResolveDataProcessorObject(string entityName)
    {
        if (string.IsNullOrEmpty(entityName)) return null;
        if (!char.IsLetter(entityName[0]) && entityName[0] != '_') return null;
        return ResolvePlatformType($"ОбработкаОбъект.{entityName}");
    }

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

        // ТЧ: "ДокументТабличнаяЧасть.X.Y" — 2 точки, последний сегмент Y.
        if (prefix is "ДокументТабличнаяЧасть" or "СправочникТабличнаяЧасть")
        {
            var lastDot = rest.LastIndexOf('.');
            if (lastDot <= 0) return null;
            // rest = "X.Y" → entityName = "X", tsName = "Y"
            return _cache.GetOrAdd(qualifiedName, _ =>
                BuildTabularSection(prefix, rest[..lastDot], rest[(lastDot + 1)..]));
        }

        // Обычный: "СправочникСсылка.X" — 1 точка.
        return _cache.GetOrAdd(qualifiedName, _ => BuildPlatformType(prefix, rest));
    }

    public static bool IsPlatformRefType(string name)
    {
        var dot = name.IndexOf('.');
        return dot > 0 && IsPlatformPrefix(name[..dot]);
    }

    /// <summary><c>СправочникМенеджер.X</c> iterable → <c>СправочникСсылка.X</c>.</summary>
    public static Type? ElementTypeOfManager(string managerName)
    {
        var dot = managerName.IndexOf('.');
        if (dot <= 0) return null;
        var refPrefix = managerName[..dot] switch
        {
            "СправочникМенеджер" => "СправочникСсылка",
            "ДокументМенеджер" => "ДокументСсылка",
            "ПеречислениеМенеджер" => "ПеречислениеСсылка",
            _ => null,
        };
        if (refPrefix is null) return null;
        return ResolvePlatformType($"{refPrefix}.{managerName[(dot + 1)..]}");
    }

    private static bool IsPlatformPrefix(string prefix)
        => _refTypePrefixes.Any(p => string.Equals(p, prefix, StringComparison.OrdinalIgnoreCase));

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

    /// <summary>Базовый тип → плейсхолдер сущности из platform-types.json.</summary>
    private static readonly Dictionary<string, string> EntityPlaceholders =
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["СправочникМенеджер"] = "<Имя справочника>",
            ["СправочникСсылка"] = "<Имя справочника>",
            ["СправочникОбъект"] = "<Имя справочника>",
            ["СправочникВыборка"] = "<Имя справочника>",
            ["ДокументМенеджер"] = "<Имя документа>",
            ["ДокументСсылка"] = "<Имя документа>",
            ["ДокументОбъект"] = "<Имя документа>",
            ["ДокументВыборка"] = "<Имя документа>",
            ["ПеречислениеМенеджер"] = "<Имя перечисления>",
            ["ПеречислениеСсылка"] = "<Имя перечисления>",
            ["ПланВидовХарактеристикМенеджер"] = "<Имя плана видов характеристик>",
            ["ПланВидовХарактеристикСсылка"] = "<Имя плана видов характеристик>",
            ["ПланВидовХарактеристикОбъект"] = "<Имя плана видов характеристик>",
            // P-1: объект обработки — тип неявной переменной `ЭтотОбъект`
            // в модуле объекта (см. SemanticAnalyzer.DeclareObjectModuleThis).
            ["ОбработкаОбъект"] = "<Имя обработки>",
        };

    /// <summary>
    /// Методы, возвращающие в 1С «пустую ссылку» (а не Неопределено) —
    /// в системе типов это <c>T | Неопределено</c>.
    /// </summary>
    private static readonly HashSet<string> NullableReturnMethods =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "НайтиПоКоду", "НайтиПоНаименованию", "НайтиПоРеквизиту", "НайтиПоНомеру",
            "ПолучитьОбъект",
        };

    /// <summary>Специализирует generic-тип справочника (<c>СправочникСсылка</c>) под сущность <c>X</c>.</summary>
    private static PlatformType BuildFromRegistry(string baseTypeName, string entityName)
    {
        var fullName = $"{baseTypeName}.{entityName}";
        if (!EntityPlaceholders.TryGetValue(baseTypeName, out var placeholder)
            || !PlatformTypeRegistry.TryGet(baseTypeName, out var info))
            return EmptyPlatform(fullName);

        var fields = SpecializeProperties(info, entityName, placeholder);
        var (methods, methodInfo) = SpecializeMethods(info, entityName, placeholder);
        return new PlatformType(fullName, fields, methods, HasUnknownFields: true, MethodInfo: methodInfo);
    }

    private static List<RecordField> SpecializeProperties(
        PlatformTypeInfo info, string entityName, string placeholder)
    {
        var prefix = placeholder + ".";
        var fields = new List<RecordField>();
        foreach (var (key, typeName) in info.Properties)
        {
            if (!key.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var fieldName = key[prefix.Length..];
            // Wildcard-ключи (<Имя реквизита>, <Имя табличной части>, ...) — пропускаем.
            if (fieldName.Length == 0 || fieldName.Contains('<')) continue;
            fields.Add(new RecordField(
                fieldName,
                ResolveSpecializedType(SpecializeTypeName(typeName, entityName, placeholder))));
        }
        return fields;
    }

    private static (Dictionary<string, FunctionType> Methods, Dictionary<string, PlatformMethod> MethodInfo)
        SpecializeMethods(PlatformTypeInfo info, string entityName, string placeholder)
    {
        var prefix = placeholder + ".";
        var methods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);
        var methodInfo = new Dictionary<string, PlatformMethod>(StringComparer.OrdinalIgnoreCase);
        foreach (var (fullMethodName, method) in info.Methods)
        {
            if (!fullMethodName.StartsWith(prefix, StringComparison.Ordinal)) continue;
            var shortName = fullMethodName[prefix.Length..];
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
                BuildSignature(shortName, ps, retName));
        }
        return (methods, methodInfo);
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
    /// Заменяет плейсхолдер сущности на конкретное имя. Строки типов в справочнике
    /// HTML-экранированы (<c>&amp;lt;Имя справочника&amp;gt;</c>), плюс встречается
    /// квирка «СправочникСсылка.» (хвостовая точка — пустая сущность).
    /// </summary>
    private static string SpecializeTypeName(string typeName, string entityName, string placeholder)
    {
        var s = UnescapeHtml(typeName).Replace(placeholder, entityName);
        if (s.EndsWith(".", StringComparison.Ordinal))
            s += entityName;
        return s;
    }

    private static string UnescapeHtml(string s)
        => s.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&amp;", "&").Replace("&quot;", "\"");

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
    string prefix, string entityName, string tsName)
    {
        // Стандартные методы табличной части — из справочника (platform-overrides.json).
        // Колонки (Fields) — из metadata (P2-12b, MetadataIndex.Enrich); без metadata — wildcard.
        var entityKind = prefix == "ДокументТабличнаяЧасть" ? "Документ" : "Справочник";
        var rowType = new NamedType($"{entityKind}ТабличнаяЧастьСтрока.{entityName}.{tsName}");

        var methods = TabularSectionSpec.GetMethods(rowType);

        return new PlatformType($"{prefix}.{entityName}.{tsName}",
            Array.Empty<RecordField>(), methods, HasUnknownFields: true);
    }

}
