using System.Text.Json;
using System.Text.Json.Serialization;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Platform;

/// <summary>
/// Встроенная таблица сигнатур платформенных функций 1С (схема v3).
/// Загружается из embedded-ресурса <c>Semantics/platform-functions.json</c>
/// (генератор — <c>tools/bsl-context-dump</c>).
///
/// Формат 3: <c>params</c> — массив <c>{name, name_en?, type, optional?, default?, variadic?}</c>,
/// плюс отдельные секции <c>globalProperties</c> (свойства глобального контекста:
/// <c>Метаданные</c>, <c>ПараметрыСеанса</c>, ...) и <c>globalEvents</c> (глобальные
/// события платформы). Union-типы (<c>"СправочникСсылка.X | Неопределено"</c>)
/// парсятся через <see cref="TypeConversion.FromName"/>. <c>variadic</c> — на
/// последнем параметре.
/// <see cref="PlatformFunction.Type"/> сохранён для обратной совместимости с
/// <c>SemanticAnalyzer.CheckFunctionCallArgs</c>; <see cref="Params"/>/
/// <see cref="ReturnType"/>/<see cref="Signature"/> — для LSP.
/// </summary>
public static class PlatformFunctionRegistry
{
    /// <summary>
    /// Свойства глобального контекста платформы (<c>Метаданные</c>, <c>ПараметрыСеанса</c>,
    /// <c>ФоновыеЗадания</c>, ...) — из <c>platform-functions.json → globalProperties</c>:
    /// имя → имя типа из справки 1С (<c>Метаданные</c> →
    /// <c>ОбъектМетаданныхКонфигурация</c>). Имена известны (<see cref="IsGlobalProperty"/>,
    /// см. <see cref="PlatformTypeRegistry.IsKnownGlobalName"/>) и типизируются
    /// (<see cref="TryGetGlobalPropertyType"/>).
    /// </summary>
    private static readonly Dictionary<string, string> _globalProperties =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Глобальные события платформы (<c>ПередНачаломРаботыСистемы</c>, ...).</summary>
    private static readonly List<string> _globalEvents = new();

    private static readonly Dictionary<string, PlatformFunction> _functions = Load();

    /// <summary>Глобальные события платформы — имена из <c>globalEvents</c>.</summary>
    public static IReadOnlyList<string> GlobalEvents => _globalEvents;

    public static bool TryGet(string name, out PlatformFunction function)
    {
        if (_functions.TryGetValue(name, out var f))
        {
            function = f;
            return true;
        }
        function = null!;
        return false;
    }

    /// <summary>Имя — свойство глобального контекста платформы (<c>Метаданные</c>, ...)?</summary>
    public static bool IsGlobalProperty(string name) => _globalProperties.ContainsKey(name);

    /// <summary>
    /// Тип свойства глобального контекста (<c>Метаданные</c> →
    /// <c>ОбъектМетаданныхКонфигурация</c>, <c>ПараметрыСеанса</c> →
    /// <c>ПараметрыСеанса</c>, <c>ФоновыеЗадания</c> → <c>МенеджерФоновыхЗаданий</c>).
    /// Нужен анализатору для <c>Метаданные.Справочники</c> и подсказок после точки.
    /// Имена-шаблоны (<c>&lt;Имя общего модуля&gt;</c>) не отдаются: это не имена
    /// глобального контекста, а образец «любое имя общего модуля».
    /// </summary>
    public static bool TryGetGlobalPropertyType(string name, out string typeName)
        => _globalProperties.TryGetValue(name, out typeName!);

    // ───────────── loading ─────────────

