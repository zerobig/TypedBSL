using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Ast;

/// <summary>
/// Record с полями, опциональными методами и флагом <c>Экспорт</c>.
///
/// <c>Record Point(X: Число, Y: Число);</c> — внутренний для модуля.
/// <c>Record Point(X: Число, Y: Число) Экспорт;</c> — виден через
/// <c>#Использовать "A"</c> из других модулей.
///
/// Cross-module доступ — через <c>Новый Point(...)</c> с импортом
/// (см. ADR для whole-program compilation).
/// </summary>
public sealed record RecordDeclAst(
    SourceSpan Span,
    string Name,
    IReadOnlyList<ParamAst> Fields,
    IReadOnlyList<FuncDeclAst>? Methods = null,
    bool IsExport = false,
    SourceSpan? NameSpan = null) : AstNode(Span)
{
    public IReadOnlyList<FuncDeclAst> MethodsOrEmpty =>
        Methods ?? Array.Empty<FuncDeclAst>();
}
