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
    IReadOnlyDictionary<string, string> Properties,
    /// <summary>Конструкторы (<c>Новый X(...)</c>) — из <c>platform-overrides.json</c>.
    /// Пусто, если данных нет (тип не конструируется через <c>Новый</c>).</summary>
    IReadOnlyList<PlatformConstructor> Constructors);

/// <summary>
/// «Библиотека значений» глобального контекста (<c>БиблиотекаКартинок</c>,
/// <c>ЦветаСтиля</c>, <c>WebЦвета</c>, ...): объект, свойства которого — именованные
/// значения фиксированного типа (<c>БиблиотекаКартинок.АктивироватьЗадачу: Картинка</c>).
/// В <c>platform-types.json</c> такие объекты выглядят как перечисления (значения
/// самотипизированы) — реальный тип значения и вид объектов конфигурации, имена
/// которых входят в набор, задаются в <c>platform-overrides.json → valueLibraries</c>.
/// </summary>
/// <param name="ValueType">Тип значения (<c>Картинка</c>, <c>Цвет</c>, <c>Строка</c>).</param>
/// <param name="MetadataKind">
/// Вид объектов <c>Configuration.xml → ChildObjects</c>, имена которых дополняют набор:
/// <c>CommonPicture</c> (общие картинки), <c>StyleItem</c> (элементы стиля).
/// <c>null</c> — набор закрыт платформой (перечисления-значения вроде <c>WebЦвета</c>).
/// </param>
public sealed record ValueLibraryInfo(string Name, string ValueType, string? MetadataKind);

public static class PlatformTypeRegistry
{
    /// <summary>Имена глобального контекста (свойства/значения вроде <c>Метаданные</c>,
    /// <c>ПараметрыСеанса</c>) — из <c>platform-overrides.json → globals</c>. Объявлены
    /// до <see cref="_types"/>: <see cref="Load"/> заполняет их при инициализации.</summary>
    private static readonly HashSet<string> _globals = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Библиотеки значений (<c>БиблиотекаКартинок</c>, ...) — из
    /// <c>platform-overrides.json → valueLibraries</c>. Объявлены до <see cref="_types"/>:
    /// <see cref="Load"/> заполняет их при инициализации.</summary>
    private static readonly Dictionary<string, ValueLibraryInfo> _valueLibraries =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Виды объектов метаданных (<c>Справочник</c>, <c>Документ</c>, ...) в
    /// порядке JSON. Объявлены до <see cref="_types"/>: <see cref="Load"/> заполняет
    /// их при инициализации.</summary>
    private static readonly List<string> _metadataObjectKinds = new();

    private static readonly Dictionary<string, PlatformTypeInfo> _types = Load();

    /// <summary>
    /// Виды объектов метаданных — короткие имена (<c>Справочник</c>, <c>Документ</c>,
    /// <c>Форма</c>, ...): то, что в исходнике дописывается после
    /// <c>ОбъектМетаданных.</c>. В реестре вид лежит под ключом
    /// «<c>ОбъектМетаданных: Справочник</c>», в системе типов — под именем
    /// <c>ОбъектМетаданных.Справочник</c> (см. <see cref="MetadataObjectTypes"/>).
    /// </summary>
    public static IReadOnlyList<string> MetadataObjectKinds => _metadataObjectKinds;

    public static bool TryGet(string name, out PlatformTypeInfo type)
    {
        if (_types.TryGetValue(name, out var t))
        {
            type = t;
            return true;
        }

        // `ОбъектМетаданных.Справочник` (написание в исходнике) → ключ реестра
        // «ОбъектМетаданных: Справочник» (MetadataObjectTypes). Одна точка
        // нормализации — анализатор и LSP ходят сюда же.
        if (MetadataObjectTypes.ToRegistryName(name) is { } registryName
            && _types.TryGetValue(registryName, out var kindInfo))
        {
            type = kindInfo;
            return true;
        }

        type = null!;
        return false;
    }

    /// <summary>
    /// Является ли имя глобальным именем платформы, а не переменной: корни
    /// менеджеров (<c>Справочники</c>, <c>Документы</c>, ...) и свойства
    /// глобального контекста (<c>Метаданные</c>, <c>ПараметрыСеанса</c>, ...).
    /// Используется анализатором, чтобы не ругаться «переменная не определена»
    /// на платформенные глобалы.
    /// </summary>
    public static bool IsKnownGlobalName(string name)
        => PlatformTypeFactory.IsManagerRoot(name) || _globals.Contains(name);

