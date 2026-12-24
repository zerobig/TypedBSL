using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Types;

namespace TypedBsl.Compiler.Semantics.Query;

/// <summary>Вид символа в структуре файла (Outline / breadcrumbs / Ctrl+Shift+O).</summary>
public enum DocumentSymbolKind
{
    Function,
    Procedure,
    Record,
    /// <summary>P-2: union-алиас типа (<c>Псевдоним Схема = A | B;</c>).</summary>
    Alias,
    Field,
    Method,
    Variable,
}

/// <summary>Элемент структуры файла: <see cref="Span"/> — полный диапазон
/// объявления (Range), <see cref="NameSpan"/> — диапазон имени (SelectionRange).</summary>
public sealed record DocumentSymbolInfo(
    string Name,
    string? Detail,
    DocumentSymbolKind Kind,
    SourceSpan Span,
    SourceSpan NameSpan,
    IReadOnlyList<DocumentSymbolInfo> Children);

/// <summary>
/// Структура файла (LSP <c>textDocument/documentSymbol</c>): Records (с полями и
/// методами), функции, переменные модуля. Строится по исходному AST; порядок —
/// как в файле. <c>#Область</c> не показываем — VS Code сворачивает их сам.
/// </summary>
public static class DocumentSymbols
{
    public static IReadOnlyList<DocumentSymbolInfo> Compute(ModuleAst module)
    {
        var result = new List<DocumentSymbolInfo>();

        foreach (var v in module.Variables)
            result.Add(new DocumentSymbolInfo(
                v.Name, TypeDetail(v.Type), DocumentSymbolKind.Variable,
                v.Span, NameRange(v.NameSpan, v.Span, v.Name),
                Array.Empty<DocumentSymbolInfo>()));

        foreach (var f in module.Declarations)
            result.Add(new DocumentSymbolInfo(
                f.Name, null, f.IsFunction ? DocumentSymbolKind.Function : DocumentSymbolKind.Procedure,
                f.Span, NameRange(f.NameSpan, f.Span, f.Name),
                Array.Empty<DocumentSymbolInfo>()));

        foreach (var r in module.RecordsOrEmpty)
        {
            var children = new List<DocumentSymbolInfo>();
            foreach (var field in r.Fields)
                children.Add(new DocumentSymbolInfo(
                    field.Name, TypeDetail(field.Type), DocumentSymbolKind.Field,
                    field.Span, NameRange(field.NameSpan, field.Span, field.Name),
                    Array.Empty<DocumentSymbolInfo>()));
            foreach (var m in r.MethodsOrEmpty)
                children.Add(new DocumentSymbolInfo(
                    m.Name, null, DocumentSymbolKind.Method,
                    m.Span, NameRange(m.NameSpan, m.Span, m.Name),
                    Array.Empty<DocumentSymbolInfo>()));

            children.Sort(static (a, b) => ComparePosition(a.Span, b.Span));

            result.Add(new DocumentSymbolInfo(
                r.Name, null, DocumentSymbolKind.Record,
                r.Span, NameRange(r.NameSpan, r.Span, r.Name),
                children));
        }

        // P-2: union-алиасы типов (`Псевдоним Схема = Zod_Объект | Zod_Массив;`).
        foreach (var a in module.AliasesOrEmpty)
            result.Add(new DocumentSymbolInfo(
                a.Name, TypeDetail(a.Type), DocumentSymbolKind.Alias,
                a.Span, NameRange(a.NameSpan, a.Span, a.Name),
                Array.Empty<DocumentSymbolInfo>()));

        result.Sort(static (a, b) => ComparePosition(a.Span, b.Span));
        return result;
    }

    private static int ComparePosition(SourceSpan a, SourceSpan b)
    {
        var c = a.Line.CompareTo(b.Line);
        return c != 0 ? c : a.Column.CompareTo(b.Column);
    }

    private static SourceSpan NameRange(SourceSpan? nameSpan, SourceSpan fallback, string name)
        => nameSpan is { } ns && ns != SourceSpan.None && ns.Line > 0
            ? ns
            : new SourceSpan(fallback.Line, fallback.Column, fallback.Line, fallback.Column + name.Length);

    /// <summary>Текст типа для detail'а символа (<c>Число</c>, <c>Массив&lt;Строка&gt;</c>).
    /// <c>null</c> — тип не задан.</summary>
    private static string? TypeDetail(TypeRef? typeRef)
        => typeRef is null ? null : TypeText.Format(TypeConversion.FromRef(typeRef));
}
