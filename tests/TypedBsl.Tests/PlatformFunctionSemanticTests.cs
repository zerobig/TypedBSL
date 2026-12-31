using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class PlatformFunctionSemanticTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    [Fact]
    public void StrLen_Return_Is_Number()
    {
        var diags = Analyze("""
        Перем N: Число;
        N = СтрДлина("hello");
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void StrLen_Wrong_Arg_Type_Is_Error()
    {
        var diags = Analyze("СтрДлина(5);");
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Аргумент 1"));
    }

    [Fact]
    public void English_Name_Of_Platform_Function_Is_Typed()
    {
        // P3-9: `StrLen` — алиас `СтрДлина` из `name_en`.
        var diags = Analyze("""
        Перем N: Число;
        N = StrLen("hello");
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void English_Name_Wrong_Arg_Type_Is_Error()
    {
        var diags = Analyze("StrLen(5);");
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Аргумент 1"));
    }

    [Fact]
    public void StrShablon_Return_Is_String()
    {
        var diags = Analyze("""
        Перем S: Строка;
        S = СтрШаблон("Привет, %1", "Мир");
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Strok_Assignment_From_StrLen_Is_Error()
    {
        var diags = Analyze("""
        Перем S: Строка;
        S = СтрДлина("hello");
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void God_From_Date_Returns_Number()
    {
        var diags = Analyze("""
        Перем Y: Число;
        Y = Год(ТекущаяДата());
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Chained_Platform_Functions_Propagate_Types()
    {
        var diags = Analyze("""
        Перем N: Число;
        N = СтрДлина(СтрШаблон("%1", 5)) + 1;
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Strok_Concatenation_Works()
    {
        var diags = Analyze("""
        Перем S: Строка;
        S = "x = " + СтрДлина("hello");
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Local_Function_Shadows_Platform()
    {
        // Перем в top-level идёт до объявлений функций, поэтому для проверки
        // shadowing используем let-форму после функции.
        var diags = Analyze("""
    Функция СтрДлина(X: Число): Строка
        Возврат "local";
    КонецФункции

    S: Строка = СтрДлина(42);
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Local_Shadow_Changes_Return_Type()
    {
        var diags = Analyze("""
    Функция СтрДлина(X: Число): Строка
        Возврат "local";
    КонецФункции

    N: Число = СтрДлина(42);
    """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Variadic_Max_Checks_All_Args()
    {
        var diags = Analyze("Макс(1, 2, \"x\");");
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Аргумент 3"));
    }

    [Fact]
    public void Variadic_Max_Accepts_All_Numbers()
    {
        var diags = Analyze("""
        Перем N: Число;
        N = Макс(1, 2, 3, 4);
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Unknown_Function_Still_Returns_Unknown()
    {
        // P2-13: имя не найдено ни в scope, ни в импортах, ни в платформенных
        // функциях → диагностика «не найдена»; результат — Unknown
        // (Unknown ⊑ любой тип, каскада ошибок совместимости нет).
        var diags = Analyze("""
        Перем X;
        X = ПолностьюНеизвестнаяФункция(5);
        """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("ПолностьюНеизвестнаяФункция", d.Message);
    }

    [Fact]
    public void Case_Insensitive_Lookup_Works()
    {
        var diags = Analyze("""
        Перем N: Число;
        N = стрдлина("hello");
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Soobshit_Returns_Undefined()
    {
        // Сообщить("x") — Undefined, нельзя присвоить в Число
        var diags = Analyze("""
        Перем N: Число;
        N = Сообщить("hello");
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void TipZnch_Return_Compatible_With_Tip()
    {
        var diags = Analyze("""
        Перем T: Тип;
        T = ТипЗнч(5);
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void String_Assign_From_Soobshit_Returns_Undefined_Error()
    {
        // Тип Неопределено несовместим с Строка в strict
        var diags = Analyze("""
        Перем S: Строка;
        S = Сообщить("x");
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── T-7: позиционная ошибка в платформенной функции ─────────────

    // T-7: в СтрНайти третий параметр — направление поиска, а не начальная
    // позиция. К сообщению добавляется сигнатура из справки 1С с именами
    // параметров, иначе не видно, что начальная позиция — это 4-й параметр.
    [Fact]
    public void StrFind_Number_As_Third_Arg_Gives_Signature_Hint()
    {
        var diags = Analyze("""
        Перем Шаблон: Строка;
        Перем Позиция: Число;
        Перем Н: Число;
        Н = СтрНайти(Шаблон, "}", Позиция + 1);
        """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("Аргумент 3", d.Message);
        Assert.Contains("'НаправлениеПоиска'", d.Message);
        Assert.Contains("Сигнатура: СтрНайти(", d.Message);
        Assert.Contains("НачальнаяПозиция: Число", d.Message);
    }

    [Fact]
    public void StrFind_With_SearchDirection_And_StartIndex_Is_Ok()
    {
        var diags = Analyze("""
        Перем Шаблон: Строка;
        Перем Позиция: Число;
        Перем Н: Число;
        Н = СтрНайти(Шаблон, "}", НаправлениеПоиска.СНачала, Позиция + 1);
        """);
        Assert.Empty(diags);
    }

    // T-7: пропущенный необязательный параметр (`СтрНайти(A, B, , Позиция)`) —
    // тоже допустимая запись, лишних диагностик не даёт.
    [Fact]
    public void StrFind_With_Skipped_Optional_Arg_Is_Ok()
    {
        var diags = Analyze("""
        Перем Шаблон: Строка;
        Перем Позиция: Число;
        Перем Н: Число;
        Н = СтрНайти(Шаблон, "}", , Позиция + 1);
        """);
        Assert.Empty(diags);
    }

    // ───────────── T-11: «Неопределено» в необязательном параметре ─────────────

    // T-11: в 1С «Неопределено» в необязательном параметре — способ передать
    // «не задано»: ЗаписьЖурналаРегистрации("SL.Журнал", Важность, Неопределено,
    // Неопределено, Комментарий).
    [Fact]
    public void Undefined_In_Optional_Platform_Param_Is_Ok()
    {
        var diags = Analyze("""
        Перем Важность: УровеньЖурналаРегистрации;
        Перем Комментарий: Строка;
        ЗаписьЖурналаРегистрации("SL.Журнал", Важность, Неопределено, Неопределено, Комментарий);
        """);
        Assert.Empty(diags);
    }

    // T-11: в обязательном параметре «Неопределено» — по-прежнему ошибка.
    [Fact]
    public void Undefined_In_Required_Platform_Param_Is_Error()
    {
        var diags = Analyze("СтрДлина(Неопределено);");
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Аргумент 1"));
    }

    // T-11: у пользовательской функции правило не действует — у её параметра
    // объявленный тип, «Неопределено» в него не положить.
    [Fact]
    public void Undefined_In_Optional_User_Param_Is_Still_Error()
    {
        var diags = Analyze("""
        Функция Ф(А: Строка = ""): Число Экспорт
            Возврат СтрДлина(А);
        КонецФункции
        Ф(Неопределено);
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Аргумент 1"));
    }

    // ───────────── P2-7h: перегрузки платформенных сигнатур ─────────────

    // P2-7h: `Дата` в справке 1С — две подписи: «По строке» (`Значение: Строка`)
    // и «По составляющим» (`Год, Месяц, День, Час?, Минута?, Секунда?`).
    // Вариант выбирается по числу и типам аргументов.
    [Fact]
    public void Date_Overload_By_String_Is_Accepted()
    {
        var diags = Analyze("""
        Перем Д: Дата;
        Д = Дата("20240101");
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Date_Overload_By_Parts_Is_Accepted()
    {
        var diags = Analyze("""
        Перем Д: Дата;
        Д = Дата(2024, 1, 1);
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Date_Overload_With_Optional_Parts_Is_Accepted()
    {
        var diags = Analyze("""
        Перем Д: Дата;
        Д = Дата(2024, 1, 1, 12, 30);
        """);
        Assert.Empty(diags);
    }

    // Диагностика — по «своему» варианту: в `Дата(2024, "январь")` ошибка в
    // Месяце («По составляющим»), а не в первом параметре «По строке».
    [Fact]
    public void Date_Overload_Wrong_Month_Reports_Second_Argument()
    {
        var diags = Analyze("""
        Перем Д: Дата;
        Д = Дата(2024, "январь");
        """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("Аргумент 2", d.Message);
        Assert.Contains("Сигнатура: Дата(Год: Число", d.Message);
    }

    // Перегрузка выбирается и у методов платформенных типов
    // (`ДанныеФормыКоллекция.Удалить(Индекс: Число)` / `Удалить(Элемент: …)`).
    [Fact]
    public void Overloaded_Method_Picks_Variant_By_Argument_Type()
    {
        // Коллекция формы: удаление по индексу и по элементу — разные подписи.
        var diags = Analyze("""
        Перем К: ДанныеФормыКоллекция;
        К.Удалить(0);
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Overloaded_Method_Wrong_Argument_Reports_Signature()
    {
        var diags = Analyze("""
        Перем К: ДанныеФормыКоллекция;
        К.Удалить("не число");
        """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("Аргумент 1", d.Message);
    }

    // ───────────── P2-7g: типизация свойств глобального контекста ─────────────

    // `Метаданные` → `ОбъектМетаданныхКонфигурация` (справка 1С,
    // `platform-functions.json → globalProperties`), поэтому цепочка
    // `Метаданные.Справочники.Количество()` типизирована, а не Unknown.
    [Fact]
    public void Global_Property_Metadata_Chain_Is_Typed()
    {
        var diags = Analyze("""
        Перем Н: Число;
        Н = Метаданные.Справочники.Количество();
        """);
        Assert.Empty(diags);
    }

    // P2-16c: коллекция корня специализируется видом — `Метаданные.Справочники`
    // это `КоллекцияОбъектовМетаданных<ОбъектМетаданных.Справочник>`, а не
    // неспециализированная коллекция со всеми видами сразу.
    [Fact]
    public void Global_Property_Metadata_Has_Type_Not_Unknown()
    {
        var diags = Analyze("""
        Перем Н: Число;
        Н = Метаданные.Справочники;
        """);
        var d = Assert.Single(diags);
        Assert.Contains(
            "'КоллекцияОбъектовМетаданных<ОбъектМетаданных.Справочник>'", d.Message);
    }

    [Fact]
    public void Global_Property_Session_Parameter_Is_Typed()
    {
        var diags = Analyze("""
        Перем С: Строка;
        С = ПараметрыСеанса.МойПараметр;
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Global_Property_Background_Jobs_Is_Typed()
    {
        var diags = Analyze("""
        Перем Н: Число;
        Н = ФоновыеЗадания.Количество();
        """);
        Assert.Empty(diags);
    }
}