    /// <summary>
    /// Похож ли тип на системное перечисление: методов нет, а все свойства
    /// имеют тип самого перечисления (<c>ДопустимыйЗнак.Любой: ДопустимыйЗнак</c>).
    /// В <c>platform-types.json</c> перечисления не помечены <c>kind: "enum"</c> —
    /// это <c>class</c> с таким набором свойств. Для <c>ДопустимыйЗнак.</c>
    /// completion показывает значения перечисления, а не члены экземпляра.
    /// </summary>
    public static bool IsEnumLike(PlatformTypeInfo info)
    {
        if (info.Methods.Count > 0 || info.Properties.Count == 0) return false;
        foreach (var (_, typeName) in info.Properties)
            if (!typeName.Equals(info.Name, StringComparison.OrdinalIgnoreCase))
                return false;
        return true;
    }

    /// <summary>
    /// Библиотека значений по имени (<c>БиблиотекаКартинок</c>, <c>ЦветаСтиля</c>, ...).
    /// Свойства такой библиотеки в реестре уже переписаны на <see cref="ValueLibraryInfo.ValueType"/>.
    /// </summary>
    public static bool TryGetValueLibrary(string name, out ValueLibraryInfo info)
    {
        if (_valueLibraries.TryGetValue(name, out var lib))
        {
            info = lib;
            return true;
        }
        info = null!;
        return false;
    }

    /// <summary>
    /// Имя платформенного объекта со значениями — системного перечисления
    /// (<c>ДопустимыйЗнак</c>) или библиотеки значений (<c>БиблиотекаКартинок</c>).
    /// В коде такое имя — не переменная, а квалификатор значения
    /// (<c>Имя.Значение</c>), поэтому анализатор не ругается «переменная не определена»
    /// и типизирует обращение к имени как объект этого типа.
    /// </summary>
    public static bool IsValueQualifier(string name)
    {
        if (_valueLibraries.ContainsKey(name)) return true;
        return TryGet(name, out var info) && IsEnumLike(info);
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

            var ctors = new List<PlatformConstructor>();
            if (entry.Constructors is not null)
                foreach (var c in entry.Constructors)
                    ctors.Add(BuildConstructor(entry.Name, c));

            result[entry.Name] = new PlatformTypeInfo(
                entry.Name, entry.NameEn, entry.Kind ?? "class", methods, props, ctors);
        }

