using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Cli;

/// <summary>
/// Текст для вывода CLI (P4-4: сообщения — по-русски, в одном месте).
/// </summary>
internal static class CliFormat
{
    /// <summary>Подпись диагностики в выводе: «Ошибка (5:10): …» / «Предупреждение (5:10): …».</summary>
    public static string SeverityText(DiagnosticSeverity severity) => severity switch
    {
        DiagnosticSeverity.Error => "Ошибка",
        DiagnosticSeverity.Warning => "Предупреждение",
        _ => severity.ToString(),
    };

    /// <summary>
    /// Позиция диагностики: «(5:10)» — если файл не известен (одиночный режим),
    /// «(src/Модуль.tbsl:5:10)» — в проектном режиме, где диагностики приходят
    /// от многих модулей и без имени файла непонятно, где искать.
    /// </summary>
    public static string Position(Diagnostic d) => d.File is null
        ? $"({d.Span.Line}:{d.Span.Column})"
        : $"({d.File}:{d.Span.Line}:{d.Span.Column})";

    /// <summary>Строка диагностики для вывода: «Ошибка (file:5:10): текст».</summary>
    public static string DiagnosticLine(Diagnostic d)
        => $"{SeverityText(d.Severity)} {Position(d)}: {d.Message}";
}
