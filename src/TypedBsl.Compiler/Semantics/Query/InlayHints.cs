using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Types;

namespace TypedBsl.Compiler.Semantics.Query;

public enum InlayHintKind
{
    /// <summary>Выведенный тип переменной (<c>: Число</c>).</summary>
    Type,
    /// <summary>Имя поля конструктора Record'а (<c>X:</c>).</summary>
    Parameter,
}

/// <summary>Подсказка в тексте (LSP <c>textDocument/inlayHint</c>). Координаты —
/// 1-based line, 0-based column, как везде в компиляторе.</summary>
public sealed record InlayHintInfo(int Line, int Column, string Label, InlayHintKind Kind);

/// <summary>
/// Inlay hints: (1) выведенный тип неявных переменных (<c>X = 5</c> без
/// <c>Перем X</c> — <c>X: Число</c>), (2) имена полей в позиционных вызовах
/// конструктора Record'а (<c>Новый Точка(1, 2)</c> → <c>X: 1, Y: 2</c>).
/// Порт подсказок типов управляется параметром <c>includeVariableTypes</c>:
/// длинные generic-типы (<c>ТаблицаЗначений&lt;…&gt;</c>) в тексте
/// загромождают код, поэтому в LSP они по умолчанию выключены
/// (настройка VS Code <c>typedbsl.inlayHints.variableTypes</c>).
/// </summary>
public static class InlayHints
{
    /// <param name="localModule">
    /// Имя текущего модуля: Record'ы этого модуля в подсказке печатаются без
    /// префикса модуля (<c>ТаблицаЗначений&lt;Данные&gt;</c>).
    /// </param>
    public static IReadOnlyList<InlayHintInfo> Compute(
        ModuleAst original,
        NavigationIndex index,
        Func<SourceSpan, Type?> typeAt,
        Func<NewExprAst, RecordType?> recordOf,
        bool includeVariableTypes = true,
        string? localModule = null)
    {
        var hints = new List<InlayHintInfo>();
        Walk(original, index, typeAt, recordOf, includeVariableTypes, localModule, hints);
        hints.Sort(static (a, b) =>
        {
            var c = a.Line.CompareTo(b.Line);
            return c != 0 ? c : a.Column.CompareTo(b.Column);
        });
        return hints;
    }

    private static void Walk(
        AstNode node,
        NavigationIndex index,
        Func<SourceSpan, Type?> typeAt,
        Func<NewExprAst, RecordType?> recordOf,
        bool includeVariableTypes,
        string? localModule,
        List<InlayHintInfo> hints)
    {
        switch (node)
        {
            case AssignmentStmtAst { Target: IdentifierExprAst id } a:
                if (includeVariableTypes) AddVariableHint(id, index, typeAt, localModule, hints);
                break;

            case NewExprAst n:
                AddConstructorHints(n, recordOf, hints);
                break;
        }

        foreach (var child in AstQuery.ChildrenOf(node))
            Walk(child, index, typeAt, recordOf, includeVariableTypes, localModule, hints);
    }

    /// <summary>Тип неявной переменной: только для первого присваивания
    /// (оно же объявление) и только без аннотации.</summary>
    private static void AddVariableHint(
        IdentifierExprAst id, NavigationIndex index, Func<SourceSpan, Type?> typeAt,
        string? localModule, List<InlayHintInfo> hints)
    {
        var occurrence = index.FindAt(id.Span.Line, id.Span.Column);
        if (occurrence is null) return;
        if (occurrence.Role != OccurrenceRole.Declaration) return;
        if (occurrence.Target.Kind is not (NavigationKind.LocalVariable or NavigationKind.ModuleVariable))
            return;
        if (!index.IsUntyped(occurrence.Target)) return;

        var type = typeAt(id.Span);
        if (type is null or UnknownType) return;

        hints.Add(new InlayHintInfo(
            occurrence.Span.Line, occurrence.Span.EndColumn,
            $": {ShortTypeText(type, localModule)}", InlayHintKind.Type));
    }

    /// <summary>Текст типа для подсказки: Record — просто имя (без модуля и схемы
    /// полей: `Точка`, а не `Модуль.Точка{X: Число}`), остальное — как в hover.</summary>
    private static string ShortTypeText(Type type, string? localModule)
        => type is RecordType rt && !DerivedRecords.IsDerivedName(rt.Name)
            ? NavigationLookup.SplitRecordName(rt.Name).Record
            : TypeText.Format(type, localModule);

    private static void AddConstructorHints(
        NewExprAst n, Func<NewExprAst, RecordType?> recordOf, List<InlayHintInfo> hints)
    {
        var record = recordOf(n);
        if (record is null || record.Fields.Count == 0) return;
        if (n.Arguments.Count != record.Fields.Count) return;

        for (var i = 0; i < n.Arguments.Count; i++)
        {
            if (n.Arguments[i] is not { } arg) return;
            hints.Add(new InlayHintInfo(
                arg.Span.Line, arg.Span.Column, $"{record.Fields[i].Name}:", InlayHintKind.Parameter));
        }
    }
}
