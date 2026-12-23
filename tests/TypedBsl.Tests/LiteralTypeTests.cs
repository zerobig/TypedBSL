using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// R7: литеральные типы — <c>"pickup"</c>, <c>"pickup" | "delivery"</c>.
/// Литеральный тип — номинальный подтип <c>Строки</c>: значение-литерал
/// подходит, произвольная строка — нет. В местах вывода типов литералы
/// расширяются до <c>Строки</c> (как в TS: <c>let x = "pickup"</c> → string).
/// </summary>
public class LiteralTypeTests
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

    private const string Доставка = """
        Функция Доставить(Вид: "pickup" | "delivery"): Число
            Возврат 1;
        КонецФункции
        """;

    [Fact]
    public void Matching_Literal_Argument_Is_Accepted()
    {
        var diags = Analyze(Доставка + """


        Функция Тест(): Число
            Возврат Доставить("pickup") + Доставить("delivery");
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Unknown_Literal_Is_Error()
    {
        var diag = Assert.Single(Errors(Доставка + """


        Функция Тест(): Число
            Возврат Доставить("самолётом");
        КонецФункции
        """));
        Assert.Contains("\"pickup\" | \"delivery\"", diag.Message);
        Assert.Contains("\"самолётом\"", diag.Message);
    }

    [Fact]
    public void Plain_String_Is_Not_Literal()
    {
        var diag = Assert.Single(Errors(Доставка + """


        Функция Тест(С: Строка): Число
            Возврат Доставить(С);
        КонецФункции
        """));
        Assert.Contains("\"pickup\" | \"delivery\"", diag.Message);
        Assert.Contains("'String'", diag.Message);
    }

    [Fact]
    public void Literal_Value_Flows_Into_Plain_String()
    {
        var diags = Analyze("""
        Функция Взять(С: Строка): Строка
            Возврат С;
        КонецФункции

        Функция Тест(): Строка
            Х: Строка = Взять("pickup");
            Возврат Х;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Record_Field_Accepts_Only_Listed_Literals()
    {
        const string record = """
            Рекорд Заказ(Вид: "pickup" | "delivery", Номер: Число) КонецРекорда
            """;

        Assert.Empty(Analyze(record + """


            Функция Тест(): Число
                З = Новый Заказ("pickup", 1);
                Возврат З.Номер;
            КонецФункции
            """));

        var diag = Assert.Single(Errors(record + """


            Функция Тест(): Число
                З = Новый Заказ("самолёт", 1);
                Возврат З.Номер;
            КонецФункции
            """));
        Assert.Contains("\"pickup\" | \"delivery\"", diag.Message);
    }

    [Fact]
    public void Variable_Inferred_From_Literal_Widens_To_String()
    {
        var diags = Analyze("""
        Функция Тест(): Строка
            А = "pickup";
            А = "самолёт";
            Возврат А;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Annotated_Variable_Keeps_Literal_Type()
    {
        var diag = Assert.Single(Errors("""
        Функция Тест(): Число
            Вид: "pickup" | "delivery" = "pickup";
            Вид = "самолёт";
            Возврат 1;
        КонецФункции
        """));
        Assert.Contains("Нельзя присвоить", diag.Message);
        Assert.Contains("\"pickup\" | \"delivery\"", diag.Message);
    }

    [Fact]
    public void Case_Over_Literal_Union_Is_Exhaustive()
    {
        var diags = Analyze("""
        Функция Описание(Вид: "pickup" | "delivery"): Строка
            Возврат Выбор Вид
                Когда "pickup" => "забрать"
                Когда "delivery" => "привезти"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Case_Without_Branch_Is_Error()
    {
        var diag = Assert.Single(Errors("""
        Функция Описание(Вид: "pickup" | "delivery"): Строка
            Возврат Выбор Вид
                Когда "pickup" => "забрать"
            КонецВыбора;
        КонецФункции
        """));
        Assert.Contains("не покрыты", diag.Message);
        Assert.Contains("\"delivery\"", diag.Message);
    }

    [Fact]
    public void Case_Branch_Narrows_Selector_To_Literal()
    {
        var diags = Analyze("""
        Функция Тест(Вид: "pickup" | "delivery"): Число
            Возврат Выбор Вид
                Когда "pickup" => ПринятьЗаказ(Вид)
                Когда "delivery" => ПринятьДоставку(Вид)
            КонецВыбора;
        КонецФункции

        Функция ПринятьЗаказ(В: "pickup"): Число
            Возврат 1;
        КонецФункции

        Функция ПринятьДоставку(В: "delivery"): Число
            Возврат 2;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void If_Equality_Narrows_Literal()
    {
        var diags = Analyze("""
        Функция Тест(Вид: "pickup" | "delivery"): Число
            Если Вид = "pickup" Тогда
                Возврат ПринятьЗаказ(Вид);
            КонецЕсли;
            Возврат ПринятьДоставку(Вид);
        КонецФункции

        Функция ПринятьЗаказ(В: "pickup"): Число
            Возврат 1;
        КонецФункции

        Функция ПринятьДоставку(В: "delivery"): Число
            Возврат 2;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Literal_Array_Context_Is_Checked_Element_Wise()
    {
        Assert.Empty(Analyze("""
            Функция Тест(): Число
                Виды: Массив<"pickup" | "delivery"> = ["pickup", "delivery"];
                Возврат Виды.Количество();
            КонецФункции
            """));

        var diag = Assert.Single(Errors("""
        Функция Тест(): Число
            Виды: Массив<"pickup" | "delivery"> = ["pickup", "самолёт"];
            Возврат Виды.Количество();
        КонецФункции
        """));
        Assert.Contains("\"pickup\" | \"delivery\"", diag.Message);
    }

    [Fact]
    public void Array_Literal_Widens_Elements_To_String()
    {
        var diags = Analyze("""
        Функция Тест(): Число
            Виды = ["pickup", "delivery"];
            Виды.Добавить("самолёт");
            Возврат Виды.Количество();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Literal_Is_Subsumed_By_Plain_String_In_Union()
    {
        // `Строка | "pickup"` = Строка: литерал покрыт базой.
        var diags = Analyze("""
        Функция Тест(Х: Строка | "pickup"): Строка
            Возврат Х;
        КонецФункции

        Функция Вызов(): Строка
            Возврат Тест("самолёт");
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Literal_Members_Are_String_Members()
    {
        var diags = Analyze("""
        Функция Тест(Вид: "pickup"): Строка
            Возврат Вид.ВРег();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Literal_Type_Is_Erased_In_Generated_Code()
    {
        var parse = new BslParserService().Parse("""
            Функция Вид(): "pickup"
                Возврат "pickup";
            КонецФункции
            """);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault().Run(module, isStrict: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        var code = new BslCodeGenerator().Generate(result.FinalModule).Code;

        Assert.Contains("Функция Вид()", code);
        Assert.Contains("Возврат \"pickup\";", code);
    }

    [Fact]
    public void Struct_Literal_Field_Is_Checked_Against_Literal_Context()
    {
        Assert.Empty(Analyze("""
            Процедура Принять(П: {Вид: "pickup" | "delivery"})
            КонецПроцедуры

            Функция Тест(): Число
                Принять({Вид: "pickup"});
                Возврат 1;
            КонецФункции
            """));

        var diag = Assert.Single(Errors("""
        Процедура Принять(П: {Вид: "pickup" | "delivery"})
        КонецПроцедуры

        Функция Тест(): Число
            Принять({Вид: "самолёт"});
            Возврат 1;
        КонецФункции
        """));
        Assert.Contains("\"pickup\" | \"delivery\"", diag.Message);
    }

    [Fact]
    public void Struct_Literal_Without_Context_Widens_Literals()
    {
        var diags = Analyze("""
        Функция Тест(): Число
            С = {Вид: "pickup"};
            С.Вид = "самолёт";
            Возврат 1;
        КонецФункции
        """);
        Assert.Empty(diags);
    }
}
