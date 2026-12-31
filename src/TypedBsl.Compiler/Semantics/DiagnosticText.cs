namespace TypedBsl.Compiler.Semantics;

/// <summary>
/// P4-30: текст диагностики одной строкой — общий для вывода CLI
/// (<c>typedbsl build</c>, <c>typedbsl test</c>) и отчётов CI
/// (<c>TypedBsl.Testing.JUnitReport</c>). Один формат на всех, чтобы
/// правила CI вроде <c>grep '\[type-mismatch\]'</c> работали и по логу, и по
/// XML-отчёту.
/// </summary>
/// <remarks>
/// <code>
/// Ошибка [type-mismatch] (src/Модуль.tbsl:5:10): Нельзя присвоить …
/// Предупреждение [self-assign] (7:3): Присваивание переменной самой себе
/// </code>
/// Диагностика без кода (<see cref="Diagnostic.Code"/> = <c>null</c>, сторонний
/// вызов) печатается в прежнем формате — без пустых скобок.
/// </remarks>
public static class DiagnosticText
{
    /// <summary>Подпись тяжести: «Ошибка» / «Предупреждение».</summary>
    public static string Severity(DiagnosticSeverity severity) => severity switch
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

    /// <summary>Строка диагностики: «Ошибка [type-mismatch] (file:5:10): текст».</summary>
    public static string Line(Diagnostic d) => d.Code is null
        ? $"{Severity(d.Severity)} {Position(d)}: {d.Message}"
        : $"{Severity(d.Severity)} [{d.Code}] {Position(d)}: {d.Message}";
}
