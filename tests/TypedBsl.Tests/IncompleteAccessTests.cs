using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// P2-13: недописанное обращение (<c>X.</c>, <c>Модуль.</c>, <c>X.Поле.</c>) —
/// <c>incompleteAccess</c> (P4-21a). Раньше компилятор молчал: точка просто
/// терялась (<c>Сообщить(X.)</c> → <c>Сообщить(X)</c>), а <c>X.;</c>
/// превращалось в вызов <c>X()</c>. Теперь — Error «Незавершённое обращение»
/// (в любом режиме, это неполный синтаксис, а не несовпадение типов) и точка
/// сохраняется в сгенерированном BSL.
/// </summary>
public class IncompleteAccessTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = false)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var ast = new AstBuilder().Build(parse.Tree);
        return new SemanticAnalyzer(strict).Analyze(ast);
    }

    private static string Generate(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var ast = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault().Run(ast, isStrict: false);
        return new BslCodeGenerator().Generate(result.FinalModule).Code;
    }

    // ───────────── Диагностика ─────────────

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Trailing_Dot_In_Call_Argument_Is_Error(bool strict)
    {
        var diags = Analyze("""
        Функция Тест()
            СтрокаТЗ = Новый Структура;
            Сообщить(СтрокаТЗ.);
        КонецФункции
        """, strict);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Незавершённое обращение", diag.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Trailing_Dot_In_Assignment_Is_Error(bool strict)
    {
        var diags = Analyze("""
        Функция Тест()
            СтрокаТЗ = Новый Структура;
            Х = СтрокаТЗ.;
        КонецФункции
        """, strict);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Незавершённое обращение", diag.Message);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Trailing_Dot_As_Call_Statement_Is_Error(bool strict)
    {
        var diags = Analyze("""
        Функция Тест()
            СтрокаТЗ = Новый Структура;
            СтрокаТЗ.;
        КонецФункции
        """, strict);

        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Незавершённое обращение", diag.Message);
    }

    [Fact]
    public void Trailing_Dot_In_Member_Chain_Is_Single_Error()
    {
        // `СтрокаТЗ.Представление.` — один incomplete в конце цепочки: одна
        // диагностика, без каскада «не найден»/«не функция».
        var diags = Analyze("""
        Функция Тест()
            СтрокаТЗ = Новый Структура;
            Сообщить(СтрокаТЗ.Представление.);
        КонецФункции
        """);

        var diag = Assert.Single(diags);
        Assert.Contains("Незавершённое обращение", diag.Message);
    }

    // ───────────── Кодогенерация ─────────────

    [Fact]
    public void Trailing_Dot_In_Argument_Keeps_Dot_In_Bsl()
    {
        var code = Generate("""
        Функция Тест()
            СтрокаТЗ = Новый Структура;
            Сообщить(СтрокаТЗ.);
        КонецФункции
        """);

        Assert.Contains("Сообщить(СтрокаТЗ.);", code);
    }

    [Fact]
    public void Trailing_Dot_As_Call_Statement_Is_Not_A_Call()
    {
        // Раньше `СтрокаТЗ.;` превращалось в вызов `СтрокаТЗ();`.
        var code = Generate("""
        Функция Тест()
            СтрокаТЗ = Новый Структура;
            СтрокаТЗ.;
        КонецФункции
        """);

        Assert.Contains("СтрокаТЗ.;", code);
        Assert.DoesNotContain("СтрокаТЗ();", code);
    }
}
