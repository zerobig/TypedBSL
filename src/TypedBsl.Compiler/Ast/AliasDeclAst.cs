using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Ast;

/// <summary>
/// P-2 (zod): union-алиас типа — <c>Псевдоним Схема = Zod_Объект | Zod_Массив;</c>.
///
/// Отличается от <c>Рекорд X = &lt;тип&gt;</c> (именованный производный Record):
/// алиас — <b>прозрачное</b> имя для выражения типа, а не новый номинальный тип.
/// Полей и методов у него нет, helper-функции конструктора в BSL не порождается,
/// а <c>Новый Схема(...)</c> невозможен: в рантайме альтернативы union'а —
/// разные функции-конструкторы, и выбор делает код пользователя
/// (<c>ЭтоТипЗнч</c>/<c>Выбор</c>).
/// </summary>
public sealed record AliasDeclAst(
    SourceSpan Span,
    string Name,
    TypeRef Type,
    bool IsExport = false,
    SourceSpan? NameSpan = null,
    IReadOnlyList<string>? GenericParams = null,
    bool HasAliasKeyword = true,
    IReadOnlyDictionary<string, TypeRef>? GenericParamBounds = null) : AstNode(Span)
{
    /// <summary>P3-12: параметры типа (<c>Псевдоним X&lt;T&gt; = ...</c>).</summary>
    public IReadOnlyList<string> GenericParamsOrEmpty
        => GenericParams ?? Array.Empty<string>();

    /// <summary>
    /// P3-12: bounds параметров типа (<c>Псевдоним X&lt;T: Число&gt; = ...</c> →
    /// <c>{ "T" → Число }</c>) — как у generic-Record'а.
    /// </summary>
    public IReadOnlyDictionary<string, TypeRef> GenericParamBoundsOrEmpty
        => GenericParamBounds ?? EmptyBounds;

    private static readonly IReadOnlyDictionary<string, TypeRef> EmptyBounds =
        new Dictionary<string, TypeRef>(StringComparer.Ordinal);
}
