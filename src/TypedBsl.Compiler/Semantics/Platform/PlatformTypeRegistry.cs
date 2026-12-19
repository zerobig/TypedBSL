using SharpCompress.Common;
using System.Text.Json;
using System.Text.Json.Serialization;
using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Platform;

/// <summary>
/// Информация о платформенном типе 1С (version 2): методы и свойства.
/// Методы хранят <see cref="PlatformMethod"/> (Type + Params + Signature) — для LSP.
/// <see cref="PlatformTypeInfo.Methods"/> — словарь по имени, для type-checker и completion.
/// </summary>
public sealed record PlatformTypeInfo(
    string Name,
    string? NameEn,
    string Kind,
    IReadOnlyDictionary<string, PlatformMethod> Methods,
    /// <summary>Сырые имена типов из JSON (с плейсхолдерами <c>&lt;Имя справочника&gt;</c>).
    /// Резолвятся в <see cref="Type"/> по месту использования.</summary>
    IReadOnlyDictionary<string, string> Properties);

public static class PlatformTypeRegistry
{
    private static readonly Dictionary<string, PlatformTypeInfo> _types = Load();

    public static bool TryGet(string name, out PlatformTypeInfo type)
    {
        if (_types.TryGetValue(name, out var t))
        {
            type = t;
            return true;
        }
        type = null!;
        return false;
    }

    // ───────────── loading ─────────────

    private static Dictionary<string, PlatformTypeInfo> Load()
    {
        var assembly = typeof(PlatformTypeRegistry).Assembly;
        using var stream = OpenResource(assembly)
            ?? throw new InvalidOperationException(
                "Embedded resource 'platform-types.json' not found. " +
                $"Available: {string.Join(", ", assembly.GetManifestResourceNames())}");

        var data = JsonSerializer.Deserialize<RegistryData>(stream)
            ?? throw new InvalidOperationException(
                "Failed to parse platform-types.json.");

        var result = new Dictionary<string, PlatformTypeInfo>(StringComparer.OrdinalIgnoreCase);
        foreach (var entry in data.Types)
        {
            var methods = new Dictionary<string, PlatformMethod>(StringComparer.OrdinalIgnoreCase);
            foreach (var m in entry.Methods)
            {
                var ps = m.Params.Select(ParseParam).ToArray();
                var returnType = ResolveTypeName(m.Return);
                var fnType = new FunctionType(
                    ps.Select(p => p.Type).ToArray(), returnType,
                    PlatformParameters.CountTrailingOptional(ps));
                var sig = BuildSignature(m.Name, ps, m.Return);
                methods[m.Name] = new PlatformMethod(
                    m.Name, m.NameEn, fnType, ps, m.Return, returnType, sig);
            }

            var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in entry.Properties)
                props[kv.Key] = kv.Value;

            result[entry.Name] = new PlatformTypeInfo(
                entry.Name, entry.NameEn, entry.Kind ?? "class", methods, props);
        }

