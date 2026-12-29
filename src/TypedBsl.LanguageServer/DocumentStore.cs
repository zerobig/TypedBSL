using System.Collections.Concurrent;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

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
        var sw = System.Diagnostics.Stopwatch.StartNew();
        // Незакрытая скобка вызова (`Схема.Метод(`) — штатное состояние
        // недописанного кода в редакторе: разбор с восстановлением даёт
        // полноценный AST (вызов на месте), иначе вызов терялся целиком и
        // hover/completion/signature help/диагностики следующих строк молчали.
        var parse = new BslParserService().Parse(source, recoverUnclosedParens: true);

        // P5-22: AstBuilder терпим к incomplete, но не идеально — на
        // некоторых incomplete (trailing dot в type annotation) бросает.
        // Ловим, чтобы doc.Ast = null (completion/hover вернут Empty/null),
        // но ParseErrors сохраняются и публикуются как diagnostics.
        ModuleAst? ast = null;
        try
        {
            ast = new AstBuilder().Build(parse.Tree);
            if (!string.IsNullOrEmpty(moduleName))
                ast = ast with { ModuleName = moduleName };
        }
        catch
        {
            ast = null;
        }

        var entry = new Entry(version, source, ast, parse.Errors);
        _docs[uri] = entry;

        // P3-19: разбор+AST на большом файле — главный кандидат в «почему
        // тормозит»: пишем в лог, только если этап заметный.
        sw.Stop();
        LspLog.Stage("DocumentStore", "разбор+AST", sw.ElapsedMilliseconds,
            $"строк: {source.AsSpan().Count('\n') + 1}, версия: {version}, " +
            $"ошибок разбора: {parse.Errors.Count}" +
            (parse.Recovered ? ", незакрытые скобки: восстановлены" : ""));
        return entry;
    }

    /// <summary>Все открытые URI (для ScheduleAll на didSave).</summary>
    public IReadOnlyCollection<Uri> AllUris() => _docs.Keys.ToList();

    public void Remove(Uri uri) => _docs.TryRemove(uri, out _);

    /// <summary>
    /// Cursor внутри комментария (<c>//</c> или блочного <c>/* … */</c>, P3-17) или
    /// строкового литерала.
    /// Упрощённо (без multiline `|`-строк — там completion не критичен).
    /// P3-22: внутри <c>{…}</c> интерполированной строки <c>f"…"</c> — обычный
    /// код: hover/completion там работают, как в любом выражении.
    /// </summary>
    public static bool IsInCommentOrString(string source, int lspLine, int lspCol)
    {
        bool inString = false;
        bool inLineComment = false;
        bool inBlockComment = false;
        int blockCommentStar = -1;
        bool inInterpText = false;   // внутри f"…", но вне {…}
        bool inInterpExpr = false;   // внутри {…} интерполированной строки
        int interpBraces = 0;        // вложенные {…} (структурные литералы) в нём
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

            if (inBlockComment)
            {
                // `*/` закрывает блочный комментарий; звёздочка открытия `/*` — не закрывает.
                if (c == '/' && i > 0 && source[i - 1] == '*' && i - 1 > blockCommentStar)
                {
                    inBlockComment = false;
                }
                continue;
            }
            if (inLineComment) continue;
            if (inInterpText)
            {
                // `{{` — литерал, одиночная `{` — начало выражения; `""` — кавычка.
                if (c == '{')
                {
                    if (i + 1 < source.Length && source[i + 1] == '{') { i++; col++; continue; }
                    inInterpText = false;
                    inInterpExpr = true;
                    interpBraces = 0;
                    continue;
                }
                if (c == '"')
                {
                    if (i + 1 < source.Length && source[i + 1] == '"') { i++; col++; continue; }
                    inInterpText = false;
                }
                continue;
            }
            if (inInterpExpr)
            {
                if (c == '{') { interpBraces++; continue; }
                if (c == '}')
                {
                    if (interpBraces == 0) { inInterpExpr = false; inInterpText = true; }
                    else interpBraces--;
                    continue;
                }
            }
            if (inString)
            {
                if (c == '"')
                {
                    if (i + 1 < source.Length && source[i + 1] == '"') { i++; col++; continue; }
                    inString = false;
                }
                continue;
            }
            if ((c == 'f' || c == 'F') && i + 1 < source.Length && source[i + 1] == '"'
                && (i == 0 || !(char.IsLetterOrDigit(source[i - 1]) || source[i - 1] == '_')))
            {
                // P3-22: `f"…"` — интерполированная строка (перед ней — не часть имени).
                inInterpText = true;
                i++; col++;   // пропускаем открывающую кавычку
                continue;
            }
            if (c == '"') { inString = true; continue; }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                inBlockComment = true;
                blockCommentStar = i + 1;
                i++; col++;
                continue;
            }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/') { inLineComment = true; i++; col++; continue; }
        }

        // Курсор «внутри строки» — только в её тексте, но не в выражении `{…}`.
        return inString || inLineComment || inBlockComment || inInterpText;
    }
}
