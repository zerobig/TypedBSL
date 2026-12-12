using System.Collections.Concurrent;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;

namespace TypedBsl.LanguageServer;

/// <summary>Versioned-хранилище открытых документов. Uri → source + AST + ParseErrors.
///
/// P4-21a: AST строится **всегда** (даже при <c>Success=false</c>) — иначе LSP
/// мёртв при любой опечатке. ANTLR восстанавливается после ошибок, `AstBuilder`
/// терпим к невалидным узлам. Если <c>AstBuilder</c> бросил — <see cref="Entry.Ast"/>
/// = null, fallback на dummy-preprocess в completion.
/// </summary>
public sealed class DocumentStore
{
    public sealed record Entry(
        int Version,
        string Source,
        ModuleAst? Ast,
        IReadOnlyList<ParseError> ParseErrors);

    private readonly ConcurrentDictionary<Uri, Entry> _docs = new();

    public Entry? Get(Uri uri) => _docs.TryGetValue(uri, out var e) ? e : null;

    public Entry Set(Uri uri, int version, string source, string? moduleName)
    {
        var parse = new BslParserService().Parse(source);

        ModuleAst? ast = null;
        try
        {
            ast = new AstBuilder().Build(parse.Tree);
            if (!string.IsNullOrEmpty(moduleName))
                ast = ast with { ModuleName = moduleName };
        }
        catch
        {
            // AstBuilder упал на невалидном дереве — fallback на dummy-path.
            ast = null;
        }

        var entry = new Entry(version, source, ast, parse.Errors);
        _docs[uri] = entry;
        return entry;
    }

    /// <summary>Все открытые URI (для ScheduleAll на didSave).</summary>
    public IReadOnlyCollection<Uri> AllUris() => _docs.Keys.ToList();

    public void Remove(Uri uri) => _docs.TryRemove(uri, out _);

    /// <summary>
    /// Cursor внутри line-комментария или строкового литерала.
    /// Упрощённо (без multiline `|`-строк — там completion не критичен).
    /// </summary>
    public static bool IsInCommentOrString(string source, int lspLine, int lspCol)
    {
        bool inString = false;
        bool inLineComment = false;
        int line = 0;
        int col = 0;

        for (int i = 0; i < source.Length; i++)
        {
            if (line == lspLine && col >= lspCol) break;
            char c = source[i];
            if (c == '\n')
            {
                line++; col = 0; inLineComment = false;
                continue;
            }
            col++;

            if (inLineComment) continue;
            if (inString)
            {
                if (c == '"')
                {
                    if (i + 1 < source.Length && source[i + 1] == '"') { i++; col++; continue; }
                    inString = false;
                }
                continue;
            }
            if (c == '"') { inString = true; continue; }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/') { inLineComment = true; i++; col++; continue; }
        }

        return inString || inLineComment;
    }
}