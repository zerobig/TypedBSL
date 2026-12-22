using Antlr4.Runtime;

namespace TypedBsl.Compiler.Compilation;

/// <summary>
/// Комментарии исходника из скрытого канала лексера (а не наивным поиском
/// <c>//</c> по тексту — иначе «комментариями» стали бы куски строковых
/// литералов). Единая точка чтения для <c>CommentCapturePass</c> (перенос
/// комментариев в BSL) и <see cref="LintSuppressions"/> (управляющие
/// комментарии линтера, P4-14d).
/// </summary>
internal static class SourceComments
{
    /// <summary>Комментарий: текст как в исходнике (<c>// …</c> или <c>/* … */</c>) + место.</summary>
    internal readonly record struct Comment(string Text, int Line, int Column);

    /// <summary>Все комментарии исходника в порядке появления: строчные и блочные.</summary>
    internal static List<Comment> Read(string source)
    {
        var lexer = new BSLLexer(CharStreams.fromString(source));
        var stream = new CommonTokenStream(lexer);
        stream.Fill();

        var result = new List<Comment>();
        foreach (var t in stream.GetTokens())
        {
            if (t.Channel != TokenConstants.HiddenChannel) continue;
            if (t.Type != BSLLexer.LINE_COMMENT && t.Type != BSLLexer.BLOCK_COMMENT) continue;

            var text = t.Text ?? "";
            if (text.Length == 0) continue;
            result.Add(new Comment(text, t.Line, t.Column));
        }
        return result;
    }
}
