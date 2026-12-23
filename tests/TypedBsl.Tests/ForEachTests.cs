using System.Text;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Lowering;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ForEachTests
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

    private static string N(string s) => s.Replace("\r\n", "\n");

    // ───────────── Inline (expression-lambda) ─────────────

    [Fact]
    public void ForEach_With_Inline_Lambda_Generates_Inline_Helper()
    {
        var r = RunCode("""
        Процедура Тест()
            Числа = [1, 2, 3];
            Числа.ДляКаждого(x => Сообщить(x));
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("__typedbsl_foreach_0(Числа)", code);
        Assert.Contains("Процедура __typedbsl_foreach_0(__arr)", code);
        Assert.Contains("Сообщить(__el);", code);
        // Inline helper — процедура, не функция
        Assert.DoesNotContain("Функция __typedbsl_foreach_0", code);
    }

    // ───────────── Runtime (block-lambda) ─────────────

    [Fact]
    public void ForEach_With_Block_Lambda_Uses_Runtime_Helper()
    {
        var r = RunCode("""
        Процедура Тест()
            Числа = [1, 2, 3];
            Числа.ДляКаждого(x => {
                Сообщить("val: " + x);
            });
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("__typedbsl_foreach_rt_0", code);
        Assert.Contains("Процедура __typedbsl_foreach_rt_0(__arr, __f)", code);
        Assert.Contains("__typedbsl_invoke_1(__f, __el)", code);
        // Лямбда материализована
        Assert.Contains("__typedbsl_make_lambda_0", code);
    }

    [Fact]
    public void ForEach_With_Block_Lambda_Does_Not_Inline()
    {
        var r = RunCode("""
        Процедура Тест()
            Числа = [1, 2, 3];
            Числа.ДляКаждого(x => {
                Сообщить(x);
            });
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        // inline-helper не создаётся для block-лямбды
        Assert.DoesNotContain("__typedbsl_foreach_0(", code);
        Assert.Contains("__typedbsl_foreach_rt_0(", code);
    }

    // ───────────── Type checking ─────────────

    [Fact]
    public void ForEach_Returns_Undefined()
    {
        var diags = Analyze("""
        Процедура Тест()
            Числа = [1, 2, 3];
            N: Число = Числа.ДляКаждого(x => Сообщить(x));
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ForEach_Param_Type_Inferred_From_Array()
    {
        var r = RunCode("""
        Процедура Тест()
            Числа = [1, 2, 3];
            Числа.ДляКаждого(x => {
                N: Число = x * 2;
                Сообщить(N);
            });
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
    }

    [Fact]
    public void ForEach_With_Return_Value_Is_Error()
    {
        // Лямбда должна быть void — Возврат значения несовместим с Undefined
        var diags = Analyze("""
        Процедура Тест()
            Числа = [1, 2, 3];
            Числа.ДляКаждого(x => {
                Возврат x;
            });
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("без возврата значения"));
    }

    [Fact]
    public void ForEach_String_Element_Works()
    {
        var r = RunCode("""
        Процедура Тест()
            Слова = ["a", "b"];
            Слова.ДляКаждого(w => {
                S: Строка = w + "!";
                Сообщить(S);
            });
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
    }

    // ───────────── Method-style call ─────────────

    [Fact]
    public void ForEach_Works_Via_UFCS()
    {
        var r = RunCode("""
        Процедура Тест()
            Числа = [1, 2, 3];
            Числа.ДляКаждого(x => Сообщить(x));
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        // UFCS развернул в Преобразовать(Числа, x => ...)
        Assert.Contains("__typedbsl_foreach_0(Числа)", code);
    }

    [Fact]
    public void ForEach_Works_As_Function_Call()
    {
        // Прямой вызов — тоже работает
        var r = RunCode("""
        Процедура Тест()
            Числа = [1, 2, 3];
            ДляКаждого(Числа, x => Сообщить(x));
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_foreach_0(Числа)", r.Code);
    }

    // ───────────── P4-17: валидация итерируемости (Для Каждого ... Из) ─────────────

    [Fact]
    public void ForEach_Over_Number_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            Для Каждого X Из 5 Цикл
                Сообщить(X);
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не является коллекцией"));
    }

    [Fact]
    public void ForEach_Over_String_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            Для Каждого X Из "abc" Цикл
                Сообщить(X);
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не является коллекцией"));
    }

    [Fact]
    public void ForEach_Over_Platform_Ref_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест(Ссылка: СправочникСсылка.Номенклатура)
            Для Каждого X Из Ссылка Цикл
                Сообщить(X);
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не является коллекцией"));
    }

    [Fact]
    public void ForEach_Over_Array_Is_Ok()
    {
        var diags = Analyze("""
        Процедура Тест()
            Числа = [1, 2, 3];
            Для Каждого X Из Числа Цикл
                Сообщить(X);
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("не является коллекцией"));
    }

    [Fact]
    public void ForEach_Over_Annotated_Array_Variable_Infers_Element()
    {
        // `а: Массив<Число> = Новый Массив` → переменная цикла `б: Число`,
        // поэтому `S: Строка = б` — ошибка.
        var diags = Analyze("""
        Процедура Тест()
            а: Массив<Число> = Новый Массив;
            Для Каждого б Из а Цикл
                S: Строка = б;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void ForEach_Over_Struct_Variable_Key_Is_String()
    {
        // Структура итерируется в КлючИЗначение: Пара.Ключ — Строка.
        var diags = Analyze("""
        Процедура Тест()
            с = {а: 1, б: "x"};
            Для Каждого Пара Из с Цикл
                K: Строка = Пара.Ключ;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ForEach_Over_Struct_Variable_Value_Is_Union()
    {
        // Значение — union по полям: Число | Строка.
        var diags = Analyze("""
        Процедура Тест()
            с = {а: 1, б: "x"};
            Для Каждого Пара Из с Цикл
                V: Число | Строка = Пара.Значение;
            КонецЦикла;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }
}
