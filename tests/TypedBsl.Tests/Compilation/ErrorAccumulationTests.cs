using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ErrorAccumulationTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true).Diagnostics;
    }

    [Fact]
    public void Multiple_Unknown_Types_All_Reported()
    {
        var diags = Analyze("""
        Функция F(A: Абракадабра, B: Чепуха, C: Бессмыслица): Число
            Возврат 0;
        КонецФункции
        """);
        var unknownErrors = diags
            .Where(d => d.Message.Contains("Неизвестный тип"))
            .ToList();
        Assert.Equal(3, unknownErrors.Count);
        Assert.Contains(unknownErrors, d => d.Message.Contains("Абракадабра"));
        Assert.Contains(unknownErrors, d => d.Message.Contains("Чепуха"));
        Assert.Contains(unknownErrors, d => d.Message.Contains("Бессмыслица"));
    }

    [Fact]
    public void TypeMismatch_And_UnknownType_Both_Reported()
    {
        var diags = Analyze("""
        Функция F(X: Абракадабра): Число
            Y: Число = "строка";
            Возврат X;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("Неизвестный тип"));
        Assert.Contains(diags, d => d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void Multiple_TypeMismatches_All_Reported()
    {
        var diags = Analyze("""
        Функция F(): Число
            A: Число = "строка";
            B: Строка = 42;
            C: Булево = 3.14;
            Возврат 0;
        КонецФункции
        """);
        var assignErrors = diags
            .Where(d => d.Message.Contains("Нельзя присвоить"))
            .ToList();
        Assert.True(assignErrors.Count >= 3);
    }

    [Fact]
    public void Lowering_Skipped_When_Error()
    {
        // Если lowering прошёл, в diagnostics было бы [internal].
        // Ошибка в аннотации → lowering пропущен → [internal] нет.
        var diags = Analyze("""
        Функция F(X: Абракадабра): Число
            Возврат [1, 2, 3][0];
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("[internal]"));
        Assert.Contains(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Lowering_Runs_When_No_Error()
    {
        // Валидный код — lowering отрабатывает, ошибок нет.
        var diags = Analyze("""
        Функция F(): Массив<Число>
            Возврат [1, 2, 3];
        КонецФункции
        """);
        Assert.Empty(diags);
    }
}
