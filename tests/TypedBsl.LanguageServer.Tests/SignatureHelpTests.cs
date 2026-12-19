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
    public async Task Signature_On_Method_Of_Platform_Property_Chain_Shows_Params()
    {
        // `ТЗ.Колонки` → КоллекцияКолонокТаблицыЗначений (свойство из
        // platform-types.json), поэтому сигнатура `Добавить` резолвится.
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить()
        КонецПроцедуры
        """);
        // `    ТЗ.Колонки.Добавить()` — cursor после `(` (0-based col 24).
        var sig = await h.SignatureHelpAtAsync(2, 24);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("Добавить", signature!.Label);
        Assert.Contains("Строка", signature.Label);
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

    [Fact]
    public async Task Signature_On_Local_Function_Shows_Params()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция Сложить(А: Число, Б: Число): Число
            Возврат А + Б;
        КонецФункции

        Функция F(): Число
            Возврат Сложить()
        КонецФункции
        """);
        // "    Возврат Сложить()" — "("(19) ")"(20), cursor после "(" = 20.
        var sig = await h.SignatureHelpAtAsync(5, 20);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("Сложить", signature!.Label);
        Assert.Contains("А: Число", signature.Label);
        Assert.Contains("Б: Число", signature.Label);
    }

    [Fact]
    public async Task Signature_On_Local_Function_ActiveParam_After_Comma()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция Сложить(А: Число, Б: Число): Число
            Возврат А + Б;
        КонецФункции

        Функция F(): Число
            Возврат Сложить(1, )
        КонецФункции
        """);
        // "    Возврат Сложить(1, )" — ","(21), cursor после "," = 22 → active param 1.
        var sig = await h.SignatureHelpAtAsync(5, 22);
        Assert.NotNull(sig);
        Assert.Equal(1, sig!.ActiveParameter);
    }

    [Fact]
    public async Task Signature_On_Local_Function_Optional_Shows_Default()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция Привет(Имя: Строка = "мир"): Строка
            Возврат Имя;
        КонецФункции

        Функция F(): Строка
            Возврат Привет()
        КонецФункции
        """);
        // "    Возврат Привет()" — "("(15) ")"(16), cursor после "(" = 16.
        var sig = await h.SignatureHelpAtAsync(5, 16);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("Имя: Строка", signature!.Label);
        Assert.Contains("= \"мир\"", signature.Label);
    }

    [Fact]
    public async Task Signature_Long_Union_Is_Collapsed()
    {
        var h = new LspTestHarness();
        h.Open("""
        Record A(X: Число) Экспорт
        Record B(X: Число) Экспорт
        Record C(X: Число) Экспорт
        Record D(X: Число) Экспорт
        Record E(X: Число) Экспорт

        Функция Ф(Знач П: A | B | C | D | E)
        КонецФункции

        Функция G()
            Ф()
        КонецФункции
        """);
        // "    Ф()" — строка 10, "("(5) ")"(6), cursor после "(" = 6.
        var sig = await h.SignatureHelpAtAsync(10, 6);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        // Длинный union свёрнут: первые 3 + «… (+2)», без D и E.
        Assert.Contains("… (+2)", signature!.Label);
        Assert.Contains("A | B | C", signature.Label);
        Assert.DoesNotContain("D | E", signature.Label);
    }

    [Fact]
    public async Task Signature_Parameters_Have_Ranges_For_Highlight()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция Сложить(А: Число, Б: Число): Число
            Возврат А + Б;
        КонецФункции

        Функция F(): Число
            Возврат Сложить(1, )
        КонецФункции
        """);
        var sig = await h.SignatureHelpAtAsync(5, 22);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        var prms = signature!.Parameters?.ToList() ?? new List<ParameterInformation>();
        Assert.True(prms.Count >= 2);
        // У параметров есть range [start, end) в Signature — для подсветки активного.
        Assert.True(prms[0].Label.Range.Item2 > prms[0].Label.Range.Item1);
        Assert.True(prms[1].Label.Range.Item2 > prms[1].Label.Range.Item1);
    }

    [Fact]
    public async Task Signature_Skipped_Param_ActiveParam_Is_Correct()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция А(В: Число, С: Число = 2, Д: Число = 3, Е: Число = 4): Число
            Возврат В;
        КонецФункции

        Функция F(): Число
            Возврат А(1,2,,4)
        КонецФункции
        """);
        // "    Возврат А(1,2,,4)" — запятые на col 15, 17, 18; cursor после запятой = col+1.
        // После 2-й запятой (col 18) → пропущенный параметр Д (index 2).
        var sig = await h.SignatureHelpAtAsync(5, 18);
        Assert.NotNull(sig);
        Assert.Equal(2, sig!.ActiveParameter);
        // После 3-й запятой (col 19) → параметр Е (index 3).
        var sig2 = await h.SignatureHelpAtAsync(5, 19);
        Assert.Equal(3, sig2!.ActiveParameter);
    }
}
