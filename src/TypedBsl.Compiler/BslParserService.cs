using System.Text.RegularExpressions;
using Antlr4.Runtime;
using Antlr4.Runtime.Atn;
using Antlr4.Runtime.Tree;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler;

public sealed record ParseResult(
    BSLParser.FileContext Tree,
    CommonTokenStream Tokens,
    string TreeText,
    IReadOnlyList<ParseError> Errors)
{
    public bool Success => Errors.Count == 0;

    /// <summary>
    /// Дерево разобрано по тексту с дописанными <c>)</c>
    /// (см. <see cref="ParenRecovery"/>): позиции в дереве — по отремонтированному
    /// тексту, ошибки — от исходного ввода плюс «незакрытая скобка».
    /// </summary>
    public bool Recovered { get; init; }
}

public sealed class BslParserService
{
    /// <param name="recoverUnclosedParens">
    /// Включить восстановление незакрытых скобок вызова (<see cref="ParenRecovery"/>):
    /// при ошибке разбора текст «ремонтируется» и разбирается заново, чтобы AST не
    /// терял вызов целиком. Ошибка при этом остаётся — одна внятная диагностика
    /// вместо каскада ANTLR. Включается редактором (LSP): компилятору нужен строгий
    /// разбор (он не должен принимать недописанный код за валидный).
    /// </param>
    public ParseResult Parse(
        string source, string sourceName = "<input>", bool recoverUnclosedParens = false)
    {
        var strict = ParseStrict(source, sourceName);
        if (!recoverUnclosedParens || strict.Errors.Count == 0) return strict;

        if (ParenRecovery.TryClose(source) is not { } repair) return strict;

        var patched = ParseStrict(repair.Text, sourceName);
        // Ремонт принимается, только если он действительно помог: иначе
        // возвращается строгий разбор (и его ошибки «как есть»).
        if (patched.Errors.Count >= strict.Errors.Count) return strict;

        var errors = new List<ParseError>(repair.Insertions.Count + patched.Errors.Count);
        foreach (var insertion in repair.Insertions)
            errors.Add(new ParseError(insertion.Line, insertion.Column,
                "Незакрытая скобка вызова: нет закрывающей ')'."));
        errors.AddRange(patched.Errors);

        return new ParseResult(patched.Tree, patched.Tokens, patched.TreeText, errors)
        {
            Recovered = true,
        };
    }

    private static ParseResult ParseStrict(string source, string sourceName)
    {
        var input = CharStreams.fromString(source);
        var lexer = new BSLLexer(input);
        var tokens = new CommonTokenStream(lexer);
        // Токены нужны целиком: разбор может пойти на второй проход (см. ниже).
        tokens.Fill();

        var (parser, tree, listener) = ParseTwoStage(tokens);
        var treeText = tree.ToStringTree(parser.RuleNames);

        // Отдельная диагностика `;`. Грамматика (из 1c-syntax) толерантна к `;`:
        // голый `;` — пустой statement, `;` после оператора опционален. Поэтому
        // «лишний»/«пропущенный» `;` ловим пост-проверкой parse-дерева, не трогая
        // грамматику.
        listener.Errors.AddRange(ValidateSemicolons(tree));

        // `#Использовать` удалена из языка — отдельное понятное сообщение.
        RewriteLegacyUseErrors(source, listener.Errors);

        // T-9: зарезервированное слово в позиции имени (`… Исключение: Строка`) —
        // «mismatched input» заменяется внятным сообщением.
        RewriteReservedWordNameErrors(listener.Errors);

        // P4-32: `Record` ниже функций — слово на своём месте, о «переименовании»
        // речи нет: сообщение T-9 здесь сбивает с толку, заменяем на «перенесите
        // в начало модуля».
        RewriteRecordAfterFunctionsErrors(source, listener.Errors);

        // P3-17: незакрытый блочный комментарий `/* …` — одно понятное сообщение
        // вместо каскада ошибок парсера.
        RewriteUnterminatedBlockCommentErrors(source, listener.Errors);

        return new ParseResult(tree, tokens, treeText, listener.Errors);
    }

    // ───────────── Двухстадийный разбор (P3-19) ─────────────

