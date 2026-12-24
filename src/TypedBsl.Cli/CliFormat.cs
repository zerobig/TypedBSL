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
}
