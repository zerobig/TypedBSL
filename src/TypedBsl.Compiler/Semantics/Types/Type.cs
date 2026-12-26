using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Types;

public abstract record Type
{
    public static readonly PrimitiveType Number = new(PrimitiveKind.Number);
    public static readonly PrimitiveType String = new(PrimitiveKind.String);
    public static readonly PrimitiveType Boolean = new(PrimitiveKind.Boolean);
    public static readonly PrimitiveType Date = new(PrimitiveKind.Date);
    public static readonly PrimitiveType Undefined = new(PrimitiveKind.Undefined);
    public static readonly PrimitiveType Null = new(PrimitiveKind.Null);
    public static readonly UnknownType Unknown = new();
    public static Type Array(Type element) => new ArrayType(element);
}

public enum PrimitiveKind { Number, String, Boolean, Date, Undefined, Null }

public sealed record PrimitiveType(PrimitiveKind Kind) : Type
{
    /// <summary>
    /// Имена — как в исходнике TypedBSL (<c>Число</c>, а не <c>Number</c>):
    /// <see cref="object.ToString"/> попадает в диагностики, а сообщения
    /// компилятора должны читаться на языке кода. Совпадает с
    /// <see cref="TypeText.Format"/> (там же — Records и структуры).
    /// </summary>
    public override string ToString() => Kind switch
    {
        PrimitiveKind.Number => "Число",
        PrimitiveKind.String => "Строка",
        PrimitiveKind.Boolean => "Булево",
        PrimitiveKind.Date => "Дата",
        PrimitiveKind.Undefined => "Неопределено",
        PrimitiveKind.Null => "Null",
        _ => Kind.ToString(),
    };
}

public sealed record FunctionType(
    IReadOnlyList<Type> Parameters, Type Return, int OptionalCount = 0) : Type
{
    public override string ToString()
        => $"({string.Join(", ", Parameters)}) => {Return}";
}

public sealed record NamedType(string QualifiedName) : Type
{
    public override string ToString() => QualifiedName;
}

public sealed record UnknownType : Type
{
    /// <summary>
    /// «Любое» — как в аннотации и в подсказках (<see cref="TypeText.Format"/>):
    /// неразрешённый тип в диагностике не должен выглядеть как «?».
    /// </summary>
    public override string ToString() => "Любое";
}

public static class TypeConversion
{
    public static Type FromRef(TypeRef? tref)
        => tref switch
        {
            null => Type.Unknown,
            NamedTypeRef n => MapNamedWithArgs(n),
            FunctionTypeRef f => new FunctionType(
                f.Parameters.Select(FromRef).ToArray(),
                FromRef(f.Return)),
            StructTypeRef s => new StructType(
                s.Fields.ToDictionary(
                    kv => kv.Key,
                    kv => FromRef(kv.Value),
                    StringComparer.Ordinal)),
            UnionTypeRef u => UnionType.Normalize(
                u.Alternatives.Select(FromRef).ToArray()),
            // R7: строковый литерал в позиции типа — литеральный тип ("pickup").
            StringLiteralTypeRef s => new LiteralType(s.Value),
            _ => Type.Unknown,
        };

    /// <summary>
    /// Как <see cref="FromRef"/>, но с учётом generic-параметров функции.
    /// Имя из <paramref name="typeVars"/> → <see cref="TypeVarType"/> с bound'ом
    /// из <paramref name="typeVarBounds"/> (если есть). Bound резолвится
    /// вызывающим кодом (SemanticAnalyzer или ProjectSymbolTable) до вызова.
    /// </summary>
    public static Type FromRefWithTypeVars(
        TypeRef? tref,
        IReadOnlySet<string> typeVars,
        IReadOnlyDictionary<string, Type>? typeVarBounds = null)
        => tref switch
        {
            null => Type.Unknown,
            NamedTypeRef n => MapNamedWithTypeVars(n, typeVars, typeVarBounds),
            FunctionTypeRef f => new FunctionType(
                f.Parameters.Select(p => FromRefWithTypeVars(p, typeVars, typeVarBounds)).ToArray(),
                FromRefWithTypeVars(f.Return, typeVars, typeVarBounds)),
            StructTypeRef s => new StructType(
                s.Fields.ToDictionary(
                    kv => kv.Key,
                    kv => FromRefWithTypeVars(kv.Value, typeVars, typeVarBounds),
                    StringComparer.Ordinal)),
            UnionTypeRef u => UnionType.Normalize(
                u.Alternatives.Select(a => FromRefWithTypeVars(a, typeVars, typeVarBounds)).ToArray()),
            // R7: строковый литерал в позиции типа — литеральный тип.
            StringLiteralTypeRef s => new LiteralType(s.Value),
            _ => Type.Unknown,
        };

