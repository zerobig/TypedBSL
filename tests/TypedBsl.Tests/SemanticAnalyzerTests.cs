using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class SemanticAnalyzerTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return new SemanticAnalyzer().Analyze(module);
    }

    // ───────────── Positive (no diagnostics) ─────────────

    [Fact]
    public void Assignment_Number_To_Number_Ok()
        => Assert.Empty(Analyze("Перем X: Число; X = 5;"));

    [Fact]
    public void Function_Return_Ok()
        => Assert.Empty(Analyze("Функция F(A: Число): Число Возврат A; КонецФункции"));

    [Fact]
    public void Higher_Order_Explicit_Types_Ok()
        => Assert.Empty(Analyze("""
            Функция Применить(Ф: (Число) => Число, X: Число): Число
                Возврат Ф(X);
            КонецФункции
            Р = Применить((x: Число) => x * 2, 5);
            """));

    [Fact]
    public void Lambda_Contextual_Typing_Ok()
        => Assert.Empty(Analyze("""
            Функция Применить(Ф: (Число) => Число, X: Число): Число
                Возврат Ф(X);
            КонецФункции
            Р = Применить(x => x * 2, 5);
            """));

    [Fact]
    public void Named_Type_Declarations_Ok()
        => Assert.Empty(Analyze("Перем X: СправочникСсылка.Товары;"));

    [Fact]
    public void Unknown_Identifier_Is_Permissive()
    {
        // P2-13: вызов неразрешённой функции — Warning в non-strict
        // (Error в strict). Тип результата по-прежнему Unknown (permissive).
        var diags = Analyze("X = НесуществующийМетод();");
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
        Assert.Contains("не найдена", d.Message);
    }

    // ───────────── Negative (has diagnostics) ─────────────

    [Fact]
    public void Assignment_Mismatch_Reported()
    {
        var diags = Analyze("Перем X: Число; X = \"строка\";");
        var d = Assert.Single(diags);
        Assert.Contains("Нельзя присвоить", d.Message);
        // R7: значение — литерал `"строка"` (ToString литерального типа).
        Assert.Contains("\"строка\"", d.Message);
        Assert.Contains("Number", d.Message);
    }

    [Fact]
    public void Argument_Mismatch_Reported()
    {
        var diags = Analyze("""
            Функция F(A: Число)
            КонецФункции
            F("строка");
            """);
        var d = Assert.Single(diags);
        Assert.Contains("Аргумент 1", d.Message);
    }

    [Fact]
    public void Return_Mismatch_Reported()
    {
        var diags = Analyze("Функция F(): Число Возврат \"строка\"; КонецФункции");
        var d = Assert.Single(diags);
        Assert.Contains("Тип возвращаемого значения", d.Message);
    }

    [Fact]
    public void Lambda_Signature_Mismatch_Reported()
    {
        var diags = Analyze("""
            Функция Применить(Ф: (Число) => Число, X: Число): Число
                Возврат Ф(X);
            КонецФункции
            Р = Применить((x: Строка) => x, 5);
            """);
        Assert.Contains(diags, d => d.Message.Contains("Аргумент 1"));
    }

    [Fact]
    public void Arithmetic_On_String_Reported()
    {
        var diags = Analyze("X = \"abc\" - 5;");
        var d = Assert.Single(diags);
        Assert.Contains("требует операнды Число", d.Message);
    }

    [Fact]
    public void Named_Types_Are_Distinct()
    {
        var diags = Analyze("""
            Функция F(A: СправочникСсылка.Товары)
            КонецФункции
            F(Новый Структура);
            """);
        // Новый Структура → NamedType("Структура"); не совпадает с "СправочникСсылка.Товары"
        Assert.Contains(diags, d => d.Message.Contains("Аргумент 1"));
    }

    // ───────────── P4-13: без дублей диагностик ─────────────

    [Fact]
    public void Diagnostics_Are_Not_Duplicated()
    {
        // Инвариант: одинаковый текст на одной и той же позиции в списке
        // диагностик встречается не более раза — обход выражений (проверка
        // присваивания, HoF-аргументы, narrowing) может дойти до узла дважды.
        var diags = Analyze("""
            Процедура П()
                Х = НеизвестныйВызов(1);
                У: Число = ?(Истина, 5, "строка");
            КонецПроцедуры
            """);
        Assert.NotEmpty(diags);
        var duplicates = diags
            .GroupBy(d => (d.Span.ToString(), d.Message, d.Severity, d.Code))
            .Where(g => g.Count() > 1)
            .Select(g => g.Key.Message)
            .ToList();
        Assert.Empty(duplicates);
    }
}
