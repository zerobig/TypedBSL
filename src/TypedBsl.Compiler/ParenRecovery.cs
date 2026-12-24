namespace TypedBsl.Compiler;

/// <summary>
/// Восстановление незакрытых скобок вызова: <c>Схема.Метод(</c>,
/// <c>Возврат Сложить(1, </c>, <c>А = Метод(1;</c>. Пока скобка не закрыта,
/// ANTLR теряет вызов целиком (в AST остаётся <c>incompleteAccess</c>, а
/// выражения после него — обрывками), поэтому вместе с ошибкой пропадает и
/// всё остальное содержимое модуля: типы, hover'ы, диагностики следующих строк.
///
/// Механизм общий для всех потребителей разбора: редактор (LSP) получает по
/// отремонтированному тексту полноценный AST и внятную диагностику, а не
/// каскад «no viable alternative». Разбор по умолчанию остаётся строгим —
/// восстановление включается флагом <c>recoverUnclosedParens</c> у
/// <see cref="BslParserService.Parse"/>.
///
/// Куда дописывается <c>)</c> — по тексту, без AST (его-то и нет): в конец
/// оператора, которому принадлежит скобка. Граница оператора — <c>;</c> на её
/// глубине, начало строки с закрывающим блок ключевым словом
/// (<c>КонецФункции</c>, <c>КонецПроцедуры</c>, …) или конец файла. Перед
/// строкой с ключевым словом <c>)</c> встаёт в конец предыдущей строки — так
/// номера строк и колонки остального текста не сдвигаются.
/// </summary>
public static class ParenRecovery
{
    /// <summary>Позиция открывающей скобки, которую пришлось закрыть (1-based строка, 0-based колонка).</summary>
    public sealed record Insertion(int Line, int Column);

    /// <summary>Отремонтированный текст и список закрытых скобок (в порядке вставки).</summary>
    public sealed record Result(string Text, IReadOnlyList<Insertion> Insertions);

    /// <summary>Предохранитель от зацикливания на патологическом вводе.</summary>
    private const int MaxPasses = 32;

    /// <summary>
    /// Ключевые слова, начинающие закрытие блока (см. <c>Grammar/BSLLexer.g4</c>).
    /// Строка с таким словом не может быть продолжением списка аргументов —
    /// значит, незакрытая скобка принадлежит оператору выше.
    /// </summary>
    private static readonly HashSet<string> BlockEndKeywords = new(StringComparer.OrdinalIgnoreCase)
    {
        "КОНЕЦПРОЦЕДУРЫ", "ENDPROCEDURE",
        "КОНЕЦФУНКЦИИ", "ENDFUNCTION",
        "КОНЕЦЕСЛИ", "ENDIF",
        "КОНЕЦЦИКЛА", "ENDDO",
        "КОНЕЦПОПЫТКИ", "ENDTRY",
        "КОНЕЦВЫБОРА", "ENDCASE",
        "КОНЕЦРЕКОРДА", "ENDRECORD",
    };

    /// <summary>
    /// Текст с дописанными <c>)</c>, если скобки не сбалансированы. <c>null</c> —
    /// скобки сбалансированы (или лежат внутри строк/комментариев), ремонт не нужен.
    /// </summary>
    public static Result? TryClose(string source)
    {
        List<Insertion>? insertions = null;
        var text = source;

        for (var pass = 0; pass < MaxPasses; pass++)
        {
            var code = CodeMask(text);
            if (LastUnclosedParen(text, code) is not { } open) break;

            var boundary = FindBoundary(text, code, open.Offset);
            text = text.Insert(boundary, ")");
            (insertions ??= new List<Insertion>()).Add(open.Position);
        }

        return insertions is null ? null : new Result(text, insertions);
    }

    /// <summary>
    /// Граница оператора для скобки на <paramref name="openOffset"/>: первый
    /// <c>;</c> на её глубине, начало строки с закрывающим блок ключевым словом
    /// (сама строка остаётся нетронутой — <c>)</c> встаёт в конец предыдущей)
    /// или конец текста.
    /// </summary>
    private static int FindBoundary(string text, bool[] code, int openOffset)
    {
        var depth = 1;
        for (var i = openOffset + 1; i < text.Length; i++)
        {
            if (code[i])
            {
                var c = text[i];
                if (c == '(') depth++;
                else if (c == ')' && depth > 0) depth--;
                else if (c == ';' && depth == 1) return i;
            }

            if (IsLineStart(text, i) && IsBlockEndLine(text, code, i))
                return EndOfPreviousLine(text, i);
        }
        return text.Length;
    }

    /// <summary>Конец предыдущей строки (перед её переводом строки) — с учётом CRLF.</summary>
    private static int EndOfPreviousLine(string text, int lineStart)
    {
        var at = lineStart;
        if (at > 0 && text[at - 1] == '\n') at--;
        if (at > 0 && text[at - 1] == '\r') at--;
        return at;
    }

    /// <summary>Строка начинается (после отступа) с закрывающего блок ключевого слова?</summary>
    private static bool IsBlockEndLine(string text, bool[] code, int lineStart)
    {
        var i = lineStart;
        while (i < text.Length && (text[i] == ' ' || text[i] == '\t' || text[i] == '\r')) i++;
        if (i >= text.Length) return false;
        // Ключевое слово внутри строки/комментария — не ключевое слово
        // (`"КонецФункции"` в многострочном литерале или закомментированный блок).
        if (!code[i]) return false;

        var start = i;
        while (i < text.Length && (char.IsLetter(text[i]) || text[i] == '_')) i++;
        return BlockEndKeywords.Contains(text[start..i]);
    }

    private static bool IsLineStart(string text, int i)
        => i == 0 || text[i - 1] == '\n';

    /// <summary>Последняя незакрытая <c>(</c> и её позиция (строка — 1-based, колонка — 0-based).</summary>
    private static (int Offset, Insertion Position)? LastUnclosedParen(string text, bool[] code)
    {
        var stack = new List<int>();

        for (var i = 0; i < text.Length; i++)
        {
            if (!code[i]) continue;
            if (text[i] == '(') stack.Add(i);
            else if (text[i] == ')' && stack.Count > 0) stack.RemoveAt(stack.Count - 1);
        }

        if (stack.Count == 0) return null;

        var offset = stack[^1];
        return (offset, PositionOf(text, offset));
    }

    private static Insertion PositionOf(string text, int offset)
    {
        var line = 1;
        var lineStart = 0;
        for (var i = 0; i < offset; i++)
        {
            if (text[i] != '\n') continue;
            line++;
            lineStart = i + 1;
        }
        return new Insertion(line, offset - lineStart);
    }

    /// <summary>
    /// Маска «символ — код»: <c>false</c> для строковых литералов (в т.ч.
    /// многострочных и с <c>""</c>) и комментариев (<c>//</c>, <c>/* … */</c>).
    /// Скобка в них — не скобка вызова.
    /// </summary>
    private static bool[] CodeMask(string source)
    {
        var mask = new bool[source.Length];
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];

            if (c == '"')
            {
                i++;
                while (i < source.Length)
                {
                    if (source[i] != '"') { i++; continue; }
                    if (i + 1 < source.Length && source[i + 1] == '"') { i += 2; continue; }
                    i++;
                    break;
                }
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n') i++;
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                i += 2;
                while (i < source.Length)
                {
                    if (source[i] == '*' && i + 1 < source.Length && source[i + 1] == '/')
                    {
                        i += 2;
                        break;
                    }
                    i++;
                }
                continue;
            }

            mask[i] = true;
            i++;
        }
        return mask;
    }
}
