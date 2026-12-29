using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics;

public enum DiagnosticSeverity { Info, Warning, Error }

/// <summary>
/// Виды быстрых исправлений (P5-46) — по ним <see cref="Query.CodeActions"/>
/// понимает, какую правку строить по данным <see cref="Diagnostic.Fix"/>.
/// </summary>
public static class DiagnosticFixKinds
{
    /// <summary>Неисчерпывающий <c>Выбор</c>: <c>Data</c> — непокрытые типы
    /// (в текстовом виде, как их пишут в <c>Когда &lt;Тип&gt;</c>).</summary>
    public const string CaseExhaustive = "case-exhaustive";

    /// <summary>Функция без типа возврата: <c>Data</c> — [выведенный тип].</summary>
    public const string ReturnType = "return-type";

    /// <summary>Возврат <c>T | Неопределено</c> там, где объявлен <c>T</c>:
    /// правка — проверка на <c>Неопределено</c> перед оператором.</summary>
    public const string ReturnNullable = "return-nullable";
}

/// <summary>
/// Данные для быстрого исправления диагностики (P5-46): то, чего не видно по
/// AST — альтернативы union'а, выведенный тип возврата, объявленный тип.
/// Семантика кладёт их рядом с диагностикой, а <see cref="Query.CodeActions"/>
/// строит по ним текстовые правки (сама диагностика данных не хранит).
/// </summary>
public sealed record DiagnosticFix(string Kind, IReadOnlyList<string> Data);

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

    /// <summary>
    /// Данные быстрого исправления (P5-46): вид правки и её строковые данные
    /// (см. <see cref="DiagnosticFixKinds"/>). <c>null</c> — правки нет.
    /// </summary>
    public DiagnosticFix? Fix { get; init; }
}
