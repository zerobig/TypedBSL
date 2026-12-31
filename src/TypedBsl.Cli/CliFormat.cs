using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Cli;

/// <summary>
/// Текст для вывода CLI (P4-4: сообщения — по-русски, в одном месте).
/// </summary>
/// <remarks>
/// P4-30: формат строки диагностики переехал в
/// <see cref="DiagnosticText"/> — он общий с отчётами CI, чтобы правило
/// <c>grep '\[type-mismatch\]'</c> работало и по логу, и по JUnit-XML.
/// </remarks>
public static class CliFormat
{
    /// <summary>Подпись диагностики в выводе: «Ошибка» / «Предупреждение».</summary>
    public static string SeverityText(DiagnosticSeverity severity) => DiagnosticText.Severity(severity);

    /// <summary>Позиция диагностики: «(5:10)» или «(src/Модуль.tbsl:5:10)».</summary>
    public static string Position(Diagnostic d) => DiagnosticText.Position(d);

    /// <summary>Строка диагностики для вывода: «Ошибка [type-mismatch] (file:5:10): текст».</summary>
    public static string DiagnosticLine(Diagnostic d) => DiagnosticText.Line(d);
}
