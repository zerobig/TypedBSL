using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics;

public enum DiagnosticSeverity { Info, Warning, Error }

public sealed record Diagnostic(
    SourceSpan Span,
    string Message,
    DiagnosticSeverity Severity = DiagnosticSeverity.Error,
    string? Code = null);