        AddMetadataObjectBase(result);
        ApplyOverrides(result);
        return result;
    }

    /// <summary>
    /// Базовый тип <c>ОбъектМетаданных</c>. Отдельной статьи в hbk для него нет,
    /// поэтому реестр синтезирует его сам — из членов видов («<c>ОбъектМетаданных:
    /// Справочник</c>», ...): берутся члены, совпадающие (имя + тип, для методов —
    /// сигнатура) у подавляющего большинства видов (2/3 и больше).
    /// Строгое пересечение по всем видам дало бы пустой тип: у статьи
    /// «<c>ОбъектМетаданных: МетодHTTPСервиса</c>» всего 2 свойства и ни одного
    /// метода, а 10 общих членов (<c>Имя</c>, <c>Синоним</c>, <c>Комментарий</c>,
    /// <c>ОбъектРасширяемойКонфигурации</c>, <c>ПринадлежностьОбъекта</c>,
    /// <c>ПолноеИмя()</c>, <c>Представление()</c>, <c>Родитель()</c>,
    /// <c>РасширениеКонфигурации()</c>, <c>ЕстьИзмененияРасширениямиКонфигурации()</c>)
    /// есть у 69 видов из 70; следующий по частоте член встречается лишь у 23.
    ///
    /// Если в hbk когда-нибудь появится настоящая статья «ОбъектМетаданных» —
    /// синтез не выполняется, берётся она.
    /// </summary>
    private static void AddMetadataObjectBase(Dictionary<string, PlatformTypeInfo> result)
    {
        var kinds = new List<PlatformTypeInfo>();
        foreach (var (name, info) in result)
            if (MetadataObjectTypes.IsKindRegistryName(name))
                kinds.Add(info);

        foreach (var kind in kinds)
            _metadataObjectKinds.Add(MetadataObjectTypes.KindFromRegistryName(kind.Name)!);

        if (kinds.Count == 0) return;
        if (result.ContainsKey(MetadataObjectTypes.BaseName)) return;

        // ceil(kinds * 2 / 3): для 70 видов — 47.
        var minCount = (kinds.Count * 2 + 2) / 3;

        result[MetadataObjectTypes.BaseName] = new PlatformTypeInfo(
            MetadataObjectTypes.BaseName,
            "MetadataObject",
            "class",
            CommonMethods(kinds, minCount),
            CommonProperties(kinds, minCount),
            Array.Empty<PlatformConstructor>());
    }

    /// <summary>Свойства, совпадающие (имя + тип) минимум у <paramref name="minCount"/> видов.</summary>
    private static Dictionary<string, string> CommonProperties(
        IReadOnlyList<PlatformTypeInfo> kinds, int minCount)
    {
        var byName = new Dictionary<string, (string Type, int Count)>(StringComparer.OrdinalIgnoreCase);
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kind in kinds)
            foreach (var (name, type) in kind.Properties)
            {
                // Wildcard-ключи (`<Имя ...>`) — шаблоны «произвольное имя», а не члены.
                if (name.Length == 0 || name.Contains('<')) continue;
                if (conflicts.Contains(name)) continue;

                if (!byName.TryGetValue(name, out var acc))
                    byName[name] = (type, 1);
                else if (acc.Type.Equals(type, StringComparison.OrdinalIgnoreCase))
                    byName[name] = (acc.Type, acc.Count + 1);
                else
                {
                    // Типы разошлись у видов — общим членом быть не может.
                    conflicts.Add(name);
                    byName.Remove(name);
                }
            }

        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, (type, count)) in byName)
            if (count >= minCount) result[name] = type;
        return result;
    }

    /// <summary>Методы, совпадающие по сигнатуре минимум у <paramref name="minCount"/> видов.</summary>
    private static Dictionary<string, PlatformMethod> CommonMethods(
        IReadOnlyList<PlatformTypeInfo> kinds, int minCount)
    {
        var byName = new Dictionary<string, (PlatformMethod Method, int Count)>(
            StringComparer.OrdinalIgnoreCase);
        var conflicts = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var kind in kinds)
            foreach (var (name, method) in kind.Methods)
            {
                if (conflicts.Contains(name)) continue;

                if (!byName.TryGetValue(name, out var acc))
                    byName[name] = (method, 1);
                else if (acc.Method.Signature.Equals(method.Signature, StringComparison.OrdinalIgnoreCase))
                    byName[name] = (acc.Method, acc.Count + 1);
                else
                {
                    conflicts.Add(name);
                    byName.Remove(name);
                }
            }

        var result = new Dictionary<string, PlatformMethod>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, (method, count)) in byName)
            if (count >= minCount) result[name] = method;
        return result;
    }

    /// <summary>Конструктор типа: сигнатура <c>Имя(Парам1: Тип, ...)</c> — без «: Возврат».</summary>
    private static PlatformConstructor BuildConstructor(string typeName, CtorEntry e)
    {
        var ps = (e.Params ?? new List<ParamEntry>()).Select(ParseParam).ToArray();
        var fnType = new FunctionType(
            ps.Select(p => p.Type).ToArray(),
            new NamedType(typeName),
            PlatformParameters.CountTrailingOptional(ps));
        return new PlatformConstructor(fnType, ps, $"{typeName}({BuildParamList(ps)})");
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
    /// У непараметризованных контейнеров (<c>Массив</c>, <c>Соответствие</c>)
    /// плейсхолдеры → «Любое» (как и в семантике — см. <c>TypeOfCall</c>), а не
    /// остаются в подсказке как <c>$Element</c>. Для не-контейнеров — пустой словарь.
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
            NamedType nt when nt.QualifiedName.Equals("Массив", StringComparison.OrdinalIgnoreCase)
                => new Dictionary<string, Type>(StringComparer.Ordinal)
                {
                    ["$Element"] = Type.Unknown,
                },
            NamedType nt2 when nt2.QualifiedName.Equals("Соответствие", StringComparison.OrdinalIgnoreCase)
                => new Dictionary<string, Type>(StringComparer.Ordinal)
                {
                    ["$Key"] = Type.Unknown,
                    ["$Value"] = Type.Unknown,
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
        => $"{name}({BuildParamList(ps)}): {returnTypeName}";

    /// <summary>Список параметров для сигнатуры: <c>Имя: Тип = Значение, ...</c>.</summary>
    private static string BuildParamList(IReadOnlyList<PlatformParameter> ps)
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
        return paramList;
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
        if (data is null) return;

        if (data.Globals is not null)
            foreach (var g in data.Globals)
                if (!string.IsNullOrWhiteSpace(g)) _globals.Add(g);

        if (data.ValueLibraries is not null)
            foreach (var (libName, libEntry) in data.ValueLibraries)
            {
                if (string.IsNullOrWhiteSpace(libEntry.ValueType)) continue;
                _valueLibraries[libName] = new ValueLibraryInfo(
                    libName, libEntry.ValueType, libEntry.MetadataKind);

                // В platform-types.json значения библиотеки самотипизированы
                // (статьи «Значения» без «Типа:») — переписываем их на реальный тип
                // значения: `БиблиотекаКартинок.X` → `Картинка`, `WebЦвета.X` → `Цвет`.
                // Заодно объект перестаёт выглядеть системным перечислением.
                if (result.TryGetValue(libName, out var libType) && libType.Properties.Count > 0)
                {
                    var props = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                    foreach (var key in libType.Properties.Keys)
                        props[key] = libEntry.ValueType;
                    result[libName] = libType with { Properties = props };
                }
            }

        if (data.Types is null) return;

        foreach (var (typeName, typeOverride) in data.Types)
        {
            if (!result.TryGetValue(typeName, out var existing)) continue;
            var hasMethods = typeOverride.Methods is { Count: > 0 };
            var hasCtors = typeOverride.Constructors is { Count: > 0 };
            if (!hasMethods && !hasCtors) continue;

            var updated = existing;

            if (hasMethods)
            {
                // Копия словаря с OrdinalIgnoreCase (existing.Methods — IReadOnly).
                var newMethods = new Dictionary<string, PlatformMethod>(
                    StringComparer.OrdinalIgnoreCase);
                foreach (var (k, v) in existing.Methods) newMethods[k] = v;

                foreach (var (methodName, m) in typeOverride.Methods!)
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

                updated = updated with { Methods = newMethods };
            }

            if (hasCtors)
            {
                var ctors = typeOverride.Constructors!
                    .Select(c => BuildConstructor(typeName, c))
                    .ToList();
                updated = updated with { Constructors = ctors };
            }

            result[typeName] = updated;
        }
    }

    private sealed class OverridesData
    {
        [JsonPropertyName("version")]
        public int Version { get; set; }

        /// <summary>Имена глобального контекста (<c>Метаданные</c>, <c>ПараметрыСеанса</c>, ...).</summary>
        [JsonPropertyName("globals")]
        public List<string>? Globals { get; set; }

        /// <summary>Библиотеки значений глобального контекста
        /// (<c>БиблиотекаКартинок</c>, <c>ЦветаСтиля</c>, ...).</summary>
        [JsonPropertyName("valueLibraries")]
        public Dictionary<string, ValueLibraryEntry>? ValueLibraries { get; set; }

        [JsonPropertyName("types")]
        public Dictionary<string, TypeOverrideEntry>? Types { get; set; }
    }

    /// <summary>
    /// Библиотека значений в JSON: тип значения + вид объектов конфигурации
    /// (<c>CommonPicture</c>, <c>StyleItem</c>), чьи имена дополняют набор значений.
    /// </summary>
    private sealed class ValueLibraryEntry
    {
        [JsonPropertyName("valueType")]
        public string ValueType { get; set; } = "";

        [JsonPropertyName("metadataKind")]
        public string? MetadataKind { get; set; }
    }

    private sealed class TypeOverrideEntry
    {
        [JsonPropertyName("methods")]
        public Dictionary<string, MethodEntry>? Methods { get; set; }

        /// <summary>Конструкторы типа: <c>Новый X(...)</c>.</summary>
        [JsonPropertyName("constructors")]
        public List<CtorEntry>? Constructors { get; set; }
    }

    /// <summary>Конструктор в JSON: только параметры (имя типа = имя типа-владельца).</summary>
    private sealed class CtorEntry
    {
        [JsonPropertyName("params")]
        public List<ParamEntry>? Params { get; set; }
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

        /// <summary>Конструкторы (задел: генератор hbk их пока не извлекает,
        /// данные приходят из <c>platform-overrides.json</c>).</summary>
        [JsonPropertyName("constructors")]
        public List<CtorEntry>? Constructors { get; set; }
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
