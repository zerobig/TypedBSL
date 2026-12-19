using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Ast;

public sealed record LiteralExprAst(SourceSpan Span, object? Value, LiteralKind Kind) : ExprAst(Span);
public sealed record IdentifierExprAst(SourceSpan Span, string Name) : ExprAst(Span);
public sealed record MemberAccessExprAst(
    SourceSpan Span,
    ExprAst Target,
    string Member,
    SourceSpan? MemberSpan = null) : ExprAst(Span);
public sealed record IndexAccessExprAst(SourceSpan Span, ExprAst Target, ExprAst Index) : ExprAst(Span);
public sealed record CallExprAst(
    SourceSpan Span,
    ExprAst Target,
    IReadOnlyList<ExprAst?> Arguments,
    IReadOnlyList<SourceSpan>? ArgumentSeparators = null) : ExprAst(Span);
public sealed record BinaryExprAst(SourceSpan Span, ExprAst Left, BinaryOp Op, ExprAst Right) : ExprAst(Span);
public sealed record UnaryExprAst(SourceSpan Span, UnaryOp Op, ExprAst Operand) : ExprAst(Span);
public sealed record TernaryExprAst(SourceSpan Span, ExprAst Condition, ExprAst Then, ExprAst Else) : ExprAst(Span);
public sealed record NewExprAst(
    SourceSpan Span,
    QualifiedName? TypeName,
    ExprAst? TypeExpr,
    IReadOnlyList<ExprAst?> Arguments,
    SourceSpan? TypeNameSpan = null,
    IReadOnlyList<SourceSpan>? ArgumentSeparators = null) : ExprAst(Span);
public sealed record WaitExprAst(SourceSpan Span, ExprAst Operand) : ExprAst(Span);