    /// <summary>
    /// Разбор в два прохода — приём ANTLR «two-stage parsing»: сначала быстрая
    /// SLL-предикция (без захода в полный контекст), и только если она дала
    /// ошибки — повторный проход в LL.
    ///
    /// Зачем: на валидном коде SLL отвечает на все решения сам, а LL-прогноз
    /// (fallback с полным контекстом) стоит на порядок дороже. Замер на модуле
    /// ~3000 строк: решения <c>returnStatement</c> и <c>modifier</c> уходили в
    /// LL на каждом операторе — разбор занимал ~0.7 с вместо ~0.1 с. Ошибки
    /// входа (и восстановление после них) по-прежнему считает LL-проход, так
    /// что тексты диагностик не меняются.
    /// </summary>
    private static (BSLParser Parser, BSLParser.FileContext Tree, CollectingErrorListener Listener)
        ParseTwoStage(CommonTokenStream tokens)
    {
        var (parser, listener) = NewParser(tokens, PredictionMode.SLL);
        var tree = parser.file();
        if (parser.NumberOfSyntaxErrors == 0)
            return (parser, tree, listener);

        // SLL не справился: либо вход некорректен, либо решению нужен контекст.
        // Повторяем в LL — с чистого места в потоке токенов.
        tokens.Seek(0);
        var (llParser, llListener) = NewParser(tokens);
        var llTree = llParser.file();
        return (llParser, llTree, llListener);
    }

    private static (BSLParser Parser, CollectingErrorListener Listener) NewParser(
        CommonTokenStream tokens, PredictionMode? mode = null)
    {
        var parser = new BSLParser(tokens);
        parser.RemoveErrorListeners();
        var listener = new CollectingErrorListener();
        parser.AddErrorListener(listener);
        if (mode is { } m) parser.Interpreter.PredictionMode = m;
        return (parser, listener);
    }

    // ───────────── Незакрытый блочный комментарий (P3-17) ─────────────

    /// <summary>
    /// Незакрытый <c>/*</c>: лексер не находит <c>*/</c> и отдаёт <c>/</c> и <c>*</c>
    /// обычными токенами, поэтому парсер сообщает про «лишний» оператор и сыпет
    /// ошибками до конца файла. Заменяем их одной диагностикой в месте открытия.
    /// </summary>
    private static void RewriteUnterminatedBlockCommentErrors(string source, List<ParseError> errors)
    {
        if (FindUnterminatedBlockComment(source) is not { } open) return;
        var (line, column) = open;

        errors.RemoveAll(e => e.Line >= line);
        errors.Add(new ParseError(line, column,
            "Незакрытый блочный комментарий: нет закрывающего '*/'."));
    }

