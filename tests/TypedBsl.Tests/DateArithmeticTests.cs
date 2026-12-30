using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Types;
using Xunit;
using Type = TypedBsl.Compiler.Semantics.Types.Type;

/// <summary>
/// P2-18: арифметика дат. В 1С это обычный код: число — секунды,
/// <c>Дата - 86400</c> и <c>Дата + 3600</c> → <c>Дата</c>, разность дат —
/// <c>Число</c>. Диагностики — для <c>Дата + Дата</c>, <c>Число - Дата</c>
/// и прочих несовместимых сочетаний.
/// </summary>
public class DateArithmeticTests
{
    /// <summary>
    /// Тип значения первого присваивания в первой функции модуля — так тест
    /// проверяет сам вывод типа, а не только отсутствие диагностик.
    /// </summary>
    private static (Type? ValueType, IReadOnlyList<Diagnostic> Diags) Analyze(
        string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var analyzer = new SemanticAnalyzer(strict: strict);
        var diags = analyzer.Analyze(module);

        var func = module.Declarations[0];
        var value = func.Body.Statements[0] switch
        {
            AssignmentStmtAst assign => assign.Value,
            LetStmtAst let => let.Initializer,
            var other => throw new InvalidOperationException($"Неожиданный узел: {other.GetType().Name}"),
        };
        return (analyzer.TryGetType(value.Span), diags);
    }

    [Fact]
    public void Date_Minus_Number_Is_Date()
    {
        var (type, diags) = Analyze("""
            Функция F(Д: Дата)
                Х = Д - 86400;
            КонецФункции
            """);
        Assert.Empty(diags);
        Assert.Equal(Type.Date, type);
    }

    [Fact]
    public void Date_Plus_Number_Is_Date()
    {
        var (type, diags) = Analyze("""
            Функция F(Д: Дата)
                Х = Д + 3600;
            КонецФункции
            """);
        Assert.Empty(diags);
        Assert.Equal(Type.Date, type);
    }

    [Fact]
    public void Number_Plus_Date_Is_Date()
    {
        // Сложение коммутативно: `3600 + ДатаНачала` — та же дата.
        var (type, diags) = Analyze("""
            Функция F(Д: Дата)
                Х = 3600 + Д;
            КонецФункции
            """);
        Assert.Empty(diags);
        Assert.Equal(Type.Date, type);
    }

    [Fact]
    public void Date_Minus_Date_Is_Number()
    {
        // Разница дат — секунды (Число).
        var (type, diags) = Analyze("""
            Функция F(Д1: Дата, Д2: Дата)
                Х = Д1 - Д2;
            КонецФункции
            """);
        Assert.Empty(diags);
        Assert.Equal(Type.Number, type);
    }

    [Fact]
    public void Date_Plus_String_Is_Still_String()
    {
        // Конкатенация даты со строкой (P2-18 не меняет поведение).
        var (type, diags) = Analyze("""
            Функция F(Д: Дата, С: Строка)
                Х = Д + С;
            КонецФункции
            """);
        Assert.Empty(diags);
        Assert.Equal(Type.String, type);
    }

    [Fact]
    public void Date_Plus_Date_Is_Error()
    {
        var (_, diags) = Analyze("""
            Функция F(Д1: Дата, Д2: Дата)
                Х = Д1 + Д2;
            КонецФункции
            """);
        var error = Assert.Single(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("двум датам", error.Message);
    }

    [Fact]
    public void Number_Minus_Date_Is_Error()
    {
        var (_, diags) = Analyze("""
            Функция F(Д: Дата)
                Х = 86400 - Д;
            КонецФункции
            """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("требует операнды Число"));
    }

    [Fact]
    public void Date_Minus_Boolean_Is_Error()
    {
        var (_, diags) = Analyze("""
            Функция F(Д: Дата)
                Х = Д - Истина;
            КонецФункции
            """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Date_Arithmetic_Assignable_To_Date_Variable_In_Strict()
    {
        // `КонецДня(ДатаПеремещения - 86400)`: присваивание в `Дата` в strict
        // проходит только потому, что выражение типизировано как Дата.
        var (_, diags) = Analyze("""
            Функция F(ДатаПеремещения: Дата): Дата
                Конец: Дата = ДатаПеремещения - 86400;
                Возврат Конец + 3600;
            КонецФункции
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Date_Difference_Assignable_To_Number_Variable_In_Strict()
    {
        var (_, diags) = Analyze("""
            Функция F(Д1: Дата, Д2: Дата): Число
                Секунд: Число = Д1 - Д2;
                Возврат Секунд;
            КонецФункции
            """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Date_Minus_Number_Not_Assignable_To_String_In_Strict()
    {
        // Дискриминатор: результат — Дата, а не «Любое» (иначе ошибки не было бы).
        var (_, diags) = Analyze("""
            Функция F(Д: Дата)
                Х: Строка = Д - 86400;
            КонецФункции
            """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }
}
