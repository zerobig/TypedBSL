using TypedBsl.Compiler;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// Диспетчер лямбд устойчив к слиянию проектов: у каждого TypedBSL-проекта свой
/// runtime-модуль (<c>__typedbsl_runtime_server_&lt;суффикс&gt;</c>), поэтому
/// отдельно скомпилированные библиотека и её потребитель в одной конфигурации 1С
/// не перезаписывают диспетчеры друг друга, а пользовательские модули ссылаются
/// на диспетчер своего проекта.
/// </summary>
public class MergeSafeRuntimeTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-merge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            File.WriteAllText(ManifestPath, manifest);
        }

        public void Write(string rel, string content)
            => File.WriteAllText(Path.Combine(Root, rel), content);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// Модуль с лямбдой: значение-функция уезжает в переменную и вызывается через
    /// неё — для диспетчера это escape-лямбда (в таблице диспетчера появляется
    /// запись модуля, а в коде — вызов диспетчера).
    /// </summary>
    private const string ModuleWithLambda = """
    Функция Тест(): Число Экспорт
        Ф = Значение => Значение * 2;
        Возврат Ф(5);
    КонецФункции
    """;

    // ───────────── Суффикс проекта ─────────────

    [Theory]
    [InlineData("zod-1c", "zod_1c")]
    [InlineData("Моя Библиотека", "Моя_Библиотека")]
    [InlineData("  app  ", "app")]
    [InlineData("a--b", "a_b")]
    [InlineData("-lead", "lead")]
    [InlineData("---", "")]
    [InlineData("", "")]
    [InlineData(null, "")]
    public void ProjectSuffix_Is_Identifier_Safe(string? name, string expected)
        => Assert.Equal(expected, GeneratedNames.ProjectSuffix(name));

    [Fact]
    public void Runtime_Module_Names_Carry_Project_Suffix()
    {
        Assert.Equal("__typedbsl_runtime_server_zod_1c",
            GeneratedNames.ServerRuntimeModule("zod_1c"));
        Assert.Equal("__typedbsl_runtime_client_zod_1c",
            GeneratedNames.ClientRuntimeModule("zod_1c"));
        // Без суффикса — прежние базовые имена (single-file-режим, старые тесты).
        Assert.Equal(GeneratedNames.ServerRuntimeModuleName, GeneratedNames.ServerRuntimeModule(null));
        Assert.Equal(GeneratedNames.ServerRuntimeModuleName, GeneratedNames.ServerRuntimeModule(""));
        Assert.Equal(GeneratedNames.ClientRuntimeModuleName, GeneratedNames.ClientRuntimeModule(""));
    }

    // ───────────── Имя проекта → имя runtime-модуля ─────────────

    [Fact]
    public void Manifest_Name_Becomes_Runtime_Suffix()
    {
        using var p = new TempProject("""
        { "version": 1, "name": "zod-1c", "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" }
        ] }
        """);
        p.Write("A.tbsl", ModuleWithLambda);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var runtime = result.Modules.Single(m => m.Name == "__typedbsl_runtime_server_zod_1c");
        Assert.Equal("__typedbsl_runtime_server_zod_1c.bsl", runtime.RelativePath);
        // Диспетчер объясняет, откуда могла взяться незнакомая лямбда.
        Assert.Contains("Она из другого TypedBSL-проекта", runtime.Code);

        // Модуль проекта зовёт диспетчер своего проекта, а не безымянный общий.
        var a = result.Modules.Single(m => m.Name == "A");
        Assert.Contains("__typedbsl_runtime_server_zod_1c.__typedbsl_invoke_1(Ф, 5)", a.Code);
        Assert.DoesNotContain("__typedbsl_runtime_server.", a.Code);
    }

    [Fact]
    public void Without_Name_Suffix_Comes_From_Directory()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" }
        ] }
        """);
        p.Write("A.tbsl", ModuleWithLambda);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var suffix = GeneratedNames.ProjectSuffix(Path.GetFileName(p.Root));
        var dispatcher = GeneratedNames.ServerRuntimeModule(suffix);
        Assert.NotEqual(GeneratedNames.ServerRuntimeModuleName, dispatcher);

        var runtime = result.Modules.Single(m => m.Name == dispatcher);
        Assert.Contains("\"A\"", runtime.Code);
        var a = result.Modules.Single(m => m.Name == "A");
        Assert.Contains($"{dispatcher}.__typedbsl_invoke_1(Ф, 5)", a.Code);
    }

    [Fact]
    public void Client_Runtime_Also_Scoped_To_Project()
    {
        using var p = new TempProject("""
        { "version": 1, "name": "app", "modules": [
            { "file": "Cli.tbsl", "name": "Cli", "kind": "client-common" }
        ] }
        """);
        p.Write("Cli.tbsl", ModuleWithLambda);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var runtime = result.Modules.Single(m => m.Name == "__typedbsl_runtime_client_app");
        Assert.Equal(ModuleKind.ClientCommon, runtime.Kind);
        var cli = result.Modules.Single(m => m.Name == "Cli");
        Assert.Contains("__typedbsl_runtime_client_app.__typedbsl_invoke_1(Ф, 5)", cli.Code);
    }

    // ───────────── Слияние двух проектов в одной конфигурации ─────────────

    [Fact]
    public void Two_Separately_Compiled_Projects_Get_Own_Dispatchers()
    {
        using var lib = new TempProject("""
        { "version": 1, "name": "zod-1c", "modules": [
            { "file": "Схемы.tbsl", "name": "Схемы", "kind": "server-common" }
        ] }
        """);
        lib.Write("Схемы.tbsl", ModuleWithLambda);

        using var app = new TempProject("""
        { "version": 1, "name": "app", "modules": [
            { "file": "Потребитель.tbsl", "name": "Потребитель", "kind": "server-common" }
        ] }
        """);
        app.Write("Потребитель.tbsl", ModuleWithLambda);

        var libResult = new ProjectPipeline().Run(lib.ManifestPath);
        var appResult = new ProjectPipeline().Run(app.ManifestPath);
        Assert.False(libResult.HasErrors, string.Join("; ", libResult.Diagnostics));
        Assert.False(appResult.HasErrors, string.Join("; ", appResult.Diagnostics));

        var libRuntime = libResult.Modules.Single(
            m => m.Name.StartsWith(GeneratedNames.RuntimeModulePrefix, StringComparison.Ordinal));
        var appRuntime = appResult.Modules.Single(
            m => m.Name.StartsWith(GeneratedNames.RuntimeModulePrefix, StringComparison.Ordinal));

        // Имена не совпадают — в одной конфигурации 1С это два разных общих модуля.
        Assert.Equal("__typedbsl_runtime_server_zod_1c", libRuntime.Name);
        Assert.Equal("__typedbsl_runtime_server_app", appRuntime.Name);
        Assert.NotEqual(libRuntime.Name, appRuntime.Name);

        // Таблицы не пересекаются: диспетчер знает только лямбды своего проекта.
        Assert.Contains("\"Схемы\"", libRuntime.Code);
        Assert.DoesNotContain("Потребитель", libRuntime.Code);
        Assert.Contains("\"Потребитель\"", appRuntime.Code);
        Assert.DoesNotContain("Схемы", appRuntime.Code);

        // Модули каждого проекта ссылаются на диспетчер своего проекта.
        var libModule = libResult.Modules.Single(m => m.Name == "Схемы");
        var appModule = appResult.Modules.Single(m => m.Name == "Потребитель");
        Assert.Contains("__typedbsl_runtime_server_zod_1c.__typedbsl_invoke_1(Ф, 5)", libModule.Code);
        Assert.Contains("__typedbsl_runtime_server_app.__typedbsl_invoke_1(Ф, 5)", appModule.Code);
    }

    // ───────────── Диагностика манифеста ─────────────

    [Fact]
    public void Project_Name_Without_Letters_Is_Error()
    {
        using var p = new TempProject("""
        { "version": 1, "name": "!!!", "modules": [
            { "file": "A.tbsl", "name": "A" }
        ] }
        """);
        p.Write("A.tbsl", "Функция F(): Число Экспорт Возврат 1; КонецФункции");

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не годится для имени runtime-модуля"));
    }

    [Fact]
    public void User_Module_With_Runtime_Prefix_Is_Reserved()
    {
        using var p = new TempProject("""
        { "version": 1, "name": "zod-1c", "modules": [
            { "file": "R.tbsl", "name": "__typedbsl_runtime_server_zod_1c" }
        ] }
        """);
        p.Write("R.tbsl", "Функция F(): Число Экспорт Возврат 1; КонецФункции");

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("зарезервировано за runtime"));
    }
}
