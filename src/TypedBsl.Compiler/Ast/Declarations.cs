using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Ast;

public sealed record VarDeclAst(
    SourceSpan Span, string Name, TypeRef? Type, bool IsExport, SourceSpan? NameSpan = null)
    : AstNode(Span);

public sealed record ParamAst(
    SourceSpan Span,
    string Name,
    TypeRef? Type,
    ExprAst? DefaultValue,
    bool ByVal,
    SourceSpan? NameSpan = null) : AstNode(Span);

public sealed record FuncDeclAst(
    SourceSpan Span,
    string Name,
    IReadOnlyList<ParamAst> Params,
    IReadOnlyList<VarDeclAst> LocalVars,
    TypeRef? ReturnType,
    BlockStmtAst Body,
    bool IsFunction,
    bool IsExport,
    bool IsAsync,
    IReadOnlyList<string> CompilerDirectives,
    MethodContext Context = MethodContext.Unknown,
    IReadOnlyList<string>? GenericParams = null,
    IReadOnlyList<StmtAst>? Preprocessors = null,
    IReadOnlyDictionary<string, TypeRef>? GenericParamBounds = null,
    SourceSpan? NameSpan = null) : AstNode(Span)
{
    public IReadOnlyList<string> GenericParamsOrEmpty
        => GenericParams ?? Array.Empty<string>();

    /// <summary>
    /// Preprocessors (#Область / #КонецОбласти перед объявлением функции).
    /// Эмитятся codegen'ом перед сигнатурой.
    /// </summary>
    public IReadOnlyList<StmtAst> PreprocessorsOrEmpty
        => Preprocessors ?? Array.Empty<StmtAst>();

    /// <summary>
    /// Bounds для generic-параметров: <c>{ "T" -> TypeRef(Число) }</c> для
    /// <c>Функция Id&lt;T: Число&gt;(X: T): T</c>. Параметры без bound'а
    /// в словаре отсутствуют (не null-значение).
    /// </summary>
    public IReadOnlyDictionary<string, TypeRef> GenericParamBoundsOrEmpty
        => GenericParamBounds ?? EmptyBounds;

    private static readonly IReadOnlyDictionary<string, TypeRef> EmptyBounds
        = new Dictionary<string, TypeRef>();
}

public sealed record ModuleAst(
    SourceSpan Span,
    IReadOnlyList<VarDeclAst> Variables,
    IReadOnlyList<FuncDeclAst> Declarations,
    BlockStmtAst TopLevelStatements,
    MethodContext DefaultContext = MethodContext.Unknown,
    string? ModuleName = null,
    IReadOnlyList<RecordDeclAst>? Records = null,
    IReadOnlyList<AliasDeclAst>? Aliases = null) : AstNode(Span)
{
    public IReadOnlyList<RecordDeclAst> RecordsOrEmpty => Records ?? Array.Empty<RecordDeclAst>();

    /// <summary>P-2: union-алиасы типов (<c>Псевдоним X = A | B;</c>).</summary>
    public IReadOnlyList<AliasDeclAst> AliasesOrEmpty => Aliases ?? Array.Empty<AliasDeclAst>();
}
