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
///
/// В generic-Record'е (<c>Рекорд Схема&lt;T&gt;</c>) <c>ЭтотТип</c> — инстанс с
/// параметрами самого Record'а: <c>Схема&lt;T&gt;</c> (см. <see cref="SelfTarget"/>).
/// Так самоссылающиеся схемы (<c>Функция Необязательное(): ЭтотТип | Неопределено</c>)
/// сохраняют связь с параметром типа.
/// </summary>
public static class SelfType
{
    /// <summary>Имя Self-типа в исходнике (<c>ЭтотТип</c>).</summary>
    public const string Name = "ЭтотТип";

    /// <summary>
    /// Контекст подстановки Self-типа: имя Record'а и его параметры типа.
    ///
    /// В generic-Record'е <c>ЭтотТип</c> — не «сырая» схема, а инстанс с
    /// параметрами самого Record'а: в <c>Рекорд Схема&lt;T&gt;</c> это
    /// <c>Схема&lt;T&gt;</c>. Сырая схема потеряла бы связь значения с
    /// параметром типа (<c>С.Необязательное()</c> вернуло бы
    /// <c>Схема&lt;T | Неопределено&gt;</c> с несвязанным <c>T</c>).
    /// </summary>
    public readonly record struct SelfTarget(string Name, IReadOnlyList<string>? TypeParams = null);

    /// <summary>Имя в позиции типа — Self-тип (<c>ЭтотТип</c>, регистр не важен)?</summary>
    public static bool IsName(string? name)
        => name is not null && name.Equals(Name, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Аргументы типа для <c>ЭтотТип</c> без явно указанных аргументов:
    /// в generic-Record'е — параметры самого Record'а (<c>Схема&lt;T&gt;</c>),
    /// иначе <c>null</c> (обычное имя без аргументов).
    /// </summary>
    public static IReadOnlyList<TypeRef>? TypeParamRefs(
        SourceSpan span, IReadOnlyList<string>? typeParams)
        => typeParams is { Count: > 0 }
            ? typeParams
                .Select(p => (TypeRef)new NamedTypeRef(span, new QualifiedName(new[] { p })))
                .ToList()
            : null;

    /// <summary>
    /// Подстановка Self-типа: <c>ЭтотТип</c> → имя Record'а из
    /// <paramref name="self"/> (в generic-Record'е — с аргументами типа)
    /// рекурсивно по аргументам generic-типов, union'ам, функциональным типам
    /// и структурным литералам. <paramref name="self"/> = <c>null</c> —
    /// подстановка не нужна (ref остаётся как есть).
    /// </summary>
    public static TypeRef? Substitute(TypeRef? tref, SelfTarget? self)
    {
        if (tref is null || self is null) return tref;
        var target = self.Value;

        switch (tref)
        {
            case NamedTypeRef named:
                if (IsSelfParts(named.Name))
                {
                    var selfArgs = named.TypeArgs is not null
                        ? named.TypeArgs.Select(a => Substitute(a, self)!).ToList()
                        : TypeParamRefs(named.Span, target.TypeParams);
                    return named with
                    {
                        Name = new QualifiedName(new[] { target.Name }),
                        TypeArgs = selfArgs,
                    };
                }
                if (named.TypeArgs is null) return named;
                return named with
                {
                    TypeArgs = named.TypeArgs.Select(a => Substitute(a, self)!).ToList(),
                };

            case UnionTypeRef union:
                return union with
                {
                    Alternatives = union.Alternatives
                        .Select(a => Substitute(a, self)!).ToList(),
                };

            case FunctionTypeRef fn:
                return fn with
                {
                    Parameters = fn.Parameters.Select(a => Substitute(a, self)!).ToList(),
                    Return = Substitute(fn.Return, self)!,
                };

            case StructTypeRef st:
                return st with
                {
                    Fields = st.Fields.ToDictionary(
                        kv => kv.Key,
                        kv => Substitute(kv.Value, self)!,
                        StringComparer.Ordinal),
                };

            default:
                return tref;
        }
    }

    /// <summary>Неквалифицированное имя ровно из одного сегмента <c>ЭтотТип</c>?</summary>
    public static bool IsSelfParts(QualifiedName name)
        => name.Parts.Count == 1 && IsName(name.Parts[0]);
}
