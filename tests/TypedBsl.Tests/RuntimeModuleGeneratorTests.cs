using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class RuntimeModuleGeneratorTests
{
    /// <summary>Прогоняет lowering-пайплайн над модулем в runtime-режиме.</summary>
    private static ModuleAst Finalize(
        string source, string moduleName, ModuleKind kind)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = moduleName };

        string? dispatcher = kind switch
        {
            ModuleKind.ServerCommon => GeneratedNames.ServerRuntimeModuleName,
            ModuleKind.ClientCommon => GeneratedNames.ClientRuntimeModuleName,
            _ => null,
        };

        var result = CompilationPipeline.CreateDefault().Run(
            ast, isStrict: false, moduleKind: kind, dispatcherModuleName: dispatcher);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        return result.FinalModule;
    }

    private static ModuleInfo Info(string name, ModuleKind kind)
        => new(name, "/tmp/" + name + ".tbsl", kind, Ast: null!);

    private static string N(string s) => s.Replace("\r\n", "\n");

    // ───────────── Empty / no-op ─────────────

    [Fact]
    public void No_Modules_Means_No_Runtimes()
    {
        var runtimes = RuntimeModuleGenerator.Generate(
            Array.Empty<ModuleInfo>(),
            new Dictionary<string, ModuleAst>());
        Assert.Empty(runtimes);
    }

    [Fact]
    public void Modules_Without_Lambdas_Produce_No_Runtimes()
    {
        var ast = Finalize("""
        Функция F(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """, "A", ModuleKind.ServerCommon);

        var runtimes = RuntimeModuleGenerator.Generate(
            new[] { Info("A", ModuleKind.ServerCommon) },
            new Dictionary<string, ModuleAst> { ["A"] = ast });
        Assert.Empty(runtimes);
    }

    [Fact]
    public void Form_Module_Is_Ignored()
    {
        var ast = Finalize("""
        &НаСервере
        Функция Т(X: Число): Число
            Ф = y => y * 2;
            Возврат Ф(X);
        КонецФункции
        """, "ФормаЗаказа", ModuleKind.Server);

        var runtimes = RuntimeModuleGenerator.Generate(
            new[] { Info("ФормаЗаказа", ModuleKind.Server) },
            new Dictionary<string, ModuleAst> { ["ФормаЗаказа"] = ast });
        Assert.Empty(runtimes);
    }

    // ───────────── Server runtime ─────────────

    [Fact]
    public void Dispatcher_Call_Without_Lambdas_Still_Generates_Server_Runtime()
    {
        // Лямбд в проекте нет, а вызов диспетчера есть: функциональное значение
        // пришло извне (например, из тестового фреймворка или отдельно
        // скомпилированной библиотеки). Ссылка на runtime-модуль должна
        // разрешаться, иначе сгенерированный BSL просто не запустится.
        var ast = Finalize("""
        Функция Применить(Ф: (Число) => Число): Число Экспорт
            Возврат Ф(1);
        КонецФункции
        """, "A", ModuleKind.ServerCommon);

        var runtimes = RuntimeModuleGenerator.Generate(
            new[] { Info("A", ModuleKind.ServerCommon) },
            new Dictionary<string, ModuleAst> { ["A"] = ast });

        Assert.Single(runtimes);
        var code = N(new BslCodeGenerator().Generate(runtimes[0].Ast, emitDirectives: false).Code);
        Assert.Contains("Функция __typedbsl_invoke_1(", code);
        Assert.Contains("__mod = __lambda.Module;", code);
        Assert.Contains("Неизвестная лямбда: %1.%2.", code);
    }

    [Fact]
    public void Single_Server_Lambda_Generates_Server_Runtime()
    {
        var ast = Finalize("""
        Функция Т(X: Число): Число Экспорт
            Ф = y => y * 2;
            Возврат Ф(X);
        КонецФункции
        """, "A", ModuleKind.ServerCommon);

        var runtimes = RuntimeModuleGenerator.Generate(
            new[] { Info("A", ModuleKind.ServerCommon) },
            new Dictionary<string, ModuleAst> { ["A"] = ast });

        Assert.Single(runtimes);
        Assert.Equal(GeneratedNames.ServerRuntimeModuleName, runtimes[0].Name);
        Assert.Equal(ModuleKind.ServerCommon, runtimes[0].Kind);

        var code = N(new BslCodeGenerator().Generate(runtimes[0].Ast, emitDirectives: false).Code);
        Assert.Contains("Функция __typedbsl_invoke_1(", code);
        Assert.Contains("__mod = __lambda.Module;", code);
        Assert.Contains("Если __mod = \"A\" Тогда", code);
        Assert.Contains("Если __lambda.Name = \"__typedbsl_lambda_A__0\" Тогда", code);
        Assert.Contains("Возврат A.__typedbsl_lambda_A__0(__a_0);", code);
        Assert.Contains("СтрШаблон(\"Неизвестная лямбда: %1.%2.", code);
        // Нет директив
        Assert.DoesNotContain("&НаСервере", code);
        Assert.DoesNotContain("&НаКлиенте", code);
    }

    [Fact]
    public void Lambda_With_Capture_Has_Cap0_In_Dispatcher()
    {
        var ast = Finalize("""
        Функция Т(X: Число, K: Число): Число Экспорт
            Ф = y => y * K;
            Возврат Ф(X);
        КонецФункции
        """, "A", ModuleKind.ServerCommon);

        var runtimes = RuntimeModuleGenerator.Generate(
            new[] { Info("A", ModuleKind.ServerCommon) },
            new Dictionary<string, ModuleAst> { ["A"] = ast });

        var code = N(new BslCodeGenerator().Generate(runtimes[0].Ast, emitDirectives: false).Code);
        Assert.Contains("A.__typedbsl_lambda_A__0(__lambda.Cap0, __a_0);", code);
    }

    [Fact]
    public void Multiple_Lambdas_In_Same_Module_Group_Under_One_Branch()
    {
        var ast = Finalize("""
        Функция Т(X: Число): Число Экспорт
            Ф1 = y => y * 2;
            Ф2 = y => y + 1;
            Возврат Ф1(Ф2(X));
        КонецФункции
        """, "A", ModuleKind.ServerCommon);

        var runtimes = RuntimeModuleGenerator.Generate(
            new[] { Info("A", ModuleKind.ServerCommon) },
            new Dictionary<string, ModuleAst> { ["A"] = ast });

        var code = N(new BslCodeGenerator().Generate(runtimes[0].Ast, emitDirectives: false).Code);
        // Один Если __mod = "A" и два Если __lambda.Name
        Assert.Contains("Если __mod = \"A\" Тогда", code);
        Assert.Contains("\"__typedbsl_lambda_A__0\"", code);
        Assert.Contains("\"__typedbsl_lambda_A__1\"", code);
    }

    [Fact]
    public void Multiple_Modules_Produce_Multiple_Branches()
    {
        var a = Finalize("""
        Функция Т(X: Число): Число Экспорт
            Ф = y => y * 2;
            Возврат Ф(X);
        КонецФункции
        """, "A", ModuleKind.ServerCommon);

        var b = Finalize("""
        Функция U(X: Число): Число Экспорт
            Ф = y => y + 1;
            Возврат Ф(X);
        КонецФункции
        """, "B", ModuleKind.ServerCommon);

        var runtimes = RuntimeModuleGenerator.Generate(
            new[]
            {
                Info("A", ModuleKind.ServerCommon),
                Info("B", ModuleKind.ServerCommon),
            },
            new Dictionary<string, ModuleAst> { ["A"] = a, ["B"] = b });

        Assert.Single(runtimes);
        var code = N(new BslCodeGenerator().Generate(runtimes[0].Ast, emitDirectives: false).Code);
        Assert.Contains("Если __mod = \"A\" Тогда", code);
        Assert.Contains("ИначеЕсли __mod = \"B\" Тогда", code);
        Assert.Contains("A.__typedbsl_lambda_A__0(", code);
        Assert.Contains("B.__typedbsl_lambda_B__0(", code);
    }

    // ───────────── Server + Client ─────────────

    [Fact]
    public void Server_And_Client_Produce_Two_Runtimes()
    {
        var srv = Finalize("""
        Функция Т(X: Число): Число Экспорт
            Ф = y => y * 2;
            Возврат Ф(X);
        КонецФункции
        """, "Srv", ModuleKind.ServerCommon);

        var cli = Finalize("""
        Функция U(X: Число): Число Экспорт
            Ф = y => y + 1;
            Возврат Ф(X);
        КонецФункции
        """, "Cli", ModuleKind.ClientCommon);

        var runtimes = RuntimeModuleGenerator.Generate(
            new[]
            {
                Info("Srv", ModuleKind.ServerCommon),
                Info("Cli", ModuleKind.ClientCommon),
            },
            new Dictionary<string, ModuleAst> { ["Srv"] = srv, ["Cli"] = cli });

        Assert.Equal(2, runtimes.Count);
        var server = runtimes.Single(r => r.Name == GeneratedNames.ServerRuntimeModuleName);
        var client = runtimes.Single(r => r.Name == GeneratedNames.ClientRuntimeModuleName);

        var serverCode = N(new BslCodeGenerator().Generate(server.Ast, emitDirectives: false).Code);
        var clientCode = N(new BslCodeGenerator().Generate(client.Ast, emitDirectives: false).Code);

        Assert.Contains("Srv.__typedbsl_lambda_Srv__0", serverCode);
        Assert.DoesNotContain("Cli.", serverCode);
        Assert.Contains("Cli.__typedbsl_lambda_Cli__0", clientCode);
        Assert.DoesNotContain("Srv.", clientCode);
    }

    [Fact]
    public void Only_Client_Produces_Only_Client_Runtime()
    {
        var cli = Finalize("""
        Функция U(X: Число): Число Экспорт
            Ф = y => y + 1;
            Возврат Ф(X);
        КонецФункции
        """, "Cli", ModuleKind.ClientCommon);

        var runtimes = RuntimeModuleGenerator.Generate(
            new[] { Info("Cli", ModuleKind.ClientCommon) },
            new Dictionary<string, ModuleAst> { ["Cli"] = cli });

        Assert.Single(runtimes);
        Assert.Equal(GeneratedNames.ClientRuntimeModuleName, runtimes[0].Name);
        Assert.Equal(ModuleKind.ClientCommon, runtimes[0].Kind);
    }
}
