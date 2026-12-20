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
