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
    public async Task Signature_On_Multiline_Nested_Call_Switches_Back_To_Outer()
    {
        // Вложенный вызов на следующей строке (внутренний левее внешнего по
        // колонке): глубина — по span, а не по одной колонке.
        const string text =
            "Функция Сложить(А: Число, Б: Число): Число\n" +
            "    Возврат А + Б;\n" +
            "КонецФункции\n" +
            "\n" +
            "Функция Тест(): Число\n" +
            "    Возврат Сложить(\n" +
            "        1, Сложить(2, 3));\n" +
            "КонецФункции\n";

        var h = new LspTestHarness();
        h.Open(text);

        var line = text.Split('\n')[6];
        var afterTwo = line.IndexOf("2,") + 2;       // после `2,` внутреннего
        var afterInner = line.LastIndexOf("))") + 1;  // после `)` внутреннего

        var inner = await h.SignatureHelpAtAsync(6, afterTwo);
        Assert.NotNull(inner);
        Assert.Contains("Сложить(", inner!.Signatures!.First().Label);
        Assert.Equal(1, inner.ActiveParameter);

        var outer = await h.SignatureHelpAtAsync(6, afterInner);
        Assert.NotNull(outer);
        Assert.Contains("Сложить(", outer!.Signatures!.First().Label);
        Assert.Equal(1, outer.ActiveParameter);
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

    // ───────────── Конструкторы (Новый X(...)) ─────────────

    [Fact]
    public async Task Signature_On_Platform_Constructor_Shows_Params()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            Описание = Новый ОписаниеТипов();
        КонецПроцедуры
        """);
        // `    Описание = Новый ОписаниеТипов()` — `(` на col 34, cursor после `(` = 35.
        var sig = await h.SignatureHelpAtAsync(1, 35);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("ОписаниеТипов(", signature!.Label);
        Assert.Contains("Типы", signature.Label);
        Assert.Contains("КвалификаторыЧисла", signature.Label);
        Assert.Equal(0, sig.ActiveParameter);
    }

    [Fact]
    public async Task Signature_On_Platform_Constructor_ActiveParam_After_Comma()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            Описание = Новый ОписаниеТипов("Число", );
        КонецПроцедуры
        """);
        // `,` на col 42 → cursor после запятой = 43 → активный параметр 1.
        var sig = await h.SignatureHelpAtAsync(1, 43);
        Assert.NotNull(sig);
        Assert.Equal(1, sig!.ActiveParameter);
    }

    [Fact]
    public async Task Signature_On_Nested_Constructor_Prefers_Inner()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            Описание = Новый ОписаниеТипов("Число", Новый КвалификаторыЧисла());
        КонецПроцедуры
        """);
        // Внутренний `(` на col 67 → cursor после него = 68.
        var sig = await h.SignatureHelpAtAsync(1, 68);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("КвалификаторыЧисла(", signature!.Label);
        Assert.Contains("ЧислоРазрядов", signature.Label);
        Assert.Contains("ДопустимыйЗнак", signature.Label);
    }

    [Fact]
    public async Task Signature_On_Multiline_Nested_Constructor_Switches_Back_To_Outer()
    {
        // Вложенный конструктор на следующей строке: внутренний начинается
        // левее внешнего (по колонке), поэтому «глубина» считается по span,
        // а не по одной колонке. Пока курсор внутри скобок внутреннего —
        // подсказка внутреннего; после его `)` — снова внешнего.
        const string text =
            "Процедура Тест()\n" +
            "    ОписаниеТипов = Новый ОписаниеТипов(\n" +
            "        \"Число\", Новый КвалификаторыЧисла(10, 0, ДопустимыйЗнак.Неотрицательный));\n" +
            "КонецПроцедуры\n";

        var h = new LspTestHarness();
        h.Open(text);

        var line = text.Split('\n')[2];
        var openInner = line.IndexOf('(') + 1;        // после `(` внутреннего
        var afterTen = line.IndexOf("10,") + 3;       // после `10,`
        var afterInner = line.LastIndexOf("))") + 1;  // после `)` внутреннего

        var sig1 = await h.SignatureHelpAtAsync(2, openInner);
        Assert.NotNull(sig1);
        Assert.Contains("КвалификаторыЧисла(", sig1!.Signatures!.First().Label);
        Assert.Equal(0, sig1.ActiveParameter);

        var sig2 = await h.SignatureHelpAtAsync(2, afterTen);
        Assert.NotNull(sig2);
        Assert.Contains("КвалификаторыЧисла(", sig2!.Signatures!.First().Label);
        Assert.Equal(1, sig2.ActiveParameter);

        var sig3 = await h.SignatureHelpAtAsync(2, afterInner);
        Assert.NotNull(sig3);
        Assert.Contains("ОписаниеТипов(", sig3!.Signatures!.First().Label);
        Assert.Equal(1, sig3.ActiveParameter);
    }

    [Fact]
    public async Task Signature_On_Constructor_Without_Data_Returns_Null()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            Р = Новый РезультатЗапроса();
        КонецПроцедуры
        """);
        // `(` на col 27 → cursor 28. У «РезультатЗапроса» конструкторов нет
        // (в platform-types.json v3 конструкторы приходят из справки: у
        // `ДвоичныеДанные` он теперь есть), поэтому подсказки нет.
        var sig = await h.SignatureHelpAtAsync(1, 28);
        Assert.Null(sig);
    }

    [Fact]
    public async Task Signature_On_User_Record_Constructor()
    {
        var h = new LspTestHarness();
        h.Open("""
        Record Point(X: Число, Y: Число) Экспорт

        Функция F(): Point
            Возврат Новый Point();
        КонецФункции
        """);
        // `    Возврат Новый Point()` — `(` на col 23 → cursor 24.
        var sig = await h.SignatureHelpAtAsync(3, 24);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("Point(", signature!.Label);
        Assert.Contains("X: Число", signature.Label);
        Assert.Contains("Y: Число", signature.Label);
    }

    [Fact]
    public async Task Signature_Inside_Unclosed_Paren_Shows_Params()
    {
        // Недописанный вызов — `(` без `)`. ANTLR теряет такой вызов целиком
        // (в AST остаётся incompleteAccess), поэтому handler дописывает `)` в
        // позицию курсора и разбирает исходник заново.
        const string callLine = "    Возврат СтрДлина(";
        var h = new LspTestHarness();
        h.Open($"Функция F(): Число\n{callLine}\nКонецФункции\n");

        var sig = await h.SignatureHelpAtAsync(1, callLine.Length);

        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("СтрДлина", signature!.Label);
        Assert.Contains("Строка", signature.Label);
    }

    [Fact]
    public async Task Signature_Inside_Unclosed_Paren_After_Comma_Shows_Second_Param()
    {
        const string callLine = "    Возврат Сложить(1, ";
        var h = new LspTestHarness();
        h.Open(
            "Функция Сложить(А: Число, Б: Число): Число\n" +
            "    Возврат А + Б;\n" +
            "КонецФункции\n" +
            "\n" +
            "Функция F(): Число\n" +
            callLine + "\n" +
            "КонецФункции\n");

        var sig = await h.SignatureHelpAtAsync(5, callLine.Length);

        Assert.NotNull(sig);
        Assert.Contains("Сложить", sig!.Signatures!.First().Label);
        Assert.Equal(1, sig.ActiveParameter);
    }

    [Fact]
    public async Task Signature_Inside_Unclosed_Paren_Ignores_Parens_In_Strings()
    {
        // Скобка в строковом литерале — не скобка вызова: при дописывании `)`
        // она не должна сбивать подсчёт открытых скобок.
        const string callLine = "    Возврат Сложить(1, \"(\"";
        var h = new LspTestHarness();
        h.Open(
            "Функция Сложить(А: Число, Б: Строка): Число\n" +
            "    Возврат А;\n" +
            "КонецФункции\n" +
            "\n" +
            "Функция F(): Число\n" +
            callLine + "\n" +
            "КонецФункции\n");

        var sig = await h.SignatureHelpAtAsync(5, callLine.Length);

        Assert.NotNull(sig);
        Assert.Contains("Сложить", sig!.Signatures!.First().Label);
        Assert.Equal(1, sig.ActiveParameter);
    }

    [Fact]
    public async Task Signature_Shows_Bsldoc_Documentation()
    {
        // bsldoc над объявлением функции — документация подсказки (как
        // doc-комментарии в C#/TS), а описания параметров — у параметров.
        var h = new LspTestHarness();
        h.Open("""
        // Сумма двух чисел.
        //
        // Параметры:
        //   * А - Число - первое слагаемое
        //
        // Возвращаемое значение:
        //   Число - сумма
        Функция Сложить(А: Число, Б: Число): Число
            Возврат А + Б;
        КонецФункции

        Функция F(): Число
            Возврат Сложить()
        КонецФункции
        """);
        // "    Возврат Сложить()" — "("(19), cursor после "(" = 20.
        var sig = await h.SignatureHelpAtAsync(12, 20);
        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);

        var doc = signature!.Documentation?.MarkupContent?.Value
            ?? signature.Documentation?.String;
        Assert.NotNull(doc);
        Assert.Contains("Сумма двух чисел.", doc);
        Assert.Contains("**Возвращает:** Число - сумма", doc);

        var first = signature.Parameters!.First();
        Assert.Equal("первое слагаемое", first.Documentation?.String);
        // У второго параметра в bsldoc строки нет — документации нет.
        Assert.Null(signature.Parameters!.ElementAt(1).Documentation);
    }

    // ───────────── P2-7h: перегруженные платформенные сигнатуры ─────────────

    // P2-7h: `Дата` в справке 1С — две подписи. В подсказке обе, активная —
    // «По строке» (аргумент один и он первый), см. выбор активной по номеру
    // аргумента (как у конструкторов с несколькими подписями).
    [Fact]
    public async Task Signature_On_Overloaded_Function_Lists_All_Variants()
    {
        const string callLine = "    Возврат Дата(";
        var h = new LspTestHarness();
        h.Open($"Функция F(): Дата\n{callLine}\nКонецФункции\n");

        var sig = await h.SignatureHelpAtAsync(1, callLine.Length);

        Assert.NotNull(sig);
        var labels = sig!.Signatures!.Select(s => s.Label).ToList();
        Assert.Equal(2, labels.Count);
        Assert.Contains(labels, l => l.Contains("Значение: Строка"));
        Assert.Contains(labels, l => l.Contains("Год: Число") && l.Contains("Месяц: Число"));
        Assert.Equal(0, sig.ActiveSignature);
    }

    // Второй аргумент (`Дата(2024, |)`) — активной становится подпись
    // «По составляющим»: в «По строке» второго параметра нет.
    [Fact]
    public async Task Signature_On_Overloaded_Function_Switches_Active_Variant()
    {
        const string callLine = "    Возврат Дата(2024, ";
        var h = new LspTestHarness();
        h.Open($"Функция F(): Дата\n{callLine}\nКонецФункции\n");

        var sig = await h.SignatureHelpAtAsync(1, callLine.Length);

        Assert.NotNull(sig);
        Assert.Equal(2, sig!.Signatures!.Count());
        Assert.Equal(1, sig.ActiveSignature);
        Assert.Equal(1, sig.ActiveParameter);
        Assert.Contains("Год: Число", sig.Signatures!.ElementAt(1).Label);
    }

}
