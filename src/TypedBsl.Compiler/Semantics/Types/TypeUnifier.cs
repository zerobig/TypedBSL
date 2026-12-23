using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Types;

public static class TypeUnifier
{
    public static bool TryUnifyInto(
        Dictionary<string, Type> subst, Type pattern, Type actual)
    {
        switch (pattern)
        {
            case TypeVarType tv:
                // Bound-проверка: actual должен быть совместим с bound.
                // Unify(TypeVar("T", Number), Number) → {T: Number}
                // Unify(TypeVar("T", Number), String) → false (Error)
                // Unify(TypeVar("T", null), X) → {T: X} — как раньше
                if (tv.Bound is not null && !TypeCompat.IsCompatible(tv.Bound, actual))
                    return false;
                // T ~ T (например, `(T) => T` против лямбды, чей ожидаемый тип —
                // он же `(T) => T`): связывать T с самим собой нельзя — иначе
                // subst["T"] = T и следующая попытка уходит в бесконечную
                // рекурсию (stack overflow на TryUnifyInto).
                if (actual is TypeVarType sameName
                    && sameName.Name.Equals(tv.Name, StringComparison.Ordinal))
                    return true;
                if (subst.TryGetValue(tv.Name, out var existing))
                {
                    if (existing is TypeVarType self && self.Name.Equals(tv.Name, StringComparison.Ordinal))
                        return true;
                    return TryUnifyInto(subst, existing, actual);
                }
                subst[tv.Name] = actual;
                return true;

            case UnknownType:
                return true;

            case ArrayType ap when actual is ArrayType aa:
                return TryUnifyInto(subst, ap.Element, aa.Element);

            // R4: именованный тип против именованного типа — тот же тег, базы унифицируются.
            case NamedTagType bp when actual is NamedTagType ba:
                return bp.Tag.Equals(ba.Tag, StringComparison.Ordinal)
                    && TryUnifyInto(subst, bp.Base, ba.Base);

            // R3: кортеж против кортежа — та же длина, поэлементно.
            case TupleType tp when actual is TupleType ta:
                if (tp.Arity != ta.Arity) return false;
                for (int i = 0; i < tp.Arity; i++)
                    if (!TryUnifyInto(subst, tp.Elements[i], ta.Elements[i]))
                        return false;
                return true;

            case MapType mp when actual is MapType ma:
                return TryUnifyInto(subst, mp.Key, ma.Key)
                    && TryUnifyInto(subst, mp.Value, ma.Value);

            case FunctionType fp when actual is FunctionType fa:
                if (fp.Parameters.Count != fa.Parameters.Count) return false;
                for (int i = 0; i < fp.Parameters.Count; i++)
                    if (!TryUnifyInto(subst, fp.Parameters[i], fa.Parameters[i]))
                        return false;
                return TryUnifyInto(subst, fp.Return, fa.Return);

            // P2-10: инстанс generic-Record'а в позиции параметра:
            // `Читать<T>(С: Схема<T>)` при вызове `Читать(Схема<Число>)` → T = Число.
            // Схема (TypeArgs == null) совместима с любым инстансом (как в
            // TypeCompat) — связывать нечего.
            case RecordType rp when actual is RecordType ra:
                if (!rp.Name.Equals(ra.Name, StringComparison.OrdinalIgnoreCase))
                    return false;
                if (rp.TypeArgs is null || ra.TypeArgs is null)
                    return true;
                if (rp.TypeArgs.Count != ra.TypeArgs.Count)
                    return false;
                for (int i = 0; i < rp.TypeArgs.Count; i++)
                    if (!TryUnifyInto(subst, rp.TypeArgs[i], ra.TypeArgs[i]))
                        return false;
                return true;

            case StructType sp when actual is StructType sa:
                foreach (var (k, pt) in sp.Fields)
                {
                    if (!sa.Fields.TryGetValue(k, out var at)) return false;
                    if (!TryUnifyInto(subst, pt, at)) return false;
                }
                return true;

            case UnionType up:
                return TryUnifyUnion(subst, up, actual);

            default:
                return TypeCompat.IsCompatible(pattern, actual);
        }
    }

