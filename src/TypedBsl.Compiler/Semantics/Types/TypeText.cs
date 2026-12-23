namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// Человекочитаемый текст типа — как его написали бы в исходнике TypedBSL:
/// <c>Число</c> / <c>Строка</c> / <c>Булево</c>,
/// <c>ТаблицаЗначений&lt;Данные&gt;</c>,
/// <c>Расширить&lt;Point, {Цвет: Строка}&gt;</c>.
///
/// Отличается от <see cref="object.ToString"/>: тот про диагностику и для
/// примитивов даёт английское <c>Number</c>/<c>String</c> (так и в сообщениях
/// об ошибках: <c>Cannot assign 'String' to 'Number'</c>). Показ человеку —
/// подсказка LSP — идёт через <see cref="Format"/>.
///
/// Второе назначение — канонический текст для имени производного Record'а
/// (<see cref="DerivedRecords"/>): там имя — это ещё и идентичность типа
/// (совместимость = равенство имён), поэтому закрытая структура рендерится
/// полями: иначе <c>Расширить&lt;Point, {Цвет: Строка}&gt;</c> и
/// <c>Расширить&lt;Point, {Цвет: Число}&gt;</c> получили бы одно имя.
/// </summary>
public static class TypeText
{
    /// <param name="localModule">
    /// Имя текущего модуля: Record'ы <b>этого</b> модуля печатаются без его
    /// префикса (<c>Данные</c>, а не <c>Модуль.Данные</c>) — как их пишут в
    /// исходнике. Чужие модули остаются квалифицированными
    /// (<c>Типы.Данные</c>). <c>null</c> — печатать как есть: диагностики
    /// компилятора и канонические имена производных Record'ов (там префикс —
    /// часть идентичности типа).
    /// </param>
    public static string Format(Type t, string? localModule = null) => t switch
    {
        PrimitiveType { Kind: PrimitiveKind.Number } => "Число",
        PrimitiveType { Kind: PrimitiveKind.String } => "Строка",
        PrimitiveType { Kind: PrimitiveKind.Boolean } => "Булево",
        PrimitiveType { Kind: PrimitiveKind.Date } => "Дата",
        PrimitiveType { Kind: PrimitiveKind.Undefined } => "Неопределено",
        PrimitiveType { Kind: PrimitiveKind.Null } => "Null",
        ArrayType a => $"Массив<{Format(a.Element, localModule)}>",
        TupleType tp => $"Кортеж<{string.Join(", ", tp.Elements.Select(e => Format(e, localModule)))}>",
        NamedTagType bp => $"ИменованныйТип<{Format(bp.Base, localModule)}, \"{bp.Tag}\">",
        // R7: литеральный тип печатается как сам литерал: `"pickup"`.
        LiteralType lit => $"\"{lit.Value}\"",
        MapType m => $"Соответствие<{Format(m.Key, localModule)}, {Format(m.Value, localModule)}>",
        // Схема таблицы — по имени Record'а (как и в ValueTableType.ToString):
        // `ТаблицаЗначений<Данные>`, а не с развёрнутым списком колонок.
        ValueTableType v => $"ТаблицаЗначений<{RecordName(v.Row.Name, localModule)}>",
        KeyAndValueType kv =>
            $"КлючИЗначение{{Ключ: {Format(kv.Key, localModule)}, Значение: {Format(kv.Value, localModule)}}}",
        // Record и структура сами знают свой текст (см. RecordType.ToString):
        // у производного Record'а схема уже в имени, у обычного — в списке полей.
        RecordType r => FormatRecord(r, localModule),
        StructType s => FormatStruct(s, localModule),
        UnionType u => string.Join(" | ", u.Alternatives.Select(a => Format(a, localModule))),
        FunctionType f =>
            $"({string.Join(", ", f.Parameters.Select(p => Format(p, localModule)))}) => " +
            Format(f.Return, localModule),
        NamedType n => n.QualifiedName,
        PlatformType p => p.Name,
        UnknownType => "Любое",
        _ => t.ToString() ?? "?",
    };

    /// <summary>Record как <see cref="RecordType.ToString"/>, но с учётом
    /// <see cref="Format(Type, string?)"/> (локальный модуль без префикса).</summary>
    internal static string FormatRecord(RecordType r, string? localModule)
    {
        var name = RecordName(r.Name, localModule);
        // P2-10: инстанс generic-Record'а печатается аргументами (`Pair<Число>`).
        if (r.TypeArgs is { Count: > 0 } typeArgs)
            return $"{name}<{string.Join(", ", typeArgs.Select(a => Format(a, localModule)))}>";
        // Производные Record'ы и проекции (`ПоляВ<…>`) целиком описаны именем —
        // поля не дублируем.
        if (DerivedRecords.IsDerivedName(r.Name) || TypeProjections.IsProjectionName(r.Name))
            return name;

        // P1-3b: самоссылающийся Record (`Record Узел(Следующий: Узел)`) в
        // fixpoint'е полей собирается послойно (см. SemanticAnalyzer, фаза C):
        // тип поля указывает на снапшот предыдущей итерации. Если печатать поля
        // вложенных снапшотов, текст типа разворачивается на глубину
        // `records.Count + 2`. Поэтому Record, уже печатаемый выше по стеку,
        // показывается одним именем: `Узел{Значение: Число, Следующий: Узел | Неопределено}`.
        _printing ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!_printing.Add(r.Name)) return name;
        try
        {
            var fields = string.Join(", ",
                r.Fields.Select(f => $"{f.Name}: {Format(f.Type, localModule)}"));
            return $"{name}{{{fields}}}";
        }
        finally
        {
            _printing.Remove(r.Name);
        }
    }

    /// <summary>Record'ы в процессе печати (P1-3b) — для обрыва рекурсии.</summary>
    [ThreadStatic] private static HashSet<string>? _printing;

    /// <summary>
    /// Имя Record'а для показа: префикс текущего модуля снимается
    /// (<c>Модуль.R</c> → <c>R</c>), в производном имени
    /// (<c>Расширить&lt;Модуль.R, …&gt;</c>) — внутри строки. Чужие модули
    /// не трогаем.
    /// </summary>
    public static string RecordName(string name, string? localModule)
    {
        if (string.IsNullOrEmpty(localModule)) return name;
        var prefix = localModule + ".";
        if (name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            return name[prefix.Length..];
        if (DerivedRecords.IsDerivedName(name) || TypeProjections.IsProjectionName(name))
            return name.Replace(prefix, string.Empty, StringComparison.OrdinalIgnoreCase);
        return name;
    }

    /// <summary>
    /// Структура полями: <c>{Цвет: Строка}</c>. Открытая структура
    /// (<see cref="StructType.HasUnknownFields"/>) — с многоточием:
    /// <c>{Цвет: Строка, ...}</c>, <c>{...}</c>.
    /// </summary>
    public static string FormatStruct(StructType st, string? localModule = null)
    {
        var fields = string.Join(", ",
            st.Fields.Select(kv => $"{kv.Key}: {Format(kv.Value, localModule)}"));
        if (!st.HasUnknownFields) return $"{{{fields}}}";
        return fields.Length == 0 ? "{...}" : $"{{{fields}, ...}}";
    }
}
