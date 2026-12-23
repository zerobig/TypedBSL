using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// R1: функциональные значения как данные — ссылка на функцию модуля, значение
/// из поля/массива, замыкание над функциональным параметром.
/// </summary>
public class FirstClassFunctionTests
{
    private static (string Code, IReadOnlyList<Diagnostic> Diagnostics) Compile(
        string source, ModuleKind kind = ModuleKind.Server, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict, moduleKind: kind);
        if (pipeline.HasErrors)
            return (string.Empty, pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(
            pipeline.FinalModule, emitDirectives: kind.EmitsDirectives());
        return (cg.Code, pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    // ───────────── R1-c: ссылка на функцию модуля ─────────────

    [Fact]
    public void Function_Name_As_HoF_Argument_Becomes_Runtime_Value()
    {
        var (code, diags) = Compile("""
        Функция Удвоить(X: Число): Число
            Возврат X * 2;
        КонецФункции

        Функция Применить(Г: (Число) => Число, X: Число): Число
            Возврат Г(X);
        КонецФункции

        Функция Тест(): Число
            Возврат Применить(Удвоить, 5);
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        // Имя функции превращается в лямбду-делегат, а та — в runtime-значение.
        Assert.Contains("Применить(__typedbsl_make_lambda_0(), 5)", code);
        Assert.Contains("Возврат Удвоить(__a_0);", code);
        // Вызов внутри HoF идёт через диспетчер, а не напрямую.
        Assert.Contains("Возврат __typedbsl_invoke_1(Г, X);", code);
    }

    [Fact]
    public void Function_Name_As_Value_In_Variable()
    {
        var (code, diags) = Compile("""
        Функция Удвоить(X: Число): Число
            Возврат X * 2;
        КонецФункции

        Функция Тест(): Число
            Ф = Удвоить;
            Возврат Ф(5);
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Ф = __typedbsl_make_lambda_0();", code);
        Assert.Contains("Возврат __typedbsl_invoke_1(Ф, 5);", code);
    }

    [Fact]
    public void Function_Name_In_Array_Literal()
    {
        var (code, diags) = Compile("""
        Функция Удвоить(X: Число): Число
            Возврат X * 2;
        КонецФункции

        Функция Тест(): Число
            А: Массив<(Число) => Число> = [Удвоить];
            Ф = А[0];
            Возврат Ф(5);
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("__typedbsl_make_lambda_0()", code);
        Assert.Contains("Возврат __typedbsl_invoke_1(Ф, 5);", code);
    }

    [Fact]
    public void Local_Variable_Shadowing_Function_Is_Not_A_Reference()
    {
        var (code, diags) = Compile("""
        Функция Удвоить(X: Число): Число
            Возврат X * 2;
        КонецФункции

        Функция Тест(): Число
            Удвоить = 5;
            Возврат Удвоить;
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Удвоить = 5;", code);
        Assert.DoesNotContain("__typedbsl_make_lambda_0", code);
    }

    [Fact]
    public void Procedure_Cannot_Be_Used_As_Value()
    {
        var (_, diags) = Compile("""
        Процедура Печать(X: Число)
            Сообщить(X);
        КонецПроцедуры

        Функция Тест()
            Ф = Печать;
        КонецФункции
        """);

        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("нельзя использовать как значение"));
    }

    [Fact]
    public void Server_Function_Reference_From_Client_Context_Is_Error()
    {
        var (_, diags) = Compile("""
        &НаСервере
        Функция Удвоить(X: Число): Число
            Возврат X * 2;
        КонецФункции

        &НаКлиенте
        Функция Тест()
            Ф = Удвоить;
        КонецФункции
        """, ModuleKind.Server);

        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("не поддерживается"));
    }

    [Fact]
    public void Function_With_Six_Params_As_Value_Is_Supported()
    {
        // Потолок «не больше 5 параметров» снят: диспетчер специализирован
        // по арности вызова (__typedbsl_invoke_<N>).
        var (code, diags) = Compile("""
        Функция Сумма6(A: Число, B: Число, C: Число, D: Число, E: Число, F: Число): Число
            Возврат A + B + C + D + E + F;
        КонецФункции

        Функция Применить(Ф: (Число, Число, Число, Число, Число, Число) => Число): Число
            Возврат Ф(1, 2, 3, 4, 5, 6);
        КонецФункции

        Функция Тест(): Число
            Возврат Применить(Сумма6);
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        // Делегат на 6 аргументов и диспетчер на 6 слотов.
        Assert.Contains("Возврат Сумма6(__a_0, __a_1, __a_2, __a_3, __a_4, __a_5);", code);
        Assert.Contains("Возврат __typedbsl_invoke_6(Ф, 1, 2, 3, 4, 5, 6);", code);
        Assert.Contains("Функция __typedbsl_invoke_6(__lambda, __a_0 = Неопределено", code);
        Assert.DoesNotContain("Функция __typedbsl_invoke_5", code);
    }

    [Fact]
    public void Dispatcher_Is_Specialized_By_Arity()
    {
        // Две лямбды разной арности → два диспетчера, у каждого свои слоты.
        var (code, diags) = Compile("""
        Функция Тест(): Число
            Ф = (x) => x * 2;
            Г = (a, b) => a + b;
            Возврат Ф(1) + Г(2, 3);
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Возврат __typedbsl_invoke_1(Ф, 1) + __typedbsl_invoke_2(Г, 2, 3);", code);
        Assert.Contains("Функция __typedbsl_invoke_1(__lambda, __a_0 = Неопределено)", code);
        Assert.Contains("Функция __typedbsl_invoke_2(__lambda, __a_0 = Неопределено, __a_1 = Неопределено)", code);
    }

    // ───────────── R1-a: invoke по семантическому типу ─────────────

    [Fact]
    public void Inferred_Functional_Local_Call_Is_Rewritten()
    {
        // Тип Ф выведен из элемента массива, а не аннотацией: вызов всё равно
        // должен идти через диспетчер (раньше молча генерировался `Ф(5)`).
        var (code, diags) = Compile("""
        Функция Тест(): Число
            А: Массив<(Число) => Число> = [x => x + 1];
            Ф = А[0];
            Возврат Ф(5);
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Возврат __typedbsl_invoke_1(Ф, 5);", code);
        Assert.DoesNotContain("Возврат Ф(5);", code);
    }

    [Fact]
    public void Generic_Function_Returning_Function_Is_Invoked()
    {
        var (code, diags) = Compile("""
        Функция Значение<T>(Х: T): () => T
            Возврат () => Х;
        КонецФункции

        Функция Тест(): Число
            Ф = Значение(5);
            Возврат Ф();
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        // Вызов самой функции модуля остаётся вызовом, вызов значения — invoke.
        Assert.Contains("Ф = Значение(5);", code);
        Assert.Contains("Возврат __typedbsl_invoke_0(Ф);", code);
    }

    // ───────────── R1-b: замыкание над функциональным параметром ─────────────

    [Fact]
    public void Closure_Over_Functional_Param_Captures_It()
    {
        var (code, diags) = Compile("""
        Функция Обернуть(Ф: (Число) => Число): (Число) => Число
            Возврат x => Ф(x) + 1;
        КонецФункции

        Функция Тест(): Число
            В = Обернуть(x => x * 2);
            Возврат В(5);
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        // HoF, экранирующий параметр, не специализируется: аргумент идёт как значение.
        Assert.DoesNotContain("__typedbsl_spec_Обернуть", code);
        Assert.Contains("В = Обернуть(__typedbsl_make_lambda_", code);
        // Захват функционального параметра эмитится в make-функцию...
        Assert.Contains("__typedbsl_make_lambda_0(Ф)", code);
        // ...и вызов внутри тела замыкания идёт через диспетчер.
        Assert.Contains("Возврат __typedbsl_invoke_1(__cap_0, __a_0) + 1;", code);
    }

    [Fact]
    public void Composition_Of_Two_Closures_Works()
    {
        var (code, diags) = Compile("""
        Функция Compose(F: (Число) => Число, G: (Число) => Число): (Число) => Число
            Возврат x => F(G(x));
        КонецФункции

        Функция Тест(): Число
            Р = Compose(x => x + 1, x => x * 2);
            Возврат Р(5);
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        // Замыкание захватывает оба функциональных параметра.
        Assert.Contains("Возврат __typedbsl_make_lambda_0(F, G);", code);
        // Тело замыкания вызывает оба захвата через диспетчер.
        Assert.Contains("__typedbsl_invoke_1(__cap_0, __typedbsl_invoke_1(__cap_1, __a_0))", code);
        Assert.Contains("Возврат __typedbsl_invoke_1(Р, 5);", code);
    }

    [Fact]
    public void Nested_HoF_Passing_Functional_Param_Through_Lambda_Works()
    {
        var (code, diags) = Compile("""
        Функция Применить(Г: (Число) => Число, X: Число): Число
            Возврат Г(X);
        КонецФункции

        Функция Дважды(Ф: (Число) => Число, X: Число): Число
            Возврат Применить(y => Ф(y), X);
        КонецФункции

        Функция Тест(): Число
            Возврат Дважды(x => x * 2, 5);
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        // Захват функционального параметра в специализации вызывается через invoke.
        Assert.Contains("Возврат __typedbsl_invoke_1(__cap_0_0, X);", code);
        // Дважды экранирует Ф (захват в лямбду) → аргумент идёт значением.
        Assert.Contains("Возврат Дважды(__typedbsl_make_lambda_", code);
    }

    [Fact]
    public void Field_Function_Value_Passed_To_HoF_Works()
    {
        var (code, diags) = Compile("""
        Record Обёртка(Ф: (Число) => Число);

        Функция Применить(Г: (Число) => Число, X: Число): Число
            Возврат Г(X);
        КонецФункции

        Функция Тест(): Число
            О = Новый Обёртка(x => x + 1);
            М = О.Ф;
            Возврат Применить(М, 5);
        КонецФункции
        """);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Возврат Применить(М, 5);", code);
        Assert.Contains("Возврат __typedbsl_invoke_1(Г, X);", code);
    }
}
