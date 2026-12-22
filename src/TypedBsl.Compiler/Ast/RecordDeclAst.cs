using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Ast;

/// <summary>
/// Record с полями, опциональными методами и флагом <c>Экспорт</c>.
///
/// <c>Record Point(X: Число, Y: Число);</c> — внутренний для модуля.
/// <c>Record Point(X: Число, Y: Число) Экспорт;</c> — виден из других модулей
/// проекта (они все в манифесте, импортов в языке нет).
///
/// Cross-module доступ — по квалифицированному имени <c>A.Point</c>:
/// <c>Новый A.Point(...)</c>, аннотации <c>P: A.Point</c>, паттерны
/// <c>Когда A.Point =&gt;</c> (см. ADR для whole-program compilation).
///
/// P2-15h: вторая форма объявления — <b>именованный производный Record</b>:
/// <c>Рекорд ПолныйКонтакт = Расширить&lt;ДанныеОСтране, {УчастникЕАЭС: Булево}&gt;</c>.
/// Тогда поля в AST пусты (их даёт семантика из <see cref="AliasType"/>),
/// а сам Record — новый номинальный тип с именем <c>ПолныйКонтакт</c>.
/// </summary>
public sealed record RecordDeclAst(
    SourceSpan Span,
    string Name,
    IReadOnlyList<ParamAst> Fields,
    IReadOnlyList<FuncDeclAst>? Methods = null,
    bool IsExport = false,
    SourceSpan? NameSpan = null,
    TypeRef? AliasType = null,
    IReadOnlyList<string>? GenericParams = null,
    IReadOnlyDictionary<string, TypeRef>? GenericParamBounds = null) : AstNode(Span)
{
    public IReadOnlyList<FuncDeclAst> MethodsOrEmpty =>
        Methods ?? Array.Empty<FuncDeclAst>();

    /// <summary>Объявление-алиас (<c>Рекорд X = &lt;тип&gt;</c>)?</summary>
    public bool IsAlias => AliasType is not null;

    /// <summary>
    /// P2-10: параметры типа generic-Record'а (<c>Рекорд Pair&lt;T&gt;(...)</c>).
    /// Пусто у обычного Record'а.
    /// </summary>
    public IReadOnlyList<string> GenericParamsOrEmpty
        => GenericParams ?? Array.Empty<string>();

    /// <summary>
    /// Bounds generic-параметров Record'а: <c>{ "T" -> TypeRef(Число) }</c> для
    /// <c>Рекорд Pair&lt;T: Число&gt;(...)</c>. Параметры без bound'а в словаре
    /// отсутствуют (не null-значение).
    /// </summary>
    public IReadOnlyDictionary<string, TypeRef> GenericParamBoundsOrEmpty
        => GenericParamBounds ?? EmptyBounds;

    private static readonly IReadOnlyDictionary<string, TypeRef> EmptyBounds
        = new Dictionary<string, TypeRef>();
}
