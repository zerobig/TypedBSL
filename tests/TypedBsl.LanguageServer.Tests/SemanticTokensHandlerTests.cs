using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>Тесты semantic tokens через LSP handler (P5-5).</summary>
public class SemanticTokensHandlerTests
{
    // Индексы в legend (см. SemanticTokensHandler.TokenTypes):
    // Variable=0, Parameter=1, Function=2, Struct=3, Type=4, Property=5.
    private const int Variable = 0;
    private const int Parameter = 1;
    private const int Function = 2;
    private const int Type = 4;

    private static List<(int Line, int Start, int Length, int Type)> Decode(SemanticTokens tokens)
    {
        var data = tokens.Data.ToArray();
        var result = new List<(int, int, int, int)>();
        int line = 0, start = 0;
        for (int i = 0; i + 4 < data.Length; i += 5)
        {
            var dLine = data[i];
            var dStart = data[i + 1];
            if (dLine != 0) { line += dLine; start = dStart; }
            else start += dStart;
            result.Add((line, start, data[i + 2], data[i + 3]));
        }
        return result;
    }

    [Fact]
    public async Task SemanticTokens_Distinguish_Type_Variable_Function()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция А(П: Число)
            X = П;
            Возврат X;
        КонецФункции
        """);

        var tokens = await h.SemanticTokensAsync();
        Assert.NotNull(tokens);
        var decoded = Decode(tokens!);
        Assert.NotEmpty(decoded);

        // line 0 (0-based): "Функция А(П: Число)" — А=function, П=parameter, Число=type.
        Assert.Contains(decoded, t => t.Line == 0 && t.Start == 8 && t.Type == Function);   // А
        Assert.Contains(decoded, t => t.Line == 0 && t.Start == 10 && t.Type == Parameter); // П
        Assert.Contains(decoded, t => t.Line == 0 && t.Start == 13 && t.Type == Type);      // Число

        // line 1: "    X = П;" — X (переменная) на col 4 → variable.
        Assert.Contains(decoded, t => t.Line == 1 && t.Start == 4 && t.Type == Variable);
    }

    [Fact]
    public async Task SemanticTokens_New_Type_Is_Type_Not_Variable()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция А()
            Запрос = Новый Запрос;
        КонецФункции
        """);

        var tokens = await h.SemanticTokensAsync();
        Assert.NotNull(tokens);
        var decoded = Decode(tokens!);

        // line 1: "    Запрос = Новый Запрос;" — Запрос-переменная (col 4) → variable,
        // Запрос-тип после `Новый` (col 19) → type.
        Assert.Contains(decoded, t => t.Line == 1 && t.Start == 4 && t.Type == Variable);
        Assert.Contains(decoded, t => t.Line == 1 && t.Start == 19 && t.Type == Type);
    }

    [Fact]
    public async Task SemanticTokens_Typed_Declaration_Keeps_Type_Tokens()
    {
        // `X: Тип = ...;` (letStatement): токен переменной должен покрывать
        // только имя, иначе он перекрывает type-токены аннотации, и клиент
        // (VS Code отбрасывает перекрытые токены) рисует их обычным текстом.
        var h = new LspTestHarness();
        h.Open("""
        Функция Ф(С: Число): Соответствие<Строка, Любое> Экспорт
            Текущая: Соответствие<Строка, Любое> | Неопределено = С.Основа.Мета;
            Возврат Текущая;
        КонецФункции
        """);

        var tokens = await h.SemanticTokensAsync();
        Assert.NotNull(tokens);
        var decoded = Decode(tokens!);

        // line 1: "    Текущая: Соответствие<Строка, Любое> | Неопределено = ..."
        var variable = Assert.Single(decoded, t =>
            t.Line == 1 && t.Start == 4 && t.Type == Variable);
        Assert.Equal("Текущая".Length, variable.Length);

        // Типы аннотации — отдельные type-токены, а не «съеденные» переменной.
        Assert.Contains(decoded, t => t.Line == 1 && t.Start == 13 && t.Type == Type
            && t.Length == "Соответствие<Строка, Любое>".Length);
        Assert.Contains(decoded, t => t.Line == 1 && t.Start == 43 && t.Type == Type
            && t.Length == "Неопределено".Length);
    }
}
