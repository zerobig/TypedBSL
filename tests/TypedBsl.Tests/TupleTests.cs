using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// R3: кортежи — <c>Кортеж&lt;Число, Строка&gt;</c>. В рантайме 1С кортежей нет,
/// значение — обычный Массив (литерал с ожидаемым типом-кортежем), тип живёт
/// только на этапе компиляции.
/// </summary>
public class TupleTests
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

    private static string Compile(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault().Run(module, isStrict: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        return new BslCodeGenerator().Generate(result.FinalModule).Code.Replace("\r\n", "\n");
    }

    // ───────────── Аннотация и литерал ─────────────

    [Fact]
    public void Tuple_Literal_In_Annotated_Variable_Is_Checked()
    {
        var diags = Analyze("""
        Функция Тест(): Число
            К: Кортеж<Число, Строка> = [1, "а"];
            Возврат К[0];
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Tuple_Literal_Wrong_Element_Type_Is_Error()
    {
        var diags = Errors("""
        Функция Тест(): Число
            К: Кортеж<Число, Строка> = [1, 2];
            Возврат 1;
        КонецФункции
        """);
        var diag = Assert.Single(diags);
        Assert.Contains("Элемент кортежа 2", diag.Message);
        Assert.Contains("String", diag.Message);
    }

    [Fact]
    public void Tuple_Literal_Wrong_Length_Is_Error()
    {
        var diags = Errors("""
        Функция Тест(): Число
            К: Кортеж<Число, Строка> = [1];
            Возврат 1;
        КонецФункции
        """);
        var diag = Assert.Single(diags);
        Assert.Contains("ожидает 2 элементов", diag.Message);
    }

    [Fact]
    public void Tuple_Literal_In_Return_Position_Is_Checked()
    {
        var diags = Analyze("""
        Функция Пара(): Кортеж<Число, Строка>
            Возврат [1, "а"];
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Tuple_Literal_As_Call_Argument_Is_Checked()
    {
        var diags = Analyze("""
        Функция Разобрать(П: Кортеж<Число, Строка>): Строка
            Возврат П[1];
        КонецФункции

        Функция Тест(): Строка
            Возврат Разобрать([1, "а"]);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Индексация ─────────────

    [Fact]
    public void Tuple_Index_Gives_Element_Type()
    {
        var diags = Analyze("""
        Функция Тест(К: Кортеж<Число, Строка>): Строка
            Н: Число = К[0];
            Возврат К[1];
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Tuple_Index_Wrong_Type_Is_Error()
    {
        var diags = Errors("""
        Функция Тест(К: Кортеж<Число, Строка>): Число
            Возврат К[1];
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("String") && d.Message.Contains("Number"));
    }

    [Fact]
    public void Tuple_Index_Out_Of_Range_Is_Error()
    {
        var diags = Errors("""
        Функция Тест(К: Кортеж<Число, Строка>): Число
            Возврат К[2];
        КонецФункции
        """);
        var diag = Assert.Single(diags);
        Assert.Contains("вне диапазона кортежа", diag.Message);
    }

    [Fact]
    public void Tuple_Non_Literal_Index_Is_Dynamic()
    {
        // Индекс-переменная: в рантайме это Массив, тип элемента не вывести.
        var diags = Analyze("""
        Функция Тест(К: Кортеж<Число, Строка>, Индекс: Число): Число
            Х = К[Индекс];
            Возврат 1;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Tuple_Homogeneous_Non_Literal_Index_Gives_Element_Type()
    {
        var diags = Analyze("""
        Функция Тест(К: Кортеж<Число, Число>, Индекс: Число): Число
            Возврат К[Индекс];
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Совместимость ─────────────

    [Fact]
    public void Tuple_Is_Compatible_With_Array()
    {
        var diags = Analyze("""
        Функция Тест(К: Кортеж<Число, Строка>): Массив
            М: Массив = К;
            Возврат М;
        КонецФункции

        Функция Тест2(К: Кортеж<Число, Строка>): Массив<Число | Строка>
            Возврат К;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Tuple_With_Different_Arity_Is_Incompatible()
    {
        var diags = Errors("""
        Функция Тест(К: Кортеж<Число, Строка>): Число
            К2: Кортеж<Число> = К;
            Возврат 1;
        КонецФункции
        """);
        Assert.NotEmpty(diags);
    }

    [Fact]
    public void Tuple_With_Different_Element_Type_Is_Incompatible()
    {
        var diags = Errors("""
        Функция Тест(К: Кортеж<Число, Строка>): Число
            К2: Кортеж<Число, Число> = К;
            Возврат 1;
        КонецФункции
        """);
        Assert.NotEmpty(diags);
    }

    [Fact]
    public void Tuple_Roundtrip_Through_Function()
    {
        var diags = Analyze("""
        Функция Пара(): Кортеж<Число, Строка>
            Возврат [1, "а"];
        КонецФункции

        Функция Тест(): Строка
            П: Кортеж<Число, Строка> = Пара();
            Возврат П[1];
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Имя и члены ─────────────

    [Fact]
    public void Tuple_Without_Type_Arguments_Is_Error()
    {
        var diags = Errors("""
        Функция Тест(К: Кортеж): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("требует аргументов типа"));
    }

    [Fact]
    public void Tuple_Methods_Are_Array_Methods()
    {
        var diags = Analyze("""
        Функция Тест(К: Кортеж<Число, Строка>): Число
            Возврат К.Количество();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Tuple_Literal_Is_Emitted_As_Array_Helper()
    {
        var code = Compile("""
        Функция Пара(): Кортеж<Число, Строка>
            Возврат [1, "а"];
        КонецФункции
        """);
        // Аннотация стирается, значение — обычный Массив.
        Assert.Contains("__typedbsl_array_", code);
        Assert.Contains("__r.Добавить(", code);
        Assert.DoesNotContain("Кортеж", code);
    }
}