        ApplyOverrides(result);
        return result;
    }

    private static PlatformParameter ParseParam(ParamEntry e) => new(
        Name: e.Name,
        TypeName: e.Type,
        Type: ResolveTypeName(e.Type),
        IsOptional: e.Optional,
        Default: e.Default,
        IsVariadic: e.Variadic);

    /// <summary>
    /// Плейсхолдеры контейнеров (единообразно с <c>$RowType</c>/<c>$RowArray</c> из
    /// <see cref="TabularSectionSpec"/>): <c>$Element</c> / <c>$Key</c> / <c>$Value</c> —
    /// тип зависит от контейнера на месте вызова, поэтому представляются
    /// <see cref="TypeVarType"/> и подставляются в <c>SemanticAnalyzer.TypeOfCall</c>.
    /// НЕ резолвятся в <see cref="TypeConversion.FromName"/> — это не имена типов 1С.
    /// </summary>
    private static Type ResolveTypeName(string typeName)
        => typeName switch
        {
            "$Element" => new TypeVarType("$Element"),
            "$Key" => new TypeVarType("$Key"),
            "$Value" => new TypeVarType("$Value"),
            _ => TypeConversion.FromName(typeName),
        };

    // ───────────── Подстановка плейсхолдеров контейнера для LSP-отображения ─────────────

    /// <summary>
    /// Плейсхолдеры generic-методов контейнера (<c>$Element</c>, <c>$Key</c>,
    /// <c>$Value</c>) → фактические типы из <paramref name="containerType"/>.
    /// Для не-контейнеров — пустой словарь.
    /// </summary>
    public static Dictionary<string, Type> GetContainerSubstitutions(Type containerType)
        => containerType switch
        {
            ArrayType at => new Dictionary<string, Type>(StringComparer.Ordinal)
            {
                ["$Element"] = at.Element,
            },
            MapType mt => new Dictionary<string, Type>(StringComparer.Ordinal)
            {
                ["$Key"] = mt.Key,
                ["$Value"] = mt.Value,
            },
            _ => new Dictionary<string, Type>(StringComparer.Ordinal),
        };

    /// <summary>
    /// Подставляет плейсхолдеры контейнера в строку (сигнатуру или имя типа).
    /// Используется для LSP-подсказок: <c>Добавить(Значение: $Element)</c> →
    /// <c>Добавить(Значение: Число)</c>.
    /// </summary>
    public static string SubstitutePlaceholders(string text, Type containerType)
    {
        foreach (var (placeholder, type) in GetContainerSubstitutions(containerType))
            text = text.Replace(placeholder, TypeDisplayName(type));
        return text;
    }

    /// <summary>
    /// Русское имя типа для подписи. В отличие от <see cref="Type.ToString"/>
    /// (который для примитивов даёт английское «Number»/«String») возвращает
    /// «Число»/«Строка» — как в исходных данных платформы.
    /// </summary>
    public static string TypeDisplayName(Type t) => t switch
    {
        PrimitiveType { Kind: PrimitiveKind.Number } => "Число",
        PrimitiveType { Kind: PrimitiveKind.String } => "Строка",
        PrimitiveType { Kind: PrimitiveKind.Boolean } => "Булево",
        PrimitiveType { Kind: PrimitiveKind.Date } => "Дата",
        PrimitiveType { Kind: PrimitiveKind.Undefined } => "Неопределено",
        PrimitiveType { Kind: PrimitiveKind.Null } => "Null",
        UnknownType => "Любое",
        _ => t.ToString(),
    };

    private static string BuildSignature(
        string name, IReadOnlyList<PlatformParameter> ps, string returnTypeName)
    {
        var parts = new List<string>(ps.Count);
        var hasVariadic = false;
        foreach (var p in ps)
        {
            if (p.IsVariadic) { hasVariadic = true; continue; }
            var s = $"{p.Name}: {p.TypeName}";
            if (p.IsOptional)
                s += " = " + (p.Default ?? "Неопределено");
            parts.Add(s);
        }
        var paramList = string.Join(", ", parts);
        if (hasVariadic)
            paramList += (paramList.Length > 0 ? ", " : "") + "...";
        return $"{name}({paramList}): {returnTypeName}";
    }

    private static Stream? OpenResource(System.Reflection.Assembly assembly)
    {
        const string Expected = "TypedBsl.Compiler.Semantics.platform-types.json";
        var s = assembly.GetManifestResourceStream(Expected);
        if (s is not null) return s;

        var match = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(
                "platform-types.json", StringComparison.OrdinalIgnoreCase));
        return match is null ? null : assembly.GetManifestResourceStream(match);
    }


    private static void ApplyOverrides(Dictionary<string, PlatformTypeInfo> result)
    {
        var assembly = typeof(PlatformTypeRegistry).Assembly;
        using var stream = assembly.GetManifestResourceStream(
            "TypedBsl.Compiler.Semantics.Platform.platform-overrides.json");
        if (stream is null) return;

        var data = JsonSerializer.Deserialize<OverridesData>(stream);
        if (data?.Types is null) return;

        foreach (var (typeName, typeOverride) in data.Types)
        {
            if (!result.TryGetValue(typeName, out var existing)) continue;
            if (typeOverride.Methods is null || typeOverride.Methods.Count == 0) continue;

            // Копия словаря с OrdinalIgnoreCase (existing.Methods — IReadOnly).
            var newMethods = new Dictionary<string, PlatformMethod>(
                StringComparer.OrdinalIgnoreCase);
            foreach (var (k, v) in existing.Methods) newMethods[k] = v;

            foreach (var (methodName, m) in typeOverride.Methods)
            {
                var ps = m.Params.Select(ParseParam).ToArray();
                var returnType = ResolveTypeName(m.Return);
                var fnType = new FunctionType(
                    ps.Select(p => p.Type).ToArray(), returnType,
                    PlatformParameters.CountTrailingOptional(ps));
                var sig = BuildSignature(methodName, ps, m.Return);
                newMethods[methodName] = new PlatformMethod(
                    methodName, m.NameEn, fnType, ps, m.Return, returnType, sig);
            }

            result[typeName] = existing with { Methods = newMethods };
        }
    }

    private sealed class OverridesData
    {
        [JsonPropertyName("version")]
        public int Version { get; set; }

        [JsonPropertyName("types")]
        public Dictionary<string, TypeOverrideEntry> Types { get; set; } = new();
    }

    private sealed class TypeOverrideEntry
    {
        [JsonPropertyName("methods")]
        public Dictionary<string, MethodEntry>? Methods { get; set; }
    }

    // ───────────── JSON model ─────────────

    private sealed class RegistryData
    {
        [JsonPropertyName("version")]
        public int Version { get; set; }

        [JsonPropertyName("types")]
        public List<TypeEntry> Types { get; set; } = new();
    }

    private sealed class TypeEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("name_en")]
        public string? NameEn { get; set; }

        [JsonPropertyName("kind")]
        public string? Kind { get; set; }

        [JsonPropertyName("methods")]
        public List<MethodEntry> Methods { get; set; } = new();

        [JsonPropertyName("properties")]
        public Dictionary<string, string> Properties { get; set; } = new();
    }

    private sealed class MethodEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("name_en")]
        public string? NameEn { get; set; }

        [JsonPropertyName("params")]
        public List<ParamEntry> Params { get; set; } = new();

        [JsonPropertyName("return")]
        public string Return { get; set; } = "";
    }

    private sealed class ParamEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("type")]
        public string Type { get; set; } = "";

        [JsonPropertyName("optional")]
        public bool Optional { get; set; }

        [JsonPropertyName("default")]
        public string? Default { get; set; }

        [JsonPropertyName("variadic")]
        public bool Variadic { get; set; }
    }
}
