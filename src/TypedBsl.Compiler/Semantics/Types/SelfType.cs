using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// P-6: Self-тип Record'а — <c>ЭтотТип</c> в объявлении Record'а означает сам
/// этот Record. Ориентир — <c>this</c>-тип TypeScript и <c>Self</c> в Rust:
/// метод, возвращающий «себя», объявляется <c>Функция Клон(): ЭтотТип</c>
/// вместо повтора имени (а у именованного производного
/// <c>Рекорд X = Расширить&lt;Базовый, ...&gt;</c> — это именно <c>X</c>,
/// а не базовый Record).
///
/// Язык решается подстановкой в AST до семантики
/// (<c>SelfTypeSubstitutePass</c>): <c>ЭтотТип</c> — не новый тип и не
/// обобщение, а синоним имени Record'а в его же объявлении, поэтому работает
/// везде, где допустимо имя типа: поля, параметры и возврат методов, локальные
/// аннотации, <c>Новый ЭтотТип(...)</c>, <c>ЭтоТипЗнч(X, ЭтотТип)</c>,
/// <c>Когда ЭтотТип =&gt;</c>, <c>ТаблицаЗначений&lt;ЭтотТип&gt;</c>.
///
/// Record'ы в TypedBSL не наследуются (методы производных не наследуют), так
/// что «полиморфизма Self» здесь нет by design: подстановка всегда даёт имя
/// того Record'а, внутри которого написано <c>ЭтотТип</c>.
/// </summary>
public static class SelfType
{
    /// <summary>Имя Self-типа в исходнике (<c>ЭтотТип</c>).</summary>
    public const string Name = "ЭтотТип";

    /// <summary>Имя в позиции типа — Self-тип (<c>ЭтотТип</c>, регистр не важен)?</summary>
    public static bool IsName(string? name)
        => name is not null && name.Equals(Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Подстановка Self-типа: <c>ЭтотТип</c> → <paramref name="recordName"/>
    /// рекурсивно по аргументам generic-типов, union'ам, функциональным типам
    /// и структурным литералам. <paramref name="recordName"/> = <c>null</c> —
    /// подстановка не нужна (ref остаётся как есть).
    /// </summary>
    public static TypeRef? Substitute(TypeRef? tref, string? recordName)
    {
        if (tref is null || recordName is null) return tref;

        switch (tref)
        {
            case NamedTypeRef named:
                if (IsSelfParts(named.Name))
                {
                    var selfArgs = named.TypeArgs?
                        .Select(a => Substitute(a, recordName)!).ToList();
                    return named with
                    {
                        Name = new QualifiedName(new[] { recordName }),
                        TypeArgs = selfArgs,
                    };
                }
                if (named.TypeArgs is null) return named;
                return named with
                {
                    TypeArgs = named.TypeArgs.Select(a => Substitute(a, recordName)!).ToList(),
                };

            case UnionTypeRef union:
                return union with
                {
                    Alternatives = union.Alternatives
                        .Select(a => Substitute(a, recordName)!).ToList(),
                };

            case FunctionTypeRef fn:
                return fn with
                {
                    Parameters = fn.Parameters.Select(a => Substitute(a, recordName)!).ToList(),
                    Return = Substitute(fn.Return, recordName)!,
                };

            case StructTypeRef st:
                return st with
                {
                    Fields = st.Fields.ToDictionary(
                        kv => kv.Key,
                        kv => Substitute(kv.Value, recordName)!,
                        StringComparer.Ordinal),
                };

            default:
                return tref;
        }
    }

    /// <summary>
    /// Вхождения Self-типа в выражении типа (span'ы <c>ЭтотТип</c>) — для
    /// диагностик там, где подстановка невозможна (generic-Record: непонятно,
    /// <c>Pair&lt;Чего&gt;</c>).
    /// </summary>
    public static IEnumerable<SourceSpan> FindSelfSpans(TypeRef? tref)
    {
        switch (tref)
        {
            case NamedTypeRef named:
                if (IsSelfParts(named.Name)) yield return named.Span;
                foreach (var arg in named.TypeArgsOrEmpty)
                    foreach (var span in FindSelfSpans(arg))
                        yield return span;
                yield break;

            case UnionTypeRef union:
                foreach (var alt in union.Alternatives)
                    foreach (var span in FindSelfSpans(alt))
                        yield return span;
                yield break;

            case FunctionTypeRef fn:
                foreach (var p in fn.Parameters)
                    foreach (var span in FindSelfSpans(p))
                        yield return span;
                foreach (var span in FindSelfSpans(fn.Return))
                    yield return span;
                yield break;

            case StructTypeRef st:
                foreach (var field in st.Fields.Values)
                    foreach (var span in FindSelfSpans(field))
                        yield return span;
                yield break;
        }
    }

    /// <summary>Неквалифицированное имя ровно из одного сегмента <c>ЭтотТип</c>?</summary>
    public static bool IsSelfParts(QualifiedName name)
        => name.Parts.Count == 1 && IsName(name.Parts[0]);
}