    public static Type Substitute(Type t, IReadOnlyDictionary<string, Type> subst)
        => t switch
        {
            TypeVarType tv when subst.TryGetValue(tv.Name, out var r) => r,
            ArrayType at => new ArrayType(Substitute(at.Element, subst)),
            TupleType tt => new TupleType(tt.Elements.Select(e => Substitute(e, subst)).ToList()),
            NamedTagType bt => new NamedTagType(Substitute(bt.Base, subst), bt.Tag),
            MapType mt => new MapType(
                Substitute(mt.Key, subst),
                Substitute(mt.Value, subst)),
            KeyAndValueType kv => new KeyAndValueType(
                Substitute(kv.Key, subst),
                Substitute(kv.Value, subst)),
            FunctionType ft => new FunctionType(
                ft.Parameters.Select(p => Substitute(p, subst)).ToArray(),
                Substitute(ft.Return, subst),
                ft.OptionalCount),
            StructType st => new StructType(
                st.Fields.ToDictionary(
                    kv => kv.Key,
                    kv => Substitute(kv.Value, subst),
                    StringComparer.Ordinal),
                st.HasUnknownFields),
            UnionType ut => UnionType.Normalize(
                ut.Alternatives.Select(a => Substitute(a, subst)).ToArray()),
            // P2-10: инстанс generic-Record'а — подстановка в аргументы
            // (`Pair<Array<T>>` при `T → Число` → `Pair<Массив<Число>>`).
            RecordType rt when rt.TypeArgs is not null
                => rt.Instantiate(rt.TypeArgs.Select(a => Substitute(a, subst)).ToArray()) ?? rt,
            _ => t,
        };

    public static bool HasTypeVars(Type t) => t switch
    {
        TypeVarType => true,
        ArrayType at => HasTypeVars(at.Element),
        TupleType tt => tt.Elements.Any(HasTypeVars),
        NamedTagType bt => HasTypeVars(bt.Base),
        MapType mt => HasTypeVars(mt.Key) || HasTypeVars(mt.Value),
        KeyAndValueType kv => HasTypeVars(kv.Key) || HasTypeVars(kv.Value),
        FunctionType ft => ft.Parameters.Any(HasTypeVars) || HasTypeVars(ft.Return),
        StructType st => st.Fields.Values.Any(HasTypeVars),
        UnionType ut => ut.Alternatives.Any(HasTypeVars),
        RecordType rt => rt.TypeArgs is not null && rt.TypeArgs.Any(HasTypeVars),
        _ => false,
    };

    /// <summary>
    /// Unify <c>Union([alt1, alt2, ...])</c> с <paramref name="actual"/>.
    ///
    /// Стратегия:
    /// 1. Каждая альтернатива unify-ится в локальную копию <paramref name="subst"/>.
    /// 2. Нет успехов → <c>false</c>.
    /// 3. Один успех → merge, <c>true</c>.
    /// 4. Больше одного — приоритет TypeVar-альтернативе (TS-style inference):
    ///    ровно один TypeVar-success → merge его; несколько → ambiguity (false);
    ///    ни одного → сравнить биндинги (идентичны → merge первого, иначе false).
    ///
    /// Multi-TypeVar union (<c>T | U</c>) без внешних привязок → ambiguity:
    /// <c>F&lt;T,U&gt;(X: T | U)</c> и <c>F(5)</c> — нельзя выбрать, какой bind.
    /// </summary>
    private static bool TryUnifyUnion(
        Dictionary<string, Type> subst, UnionType union, Type actual)
    {
        var successes = new List<Dictionary<string, Type>>();
        var typeVarSuccesses = new List<Dictionary<string, Type>>();

        foreach (var alt in union.Alternatives)
        {
            var localSubst = new Dictionary<string, Type>(subst, StringComparer.Ordinal);
            if (!TryUnifyInto(localSubst, alt, actual)) continue;
            successes.Add(localSubst);
            if (alt is TypeVarType) typeVarSuccesses.Add(localSubst);
        }

        if (successes.Count == 0) return false;
        if (successes.Count == 1) { MergeInto(subst, successes[0]); return true; }

        if (typeVarSuccesses.Count == 1)
        {
            MergeInto(subst, typeVarSuccesses[0]);
            return true;
        }
        if (typeVarSuccesses.Count > 1)
            return false;  // multi-TypeVar ambiguity

        var first = successes[0];
        for (int i = 1; i < successes.Count; i++)
            if (!SameBindings(first, successes[i])) return false;

        MergeInto(subst, first);
        return true;
    }

    /// <summary>
    /// Добавляет в <paramref name="target"/> биндинги из <paramref name="source"/>,
    /// не перезаписывая существующие ключи. Конфликтов быть не может:
    /// <see cref="TryUnifyInto"/> при существующем биндинге вызывает
    /// рекурсивную проверку и возвращает <c>false</c> при несовместимости.
    /// </summary>
    private static void MergeInto(
        Dictionary<string, Type> target, Dictionary<string, Type> source)
    {
        foreach (var (k, v) in source)
            if (!target.ContainsKey(k))
                target[k] = v;
    }

    /// <summary>Два биндинг-словаря эквивалентны (по совместимости в обе стороны).</summary>
    private static bool SameBindings(
        Dictionary<string, Type> a, Dictionary<string, Type> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (k, v) in a)
        {
            if (!b.TryGetValue(k, out var bv)) return false;
            if (!TypeCompat.IsCompatible(v, bv)) return false;
            if (!TypeCompat.IsCompatible(bv, v)) return false;
        }
        return true;
    }
}
