using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// R7: литеральный тип — строковый литерал в позиции типа: <c>"pickup"</c>,
/// <c>"pickup" | "delivery"</c>.
///
/// Смысл: множество допустимых значений сужается до перечисленных. Типичный
/// приём — дискриминант («вид» объекта) или закрытый набор кодов:
/// <c>Функция Доставить(Вид: "pickup" | "delivery")</c> — вызов
/// <c>Доставить("самолётом")</c> не скомпилируется.
///
/// Правила совместимости (<see cref="TypeCompat"/>):
/// <list type="bullet">
/// <item>литеральный тип совместим со своей базой (<c>Строка</c>): значение
/// <c>"pickup"</c> свободно передаётся туда, где ждут строку;</item>
/// <item>наоборот — нет: <c>Строка</c> в литеральный тип не идёт, значение
/// должно быть именно этим литералом (проверяет компилятор);</item>
/// <item>разные литералы несовместимы (<c>"pickup"</c> ≠ <c>"delivery"</c>).</item>
/// </list>
///
/// Литеральный тип сохраняется только там, где задан явно (аннотация
/// параметра/поля/возврата) или где значение — сам литерал в контексте такого
/// типа. В местах вывода типов литералы расширяются до базы
/// (<see cref="Widen"/>): <c>А = "pickup"</c> → <c>А: Строка</c>, как в TS
/// (<c>let x = "pickup"</c> → <c>string</c>).
///
/// В рантайме стирается: значение — обычная строка, кода не генерируется.
/// Пока только строки: числовых и булевых литеральных типов нет (нужны
/// токены в позиции типа — см. <c>docs/limitations.md</c>).
/// </summary>
public sealed record LiteralType(string Value) : Type
{
    /// <summary>База литерального типа — <c>Строка</c>.</summary>
    public PrimitiveType Base => Type.String;

    public override string ToString() => $"\"{Value}\"";

    /// <summary>
    /// Литеральный тип из исходного текста строкового литерала выражения
    /// (<c>"pickup"</c> → <c>pickup</c>, <c>"a""b"</c> → <c>a"b</c>).
    /// <c>null</c> — не одиночный однострочный литерал: многострочные строки и
    /// конкатенация соседних литералов (<c>"a" "b"</c>) остаются <c>Строка</c>.
    /// </summary>
    public static LiteralType? FromLiteralSource(object? raw)
    {
        if (raw is not string s) return null;
        if (s.Length < 2 || s[0] != '"' || s[^1] != '"') return null;
        if (s.IndexOf('\n') >= 0 || s.IndexOf('\r') >= 0) return null;

        var inner = s[1..^1];
        // Кавычки внутри допустимы только удвоенные (`""`); одиночная —
        // признак того, что рядом стоят два литерала (`"a" "b"`).
        for (var i = 0; i < inner.Length; i++)
        {
            if (inner[i] != '"') continue;
            if (i + 1 < inner.Length && inner[i + 1] == '"') { i++; continue; }
            return null;
        }
        return new LiteralType(inner.Replace("\"\"", "\""));
    }

    /// <summary>
    /// Расширение литеральных типов до баз: литерал → <c>Строка</c>, union
    /// литералов → <c>Строка</c>, рекурсивно в контейнерах и функциях.
    /// Применяется в местах вывода типов (новая переменная, элемент массива,
    /// поле структуры, возврат лямбды, ветви <c>Выбор</c>/тернарника).
    /// </summary>
    public static Type Widen(Type t) => t switch
    {
        LiteralType l => l.Base,
        UnionType u => UnionType.Normalize(u.Alternatives.Select(Widen).ToList()),
        ArrayType a => new ArrayType(Widen(a.Element)),
        MapType m => new MapType(Widen(m.Key), Widen(m.Value)),
        TupleType tp => new TupleType(tp.Elements.Select(Widen).ToList()),
        StructType s => new StructType(
            s.Fields.ToDictionary(kv => kv.Key, kv => Widen(kv.Value), StringComparer.Ordinal),
            s.HasUnknownFields),
        KeyAndValueType kv => new KeyAndValueType(Widen(kv.Key), Widen(kv.Value)),
        FunctionType f => new FunctionType(
            f.Parameters.Select(Widen).ToArray(), Widen(f.Return), f.OptionalCount),
        NamedTagType nt => new NamedTagType(Widen(nt.Base), nt.Tag),
        _ => t,
    };

    /// <summary>
    /// Есть ли в типе литеральная альтернатива: сам литерал или union, в котором
    /// он встречается. Нужно, чтобы отличать «литеральный» тип-контекст
    /// (<c>Массив&lt;"a" | "b"&gt;</c>) от обычного (<c>Массив&lt;Строка&gt;</c>)
    /// при проверке литералов.
    /// </summary>
    public static bool IsLiteralish(Type t) => t switch
    {
        LiteralType => true,
        UnionType u => u.Alternatives.Any(a => a is LiteralType),
        _ => false,
    };
}
