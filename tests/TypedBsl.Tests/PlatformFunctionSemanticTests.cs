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
}
