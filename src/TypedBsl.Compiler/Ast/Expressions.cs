using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Ast;

public sealed record LiteralExprAst(SourceSpan Span, object? Value, LiteralKind Kind) : ExprAst(Span);
public sealed record IdentifierExprAst(SourceSpan Span, string Name) : ExprAst(Span);
/// <summary>
/// Обращение к члену: <c>Заказ.Клиент</c>, <c>Заказ?.Клиент</c> (P3-21).
/// <c>Safe</c> (<c>?.</c>) — опциональная цепочка: если <c>Target</c> равен
/// <c>Неопределено</c>, обращение не вычисляется, результат —
/// <c>Неопределено</c>; тип выражения — «тип члена | Неопределено».
/// <c>Safe</c> разворачивается в тернарник <c>NullSafeDesugarPass</c>, до
/// кодогенерации не доживает.
/// </summary>
public sealed record MemberAccessExprAst(
    SourceSpan Span,
    ExprAst Target,
    string Member,
    SourceSpan? MemberSpan = null,
    bool Safe = false) : ExprAst(Span);
public sealed record IndexAccessExprAst(SourceSpan Span, ExprAst Target, ExprAst Index) : ExprAst(Span);
/// <summary>
/// Вызов. <c>Incomplete</c> — синтетический вызов из <c>callStatement</c> с
/// trailing dot (<c>Модуль.</c>, <c>X.</c>, <c>X.Поле.</c>, правило
/// <c>incompleteAccess</c>): это не вызов, а недописанное обращение. Семантика
/// типизирует такой узел как обращение к <c>Target</c> и не выдаёт «функция не
/// найдена» (P4-21a, P2-13).
/// </summary>
public sealed record CallExprAst(
    SourceSpan Span,
    ExprAst Target,
    IReadOnlyList<ExprAst?> Arguments,
    IReadOnlyList<SourceSpan>? ArgumentSeparators = null,
    bool Incomplete = false) : ExprAst(Span);
public sealed record BinaryExprAst(SourceSpan Span, ExprAst Left, BinaryOp Op, ExprAst Right) : ExprAst(Span);
public sealed record UnaryExprAst(SourceSpan Span, UnaryOp Op, ExprAst Operand) : ExprAst(Span);
public sealed record TernaryExprAst(SourceSpan Span, ExprAst Condition, ExprAst Then, ExprAst Else) : ExprAst(Span);
public sealed record NewExprAst(
    SourceSpan Span,
    QualifiedName? TypeName,
    ExprAst? TypeExpr,
    IReadOnlyList<ExprAst?> Arguments,
    SourceSpan? TypeNameSpan = null,
    IReadOnlyList<SourceSpan>? ArgumentSeparators = null,
    IReadOnlyList<TypeRef>? TypeArgs = null) : ExprAst(Span)
{
    /// <summary>
    /// P3-16: generic-аргументы в <c>Новый</c> — <c>Новый ТаблицаЗначений&lt;Данные&gt;()</c>.
    /// Резолвятся тем же <c>ResolveTypeRef</c>, что и аргументы аннотации.
    /// </summary>
    public IReadOnlyList<TypeRef> TypeArgsOrEmpty => TypeArgs ?? Array.Empty<TypeRef>();
}
public sealed record WaitExprAst(SourceSpan Span, ExprAst Operand) : ExprAst(Span);
