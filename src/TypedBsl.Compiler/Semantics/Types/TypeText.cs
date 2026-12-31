namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// Человекочитаемый текст типа — как его написали бы в исходнике TypedBSL:
/// <c>Число</c> / <c>Строка</c> / <c>Булево</c>,
/// <c>ТаблицаЗначений&lt;Данные&gt;</c>,
/// <c>Расширить&lt;Point, {Цвет: Строка}&gt;</c>.
///
/// Отличается от <see cref="object.ToString"/>: тот печатает тип «как в
/// диагностике» (примитивы — тоже по-русски, см. <see cref="PrimitiveType.ToString"/>),
/// а здесь тип раскрывается до исходниковой записи. Показ человеку —
/// подсказка LSP — идёт через <see cref="FormatShort"/>: там Record называется
/// по имени, а не списком полей.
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
    public static string Format(Type t, string? localModule = null)
        => Format(t, localModule, expandRecords: true);

    /// <summary>
    /// Краткий текст типа — для подсказок редактора (hover, detail completion,
    /// inlay hints): как в TypeScript/C#, именованный тип называется по имени,
    /// а не по составу полей.
    ///
    /// Отличия от <see cref="Format(Type, string?)"/>:
    /// • Record — только имя (<c>Точка</c>, <c>Пара&lt;Число&gt;</c>), без
    ///   списка полей: схема и так видна в completion после точки, а в
    ///   подсказке типа она превращается в шум;
    /// • union — перечисление имён альтернатив (<c>А | Б | В</c>): без
    ///   разворота альтернатив в поля строка остаётся читаемой, а длинный union
    ///   сворачивается в <c>А | Б | В | Г | … (+K)</c>;
    /// • открытая структура остаётся полями (<c>{Цвет: Строка}</c>): отдельного
    ///   имени, по которому её схему можно посмотреть, у неё нет.
    /// </summary>
    public static string FormatShort(Type t, string? localModule = null)
        => Format(t, localModule, expandRecords: false);

    /// <summary>Сколько альтернатив union показывать в краткой форме до
    /// сворачивания (дальше — «… (+K)», как в IDE C#/TS).</summary>
    private const int MaxShortUnionAlternatives = 4;

    /// <summary>
    /// Краткая форма union: имена альтернатив, длинный union сворачивается в
    /// «А | Б | В | Г | … (+K)» — чтобы подсказка не превращалась в портянку.
    /// </summary>
    private static string FormatUnionShort(UnionType u, string? localModule)
    {
        var alts = u.Alternatives;
        var shown = Math.Min(alts.Count, MaxShortUnionAlternatives);
        var text = string.Join(" | ",
            alts.Take(shown).Select(a => Format(a, localModule, expandRecords: false)));
        return alts.Count > shown ? $"{text} | … (+{alts.Count - shown})" : text;
    }

    private static string Format(Type t, string? localModule, bool expandRecords) => t switch
    {
        PrimitiveType { Kind: PrimitiveKind.Number } => "Число",
        PrimitiveType { Kind: PrimitiveKind.String } => "Строка",
        PrimitiveType { Kind: PrimitiveKind.Boolean } => "Булево",
        PrimitiveType { Kind: PrimitiveKind.Date } => "Дата",
        PrimitiveType { Kind: PrimitiveKind.Undefined } => "Неопределено",
        PrimitiveType { Kind: PrimitiveKind.Null } => "Null",
        ArrayType a => $"Массив<{Format(a.Element, localModule, expandRecords)}>",
        TupleType tp => $"Кортеж<{string.Join(", ", tp.Elements.Select(e => Format(e, localModule, expandRecords)))}>",
        NamedTagType bp => $"ИменованныйТип<{Format(bp.Base, localModule, expandRecords)}, \"{bp.Tag}\">",
        // R7: литеральный тип печатается как сам литерал: `"pickup"`.
        LiteralType lit => $"\"{lit.Value}\"",
        MapType m => $"Соответствие<{Format(m.Key, localModule, expandRecords)}, {Format(m.Value, localModule, expandRecords)}>",
        // Схема таблицы — по имени Record'а (как и в ValueTableType.ToString):
        // `ТаблицаЗначений<Данные>`, а не с развёрнутым списком колонок.
        ValueTableType v => $"ТаблицаЗначений<{RecordName(v.Row.Name, localModule)}>",
        // P2-15b: то же для выборки запроса со схемой.
        QuerySelectionType qs => $"ВыборкаИзРезультатаЗапроса<{RecordName(qs.Row.Name, localModule)}>",
        // P2-15i: результат запроса, дерево по группировкам и его строка/коллекция
        // строк — схема тоже по имени Record'а.
        QueryResultType qr => $"{QueryResultType.RegistryName}<{RecordName(qr.Row.Name, localModule)}>",
        TreeValueType tv => $"{TreeValueType.RegistryName}<{RecordName(tv.Row.Name, localModule)}>",
        TreeRowType tr => $"{TreeRowType.RegistryName}<{RecordName(tr.Row.Name, localModule)}>",
        TreeRowCollectionType tc =>
            $"{TreeRowCollectionType.RegistryName}<{RecordName(tc.Row.Name, localModule)}>",
        // P2-16c: коллекция объектов метаданных одного вида — вид в угловых скобках.
        MetadataCollectionType mc =>
            $"{MetadataCollectionType.RegistryName}<{mc.ElementType.QualifiedName}>",
        KeyAndValueType kv =>
            $"КлючИЗначение{{Ключ: {Format(kv.Key, localModule, expandRecords)}, Значение: {Format(kv.Value, localModule, expandRecords)}}}",
        // Record и структура сами знают свой текст (см. RecordType.ToString):
        // у производного Record'а схема уже в имени, у обычного — в списке полей.
        RecordType r => FormatRecord(r, localModule, expandRecords),
        StructType s => FormatStruct(s, localModule, expandRecords),
        UnionType u => expandRecords
            ? string.Join(" | ", u.Alternatives.Select(a => Format(a, localModule, expandRecords)))
            : FormatUnionShort(u, localModule),
        FunctionType f =>
            $"({string.Join(", ", f.Parameters.Select(p => Format(p, localModule, expandRecords)))}) => " +
            Format(f.Return, localModule, expandRecords),
        NamedType n => n.QualifiedName,
        PlatformType p => p.Name,
        UnknownType => "Любое",
        _ => t.ToString() ?? "?",
    };

    /// <summary>Record как <see cref="RecordType.ToString"/>, но с учётом
    /// <see cref="Format(Type, string?)"/> (локальный модуль без префикса).</summary>
    internal static string FormatRecord(RecordType r, string? localModule)
        => FormatRecord(r, localModule, expandRecords: true);

    private static string FormatRecord(RecordType r, string? localModule, bool expandRecords)
    {
        var name = RecordName(r.Name, localModule);
        // P2-10: инстанс generic-Record'а печатается аргументами (`Pair<Число>`).
        if (r.TypeArgs is { Count: > 0 } typeArgs)
            return $"{name}<{string.Join(", ", typeArgs.Select(a => Format(a, localModule, expandRecords)))}>";
        // Краткая форма (подсказки редактора): Record — это имя, список полей
        // в подсказке типа не печатаем.
        if (!expandRecords) return name;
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
                r.Fields.Select(f => $"{f.Name}: {Format(f.Type, localModule, expandRecords)}"));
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
        => FormatStruct(st, localModule, expandRecords: true);

    private static string FormatStruct(StructType st, string? localModule, bool expandRecords)
    {
        var fields = string.Join(", ",
            st.Fields.Select(kv => $"{kv.Key}: {Format(kv.Value, localModule, expandRecords)}"));
        if (!st.HasUnknownFields) return $"{{{fields}}}";
        return fields.Length == 0 ? "{...}" : $"{{{fields}, ...}}";
    }
}