    private static Dictionary<string, PlatformFunction> Load()
    {
        var assembly = typeof(PlatformFunctionRegistry).Assembly;
        using var stream = OpenResource(assembly)
            ?? throw new InvalidOperationException(
                "Embedded resource 'platform-functions.json' not found. " +
                $"Available: {string.Join(", ", assembly.GetManifestResourceNames())}");

        var data = JsonSerializer.Deserialize<RegistryData>(stream)
            ?? throw new InvalidOperationException(
                "Failed to parse platform-functions.json.");

        var result = new Dictionary<string, PlatformFunction>(StringComparer.OrdinalIgnoreCase);
        foreach (var fn in data.Functions)
        {
            var ps = fn.Params.Select(ParseParam).ToArray();
            var returnType = TypeConversion.FromName(fn.Return);
            var fnType = new FunctionType(
                ps.Select(p => p.Type).ToArray(), returnType,
                PlatformParameters.CountTrailingOptional(ps));
            var variadic = ps.Length > 0 && ps[^1].IsVariadic;
            var sig = BuildSignature(fn.Name, ps, fn.Return);

            var function = new PlatformFunction(fnType, variadic, ps, fn.Return, returnType, sig)
            {
                Signatures = BuildSignatures(fn.Name, fn.Return, fn.Signatures),
            };
            result[fn.Name] = function;
            // P3-9: английское имя (`StrLen` → `СтрДлина`) — алиас на тот же
            // объект: сигнатура одна, в BSL-выводе имя остаётся как написал
            // пользователь (1С понимает оба варианта). Математические функции
            // в 1С совпадают (`Sin`/`Sin`), поэтому алиас регистрируется только
            // если имя ещё не занято — русская (или английская) запись в JSON
            // остаётся главной.
            if (!string.IsNullOrWhiteSpace(fn.NameEn) && !result.ContainsKey(fn.NameEn))
                result[fn.NameEn] = function;
        }
        // Свойства глобального контекста и глобальные события платформы — отдельные
        // секции схемы v3 (в v2 глобальные события лежали вперемешку с функциями).
        foreach (var p in data.GlobalProperties)
        {
            // Шаблон «<Имя общего модуля>» — не имя глобального контекста, а
            // образец: каждое имя общего модуля платформа считает
            // свойством глобального контекста (тип — `ОбщийМодуль`).
            if (p.Name.Length == 0 || p.Name.Contains('<')) continue;
            _globalProperties[p.Name] = p.Type;
        }
        foreach (var e in data.GlobalEvents)
            _globalEvents.Add(e.Name);

        // Overrides: ручные правки (variadic, overloaded-like параметры).
        // Парсер HTML не различает `...` в Синтаксисе и не поддерживает
        // перегрузки. Overrides — маленький статичный файл, переопределяет
        // entry из platform-functions.json (или добавляет, если не было).
        ApplyOverrides(result);
        return result;
    }

    private static PlatformParameter ParseParam(ParamEntry e) => new(
        Name: e.Name,
        TypeName: e.Type,
        Type: TypeConversion.FromName(e.Type),
        IsOptional: e.Optional,
        Default: e.Default,
        IsVariadic: e.Variadic);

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

    /// <summary>
    /// Варианты сигнатуры перегруженной функции (<c>signatures</c> в JSON, P2-7h).
    /// Пустой список — подпись одна (см. <see cref="PlatformFunction.Signatures"/>).
    /// </summary>
    private static IReadOnlyList<PlatformSignature> BuildSignatures(
        string name, string returnTypeName, List<SignatureEntry>? alternatives)
    {
        if (alternatives is not { Count: > 1 }) return Array.Empty<PlatformSignature>();

        var result = new List<PlatformSignature>(alternatives.Count);
        foreach (var alt in alternatives)
        {
            var ps = (alt.Params ?? new List<ParamEntry>()).Select(ParseParam).ToArray();
            result.Add(new PlatformSignature(alt.Name, ps, BuildSignature(name, ps, returnTypeName)));
        }
        return result;
    }

    private static Stream? OpenResource(System.Reflection.Assembly assembly)
    {
        const string Expected = "TypedBsl.Compiler.Semantics.platform-functions.json";
        var s = assembly.GetManifestResourceStream(Expected);
        if (s is not null) return s;

        var match = assembly.GetManifestResourceNames()
            .FirstOrDefault(n => n.EndsWith(
                "platform-functions.json", StringComparison.OrdinalIgnoreCase));
        return match is null ? null : assembly.GetManifestResourceStream(match);
    }

