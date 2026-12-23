using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class RecordMethodTests
{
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

    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault().Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Parsing ─────────────

    [Fact]
    public void Record_With_Methods_Parses()
    {
        var m = new AstBuilder().Build(
            new BslParserService().Parse("""
            Record Point(X: Число, Y: Число)
                Функция Sum(): Число
                    Возврат this.X + this.Y;
                КонецФункции
            КонецРекорда
            """).Tree);
        var rec = m.RecordsOrEmpty.Single();
        Assert.Equal(2, rec.Fields.Count);
        Assert.NotNull(rec.Methods);
        Assert.Single(rec.Methods!);
    }

    // ───────────── Codegen ─────────────

    [Fact]
    public void Method_Generates_Helper_With_This_Param()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция __typedbsl_record_Point_Sum(__this)", r.Code);
        Assert.Contains("Возврат __this.X + __this.Y;", r.Code);
    }

    [Fact]
    public void Method_Call_Is_Rewritten_To_Helper()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда

        Процедура Тест()
            P = Новый Point(1, 2);
            N = P.Sum();
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("N = __typedbsl_record_Point_Sum(P);", r.Code);
    }

    [Fact]
    public void Method_With_Args_Receives_Them_After_This()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Функция Scale(K: Число): Point
                Возврат Новый Point(this.X * K, this.Y * K);
            КонецФункции
        КонецРекорда

        Процедура Тест()
            P = Новый Point(1, 2);
            Q = P.Scale(3);
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция __typedbsl_record_Point_Scale(__this, K)", r.Code);
        Assert.Contains("Q = __typedbsl_record_Point_Scale(P, 3);", r.Code);
    }

    // ───────────── Type checking ─────────────

    [Fact]
    public void Method_Return_Type_Is_Checked()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда

        Процедура Тест()
            P = Новый Point(1, 2);
            N: Число = P.Sum();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Method_Wrong_Return_Type_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат "не число";
            КонецФункции
        КонецРекорда
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Method_Wrong_Arg_Type_At_Callsite_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число)
            Функция Scale(K: Число): Point
                Возврат Новый Point(this.X * K, this.Y * K);
            КонецФункции
        КонецРекорда

        Процедура Тест()
            P = Новый Point(1, 2);
            Q = P.Scale("не число");
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Calling_Unknown_Method_On_Record_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            P = Новый Point(1, 2);
            Q = P.Unknown();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("не имеет члена 'Unknown'"));
    }

    // ───────────── Inter-method calls ─────────────

    [Fact]
    public void This_Method_Call_Works()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции

            Функция DoubleSum(): Число
                Возврат this.Sum() * 2;
            КонецФункции
        КонецРекорда

        Процедура Тест()
            P = Новый Point(1, 2);
            N = P.DoubleSum();
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Внутри DoubleSum: this.Sum() → __this.Sum() → __typedbsl_record_Point_Sum(__this)
        Assert.Contains("Возврат __typedbsl_record_Point_Sum(__this) * 2;", r.Code);
    }

    // ───────────── Field vs method ─────────────

    [Fact]
    public void Field_Function_And_Method_Both_Work()
    {
        var r = RunCode("""
        Record Holder(X: Число, F: (Число) => Число)
            Функция Double(): Число
                Возврат this.X * 2;
            КонецФункции
        КонецРекорда

        Процедура Тест()
            H = Новый Holder(5, x => x + 1);
            A = H.F(10);        // поле-функция
            B = H.Double();     // метод
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("A = __typedbsl_invoke_1(H.F, 10);", r.Code);
        Assert.Contains("B = __typedbsl_record_Holder_Double(H);", r.Code);
    }

    // ───────────── Errors ─────────────

    [Fact]
    public void Duplicate_Field_And_Method_Name_Is_Error()
    {
        var diags = Analyze("""
        Record Bad(X: Число)
            Функция X(): Число
                Возврат 1;
            КонецФункции
        КонецРекорда
        """);
        Assert.Contains(diags, d =>
            d.Message.Contains("занято и полем, и методом"));
    }

    [Fact]
    public void Generic_Method_In_Record_Is_Supported()
    {
        // P3-6: generic-метод Record'а разворачивается в обычную обобщённую
        // функцию модуля (helper принимает __this первым параметром).
        var r = RunCode("""
        Record Point(X: Число)
            Функция Map<T: Число>(F: (T) => T, V: T): T
                Возврат F(V);
            КонецФункции
        КонецРекорда

        Процедура Тест()
            P = Новый Point(1);
            R = P.Map(x => x + 1, 10);
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция __typedbsl_record_Point_Map(__this, F, V)", r.Code);
        // Лямбда-аргумент специализирует generic-метод (дефункционализатор):
        // тело лямбды встраивается, `__this` остаётся первым параметром.
        Assert.Contains("__typedbsl_record_Point_Map_0(P, 10);", r.Code);
    }

    [Fact]
    public void Generic_Method_In_Record_Infers_Type_From_Argument()
    {
        // Тип возврата выводится из аргумента: Echo(10) → Число.
        var r = RunCode("""
        Record Point(X: Число)
            Функция Echo<T>(V: T): T
                Возврат V;
            КонецФункции
        КонецРекорда

        Процедура Тест()
            P = Новый Point(1);
            N: Число = P.Echo(10);
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("N = __typedbsl_record_Point_Echo(P, 10);", r.Code);
    }

    // ───────────── Nominal + methods ─────────────

    [Fact]
    public void Two_Records_Same_Fields_Different_Methods_Are_Not_Compatible()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда
        Record Coord(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда

        Функция F(P: Point)
        КонецФункции

        Процедура Тест()
            C = Новый Coord(1, 2);
            F(C);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Field_Function_Call_Uses_Invoke()
    {
        var r = RunCode("""
    Record Holder(X: Число, F: (Число) => Число);

    Процедура Тест()
        H = Новый Holder(5, x => x + 1);
        A = H.F(10);
    КонецПроцедуры
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("A = __typedbsl_invoke_1(H.F, 10);", r.Code);
        Assert.Contains("Функция __typedbsl_invoke", r.Code);
        Assert.Contains("__typedbsl_make_lambda_0", r.Code);
    }
}
