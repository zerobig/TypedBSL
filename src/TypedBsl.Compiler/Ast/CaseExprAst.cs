using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Ast;

/// <summary>
/// <c>Выбор X Когда 0 => "a" Когда Ok => X.Value Иначе => "b" КонецВыбора</c>.
/// Синтаксис expression-позиции (<c>x = Выбор...</c>, <c>Возврат Выбор...</c>).
///
/// Selector — предмет анализа: значение сравнивается с литералами,
/// тип сравнивается с Record-идентификаторами в type patterns.
///
/// Паттерны различаются по AST-узлу:
///   <see cref="LiteralCasePatternAst"/> — <c>Когда 0</c>, <c>Когда "abc"</c>, <c>Когда Неопределено</c>
///   <see cref="TypeCasePatternAst"/>    — <c>Когда Ok</c>, <c>Когда A.Point</c> (Record)
/// <c>Иначе</c> — wildcard-ветка (<see cref="Else"/>, без паттерна).
///
/// Семантика exhaustiveness: если selector — union, все его alternatives
/// должны быть покрыты type-паттернами (или присутствовать <see cref="Else"/>).
/// </summary>
public sealed record CaseExprAst(
    SourceSpan Span,
    ExprAst Selector,
    IReadOnlyList<CaseBranchAst> Branches,
    ExprAst? Else) : ExprAst(Span);

/// <summary>
/// Ветка <c>Когда P1 | P2 Если guard => body</c>.
/// <see cref="Patterns"/> — альтернативы or-паттерна (P2-2c), всегда непустой список;
/// при одном паттерне поведение прежнее. <see cref="Guard"/> — опциональное
/// дополнительное условие (P2-2b): ветка срабатывает, только если оно истинно,
/// и не участвует в проверке полноты.
/// </summary>
public sealed record CaseBranchAst(
    SourceSpan Span,
    IReadOnlyList<CasePatternAst> Patterns,
    ExprAst Body,
    ExprAst? Guard = null) : AstNode(Span);

public abstract record CasePatternAst(SourceSpan Span) : AstNode(Span);

public sealed record LiteralCasePatternAst(
    SourceSpan Span,
    LiteralExprAst Value) : CasePatternAst(Span);

public sealed record TypeCasePatternAst(
    SourceSpan Span,
    QualifiedName TypeName) : CasePatternAst(Span);