    /// <summary>
    /// Ищет незакрытый <c>/*</c> вне строковых литералов и <c>//</c>-комментариев.
    /// Возвращает 1-based строку и 0-based колонку открытия.
    /// </summary>
    private static (int Line, int Column)? FindUnterminatedBlockComment(string source)
    {
        var line = 1;
        var col = 0;
        var i = 0;
        while (i < source.Length)
        {
            var c = source[i];

            if (c == '\n') { line++; col = 0; i++; continue; }

            if (c == '"')
            {
                // Строковый литерал (в т.ч. многострочный с `|`) — до закрывающей
                // кавычки; `""` — экранированная кавычка.
                i++; col++;
                while (i < source.Length)
                {
                    if (source[i] == '\n') { line++; col = 0; i++; continue; }
                    if (source[i] == '"')
                    {
                        if (i + 1 < source.Length && source[i + 1] == '"') { i += 2; col += 2; continue; }
                        i++; col++;
                        break;
                    }
                    i++; col++;
                }
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                while (i < source.Length && source[i] != '\n') { i++; col++; }
                continue;
            }

            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                var startLine = line;
                var startCol = col;
                i += 2; col += 2;
                var closed = false;
                while (i < source.Length)
                {
                    if (source[i] == '*' && i + 1 < source.Length && source[i + 1] == '/')
                    {
                        i += 2; col += 2; closed = true; break;
                    }
                    if (source[i] == '\n') { line++; col = 0; i++; continue; }
                    i++; col++;
                }
                if (!closed) return (startLine, startCol);
                continue;
            }

            i++; col++;
        }
        return null;
    }

    // ───────────── Зарезервированное слово в позиции имени (T-9) ─────────────

    /// <summary>
    /// Сообщение ANTLR «mismatched input 'X' expecting {...}»: <c>token</c> —
    /// текст токена, <c>expected</c> — список ожидаемых токенов.
    /// </summary>
    private static readonly Regex MismatchedInputPattern = new(
        @"^mismatched input '(?<token>[^']+)' expecting (?<expected>.+)$",
        RegexOptions.Compiled);

    /// <summary>
    /// Зарезервированное слово языка в позиции имени (<c>Рекорд Итог(Код: Число,
    /// Исключение: Строка);</c>): для лексера это ключевое слово
    /// (<c>EXCEPT_KEYWORD</c>), а грамматика ждёт <c>IDENTIFIER</c>, поэтому ANTLR
    /// отвечает «mismatched input 'Исключение' expecting {'&', VAL_KEYWORD,
    /// IDENTIFIER}» — из этого текста не видно, что слово просто зарезервировано.
    /// Заменяем сообщение на внятное; там, где слово стоит не в позиции имени
    /// (<c>Исключение = 1;</c>), тоже объясняем причину сами — английский текст
    /// ANTLR с ожидаемым <c>ENDPROCEDURE_KEYWORD</c> только сбивает с толку (T-9).
    /// </summary>
    private static void RewriteReservedWordNameErrors(List<ParseError> errors)
    {
        for (var i = 0; i < errors.Count; i++)
        {
            if (TryRewriteReservedWordNameError(errors[i]) is not { } rewritten) continue;
            errors[i] = rewritten;
        }
    }

    private static ParseError? TryRewriteReservedWordNameError(ParseError error)
    {
        var m = MismatchedInputPattern.Match(error.Message);
        if (!m.Success) return null;

        var token = m.Groups["token"].Value;
        if (!BslKeywords.IsReserved(token)) return null;

        // Позиция имени (параметр, поле, переменная, функция): грамматика ждёт
        // IDENTIFIER — сообщение ANTLR здесь бесполезно, заменяем целиком.
        if (m.Groups["expected"].Value.Contains("IDENTIFIER", StringComparison.Ordinal))
            return new ParseError(error.Line, error.Column,
                $"«{token}» — зарезервированное слово языка: его нельзя использовать " +
                "как имя параметра, поля, переменной или функции. Переименуйте.");

        // Иначе — слово встретилось не в позиции имени (например, `Исключение = 1;`):
        // сообщение ANTLR про ожидаемый ENDPROCEDURE_KEYWORD не читается, поэтому
        // причину объясняем сами.
        return new ParseError(error.Line, error.Column,
            $"«{token}» — зарезервированное слово языка: оно не может быть именем. " +
            "Переименуйте переменную, параметр, поле или функцию.");
    }

    // ───────────── `Record` ниже функций (P4-32) ─────────────

    /// <summary>Начало сообщения T-9: <c>«Исключение» — зарезервированное слово языка…</c>.</summary>
    private static readonly Regex ReservedWordErrorPattern = new(
        @"^«(?<token>[^»]+)» — зарезервированное слово языка", RegexOptions.Compiled);

    /// <summary>Ключевые слова объявления подпрограммы (русский и английский алиасы).</summary>
    private static readonly string[] SubroutineKeywords =
        ["Функция", "Function", "Процедура", "Procedure"];

    /// <summary>Модификаторы перед ключевым словом подпрограммы.</summary>
    private static readonly string[] SubroutineModifiers = ["Асинх ", "Async "];

    /// <summary>
    /// <c>Record</c>, объявленный после функций/процедур
    /// (<c>Функция Описание()… Record Заказ(…)</c>): слово стоит на своём месте,
    /// просто не там, где нужно — структура модуля BSL требует Record'ов до
    /// подпрограмм (<c>docs/guide/architecture/06-limitations.md</c> §6.6).
    /// Общая подмена T-9 (см. <see cref="RewriteReservedWordNameErrors"/>)
    /// отправляет читателя «переименовывать», поэтому здесь отдельное сообщение
    /// с тем, что реально сделать. Срабатывает только на настоящей ошибке разбора
    /// в позиции <c>Record Имя(</c> — валидный Record (в т.ч. внутри Record'а
    /// с методами) её не даёт и под замену не попадает.
    /// </summary>
    private static void RewriteRecordAfterFunctionsErrors(string source, List<ParseError> errors)
    {
        var lines = source.Split('\n');
        for (var i = 0; i < errors.Count; i++)
        {
            var error = errors[i];
            if (!IsRecordDeclarationError(error, lines)) continue;
            if (!HasSubroutineBefore(lines, error.Line - 1)) continue;

            errors[i] = new ParseError(error.Line, error.Column,
                "Record объявляется до функций и процедур: перенесите его в начало модуля.");
        }
    }

    /// <summary>
    /// Ошибка T-9 про ключевое слово <c>Record</c>/<c>Рекорд</c> там, где в тексте
    /// действительно начинается объявление <c>Record Имя(…)</c> или
    /// <c>Record Имя = …</c> (производный Record, P2-15h).
    /// </summary>
    private static bool IsRecordDeclarationError(ParseError error, string[] lines)
    {
        var m = ReservedWordErrorPattern.Match(error.Message);
        if (!m.Success) return false;

        var token = m.Groups["token"].Value;
        if (!IsRecordKeyword(token)) return false;

        if (error.Line < 1 || error.Line > lines.Length) return false;
        var line = lines[error.Line - 1].TrimEnd('\r');
        if (error.Column < 0 || error.Column >= line.Length) return false;

        var rest = line[error.Column..];
        if (!rest.StartsWith(token, StringComparison.OrdinalIgnoreCase)) return false;
        rest = rest[token.Length..].TrimStart();

        // Имя Record'а.
        var nameEnd = 0;
        while (nameEnd < rest.Length && (char.IsLetterOrDigit(rest[nameEnd]) || rest[nameEnd] == '_'))
            nameEnd++;
        if (nameEnd == 0) return false;
        rest = rest[nameEnd..].TrimStart();

        // Параметры типа (`Рекорд Пара<A, B>(…)`).
        if (rest.StartsWith('<'))
        {
            var close = rest.IndexOf('>');
            if (close < 0) return false;
            rest = rest[(close + 1)..].TrimStart();
        }

        return rest.StartsWith('(') || rest.StartsWith('=');
    }

    private static bool IsRecordKeyword(string token)
        => token.Equals("Record", StringComparison.OrdinalIgnoreCase)
           || token.Equals("Рекорд", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Есть ли среди первых <paramref name="linesBefore"/> строк объявление функции
    /// или процедуры — по началу строки, вне строковых литералов (многострочные
    /// начинаются с <c>|</c>) и комментариев (<c>//</c>).
    /// </summary>
    private static bool HasSubroutineBefore(string[] lines, int linesBefore)
    {
        var count = Math.Min(linesBefore, lines.Length);
        for (var i = 0; i < count; i++)
            if (IsSubroutineDeclarationLine(lines[i])) return true;
        return false;
    }

    private static bool IsSubroutineDeclarationLine(string line)
    {
        var trimmed = line.Trim().TrimStart('\uFEFF');
        foreach (var modifier in SubroutineModifiers)
            if (trimmed.StartsWith(modifier, StringComparison.OrdinalIgnoreCase))
                trimmed = trimmed[modifier.Length..].TrimStart();

        foreach (var keyword in SubroutineKeywords)
        {
            if (!trimmed.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) continue;
            if (trimmed.Length == keyword.Length) return true;
            var next = trimmed[keyword.Length];
            return !(char.IsLetter(next) || next == '_');
        }
        return false;
    }

    // ───────────── `#Использовать` удалена из языка ─────────────

    /// <summary>
    /// Директивы <c>#Использовать</c> в языке больше нет: все модули манифеста
    /// видны друг другу (<c>Модуль.Метод(...)</c>), импортов нет. Грамматика
    /// даёт на неё generic syntax error — заменяем сообщение на понятное:
    /// что делать (удалить директиву) и почему.
    /// </summary>
    private static void RewriteLegacyUseErrors(string source, List<ParseError> errors)
    {
        var lines = source.Split('\n');
        for (var i = 0; i < lines.Length; i++)
        {
            if (!IsLegacyUseDirective(lines[i].Trim())) continue;

            var lineNumber = i + 1;
            errors.RemoveAll(e => e.Line == lineNumber);
            errors.Add(new ParseError(lineNumber, 0,
                "#Использовать больше не поддерживается: модули проекта видны по " +
                "манифесту (typedbsl.json) — обращайтесь к ним как 'Модуль.Метод(...)'. " +
                "Удалите директиву."));
        }
    }

    private static bool IsLegacyUseDirective(string trimmedLine)
    {
        if (!trimmedLine.StartsWith('#')) return false;
        var rest = trimmedLine[1..].TrimStart();
        return HasDirectiveKeyword(rest, "Использовать") || HasDirectiveKeyword(rest, "Use");
    }

    private static bool HasDirectiveKeyword(string rest, string keyword)
    {
        if (!rest.StartsWith(keyword, StringComparison.OrdinalIgnoreCase)) return false;
        if (rest.Length == keyword.Length) return true;
        var next = rest[keyword.Length];
        return !(char.IsLetter(next) || next == '_');
    }

    // ───────────── Пост-проверка `;` (разделитель, а не терминатор) ─────────────

    private static IEnumerable<ParseError> ValidateSemicolons(BSLParser.FileContext tree)
    {
        var errors = new List<ParseError>();
        Walk(tree, errors);
        return errors;
    }

    private static void Walk(IParseTree node, List<ParseError> errors)
    {
        if (node is BSLParser.CodeBlockContext cb)
            CheckCodeBlock(cb, errors);
        for (int i = 0; i < node.ChildCount; i++)
            Walk(node.GetChild(i), errors);
    }

    private static void CheckCodeBlock(BSLParser.CodeBlockContext cb, List<ParseError> errors)
    {
        var children = cb.children;
        if (children is null) return;

        // Собираем контент-операторы (не preprocessor, не голый `;`) в порядке
        // следования, отмечая наличие `;`. `letStatement` не потребляет `;` —
        // его терминатор приходит отдельным голым `;`.
        var content = new List<(BSLParser.StatementContext Stmt, bool HasSemicolon)>();
        BSLParser.StatementContext? pendingLet = null;

        foreach (var child in children)
        {
            if (child is not BSLParser.StatementContext st)
                continue;

            if (st.preprocessor() is not null)
                continue;

            // Узел-ошибка (incomplete) — ни `;`, ни контента: пропускаем,
            // о нём уже сообщил ANTLR.
            if (!IsBareSemicolon(st) && !HasContent(st))
                continue;

            if (IsBareSemicolon(st))
            {
                if (pendingLet is not null)
                {
                    content.Add((pendingLet, true));   // `;` после letStatement — валиден
                    pendingLet = null;
                }
                else
                {
                    var tok = st.SEMICOLON()!;
                    errors.Add(new ParseError(tok.Symbol.Line, tok.Symbol.Column,
                        "Лишний символ ';' (пустой оператор)"));
                }
                continue;
            }

            if (pendingLet is not null)
            {
                content.Add((pendingLet, false));   // letStatement без `;` — «пропущен»
                pendingLet = null;
            }

            if (st.letStatement() is not null)
                pendingLet = st;
            else
                content.Add((st, st.SEMICOLON() is not null));
        }

        if (pendingLet is not null)
            content.Add((pendingLet, false));

        // Все контент-операторы, кроме последнего, должны завершаться `;`.
        for (int i = 0; i < content.Count - 1; i++)
        {
            if (!content[i].HasSemicolon)
            {
                var stop = content[i].Stmt.Stop;
                errors.Add(new ParseError(
                    stop.Line,
                    stop.Column + (stop.Text?.Length ?? 0),
                    "Пропущен символ ';' между операторами"));
            }
        }
    }

    private static bool HasContent(BSLParser.StatementContext st)
        => st.letStatement() is not null
           || st.label() is not null
           || st.assignment() is not null
           || st.callStatement() is not null
           || st.waitStatement() is not null
           || st.compoundStatement() is not null;

    private static bool IsBareSemicolon(BSLParser.StatementContext st)
        => st.SEMICOLON() is not null && !HasContent(st);

    private sealed class CollectingErrorListener : BaseErrorListener
    {
        public List<ParseError> Errors { get; } = new();

        public override void SyntaxError(
            TextWriter output,
            IRecognizer recognizer,
            IToken offendingSymbol,
            int line,
            int charPositionInLine,
            string msg,
            RecognitionException e)
        {
            // ANTLR DefaultErrorStrategy накапливает токены в `input` до
            // следующей точки восстановления — сообщение раздувается.
            // Ограничиваем 200 символами (первая строка ошибки — самое важное).
            var trimmed = msg.Length <= 200 ? msg : msg[..200] + "…";
            Errors.Add(new ParseError(line, charPositionInLine, trimmed));
        }
    }
}
