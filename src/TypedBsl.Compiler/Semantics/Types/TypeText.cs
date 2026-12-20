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
    public static string Format(Type t) => t switch
    {
        PrimitiveType { Kind: PrimitiveKind.Number } => "Число",
        PrimitiveType { Kind: PrimitiveKind.String } => "Строка",
        PrimitiveType { Kind: PrimitiveKind.Boolean } => "Булево",
        PrimitiveType { Kind: PrimitiveKind.Date } => "Дата",
        PrimitiveType { Kind: PrimitiveKind.Undefined } => "Неопределено",
        PrimitiveType { Kind: PrimitiveKind.Null } => "Null",
        ArrayType a => $"Массив<{Format(a.Element)}>",
        MapType m => $"Соответствие<{Format(m.Key)}, {Format(m.Value)}>",
        // Схема таблицы — по имени Record'а (как и в ValueTableType.ToString):
        // `ТаблицаЗначений<Данные>`, а не с развёрнутым списком колонок.
        ValueTableType v => $"ТаблицаЗначений<{v.Row.Name}>",
        KeyAndValueType kv => $"КлючИЗначение{{Ключ: {Format(kv.Key)}, Значение: {Format(kv.Value)}}}",
        // Record и структура сами знают свой текст (см. RecordType.ToString):
        // у производного Record'а схема уже в имени, у обычного — в списке полей.
        RecordType r => r.ToString(),
        StructType s => FormatStruct(s),
        UnionType u => string.Join(" | ", u.Alternatives.Select(Format)),
        FunctionType f => $"({string.Join(", ", f.Parameters.Select(Format))}) => {Format(f.Return)}",
        NamedType n => n.QualifiedName,
        PlatformType p => p.Name,
        UnknownType => "Любое",
        _ => t.ToString() ?? "?",
    };

    /// <summary>
    /// Структура полями: <c>{Цвет: Строка}</c>. Открытая структура
    /// (<see cref="StructType.HasUnknownFields"/>) — с многоточием:
    /// <c>{Цвет: Строка, ...}</c>, <c>{...}</c>.
    /// </summary>
    public static string FormatStruct(StructType st)
    {
        var fields = string.Join(", ", st.Fields.Select(kv => $"{kv.Key}: {Format(kv.Value)}"));
        if (!st.HasUnknownFields) return $"{{{fields}}}";
        return fields.Length == 0 ? "{...}" : $"{{{fields}, ...}}";
    }
}
