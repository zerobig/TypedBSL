using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class BoundsGenericsSemanticTests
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
    public void Id_With_Number_Bound_Accepts_Number()
    {
        var diags = Analyze("""
    Функция Id<T: Число>(X: T): T
        Возврат X;
    КонецФункции

    N: Число = Id(5);
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Id_With_Number_Bound_Rejects_String()
    {
        var diags = Analyze("""
    Функция Id<T: Число>(X: T): T
        Возврат X;
    КонецФункции

    S = Id("hi");
    """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не соответствует обобщённому параметру"));
    }

    [Fact]
    public void Id_Without_Bound_Still_Accepts_Anything()
    {
        var diags = Analyze("""
    Функция Id<T>(X: T): T
        Возврат X;
    КонецФункции

    N: Число = Id(5);
    S: Строка = Id("hi");
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Bound_On_Record_Accepts_Record()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число) Экспорт;

        Функция GetX<T: Point>(P: T): Число
            Возврат 0;
        КонецФункции

        Процедура Тест()
            N: Число = GetX(Новый Point(1, 2));
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Bound_On_Record_Rejects_Number()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число) Экспорт;

        Функция GetX<T: Point>(P: T): Число
            Возврат 0;
        КонецФункции

        Процедура Тест()
            N: Число = GetX(5);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Cross_Module_Generic_With_Bound_Is_Inferred()
    {
        // Через ProjectSymbolTable: bound сохраняется в сигнатуре
        // (проверяется в ProjectPipelineTests, здесь — базовый внутримодульный)
        var diags = Analyze("""
        Функция First<T: Число>(Items: Массив<T>): T
            Возврат Items[0];
        КонецФункции

        Процедура Тест()
            N: Число = First([1, 2, 3]);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }
}
