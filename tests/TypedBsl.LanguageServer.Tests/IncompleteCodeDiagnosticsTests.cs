using TypedBsl.LanguageServer;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// P4-21c: LSP молчит на недописанном коде в конце документа. Пока пользователь
/// печатает (<c>Х = Сумма(</c>, <c>Х = "адрес</c>, <c>Х = Точка.</c>), парсер
/// сообщает об ошибке в конце файла или на ближайшем <c>КонецПроцедуры</c>, и
/// красная строка дёргалась бы на каждое нажатие клавиши. Хвост документа, у
/// которого последняя строка с кодом недописана, диагностик не даёт; ошибки
/// выше хвоста и в законченных строках — как обычно.
/// </summary>
public class IncompleteCodeDiagnosticsTests
{
    private static IReadOnlyList<TypedBsl.Compiler.Semantics.Diagnostic> Merged(string source)
    {
        var h = new LspTestHarness();
        var doc = h.Open(source);
        var provider = h.Cache.GetOrCreate(h.Uri, doc, null);
        return DiagnosticsHandler.MergeDiagnostics(doc, provider);
    }

    // ───────────── Недописанный хвост — тишина ─────────────

    [Fact]
    public void Unclosed_Call_At_Tail_Is_Silent()
    {
        // `    Х = Сумма(` + `КонецПроцедуры`: парсер ругается на `КонецПроцедуры`.
        var merged = Merged("""
        Процедура Тест()
            Х = Сумма(
        КонецПроцедуры
        """);
        Assert.DoesNotContain(merged, d => d.Message.Contains("no viable"));
        Assert.All(merged, d => Assert.True(d.Span.Line < 2));
    }

    [Fact]
    public void Unclosed_Call_At_Document_End_Is_Silent()
    {
        // Документ оборван посреди выражения: ошибка приходит на строку EOF.
        var merged = Merged("""
        Процедура Тест()
            Х = Сумма(
        """);
        Assert.DoesNotContain(merged, d => d.Message.Contains("no viable"));
        Assert.DoesNotContain(merged, d => d.Span.Line >= 2);
    }

    [Fact]
    public void Unterminated_String_At_Tail_Is_Silent()
    {
        var merged = Merged("""
        Процедура Тест()
            Х = "недописанная
        КонецПроцедуры
        """);
        Assert.DoesNotContain(merged, d => d.Span.Line >= 2);
    }

    [Fact]
    public void Trailing_Dot_At_Tail_Is_Silent()
    {
        // `Точка.` — недописанное обращение к члену: семантическая ошибка
        // «Незавершённое обращение» тоже не показывается, пока строка не дописана.
        var merged = Merged("""
        Процедура Тест()
            Х = Точка.
        """);
        Assert.DoesNotContain(merged, d => d.Message.Contains("Незавершённое обращение"));
        Assert.DoesNotContain(merged, d => d.Span.Line >= 2);
    }

    [Fact]
    public void Trailing_Operator_At_Tail_Is_Silent()
    {
        var merged = Merged("""
        Функция Сумма(А: Число, Б: Число): Число
            Возврат А +
        КонецФункции
        """);
        Assert.DoesNotContain(merged, d => d.Span.Line >= 2);
    }

    // ───────────── Ошибки вне хвоста — как обычно ─────────────

    [Fact]
    public void Complete_Last_Line_Still_Reports_Errors()
    {
        var merged = Merged("""
        Процедура Тест()
            Г: Абракадабра = "";
        КонецПроцедуры
        """);
        Assert.Contains(merged, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Error_Above_Incomplete_Tail_Is_Reported()
    {
        var merged = Merged("""
        Процедура М()
            Г: Абракадабра = "";
        КонецПроцедуры

        Процедура Тест()
            Х = Сумма(
        КонецПроцедуры
        """);
        Assert.Contains(merged, d => d.Message.Contains("Неизвестный тип"));
        Assert.DoesNotContain(merged, d => d.Span.Line >= 6);
    }

    [Fact]
    public void Incomplete_Line_Before_More_Code_Is_Reported()
    {
        // Недописанная строка в середине модуля (ниже — настоящий код) — это
        // ошибка, а не «печатаю»: диагностика остаётся.
        var merged = Merged("""
        Функция F(): Число
            Возврат СтрДлина(
        КонецФункции

        Функция G(): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(merged, d => d.Span.Line == 2);
    }

    [Fact]
    public void Comment_At_Tail_Is_Complete_Line()
    {
        var merged = Merged("""
        Процедура Тест()
            Г: Абракадабра = "";   // комментарий
        КонецПроцедуры
        """);
        Assert.Contains(merged, d => d.Message.Contains("Неизвестный тип"));
    }

    // ───────────── Эвристика хвоста (юнит) ─────────────

    [Theory]
    [InlineData("Процедура Тест()\r\n    Х = Сумма(\r\nКонецПроцедуры\r\n", 2)]
    [InlineData("Процедура Тест()\r\n    Х = Точка.\r\n", 2)]
    [InlineData("Процедура Тест()\r\n    Х = \"адрес\r\nКонецПроцедуры\r\n", 2)]
    [InlineData("Процедура Тест()\r\n    Х = 1 +\r\nКонецПроцедуры\r\n", 2)]
    [InlineData("Процедура Тест()\r\n    Х = Массив(1,\r\nКонецПроцедуры\r\n", 2)]
    [InlineData("Процедура Тест()\r\n    Х = а = \r\nКонецПроцедуры\r\n", 2)]
    [InlineData("Процедура Тест()\r\n    Х = 1;\r\nКонецПроцедуры\r\n", 0)]
    [InlineData("Процедура Тест()\r\n    Х = \"адрес\";\r\nКонецПроцедуры\r\n", 0)]
    [InlineData("Процедура Тест()\r\n    Х = \"а\"; // не закрыл \"\r\nКонецПроцедуры\r\n", 0)]
    [InlineData("Процедура Тест()\r\n    Х = НетФункции();\r\nКонецПроцедуры\r\n", 0)]
    [InlineData("Функция F()\r\n    Возврат 1;\r\nEndFunction\r\n", 0)]
    [InlineData("Процедура Тест()\r\n    Х = Сумма(\r\nEndProcedure\r\n", 2)]
    public void Incomplete_Tail_Start_Line(string source, int expected)
        => Assert.Equal(expected, DiagnosticsHandler.IncompleteTailStartLine(source));
}
