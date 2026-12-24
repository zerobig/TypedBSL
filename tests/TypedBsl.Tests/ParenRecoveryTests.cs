using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Query;
using Xunit;

/// <summary>
/// Восстановление незакрытой скобки вызова (<see cref="ParenRecovery"/>): редактор
/// (LSP) разбирает недописанный код по «отремонтированному» тексту и получает
/// полноценный AST — вызов на месте, остальной модуль не потерян.
/// </summary>
public class ParenRecoveryTests
{
    private static string Norm(string text) => text.Replace("\r\n", "\n");

    private static T? FindFirst<T>(AstNode node) where T : AstNode
    {
        if (node is T t) return t;
        foreach (var child in AstQuery.ChildrenOf(node))
            if (FindFirst<T>(child) is { } found) return found;
        return null;
    }

    // ───────────── ремонт не нужен ─────────────

    [Fact]
    public void Balanced_Code_Is_Not_Touched()
    {
        Assert.Null(ParenRecovery.TryClose("""
        Функция F(): Число
            Возврат СтрДлина("abc");
        КонецФункции
        """));
    }

    [Fact]
    public void Parens_In_Strings_And_Comments_Are_Not_Counted()
    {
        Assert.Null(ParenRecovery.TryClose("""
        Функция F()
            // (
            /* ( */
            Х = "(";
        КонецФункции
        """));
    }

    // ───────────── куда встаёт `)` ─────────────

    [Fact]
    public void Unclosed_Paren_Closed_At_End_Of_Previous_Line()
    {
        // `КонецФункции` закрывает блок: строка нетронута, `)` — в конце
        // предыдущей. Номера строк и колонки остального текста не сдвигаются.
        var result = ParenRecovery.TryClose("""
        Функция F(): Число
            Возврат СтрДлина(
        КонецФункции
        """);
        Assert.NotNull(result);
        Assert.Equal(Norm("""
        Функция F(): Число
            Возврат СтрДлина()
        КонецФункции
        """), Norm(result!.Text));

        var insertion = Assert.Single(result.Insertions);
        Assert.Equal(2, insertion.Line);
        Assert.Equal(20, insertion.Column);
    }

    [Fact]
    public void Unclosed_Paren_Closed_Before_Semicolon()
    {
        // `;` на глубине скобки — конец оператора, которому она принадлежит.
        var result = ParenRecovery.TryClose("""
        Процедура П()
            Метод(1;
            Б = 2;
        КонецПроцедуры
        """);
        Assert.NotNull(result);
        Assert.Equal(Norm("""
        Процедура П()
            Метод(1);
            Б = 2;
        КонецПроцедуры
        """), Norm(result!.Text));
        Assert.Single(result.Insertions);
    }

    [Fact]
    public void Two_Nested_Unclosed_Parens_Are_Closed_Inner_First()
    {
        var result = ParenRecovery.TryClose("""
        Функция F(): Число
            Возврат СтрШаблон(
                СтрДлина(
        КонецФункции
        """);
        Assert.NotNull(result);
        Assert.Equal(Norm("""
        Функция F(): Число
            Возврат СтрШаблон(
                СтрДлина())
        КонецФункции
        """), Norm(result!.Text));
        Assert.Equal(2, result.Insertions.Count);
    }

    // ───────────── разбор с восстановлением ─────────────

    [Fact]
    public void Strict_Parse_Is_Default_And_Reports_Antlr_Errors()
    {
        var parse = new BslParserService().Parse("""
        Функция F(): Число
            Возврат СтрДлина(
        КонецФункции
        """);
        Assert.False(parse.Recovered);
        Assert.NotEmpty(parse.Errors);
        Assert.DoesNotContain(parse.Errors, e => e.Message.Contains("Незакрытая скобка"));
    }

    [Fact]
    public void Recovered_Parse_Keeps_One_Clear_Error_And_Call_In_Ast()
    {
        var source = """
        Функция F(): Число
            Возврат СтрДлина(
        КонецФункции
        """;
        var parse = new BslParserService().Parse(source, recoverUnclosedParens: true);

        Assert.True(parse.Recovered);
        var error = Assert.Single(parse.Errors);
        Assert.Contains("Незакрытая скобка вызова", error.Message);
        Assert.Equal(2, error.Line);
        Assert.Equal(20, error.Column);

        var ast = new AstBuilder().Build(parse.Tree);
        var call = FindFirst<CallExprAst>(ast);
        Assert.NotNull(call);
        Assert.Equal("СтрДлина", (call!.Target as IdentifierExprAst)?.Name);
    }

    [Fact]
    public void Recovered_Parse_Does_Not_Lose_Rest_Of_Module()
    {
        // Ради этого ремонт и нужен: без него ANTLR теряет и вызов, и то, что
        // идёт после него, — семантика не видит `Г` и остаётся без диагностик.
        var source = """
        Функция F(): Число
            Возврат СтрДлина(
        КонецФункции

        Функция G(): Число
            Г: Абракадабра = "";
            Возврат 0;
        КонецФункции
        """;
        var parse = new BslParserService().Parse(source, recoverUnclosedParens: true);

        Assert.True(parse.Recovered);
        var ast = new AstBuilder().Build(parse.Tree);
        Assert.Equal(new[] { "F", "G" }, ast.Declarations.Select(d => d.Name));
    }
}
