using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Query;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Конвертация навигационных данных компилятора в LSP-модели: 1-based line
/// <see cref="SourceSpan"/> → 0-based <see cref="Range"/>; имя модуля →
/// URI файла (<c>Модуль.Ф</c> из другого модуля проекта).
/// </summary>
internal static class LspNavigation
{
    public static Range ToRange(SourceSpan span)
        => new(span.Line - 1, span.Column, span.EndLine - 1, span.EndColumn);

    public static Position ToPosition(SourceSpan span)
        => new(span.Line - 1, span.Column);

    /// <summary>URI модуля: текущий документ для своего модуля (или если имя
    /// модуля неизвестно), иначе — файл модуля из манифеста проекта.<c>null</c> —
    /// модуль в проекте не найден.</summary>
    public static DocumentUri? ResolveUri(
        string? moduleName, DocumentUri currentUri, ProjectContext? project, string? currentModuleName)
    {
        if (moduleName is null
            || (currentModuleName is not null
                && moduleName.Equals(currentModuleName, StringComparison.OrdinalIgnoreCase)))
        {
            return currentUri;
        }

        if (project is not null && project.ByName.TryGetValue(moduleName, out var info)
            && !string.IsNullOrEmpty(info.FilePath))
        {
            return DocumentUri.FromFileSystemPath(info.FilePath);
        }

        return null;
    }

    /// <summary>
    /// URI из строки кастомного запроса (<c>typedbsl/compile</c>,
    /// <c>typedbsl/project/export</c>) → <see cref="Uri"/>. Строку разбирает
    /// тот же <see cref="DocumentUri"/>, что и <c>textDocument</c>-запросы:
    /// VS Code присылает URI в своём формате (<c>file:///c%3A/…</c> — диск в
    /// нижнем регистре, двоеточие экранировано), а <c>new Uri(…).LocalPath</c>
    /// на Windows даёт из него <c>/c:/…</c> — путь, которого на диске нет.
    /// <c>null</c> — пустая строка, не URI или не файл.
    /// </summary>
    public static Uri? ParseFileUri(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        try
        {
            var uri = DocumentUri.From(raw).ToUri();
            return uri is { IsFile: true } ? uri : null;
        }
        catch
        {
            return null;
        }
    }

    public static Location? ToLocation(
        NavigationSymbol? symbol, DocumentUri currentUri, ProjectContext? project,
        string? currentModuleName)
    {
        if (symbol is null) return null;
        var targetUri = ResolveUri(symbol.ModuleName, currentUri, project, currentModuleName);
        if (targetUri is null) return null;
        return new Location { Uri = targetUri, Range = ToRange(symbol.NameSpan) };
    }
}
