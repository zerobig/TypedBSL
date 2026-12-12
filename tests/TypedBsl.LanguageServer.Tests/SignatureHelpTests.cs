using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

public class SignatureHelpTests
{
    [Fact]
    public async Task Signature_On_Global_Function_Shows_Params()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(): Число
            Возврат СтрДлина()
        КонецФункции
        """);
        // Cursor внутри "()" — после "(", LSP (1, 21)
        var sig = await h.SignatureHelpAtAsync(1, 21);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("СтрДлина", signature!.Label);
        Assert.Contains("Строка", signature.Label);
        Assert.Contains("Число", signature.Label);
    }

    [Fact]
    public async Task Signature_On_Method_Shows_Params()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(A: Массив<Число>)
            A.Добавить()
        КонецФункции
        """);
        // Cursor внутри "()" после "(" — LSP (1, 14)
        var sig = await h.SignatureHelpAtAsync(1, 14);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.Contains("Добавить", signature!.Label);
        Assert.Contains("Значение", signature.Label);
    }

    [Fact]
    public async Task ActiveParameter_First_Arg()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(): Число
            Возврат Найти()
        КонецФункции
        """);
        // Cursor после "(" — активный параметр 0
        var sig = await h.SignatureHelpAtAsync(1, 18);
        Assert.NotNull(sig);
        Assert.Equal(0, sig!.ActiveParameter);
    }

    [Fact]
    public async Task ActiveParameter_Second_Arg()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(): Число
            Возврат Найти("a", )
        КонецФункции
        """);
        // Cursor после запятой — активный параметр 1
        var sig = await h.SignatureHelpAtAsync(1, 23);
        Assert.NotNull(sig);
        Assert.Equal(1, sig!.ActiveParameter);
    }

    [Fact]
    public async Task Signature_Not_In_Call_Returns_Null()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            X = 5;
        КонецФункции
        """);
        // Cursor на "5" — не в CallExpr
        var sig = await h.SignatureHelpAtAsync(1, 8);
        Assert.Null(sig);
    }

    [Fact]
    public async Task Signature_On_User_Record_Method()
    {
        var h = new LspTestHarness();
        h.Open("""
        Record Point(X: Число, Y: Число) Экспорт {
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        }

        Функция F(P: Point): Число
            Возврат P.Sum()
        КонецФункции
        """);
        // Cursor в "(" (перед скобкой) — LSP (8, 17). Span "P.Sum()" [12..19),
        // 17 внутри. 18 = ")", exclusive-граница — риск null.
        var sig = await h.SignatureHelpAtAsync(7, 17);
        Assert.NotNull(sig);
        Assert.Contains("Sum", sig!.Signatures!.First().Label);
    }
}