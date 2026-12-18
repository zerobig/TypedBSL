using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Ast;

public sealed record BlockStmtAst(SourceSpan Span, IReadOnlyList<StmtAst> Statements) : StmtAst(Span);
public sealed record VarDeclStmtAst(SourceSpan Span, VarDeclAst Decl) : StmtAst(Span);
public sealed record AssignmentStmtAst(SourceSpan Span, ExprAst Target, ExprAst Value) : StmtAst(Span);
public sealed record CallStmtAst(SourceSpan Span, CallExprAst Call) : StmtAst(Span);
public sealed record IfStmtAst(
    SourceSpan Span,
    ExprAst Condition,
    BlockStmtAst ThenBody,
    IReadOnlyList<(ExprAst Condition, BlockStmtAst Body)> ElseIfs,
    BlockStmtAst? ElseBody) : StmtAst(Span);
public sealed record WhileStmtAst(SourceSpan Span, ExprAst Condition, BlockStmtAst Body) : StmtAst(Span);
public sealed record ForStmtAst(SourceSpan Span, string Variable, SourceSpan VariableSpan, ExprAst From, ExprAst To, BlockStmtAst Body) : StmtAst(Span);
public sealed record ForEachStmtAst(SourceSpan Span, string Variable, SourceSpan VariableSpan, ExprAst In, BlockStmtAst Body) : StmtAst(Span);
public sealed record TryStmtAst(SourceSpan Span, BlockStmtAst TryBody, BlockStmtAst ExceptBody) : StmtAst(Span);
public sealed record ReturnStmtAst(SourceSpan Span, ExprAst? Value) : StmtAst(Span);
public sealed record ContinueStmtAst(SourceSpan Span) : StmtAst(Span);
public sealed record BreakStmtAst(SourceSpan Span) : StmtAst(Span);
public sealed record RaiseStmtAst(SourceSpan Span, ExprAst? Value) : StmtAst(Span);
public sealed record ExecuteStmtAst(SourceSpan Span, ExprAst Arg) : StmtAst(Span);
public sealed record GotoStmtAst(SourceSpan Span, string Label) : StmtAst(Span);
public sealed record LabelStmtAst(SourceSpan Span, string Name, StmtAst? Inner) : StmtAst(Span);
public sealed record AddHandlerStmtAst(SourceSpan Span, ExprAst Event, ExprAst Handler) : StmtAst(Span);
public sealed record RemoveHandlerStmtAst(SourceSpan Span, ExprAst Event, ExprAst Handler) : StmtAst(Span);
public sealed record WaitStmtAst(SourceSpan Span, ExprAst Operand) : StmtAst(Span);

/// <summary>#Область Имя</summary>
public sealed record RegionStmtAst(SourceSpan Span, string Name) : StmtAst(Span);

/// <summary>#КонецОбласти</summary>
public sealed record EndRegionStmtAst(SourceSpan Span) : StmtAst(Span);
