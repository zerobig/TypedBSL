using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class RecordArrayAnnotationTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault().Run(module, isStrict: strict).Diagnostics;
    }

    private static CodegenResult RunCode(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault().Run(module, isStrict: strict);
        if (pipeline.HasErrors)
            return new CodegenResult("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(pipeline.FinalModule);
        return new CodegenResult(cg.Code,
            pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    // ───────────── Positive ─────────────

    [Fact]
    public void Massiv_Of_Record_In_Var_Annotation()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            Перем Points: Массив<Point>;
            Points = [Новый Point(1, 2), Новый Point(3, 4)];
            N: Число = Points[0].X + Points[1].Y;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Massiv_Of_Record_In_Param()
    {
        var diags = Analyze("""
    Record Point(X: Число, Y: Число);

    Функция Distance(A: Point, B: Point): Число
        DX = A.X - B.X;
        DY = A.Y - B.Y;
        Возврат Sqrt(DX * DX + DY * DY);
    КонецФункции

    Функция SumDistances(Points: Массив<Point>): Число
        S: Число = 0;
        I: Число = 0;
        Пока I < (Points.Количество() - 1) Цикл
            S = S + Distance(Points[I], Points[I + 1]);
            I = I + 1;
        КонецЦикла;
        Возврат S;
    КонецФункции

    Процедура Тест()
        D: Число = SumDistances([Новый Point(0, 0), Новый Point(1, 1)]);
    КонецПроцедуры
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Massiv_Of_Record_In_Return()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Функция MakePoints(): Массив<Point>
            Возврат [Новый Point(1, 2), Новый Point(3, 4)];
        КонецФункции

        Процедура Тест()
            Points: Массив<Point> = MakePoints();
            N: Число = Points[0].X;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Nested_Massiv_Of_Record()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            Перем Grid: Массив<Массив<Point>>;
            Grid = [[Новый Point(0, 0), Новый Point(1, 0)],
                    [Новый Point(0, 1), Новый Point(1, 1)]];
            N: Число = Grid[0][0].X;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Record_With_Massiv_Field()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Record Polygon(Vertices: Массив<Point>);

        Процедура Тест()
            Перем P: Polygon;
            P = Новый Polygon([Новый Point(0, 0), Новый Point(1, 0), Новый Point(0, 1)]);
            N: Число = P.Vertices[0].X;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Massiv_Of_Inline_Struct()
    {
        var diags = Analyze("""
        Процедура Тест()
            Перем Items: Массив<{Name: Строка}>;
            Items = [{Name: "a"}, {Name: "b"}];
            S: Строка = Items[0].Name;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Negative ─────────────

    [Fact]
    public void Massiv_Of_Record_Wrong_Element_Type_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            Перем Points: Массив<Point>;
            Points = [Новый Point(1, 2), "не point"];
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Massiv_Of_Record_Field_Access_Checked()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            Перем Points: Массив<Point>;
            Points = [Новый Point(1, 2)];
            N: Число = Points[0].Z;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("не имеет поля 'Z'"));
    }

    [Fact]
    public void Massiv_Of_Record_Nominal_Checked()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Record Coord(X: Число, Y: Число);

        Процедура Тест()
            Перем Points: Массив<Point>;
            Points = [Новый Coord(1, 2)];
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Massiv_Of_Record_Assigned_To_Number_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            Points: Массив<Point> = [Новый Point(1, 2)];
            N: Число = Points;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Codegen ─────────────

    [Fact]
    public void Massiv_Of_Record_Codegen_Erases_Types()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            Перем Points: Массив<Point>;
            Points = [Новый Point(1, 2)];
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Типы стираются — в BSL нет Массив<Point>
        Assert.Contains("Перем Points;", r.Code);
        Assert.DoesNotContain("Массив<Point>", r.Code);
        Assert.Contains("__typedbsl_record_Point(1, 2)", r.Code);
    }
}
