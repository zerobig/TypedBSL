using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// Тесты типизации переменной цикла <c>Для X = A По B</c> (P4-20).
/// </summary>
public class ForLoopTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault().Run(module, isStrict: strict).Diagnostics;
    }

    [Fact]
    public void For_Loop_Variable_Is_Number()
    {
        var diags = Analyze("""
        Функция Сумма(N: Число): Число
            S: Число = 0;
            Для I = 1 По N Цикл
                S = S + I;
            КонецЦикла;
            Возврат S;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void For_Loop_Variable_Is_Not_String()
    {
        var diags = Analyze("""
        Процедура Тест()
            Для I = 1 По 10 Цикл
                S: Строка = I;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void For_Loop_Variable_Shadows_Outer_Number()
    {
        // Внешняя I: Строка — цикл сужает до Число (shadowing), а не перезаписывает.
        var diags = Analyze("""
        Процедура Тест()
            I: Строка = "текст";
            Для I = 1 По 10 Цикл
                N: Число = I + 1;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }
}
