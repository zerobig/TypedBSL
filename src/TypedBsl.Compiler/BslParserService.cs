using Antlr4.Runtime;

namespace TypedBsl.Compiler;

public sealed record ParseResult(
    BSLParser.FileContext Tree,
    CommonTokenStream Tokens,
    string TreeText,
    IReadOnlyList<ParseError> Errors)
{
    public bool Success => Errors.Count == 0;
}

public sealed class BslParserService
{
    public ParseResult Parse(string source, string sourceName = "<input>")
    {
        var input = CharStreams.fromString(source);
        var lexer = new BSLLexer(input);
        var tokens = new CommonTokenStream(lexer);
        var parser = new BSLParser(tokens);

        parser.RemoveErrorListeners();
        var listener = new CollectingErrorListener();
        parser.AddErrorListener(listener);

        var tree = parser.file();
        var treeText = tree.ToStringTree(parser.RuleNames);

        return new ParseResult(tree, tokens, treeText, listener.Errors);
    }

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
