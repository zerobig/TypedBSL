using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Ast;

public abstract record AstNode(SourceSpan Span);
public abstract record StmtAst(SourceSpan Span) : AstNode(Span);
public abstract record ExprAst(SourceSpan Span) : AstNode(Span);

public sealed record QualifiedName(IReadOnlyList<string> Parts)
{
    public override string ToString() => string.Join(".", Parts);
}

public abstract record TypeRef(SourceSpan Span) : AstNode(Span);
public sealed record NamedTypeRef(
    SourceSpan Span,
    QualifiedName Name,
    IReadOnlyList<TypeRef>? TypeArgs = null) : TypeRef(Span)
{
    public IReadOnlyList<TypeRef> TypeArgsOrEmpty => TypeArgs ?? Array.Empty<TypeRef>();
}
public sealed record FunctionTypeRef(SourceSpan Span, IReadOnlyList<TypeRef> Parameters, TypeRef Return) : TypeRef(Span);
public sealed record UnionTypeRef(
    SourceSpan Span,
    IReadOnlyList<TypeRef> Alternatives) : TypeRef(Span);

public enum BinaryOp { Add, Sub, Mul, Div, Mod, And, Or, Eq, Neq, Lt, Gt, Lte, Gte, Coalesce }
public enum UnaryOp { Not, Minus, Plus }
public enum LiteralKind { Number, String, Boolean, Undefined, Null, Date }
