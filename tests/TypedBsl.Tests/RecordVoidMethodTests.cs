using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// Void-методы Record'ов (P3-8): в теле <c>Рекорда</c> наряду с <c>Функцией</c>
/// допустима <c>Процедура</c>. Она разворачивается в helper-процедуру
/// <c>__typedbsl_record_&lt;R&gt;_&lt;M&gt;(__this, ...)</c> с типом возврата
/// <c>Неопределено</c> (не <c>?</c> — иначе результат процедуры считался бы
/// динамикой и присваивался куда угодно).
/// </summary>
public class RecordVoidMethodTests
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
    public void Record_With_Procedure_Parses()
    {
        var m = new AstBuilder().Build(
            new BslParserService().Parse("""
            Record Point(X: Число, Y: Число)
                Процедура Reset()
                    this.X = 0;
                КонецПроцедуры
            КонецРекорда
            """).Tree);
        var rec = m.RecordsOrEmpty.Single();
        var method = rec.Methods!.Single();
        Assert.Equal("Reset", method.Name);
        Assert.False(method.IsFunction);
    }

    [Fact]
    public void Function_And_Procedure_Keep_Declaration_Order()
    {
        var m = new AstBuilder().Build(
            new BslParserService().Parse("""
            Record Point(X: Число)
                Процедура Reset()
                    this.X = 0;
                КонецПроцедуры

                Функция Sum(): Число
                    Возврат this.X + 1;
                КонецФункции
            КонецРекорда
            """).Tree);
        var names = m.RecordsOrEmpty.Single().Methods!.Select(x => x.Name).ToArray();
        Assert.Equal(new[] { "Reset", "Sum" }, names);
    }

    // ───────────── Codegen ─────────────

    [Fact]
    public void Procedure_Generates_Helper_Procedure()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Процедура Reset()
                this.X = 0;
                this.Y = 0;
            КонецПроцедуры
        КонецРекорда
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Процедура __typedbsl_record_Point_Reset(__this)", r.Code);
        Assert.Contains("__this.X = 0;", r.Code);
        Assert.DoesNotContain("Функция __typedbsl_record_Point_Reset", r.Code);
    }

    [Fact]
    public void Procedure_Call_Is_Rewritten_To_Helper()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Процедура SetX(V: Число)
                this.X = V;
            КонецПроцедуры
        КонецРекорда

        Процедура Тест()
            P = Новый Point(1, 2);
            P.SetX(10);
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_record_Point_SetX(P, 10);", r.Code);
    }

    [Fact]
    public void Procedure_Calls_Another_Procedure_Via_This()
    {
        var r = RunCode("""
        Record Counter(N: Число)
            Процедура Inc()
                this.N = this.N + 1;
            КонецПроцедуры

            Процедура IncTwice()
                this.Inc();
                this.Inc();
            КонецПроцедуры
        КонецРекорда

        Процедура Тест()
            C = Новый Counter(0);
            C.IncTwice();
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_record_Counter_Inc(__this);", r.Code);
        Assert.Contains("__typedbsl_record_Counter_IncTwice(C);", r.Code);
    }

    // ───────────── Type checking ─────────────

    [Fact]
    public void Procedure_With_Bare_Return_Is_Ok()
    {
        var diags = Analyze("""
        Record Point(X: Число)
            Процедура Reset()
                this.X = 0;
                Возврат;
            КонецПроцедуры
        КонецРекорда
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Procedure_Result_Is_Undefined_Not_Dynamic()
    {
        var diags = Analyze("""
        Record Point(X: Число)
            Процедура Reset()
                this.X = 0;
            КонецПроцедуры
        КонецРекорда

        Процедура Тест()
            P = Новый Point(1);
            N: Число = P.Reset();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Procedure_Wrong_Arg_Type_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число)
            Процедура SetX(V: Число)
                this.X = V;
            КонецПроцедуры
        КонецРекорда

        Процедура Тест()
            P = Новый Point(1);
            P.SetX("не число");
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Errors ─────────────

    [Fact]
    public void Duplicate_Function_And_Procedure_Name_Is_Error()
    {
        var diags = Analyze("""
        Record Bad(X: Число)
            Функция F(): Число
                Возврат 1;
            КонецФункции

            Процедура F()
                this.X = 0;
            КонецПроцедуры
        КонецРекорда
        """);
        Assert.Contains(diags, d => d.Message.Contains("Дублирующийся метод 'F'"));
    }

    [Fact]
    public void Procedure_Name_Clashing_With_Field_Is_Error()
    {
        var diags = Analyze("""
        Record Bad(X: Число)
            Процедура X()
            КонецПроцедуры
        КонецРекорда
        """);
        Assert.Contains(diags, d => d.Message.Contains("занято и полем, и методом"));
    }

    [Fact]
    public void Generic_Procedure_In_Record_Is_Supported()
    {
        // P3-6: generic-процедура Record'а разворачивается в helper-процедуру.
        var r = RunCode("""
        Record Bad(X: Число)
            Процедура Set<T>(V: T)
                this.X = 0;
            КонецПроцедуры
        КонецРекорда

        Процедура Тест()
            B = Новый Bad(1);
            B.Set("любое");
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Процедура __typedbsl_record_Bad_Set(__this, V)", r.Code);
    }
}
