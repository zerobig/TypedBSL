using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// R4: брендированные типы — <c>Бренд&lt;Число, "Идентификатор"&gt;</c>.
/// Бренд — номинальный подтип базы; «надеть» бренд можно только вернув значение
/// из функции с объявленным типом-брендом (точка утверждения). В рантайме бренд
/// стирается: значение — обычное значение базы.
/// </summary>
public class BrandedTypeTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    private static IReadOnlyList<Diagnostic> Errors(string source)
        => Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

    private const string Validator = """
        Функция Идентификатор(Х: Число): Бренд<Число, "Идентификатор">
            Если Х <= 0 Тогда
                ВызватьИсключение "Идентификатор должен быть положительным";
            КонецЕсли;
            Возврат Х;
        КонецФункции
        """;

    [Fact]
    public void Return_From_Brand_Validator_Is_Assertion_Point()
    {
        var diags = Analyze(Validator);
        Assert.Empty(diags);
    }

    [Fact]
    public void Brand_Value_Is_Compatible_With_Base()
    {
        var diags = Analyze(Validator + """

        Функция ПринятьЧисло(Н: Число): Число
            Возврат Н;
        КонецФункции

        Функция Тест(): Число
            Ид = Идентификатор(5);
            Н: Число = Ид;
            Н2: Число = ПринятьЧисло(Ид);
            Возврат Ид + 1;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Base_Value_Cannot_Be_Passed_As_Brand()
    {
        var diags = Errors(Validator + """

        Функция ПринятьИд(Ид: Бренд<Число, "Идентификатор">): Число
            Возврат Ид;
        КонецФункции

        Функция Тест(): Число
            Возврат ПринятьИд(5);
        КонецФункции
        """);
        var diag = Assert.Single(diags);
        Assert.Contains("Бренд<Number, \"Идентификатор\">", diag.Message);
    }

    [Fact]
    public void Brands_With_Different_Tags_Are_Incompatible()
    {
        var diags = Errors(Validator + """

        Функция Другой(Х: Число): Бренд<Число, "Другой">
            Возврат Х;
        КонецФункции

        Функция Тест(): Число
            А = Идентификатор(5);
            Б = Другой(5);
            Возврат А + Б;
        КонецФункции
        """);
        // Сложение сходится (оба — Число), но присваивание одного бренда в
        // переменную другого — нет.
        Assert.DoesNotContain(diags, d => d.Message.Contains("требует операнды"));

        var assign = Errors(Validator + """

        Функция Другой(Х: Число): Бренд<Число, "Другой">
            Возврат Х;
        КонецФункции

        Функция Тест(): Число
            А: Бренд<Число, "Другой"> = Идентификатор(5);
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(assign, d => d.Message.Contains("Бренд<Number, \"Другой\">"));
    }

    [Fact]
    public void Same_Brand_Is_Compatible()
    {
        var diags = Analyze(Validator + """

        Функция ПринятьИд(Ид: Бренд<Число, "Идентификатор">): Число
            Возврат Ид;
        КонецФункции

        Функция Тест(): Число
            А: Бренд<Число, "Идентификатор"> = Идентификатор(5);
            Возврат ПринятьИд(А);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Brand_Members_Are_Base_Members()
    {
        var diags = Analyze("""
        Функция Тест(Почта: Бренд<Строка, "Email">): Строка
            Возврат Почта.ВРег();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Brand_Requires_Two_Arguments()
    {
        var diags = Errors("""
        Функция Тест(Х: Бренд<Число>): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("'Бренд' требует базу и тег"));
    }

    [Fact]
    public void Brand_Tag_Must_Be_String_Literal()
    {
        var diags = Errors("""
        Функция Тест(Х: Бренд<Число, Число>): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("тег строковым литералом"));
    }

    [Fact]
    public void Brand_Is_Erased_In_Generated_Code()
    {
        var parse = new BslParserService().Parse(Validator + """

            Функция Тест(): Число
                Возврат Идентификатор(5);
            КонецФункции
            """);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault().Run(module, isStrict: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        var code = new BslCodeGenerator().Generate(result.FinalModule).Code;

        Assert.Contains("Функция Идентификатор(Х)", code);
        Assert.Contains("Возврат Х;", code);
        Assert.DoesNotContain("Бренд", code);
    }
}
