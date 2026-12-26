using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// P-2 / P3-12: объявление алиаса типа — <c>Псевдоним Схема = A | B;</c>,
/// <c>Псевдоним X&lt;T&gt; = T | Неопределено;</c>.
///
/// Алиас — <b>прозрачное</b> имя, а не тип: в системе типов его нет. При ссылке
/// возвращается <see cref="Body"/> (для generic-алиаса — с подстановкой
/// аргументов, см. <see cref="Instantiate"/>), поэтому в совместимости типов
/// участвует только тело, а в BSL алиас ничего не порождает.
///
/// <see cref="TypeParams"/> — параметры типа объявления (<c>T</c>); <c>null</c> —
/// не-generic алиас. Для generic-алиаса <see cref="Body"/> — шаблон: параметры
/// представлены в нём <see cref="TypeVarType"/> (как поля generic-Record'а).
///
/// <see cref="TypeParamBounds"/> — bounds параметров (<c>Псевдоним X&lt;T: Число&gt;</c>
/// → <c>{ "T" → Число }</c>); параметры без bound'а отсутствуют.
/// </summary>
public sealed record TypeAlias(
    string Name,
    Type Body,
    IReadOnlyList<string>? TypeParams = null,
    IReadOnlyDictionary<string, Type>? TypeParamBounds = null)
{
    /// <summary>У алиаса есть параметры типа (<c>Псевдоним X&lt;T&gt;</c>)?</summary>
    public bool IsGeneric => TypeParams is { Count: > 0 };

    /// <summary>
    /// Тело алиаса для показа: если это union, ему проставляется имя алиаса
    /// (<see cref="UnionType.AliasName"/>), чтобы диагностика говорила
    /// «Статус», а не печатала развёрнутый список альтернатив.
    /// Идентичность типа не меняется: <see cref="UnionType"/> сравнивается по
    /// альтернативам, <c>AliasName</c> в равенстве не участвует.
    /// </summary>
    /// <param name="typeArgs">аргументы ссылки — для generic-алиаса имя печатается
    /// с ними (<c>X&lt;Число&gt;</c>).</param>
    public Type Named(Type body, IReadOnlyList<Type>? typeArgs = null)
    {
        if (body is not UnionType u || u.AliasName is not null) return body;
        var display = typeArgs is { Count: > 0 }
            ? $"{Name}<{string.Join(", ", typeArgs.Select(a => TypeText.Format(a)))}>"
            : Name;
        return u with { AliasName = display };
    }

    /// <summary>
    /// P3-12: подстановка аргументов ссылки в тело generic-алиаса
    /// (<c>X&lt;Строка&gt;</c> → <c>Body</c> с <c>T = Строка</c>), как
    /// <see cref="RecordType.Instantiate"/> у generic-схемы.
    /// <c>null</c>, если алиас не generic или передано неверное число аргументов.
    /// </summary>
    public Type? Instantiate(IReadOnlyList<Type> typeArgs)
    {
        if (TypeParams is not { Count: > 0 } parameters || typeArgs.Count != parameters.Count)
            return null;

        var subst = new Dictionary<string, Type>(StringComparer.Ordinal);
        for (var i = 0; i < parameters.Count; i++)
            subst[parameters[i]] = typeArgs[i];

        return TypeUnifier.Substitute(Body, subst);
    }
}
