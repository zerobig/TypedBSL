using TypedBsl.Compiler;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ParserServiceTests
{
    [Fact]
    public void Parses_Valid_Procedure()
    {
        var source = "Процедура Тест() КонецПроцедуры";
        var result = new BslParserService().Parse(source);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.NotNull(result.Tree);
    }

    [Fact]
    public void Reports_Error_For_Garbage_Input()
    {
        var source = "Процедура (((";
        var result = new BslParserService().Parse(source);

        Assert.False(result.Success);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Parses_Lambda_With_Typed_Params()
    {
        var source = "Ф = (x: Число, y: Число) => x + y;";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Parses_Lambda_With_No_Params()
    {
        var source = "Ф = () => Истина;";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Parses_Single_Param_Lambda_Without_Parens()
    {
        var source = "Ф = x => x * 2;";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Parses_Function_Return_Type()
    {
        var source = "Функция F(A: Число): Число Возврат A; КонецФункции";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Parses_Var_With_Type()
    {
        var source = "Перем X: Число;";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Parses_Function_Type_As_Var_Type()
    {
        var source = "Перем F: (Число, Число) => Число;";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    // ───────────── Строгая `;`-семантика (разделитель, а не терминатор) ─────────────

    [Fact]
    public void Semicolon_After_Function_Header_Is_Error()
    {
        var result = new BslParserService().Parse("""
        Функция Г();
            А = 1;
        КонецФункции
        """);
        Assert.False(result.Success);
    }

    [Fact]
    public void Missing_Semicolon_Between_Statements_Is_Error()
    {
        var result = new BslParserService().Parse("""
        Функция Г()
            А = 1
            Б = 2;
        КонецФункции
        """);
        Assert.False(result.Success);
    }

    [Fact]
    public void Semicolon_After_EndFunction_Is_Error()
    {
        var result = new BslParserService().Parse("""
        Функция Г()
            А = 1;
        КонецФункции;
        """);
        Assert.False(result.Success);
    }

    [Fact]
    public void Last_Statement_Without_Semicolon_Is_Ok()
    {
        var result = new BslParserService().Parse("""
        Функция Г()
            А = 1;
            Б = 2
        КонецФункции
        """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    // ───────────── `#Использовать` удалена из языка ─────────────

    [Fact]
    public void Legacy_Use_Directive_Reports_Hint()
    {
        // Директивы больше нет: модули манифеста видны друг другу. Вместо
        // generic syntax error — понятное сообщение, что делать.
        var result = new BslParserService().Parse("""
        #Использовать "A"
        Функция Тест() КонецФункции
        """);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 1 && e.Message.Contains("#Использовать больше не поддерживается"));
    }

    [Fact]
    public void Legacy_Use_Directive_English_Reports_Hint()
    {
        var result = new BslParserService().Parse("""
        #Use "A"
        Функция Тест() КонецФункции
        """);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 1 && e.Message.Contains("#Использовать больше не поддерживается"));
    }

    [Fact]
    public void Region_Directive_Is_Not_Treated_As_Legacy_Use()
    {
        // `#Область` — живая директива; подмена сообщения не должна её задевать.
        var result = new BslParserService().Parse("""
        #Область Тест
        Функция Тест() КонецФункции
        #КонецОбласти
        """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }
}
