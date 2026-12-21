using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class BoundsGenericsOperationsTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Позитив ─────────────

    [Fact]
    public void Inc_With_Number_Bound_Works()
    {
        var diags = Analyze("""
        Функция Inc<T: Число>(X: T): Число
            Возврат X + 1;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Negate_With_Number_Bound_Works()
    {
        var diags = Analyze("""
        Функция Negate<T: Число>(X: T): Число
            Возврат -X;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Sum_Of_Two_Bound_Vars_Works()
    {
        var diags = Analyze("""
        Функция Sum<T: Число>(A: T, B: T): Число
            Возврат A + B;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Concat_With_String_Bound_Works()
    {
        var diags = Analyze("""
        Функция Concat<T: Строка>(A: T, B: T): Строка
            Возврат A + B;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Compare_With_Number_Bound_Works()
    {
        var diags = Analyze("""
        Функция Less<T: Число>(A: T, B: T): Булево
            Возврат A < B;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void PointX_With_Record_Bound_Works()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число) Экспорт;

        Функция PointX<T: Point>(P: T): Число
            Возврат P.X;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Method_Call_On_Record_Bound_Works()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число) Экспорт
            Функция DistanceTo(Other: Point): Число
                DX: Число = this.X - Other.X;
                DY: Число = this.Y - Other.Y;
                Возврат Sqrt(DX * DX + DY * DY);
            КонецФункции
        КонецРекорда

        Функция Dist<T: Point>(A: T, B: T): Число
            Возврат A.DistanceTo(B);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Негатив ─────────────

    [Fact]
    public void Arithmetic_Without_Bound_Is_Error()
    {
        var diags = Analyze("""
        Функция Bad<T>(X: T): Число
            Возврат X + 1;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("без bound"));
    }

    [Fact]
    public void Return_Arithmetic_Result_As_T_Is_Error()
    {
        // X + 1 : Number, return type T — Number ⊄ T
        var diags = Analyze("""
        Функция Bad<T: Число>(X: T): T
            Возврат X + 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Arithmetic_With_Record_Bound_Is_Error()
    {
        // P + 1 : bound Point не Number/String, TypeVar → explicit error
        var diags = Analyze("""
        Record Point(X: Число, Y: Число) Экспорт;

        Функция Bad<T: Point>(P: T): Число
            Возврат P + 1;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("требует операнды Число или Строка"));
    }
}
