using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class RuntimeModeInfraTests
{
    private static CodegenResult RunCode(
        string source,
        string? dispatcherModuleName = null,
        string? moduleName = null,
        bool emitDirectives = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        if (moduleName is not null)
            module = module with { ModuleName = moduleName };

        var pipeline = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true,
                 dispatcherModuleName: dispatcherModuleName);
        if (pipeline.HasErrors)
            return new CodegenResult("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(
            pipeline.FinalModule,
            emitDirectives: emitDirectives,
            dispatcherModuleName: dispatcherModuleName);
        return new CodegenResult(cg.Code,
            pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    private static string N(string s) => s.Replace("\r\n", "\n");

    [Fact]
    public void SingleFile_Lambda_No_Module_Prefix()
    {
        var r = RunCode("""
        Функция Тест(X: Число): Число
            Ф = y => y * 2;
            Возврат Ф(X);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_make_lambda_0", r.Code);
        Assert.Contains("__typedbsl_lambda_0", r.Code);
        Assert.DoesNotContain("Module", r.Code);
        Assert.DoesNotContain("Экспорт", N(r.Code).Replace("Функция Тест", ""));
    }

    [Fact]
    public void RuntimeMode_Lambda_Has_Prefix_And_Export()
    {
        var r = RunCode("""
        Функция Тест(X: Число): Число
            Ф = y => y * 2;
            Возврат Ф(X);
        КонецФункции
        """,
        dispatcherModuleName: "__typedbsl_runtime_server",
        moduleName: "Коллекции");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));

        var code = N(r.Code);
        Assert.Contains("__typedbsl_make_lambda_Коллекции__0", code);
        Assert.Contains("__typedbsl_lambda_Коллекции__0", code);
        Assert.Contains("\"Module, Name, Dispatcher\"", code);
        Assert.Contains("\"Коллекции\"", code);
        // Поле Dispatcher — имя runtime-модуля проекта-создателя (для
        // кросс-проектного вызова значения из чужого проекта).
        Assert.Contains("Новый Структура(\"Module, Name, Dispatcher\", \"Коллекции\", " +
            "\"__typedbsl_lambda_Коллекции__0\", \"__typedbsl_runtime_server\")", code);
        // Экспорт на make и body
        Assert.Contains("Функция __typedbsl_make_lambda_Коллекции__0() Экспорт", code);
        Assert.Contains("Функция __typedbsl_lambda_Коллекции__0(__a_0) Экспорт", code);
        // Диспетчер не сгенерирован
        Assert.DoesNotContain("Функция __typedbsl_invoke", code);
    }

    [Fact]
    public void RuntimeMode_Call_Uses_Module_Qualified_Dispatcher()
    {
        var r = RunCode("""
        Функция Тест(X: Число): Число
            Ф = y => y * 2;
            Возврат Ф(X);
        КонецФункции
        """,
        dispatcherModuleName: "__typedbsl_runtime_server",
        moduleName: "Коллекции");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));

        var code = N(r.Code);
        Assert.Contains("__typedbsl_runtime_server.__typedbsl_invoke_1(Ф, X)", code);
    }

    [Fact]
    public void RuntimeMode_With_Capture_Has_Cap()
    {
        var r = RunCode("""
        Функция Тест(X: Число, K: Число): Число
            Ф = y => y * K;
            Возврат Ф(X);
        КонецФункции
        """,
        dispatcherModuleName: "__typedbsl_runtime_server",
        moduleName: "Коллекции");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));

        var code = N(r.Code);
        Assert.Contains("\"Module, Name, Dispatcher, Cap0\"", code);
        Assert.Contains("__typedbsl_make_lambda_Коллекции__0(K)", code);
        Assert.Contains("Функция __typedbsl_lambda_Коллекции__0(__cap_0, __a_0) Экспорт", code);
    }

    [Fact]
    public void RuntimeMode_Runtime_Intrinsic_Uses_Module_Qualified_Invoke()
    {
        var r = RunCode("""
        Функция Тест(): Массив
            Ф: (Число) => Число = x => x * 2;
            Возврат Преобразовать([1, 2, 3], Ф);
        КонецФункции
        """,
        dispatcherModuleName: "__typedbsl_runtime_server",
        moduleName: "Коллекции");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));

        var code = N(r.Code);
        Assert.Contains("__typedbsl_map_rt_0", code);
        Assert.Contains("__typedbsl_runtime_server.__typedbsl_invoke_1(__f, __el)", code);
    }

    [Fact]
    public void Form_Module_In_Project_Keeps_Local_Dispatcher()
    {
        // Модуль формы (dispatcherModuleName = null, даже если есть project)
        var r = RunCode("""
        &НаКлиенте
        Функция Тест(X: Число): Число
            Ф = y => y * 2;
            Возврат Ф(X);
        КонецФункции
        """,
        dispatcherModuleName: null,
        moduleName: "ФормаЗаказа");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));

        var code = N(r.Code);
        // Без префикса, локальный диспетчер
        Assert.Contains("__typedbsl_make_lambda_0", code);
        Assert.Contains("__typedbsl_lambda_0", code);
        Assert.Contains("Функция __typedbsl_invoke_1_client", code);
    }

    [Fact]
    public void SingleFile_Intrinsic_Unchanged()
    {
        // Обратная совместимость: single-file без runtime
        var r = RunCode("Р = Преобразовать([1, 2, 3], x => x * 2);");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_map_0", r.Code);
        Assert.DoesNotContain("__typedbsl_runtime_server", r.Code);
    }
}
