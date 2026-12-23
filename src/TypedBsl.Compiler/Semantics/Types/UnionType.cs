using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// Union-тип: A | B | C. Порядок альтернатив стабилен (first-occurrence),
/// дубликаты удаляются при создании, вложенные union'ы flatten'ятся.
///
/// Семантика совместимости (реализована в <see cref="TypeCompat"/>):
///   IsCompatible(Union, value)   → Any(alt → IsCompatible(alt, value))
///   IsCompatible(target, Union)  → All(alt → IsCompatible(target, alt))
/// То есть union в target-position permissive, в value-position строгий.
///
/// Equality — set-equality по альтернативам. Это отличается от record-equality
/// по умолчанию (IReadOnlyList сравнивается по ссылке), поэтому переопределено.
/// </summary>
public sealed record UnionType : Type
{
    public IReadOnlyList<Type> Alternatives { get; }

    public UnionType(IReadOnlyList<Type> alternatives)
    {
        var flat = new List<Type>(alternatives.Count);
        foreach (var a in alternatives)
        {
            if (a is UnionType nested)
                flat.AddRange(nested.Alternatives);
            else
                flat.Add(a);
        }
        Alternatives = flat.Distinct().ToList();
    }

    /// <summary>
    /// Нормализация: flatten + dedupe + collapse-single.
    /// Если после нормализации остаётся одна альтернатива — возвращает её
    /// напрямую (без UnionType-обёртки).
    ///
    /// R7: литерал, покрытый другой альтернативой (<c>Строка | "a"</c>),
    /// отбрасывается — множество значений от него не меняется.
    /// </summary>
    public static Type Normalize(IReadOnlyList<Type> alternatives)
    {
        var u = new UnionType(alternatives);
        var alts = u.Alternatives;
        if (alts.Any(a => a is LiteralType) && alts.Any(a => a is not LiteralType))
        {
            var kept = alts
                .Where(a => a is not LiteralType
                    || !alts.Any(o => o is not LiteralType && TypeCompat.IsCompatible(o, a)))
                .ToList();
            if (kept.Count != alts.Count)
                return kept.Count == 1 ? kept[0] : new UnionType(kept);
        }
        return alts.Count == 1 ? alts[0] : u;
    }

    public bool Equals(UnionType? other)
        => other is not null
        && Alternatives.Count == other.Alternatives.Count
        && Alternatives.ToHashSet().SetEquals(other.Alternatives);

    public override int GetHashCode()
    {
        int h = Alternatives.Count;
        foreach (var a in Alternatives) h ^= a.GetHashCode();
        return h;
    }

    public override string ToString() => string.Join(" | ", Alternatives);
}
