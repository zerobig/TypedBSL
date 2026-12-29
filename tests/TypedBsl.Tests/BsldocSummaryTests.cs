using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Query;
using Xunit;

/// <summary>
/// Разбор bsldoc-комментария (std453) для hover/документации: описание,
/// параметры с описаниями, возврат.
/// </summary>
public class BsldocSummaryTests
{
    private const string Source = """
    // Сумма координат точки.
    //
    // Параметры:
    //   * К - Число - коэффициент
    //   * С - Строка - подпись
    //
    // Возвращаемое значение:
    //   Число - сумма координат, умноженная на К
    Функция Сумма(К: Число, С: Строка): Число
        Возврат 0;
    КонецФункции
    """;

    [Fact]
    public void Parses_Description_Params_And_Returns()
    {
        var doc = BsldocSummary.Above(Source, 9);

        Assert.NotNull(doc);
        Assert.Equal("Сумма координат точки.", doc!.Description);
        Assert.Equal(2, doc.Parameters.Count);
        Assert.Equal("К", doc.Parameters[0].Name);
        Assert.Equal("Число", doc.Parameters[0].Type);
        Assert.Equal("коэффициент", doc.Parameters[0].Description);
        Assert.Equal("С", doc.Parameters[1].Name);
        Assert.Equal("подпись", doc.Parameters[1].Description);
        Assert.Equal("Число - сумма координат, умноженная на К", doc.ReturnsDescription);
    }

    [Fact]
    public void Returns_Null_When_No_Comment_Block()
    {
        var source = """
        Функция БезДокументации(): Число
            Возврат 1;
        КонецФункции
        """;
        Assert.Null(BsldocSummary.Above(source, 1));
    }

    [Fact]
    public void Directives_Do_Not_Break_The_Block()
    {
        // &НаСервере между комментарием и объявлением — обычный стиль 1С.
        var source = """
        // Сумма.
        &НаСервере
        Функция Сумма(): Число
            Возврат 1;
        КонецФункции
        """;
        var doc = BsldocSummary.Above(source, 3);
        Assert.NotNull(doc);
        Assert.Equal("Сумма.", doc!.Description);
    }

    [Fact]
    public void Param_Without_Type_And_Description_Is_Parsed()
    {
        var source = """
        // Описание.
        //
        // Параметры:
        //   * Значение - просто описание без типа
        Функция Ф(Значение): Число
            Возврат 1;
        КонецФункции
        """;
        var doc = BsldocSummary.Above(source, 5);
        Assert.NotNull(doc);
        var param = Assert.Single(doc!.Parameters);
        Assert.Equal("Значение", param.Name);
        Assert.Equal("просто описание без типа", param.Type);
        Assert.Null(param.Description);
    }

    // T-8: тире (—) внутри описания параметра не должно ломать строку
    // «* Имя - Тип - описание»: раньше она резалась по первому тире, и в имя
    // параметра попадало всё до него.
    [Fact]
    public void Param_Description_With_Em_Dash_Is_Parsed()
    {
        var source = """
        // Описание.
        //
        // Параметры:
        //   * Значения - Структура - описание — по имени
        Функция Ф(Значения: Структура): Число
            Возврат 1;
        КонецФункции
        """;
        var doc = BsldocSummary.Above(source, 5);

        Assert.NotNull(doc);
        var param = Assert.Single(doc!.Parameters);
        Assert.Equal("Значения", param.Name);
        Assert.Equal("Структура", param.Type);
        Assert.Equal("описание — по имени", param.Description);
    }

    [Fact]
    public void Markdown_Renders_Description_Params_And_Return()
    {
        var doc = BsldocSummary.Above(Source, 9)!;

        Assert.Equal("""
        Сумма координат точки.

        **Параметры:**
        - `К` (`Число`) — коэффициент
        - `С` (`Строка`) — подпись

        **Возвращает:** Число - сумма координат, умноженная на К
        """.Replace("\r\n", "\n"), doc.ToMarkdown());
    }

    [Fact]
    public void Finds_Declaration_Lines_In_Module_Ast()
    {
        // Строки объявлений нужны там, где известны только модуль и имя:
        // документация в completion, signature help и кросс-модульный hover.
        var source = """
        Рекорд Точка(X: Число)
            Функция Длина(): Число
                Возврат this.X;
            КонецФункции
        КонецРекорда

        Псевдоним Схема = Точка | Неопределено;

        Функция Сумма(А: Число): Число
            Возврат А;
        КонецФункции
        """;
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);

        Assert.Equal(1, BsldocSummary.RecordLine(module, "Точка"));
        Assert.Null(BsldocSummary.RecordLine(module, "НетТакого"));
        Assert.Equal(2, BsldocSummary.RecordMethodLine(module, "Точка", "Длина"));
        Assert.Null(BsldocSummary.RecordMethodLine(module, "Точка", "НетТакого"));
        Assert.Null(BsldocSummary.RecordMethodLine(module, "НетТакого", "Длина"));
        Assert.Equal(7, BsldocSummary.AliasLine(module, "Схема"));
        Assert.Equal(9, BsldocSummary.FunctionLine(module, "Сумма"));
        Assert.Null(BsldocSummary.FunctionLine(module, "НетТакой"));
    }
}
