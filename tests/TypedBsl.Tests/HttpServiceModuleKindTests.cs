using TypedBsl.Cli;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.Compiler.Semantics.Query;
using TypedBsl.Compiler.Semantics.Types;
using Xunit;

/// <summary>
/// Вид модуля <c>http-service-module</c> — модуль HTTP-сервиса 1С
/// (<c>HTTPServices/&lt;Имя&gt;/Ext/Module.bsl</c>).
///
/// Контракт тот же, что у модуля менеджера: директивы не эмитятся, разрешён
/// только серверный контекст, неявной переменной <c>ЭтотОбъект</c> нет — в 1С
/// платформа вызывает экспортные функции-обработчики по URL, а не методы
/// объекта. Вид нужен, чтобы модуль лёг в раскладку выгрузки конфигурации по
/// своему объекту.
/// </summary>
public class HttpServiceModuleKindTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-http-service-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            File.WriteAllText(ManifestPath, manifest);
        }

        public void Write(string rel, string content)
        {
            var full = Path.Combine(Root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static ModuleAst Build(string source, string? moduleName = null)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return moduleName is null ? module : module with { ModuleName = moduleName };
    }

    // ───────────── вид модуля ─────────────

    [Fact]
    public void Kind_Name_Roundtrip()
    {
        Assert.True(ModuleKindExtensions.TryParse("http-service-module", out var kind));
        Assert.Equal(ModuleKind.HttpServiceModule, kind);
        Assert.Equal("http-service-module", kind.ToKindName());
        Assert.Contains("http-service-module", ModuleKindExtensions.ValidKindNames);
    }

    [Fact]
    public void Kind_Is_Server_Only_Without_Directives()
    {
        Assert.Equal(MethodContext.Server, ModuleKind.HttpServiceModule.DefaultContext());
        Assert.False(ModuleKind.HttpServiceModule.EmitsDirectives());
        Assert.True(ModuleKind.HttpServiceModule.IsContextAllowed(MethodContext.Server));
        Assert.False(ModuleKind.HttpServiceModule.IsContextAllowed(MethodContext.Client));
        Assert.False(ModuleKind.HttpServiceModule.IsContextAllowed(MethodContext.ServerNoContext));
    }

    [Fact]
    public void Single_File_Kind_Parses_From_Cli()
    {
        var parsed = ArgumentParser.Parse(new[] { "--module-type=http-service-module", "f.tbsl" });
        Assert.Equal(ModuleKind.HttpServiceModule, parsed.ModuleKind);
    }

    // ───────────── контексты ─────────────

    [Fact]
    public void Client_Directive_Is_Error()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Сервис.tbsl", "name": "МодульСервиса", "kind": "http-service-module",
              "config-path": "HTTPService.ЗдAPI" }
        ] }
        """);
        p.Write("Сервис.tbsl", """
        &НаКлиенте
        Процедура Клиент() КонецПроцедуры
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("недопустим в модуле HTTP-сервиса"));
    }

    // ───────────── вывод ─────────────

    [Fact]
    public void Project_Output_Path_Is_HttpService_Layout()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Сервис.tbsl", "name": "МодульСервиса", "kind": "http-service-module",
              "config-path": "HTTPService.ЗдAPI" }
        ] }
        """);
        p.Write("Сервис.tbsl", """
        Функция получитьПакет(Запрос) Экспорт
            Возврат Запрос;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        var module = Assert.Single(result.Modules);
        Assert.Equal("HTTPServices/ЗдAPI/Ext/Module.bsl", module.RelativePath);
        Assert.DoesNotContain("&НаСервере", module.Code);
    }

    // ───────────── нет неявного ЭтотОбъект ─────────────

    [Fact]
    public void ThisObject_Is_Not_Declared_In_HttpServiceModule()
    {
        // Модуль HTTP-сервиса не объявляет `ЭтотОбъект`: у вида нет ни объекта,
        // ни менеджера — платформа вызывает экспортные функции по URL.
        const string source = """
        Процедура Тест() Экспорт
            Х = ЭтотОбъект;
        КонецПроцедуры
        """;

        var provider = new TypeInfoProvider(
            Build(source, "МодульСервиса"),
            strict: false,
            moduleKind: ModuleKind.HttpServiceModule,
            objectModuleName: "ЗдAPI",
            objectKind: MetadataKind.ByKind("HTTPService"));

        var type = provider.GetTypeAtPosition(2, 8);
        Assert.IsType<UnknownType>(type);
    }
}