    private static Type MapNamedWithArgs(NamedTypeRef n)
    {
        var name = n.Name.ToString();
        var args = n.TypeArgsOrEmpty;

        if (name == "Массив" && args.Count == 1)
            return new ArrayType(FromRef(args[0]));

        if (name == "Соответствие" && args.Count == 2)
            return new MapType(FromRef(args[0]), FromRef(args[1]));

        // R3: Кортеж<A, B, ...> — позиционный тип (см. TupleType).
        if ((name.Equals("Кортеж", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Tuple", StringComparison.OrdinalIgnoreCase))
            && args.Count > 0)
        {
            return new TupleType(args.Select(FromRef).ToList());
        }

        // R4: ИменованныйТип<T, "Тег"> (см. NamedTagType).
        if ((name.Equals("ИменованныйТип", StringComparison.OrdinalIgnoreCase)
                || name.Equals("NamedType", StringComparison.OrdinalIgnoreCase))
            && args.Count == 2 && args[1] is StringLiteralTypeRef namedTag)
        {
            return new NamedTagType(FromRef(args[0]), namedTag.Value);
        }

        return MapNamed(name);
    }

    private static Type MapNamedWithTypeVars(
        NamedTypeRef n,
        IReadOnlySet<string> typeVars,
        IReadOnlyDictionary<string, Type>? typeVarBounds)
    {
        var name = n.Name.ToString();
        if (typeVars.Contains(name))
        {
            var bound = typeVarBounds is not null && typeVarBounds.TryGetValue(name, out var b)
                ? b
                : null;
            return new TypeVarType(name, bound);
        }

        var args = n.TypeArgsOrEmpty;
        if (name == "Массив" && args.Count == 1)
            return new ArrayType(FromRefWithTypeVars(args[0], typeVars, typeVarBounds));

        if (name == "Соответствие" && args.Count == 2)
            return new MapType(
                FromRefWithTypeVars(args[0], typeVars, typeVarBounds),
                FromRefWithTypeVars(args[1], typeVars, typeVarBounds));

        // R3: Кортеж<A, B, ...>.
        if ((name.Equals("Кортеж", StringComparison.OrdinalIgnoreCase)
                || name.Equals("Tuple", StringComparison.OrdinalIgnoreCase))
            && args.Count > 0)
        {
            return new TupleType(args
                .Select(a => FromRefWithTypeVars(a, typeVars, typeVarBounds))
                .ToList());
        }

        // R4: ИменованныйТип<T, "Тег">.
        if ((name.Equals("ИменованныйТип", StringComparison.OrdinalIgnoreCase)
                || name.Equals("NamedType", StringComparison.OrdinalIgnoreCase))
            && args.Count == 2 && args[1] is StringLiteralTypeRef namedTag)
        {
            return new NamedTagType(
                FromRefWithTypeVars(args[0], typeVars, typeVarBounds), namedTag.Value);
        }

        return MapNamed(name);
    }

    private static Type MapNamed(string name)
    {
        // Вид объекта метаданных из platform-types.json («ОбъектМетаданных: Справочник»)
        // → исходниковое написание «ОбъектМетаданных.Справочник»: двоеточие в грамматике
        // недопустимо, а в системе типов должно быть одно имя (иначе hover/диагностики
        // покажут не то, что можно написать в коде). См. MetadataObjectTypes.
        if (MetadataObjectTypes.FromRegistryName(name) is { } metadataKindName)
            return new NamedType(metadataKindName);

        // Шаблонные имена из справочника («СправочникСсылка.<Имя справочника>» и т.п.) —
        // это плейсхолдеры, а не конкретные объекты. Не резолвим их в PlatformType:
        // заодно это разрывает цикл PlatformTypeRegistry.Load → FromName →
        // PlatformTypeFactory (фабрика читает реестр, а реестр ещё не загружен).
        // В строках типов плейсхолдеры HTML-экранированы (&lt;Имя справочника&gt;),
        // поэтому проверяем обе формы.
        if (name.IndexOf('<') < 0 && name.IndexOf("&lt;", StringComparison.Ordinal) < 0)
        {
            // P2-11: СправочникСсылка.X, ДокументСсылка.X и т.п.
            // Возвращают PlatformType со standard-properties (HasUnknownFields: true).
            var platform = PlatformTypeFactory.ResolvePlatformType(name);
            if (platform is not null) return platform;
        }

        return name switch
        {
            "Число" or "Number" => Type.Number,
            "Строка" or "String" => Type.String,
            "Булево" or "Boolean" => Type.Boolean,
            "Дата" or "Date" => Type.Date,
            "Неопределено" or "Undefined" => Type.Undefined,
            "Null" => Type.Null,
            // "Любое" — валидная аннотация (принимается всё), = Unknown.
            // Не попадает в PlatformTypeFactory (не platform-префикс), идёт сюда.
            // "Произвольный" — то же самое в данных платформы (bsl-context так
            // называет «любой тип»; генератор нормализует его в «Любое», но в ручных
            // оверрайдах и старых данных он встречается).
            "Любое" or "Any" or "Произвольный" or "Arbitrary" => Type.Unknown,
            // "ЛюбаяСсылка" — 1С-тип «ссылка на любой объект»: общего предка ссылок
            // в нашей системе типов нет, поэтому принимаем как «Любое» (иначе
            // `СтрокиДинамическогоСписка.Получить(Ссылка)` не принимал бы ни одну
            // ссылку — `ЛюбаяСсылка` оставалась бы типом-призраком).
            "ЛюбаяСсылка" or "AnyRef" => Type.Unknown,
            // В справке 1С часть «типов» — словесные описания, а не имена типов:
            // «Тип: Произвольный», «Элемент формы», «Тип ключа строки (ссылка для …)»,
            // «Возвращает позицию курсора». Идентификатор типа в TypedBSL пробелов
            // не содержит, а шаблоны вида «СправочникСсылка.&lt;Имя справочника&gt;»
            // узнаются по «&lt;»/«&lt;» и остаются как были. Такие описания дают
            // «Любое» (Unknown): иначе они всплывали в диагностиках как тип, которого
            // нет в языке («ожидается 'Тип ключа строки (…)'»).
            _ when IsProseTypeName(name) => Type.Unknown,
            _ => new NamedType(name),
        };
    }

    /// <summary>
    /// Похоже ли имя типа на словесное описание из справки 1С, а не на имя типа
    /// (см. <see cref="MapNamed"/>). Признак — пробел; шаблонные имена
    /// («&lt;Имя справочника&gt;», в JSON экранированные как <c>&amp;lt;…&amp;gt;</c>)
    /// словесными не считаются, хотя пробелы внутри плейсхолдера содержат.
    /// </summary>
    private static bool IsProseTypeName(string name)
        => name.IndexOf(' ') >= 0
           && name.IndexOf('<') < 0
           && name.IndexOf("&lt;", StringComparison.Ordinal) < 0;

    /// <summary>
    /// Парсит имя типа из внешнего источника (platform-functions.json,
    /// platform-types.json). <c>"Любое"</c> → <see cref="Type.Unknown"/>.
    /// Union через <c>|</c>: <c>"СправочникСсылка.X | Неопределено"</c> →
    /// <c>UnionType([RecordType(X), Undefined])</c>. Пустые сегменты
    /// (trailing/leading <c>|</c>) игнорируются.
    /// </summary>
    public static Type FromName(string name)
    {
        if (string.IsNullOrEmpty(name)) return Type.Unknown;
        if (name == "Любое" || name == "Any") return Type.Unknown;

        if (name.Contains('|'))
        {
            var parts = name.Split('|')
                .Select(p => p.Trim())
                .Where(p => p.Length > 0)
                .Select(FromName)
                .ToArray();
            return parts.Length == 0
                ? Type.Unknown
                : UnionType.Normalize(parts);
        }

        return MapNamed(name);
    }
}
