using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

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
    public async Task Signature_On_Array_Add_Substitutes_Element_Type()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(A: Массив<Число>)
            A.Добавить()
        КонецФункции
        """);
        var sig = await h.SignatureHelpAtAsync(1, 14);
        var signature = sig!.Signatures!.First();
        Assert.Contains("Число", signature.Label);
        Assert.DoesNotContain("$Element", signature.Label);
    }

    [Fact]
    public async Task Signature_On_Map_Insert_Substitutes_Key_Value()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(M: Соответствие<Строка, Число>)
            M.Вставить()
        КонецФункции
        """);
        var sig = await h.SignatureHelpAtAsync(1, 14);
        var signature = sig!.Signatures!.First();
        Assert.Contains("Строка", signature.Label);
        Assert.Contains("Число", signature.Label);
        Assert.DoesNotContain("$Key", signature.Label);
        Assert.DoesNotContain("$Value", signature.Label);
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
        Record Point(X: Число, Y: Число) Экспорт
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда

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

    [Fact]
    public async Task Signature_On_User_Record_Method_Shows_Param_Names()
    {
        var h = new LspTestHarness();
        h.Open("""
        Record Point(X: Число, Y: Число) Экспорт
            Функция Сместить(DX: Число, DY: Число): Число
                Возврат this.X + DX + DY;
            КонецФункции
        КонецРекорда

        Функция F(P: Point): Число
            Возврат P.Сместить()
        КонецФункции
        """);
        var sig = await h.SignatureHelpAtAsync(7, 17);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("Сместить", signature!.Label);
        // Реальные имена параметров, а не a0/a1.
        Assert.Contains("DX", signature.Label);
        Assert.Contains("DY", signature.Label);
        Assert.DoesNotContain("a0", signature.Label);
    }
}