    private static void ApplyOverrides(Dictionary<string, PlatformFunction> result)
    {
        var assembly = typeof(PlatformFunctionRegistry).Assembly;
        using var stream = assembly.GetManifestResourceStream(
            "TypedBsl.Compiler.Semantics.Platform.platform-overrides.json");
        if (stream is null) return;

        var data = JsonSerializer.Deserialize<OverridesData>(stream);
        if (data?.Functions is null) return;

        foreach (var (name, entry) in data.Functions)
        {
            var ps = entry.Params.Select(ParseParam).ToArray();
            var returnType = TypeConversion.FromName(entry.Return);
            var fnType = new FunctionType(
                ps.Select(p => p.Type).ToArray(), returnType,
                PlatformParameters.CountTrailingOptional(ps));
            var variadic = ps.Length > 0 && ps[^1].IsVariadic;
            var sig = BuildSignature(name, ps, entry.Return);
            result[name] = new PlatformFunction(
                fnType, variadic, ps, entry.Return, returnType, sig);
        }
    }

    private sealed class OverridesData
    {
        [JsonPropertyName("version")]
        public int Version { get; set; }
        [JsonPropertyName("functions")]
        public Dictionary<string, FunctionEntry> Functions { get; set; } = new();
    }

    private sealed class RegistryData
    {
        [JsonPropertyName("version")]
        public int Version { get; set; }

        [JsonPropertyName("functions")]
        public List<FunctionEntry> Functions { get; set; } = new();

        /// <summary>Свойства глобального контекста (<c>Метаданные</c>, <c>ПараметрыСеанса</c>, ...).</summary>
        [JsonPropertyName("globalProperties")]
        public List<GlobalPropertyEntry> GlobalProperties { get; set; } = new();

        /// <summary>Глобальные события платформы (<c>ПередНачаломРаботыСистемы</c>, ...).</summary>
        [JsonPropertyName("globalEvents")]
        public List<GlobalEventEntry> GlobalEvents { get; set; } = new();
    }

    private sealed class GlobalPropertyEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("type")]
        public string Type { get; set; } = "";
    }

    private sealed class GlobalEventEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";
    }

    private sealed class FunctionEntry
    {
        [JsonPropertyName("name")]
        public string Name { get; set; } = "";

        [JsonPropertyName("name_en")]
        public string? NameEn { get; set; }

        [JsonPropertyName("params")]
        public List<ParamEntry> Params { get; set; } = new();

        [JsonPropertyName("return")]
        public string Return { get; set; } = "";

        /// <summary>Варианты сигнатуры перегруженной функции (справка 1С).</summary>
        [JsonPropertyName("signatures")]
        public List<SignatureEntry>? Signatures { get; set; }
    }

    /// <summary>Вариант сигнатуры в JSON: <c>{ name?, params }</c>.</summary>
    private sealed class SignatureEntry
    {
        [JsonPropertyName("name")]
        public string? Name { get; set; }

        [JsonPropertyName("params")]
        public List<ParamEntry>? Params { get; set; }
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

/// <summary>
/// Запись в таблице платформенных функций: сигнатура + параметры + флаг variadic.
/// <see cref="Type"/> — <see cref="FunctionType"/> для type-checker.
/// <see cref="Variadic"/> — флаг «последний параметр повторяется»
/// (для <c>CheckFunctionCallArgs</c>).
/// <see cref="Signature"/> — готовая строка <c>"СтрДлина(Строка: Строка): Число"</c>
/// для hover/completion detail.
/// </summary>
public sealed record PlatformFunction(
    FunctionType Type,
    bool Variadic,
    IReadOnlyList<PlatformParameter> Params,
    string ReturnTypeName,
    Type ReturnType,
    string Signature)
{
    /// <summary>
    /// Все варианты сигнатуры перегруженной функции из справки 1С (P2-7h):
    /// <c>Дата</c>, <c>ОткрытьФорму</c>, <c>ПолучитьНавигационнуюСсылку</c> и др.
    /// Пусто — сигнатура одна: <see cref="Params"/>/<see cref="Signature"/>;
    /// <see cref="Type"/> — всегда по основному (первому) варианту.
    /// </summary>
    public IReadOnlyList<PlatformSignature> Signatures { get; init; }
        = Array.Empty<PlatformSignature>();
}
