using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class LetStatementTests
{
    private static CodegenResult RunCode(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict);
        if (pipeline.HasErrors)
            return new CodegenResult("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(pipeline.FinalModule);
        return new CodegenResult(cg.Code,
            pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    private static string N(string s) => s.Replace("\r\n", "\n");

    // ───────────── Codegen ─────────────

    [Fact]
    public void Let_In_Function_Becomes_Perem_Plus_Assignment()
    {
        var r = RunCode("""
        Процедура Тест()
            Y: Число = 5;
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("Процедура Тест()", code);
        Assert.Contains("    Перем Y;", code);
        Assert.Contains("    Y = 5;", code);
    }

    [Fact]
    public void Multiple_Lets_Merged_In_One_Perem()
    {
        var r = RunCode("""
        Процедура Тест()
            A: Число = 1;
            B: Строка = "hi";
            C: Булево = Истина;
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("    Перем A, B, C;", code);
        Assert.Contains("    A = 1;", code);
        Assert.Contains("    B = \"hi\";", code);
        Assert.Contains("    C = Истина;", code);
    }

    [Fact]
    public void Let_At_Top_Level_Becomes_Module_Var()
    {
        var r = RunCode("X: Число = 5;");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("Перем X;", code);
        Assert.Contains("X = 5;", code);
    }

    [Fact]
    public void Let_With_Struct_Literal_Works()
    {
        var r = RunCode("""
        Процедура Тест()
            P: Структура = {Name: "John", Age: 30};
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("    Перем P;", code);
        Assert.Contains("P = Новый Структура(\"Name, Age\", \"John\", 30);", code);
    }

    [Fact]
    public void Let_With_Lambda_Works()
    {
        var r = RunCode("""
        Процедура Тест()
            Ф: (Число) => Число = x => x * 2;
            Р = Ф(5);
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("    Перем Ф;", code);
        Assert.Contains("Ф = __typedbsl_make_lambda_0();", code);
        Assert.Contains("__typedbsl_invoke_1(Ф, 5)", code);
    }

    [Fact]
    public void Let_In_Nested_Block_Hoisted()
    {
        var r = RunCode("""
        Процедура Тест()
            Если Истина Тогда
                Y: Число = 5;
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        // Перем Y; — на уровне функции, не внутри блока
        Assert.Contains("    Перем Y;", code);
    }

    // ───────────── Type check ─────────────

    [Fact]
    public void Let_Init_Wrong_Type_Is_Error()
    {
        var diags = CompilationPipeline.CreateDefault()
            .Run(
                new AstBuilder().Build(
                    new BslParserService().Parse("""
                    Процедура Тест()
                        Y: Число = "hello";
                    КонецПроцедуры
                    """).Tree),
                isStrict: true)
            .Diagnostics;

        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Let_Duplicates_Perem_Reports_Error()
    {
        var diags = CompilationPipeline.CreateDefault()
            .Run(
                new AstBuilder().Build(
                    new BslParserService().Parse("""
                    Процедура Тест()
                        Перем X: Число;
                        X: Число = 5;
                    КонецПроцедуры
                    """).Tree),
                isStrict: true)
            .Diagnostics;

        Assert.Contains(diags, d => d.Message.Contains("Дублирующаяся локальная переменная 'X'"));
    }

    [Fact]
    public void Let_Type_Is_Preserved_For_Later_Assignment()
    {
        // Y: Число объявлен; Y = "hi" должно ловиться как type error
        var diags = CompilationPipeline.CreateDefault()
            .Run(
                new AstBuilder().Build(
                    new BslParserService().Parse("""
                    Процедура Тест()
                        Y: Число = 5;
                        Y = "hi";
                    КонецПроцедуры
                    """).Tree),
                isStrict: true)
            .Diagnostics;

        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Нельзя присвоить"));
    }

    // ───────────── Regression: LocalVars emission ─────────────

    [Fact]
    public void Explicit_Perem_In_Function_Is_Emitted()
    {
        // Bug-fix: LocalVars теперь эмитятся; раньше терялись молча
        var r = RunCode("""
        Процедура Тест()
            Перем X: Число;
            X = 5;
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("    Перем X;", N(r.Code));
    }

    // ───────────── Combined with struct typing ─────────────

    [Fact]
    public void Let_Struct_Field_Access_After_Let()
    {
        // С явным типом Структура — динамика, поля не проверяются.
        // Для struct typing пользователь использует auto-declare без let.
        var r = RunCode("""
        Процедура Тест()
            N: Число = 42;
            P: Структура = {Name: "John"};
            N2: Число = P.Name;
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
    }
}
