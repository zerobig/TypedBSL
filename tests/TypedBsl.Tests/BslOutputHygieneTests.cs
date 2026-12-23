using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using Xunit;

/// <summary>
/// Гигиена сгенерированного BSL: служебные помощники — в области
/// «СлужебныеПроцедурыИФункции», а диспетчер лямбд объясняет, что на входе
/// ожидалось функциональное значение (а не падает на обращении к полю строки).
/// </summary>
public class BslOutputHygieneTests
{
    private static string Compile(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault().Run(module, isStrict: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        return new BslCodeGenerator().Generate(result.FinalModule).Code.Replace("\r\n", "\n");
    }

    // ───────────── Область служебных помощников ─────────────

    [Fact]
    public void Inline_Array_Helper_Is_Inside_Service_Region()
    {
        var code = Compile("""
        Функция Один(Значение: Число): Массив<Число> Экспорт
            Возврат [Значение];
        КонецФункции
        """);

        var regionStart = code.IndexOf("#Область СлужебныеПроцедурыИФункции", StringComparison.Ordinal);
        var helper = code.IndexOf("Функция __typedbsl_array_", StringComparison.Ordinal);
        var regionEnd = code.LastIndexOf("#КонецОбласти", StringComparison.Ordinal);

        Assert.True(regionStart >= 0, "нет области служебных помощников");
        Assert.True(helper > regionStart, "помощник вне области");
        Assert.True(regionEnd > helper, "область не закрыта после помощников");
    }

    [Fact]
    public void Module_Without_Helpers_Has_No_Service_Region()
    {
        var code = Compile("""
        Функция Удвоить(Значение: Число): Число Экспорт
            Возврат Значение * 2;
        КонецФункции
        """);

        Assert.DoesNotContain("#Область СлужебныеПроцедурыИФункции", code);
        Assert.DoesNotContain("#КонецОбласти", code);
    }

    // ───────────── Понятная ошибка диспетчера ─────────────

    [Fact]
    public void Local_Dispatcher_Explains_Non_Lambda_Argument()
    {
        var code = Compile("""
        Функция Удвоить(Значение: Число): Число
            Возврат Значение * 2;
        КонецФункции

        Функция Тест(): Число
            Ф = Удвоить;
            Возврат Ф(5);
        КонецФункции
        """);

        Assert.Contains("Если ТипЗнч(__lambda) <> Тип(\"Структура\") ИЛИ НЕ __lambda.Свойство(\"Name\") Тогда", code);
        Assert.Contains("Ожидается функциональное значение TypedBSL", code);
    }

    [Fact]
    public void Runtime_Dispatcher_Checks_Module_Too()
    {
        var parse = new BslParserService().Parse("""
        Функция Тест(): Число Экспорт
            Ф = (Х) => Х * 2;
            Возврат Ф(5);
        КонецФункции
        """);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = "A" };

        var result = CompilationPipeline.CreateDefault().Run(
            ast, isStrict: true, moduleKind: ModuleKind.ServerCommon,
            dispatcherModuleName: GeneratedNames.ServerRuntimeModuleName);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var runtimes = RuntimeModuleGenerator.Generate(
            new[] { new ModuleInfo("A", "/tmp/A.tbsl", ModuleKind.ServerCommon, Ast: null!) },
            new Dictionary<string, ModuleAst> { ["A"] = result.FinalModule });
        Assert.Single(runtimes);

        var code = new BslCodeGenerator()
            .Generate(runtimes[0].Ast, emitDirectives: false).Code.Replace("\r\n", "\n");

        Assert.Contains(
            "Если ТипЗнч(__lambda) <> Тип(\"Структура\") ИЛИ НЕ __lambda.Свойство(\"Name\") ИЛИ НЕ __lambda.Свойство(\"Module\") Тогда",
            code);
        Assert.Contains("Ожидается функциональное значение TypedBSL", code);
    }
}
