using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics;

public enum DiagnosticSeverity { Info, Warning, Error }

public sealed record Diagnostic(
    SourceSpan Span,
    string Message,
    DiagnosticSeverity Severity = DiagnosticSeverity.Error,
    string? Code = null)
{
    /// <summary>
    /// Файл, к которому относится диагностика (относительный путь от каталога
    /// манифеста) — заполняется проектным конвейером. В одиночном режиме и в
    /// LSP остаётся <c>null</c>: там файл известен вызывающему.
    /// </summary>
    public string? File { get; init; }
}
