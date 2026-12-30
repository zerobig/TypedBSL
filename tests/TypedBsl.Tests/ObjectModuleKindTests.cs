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
/// P-1: вид модуля <c>object-module</c> — модуль объекта обработки 1С.
///
/// Контракт: директивы не эмитятся, разрешён только серверный контекст,
/// неявная переменная <c>ЭтотОбъект</c> имеет тип <c>ОбработкаОбъект.&lt;Имя&gt;</c>,
/// вывод в <c>--out-dir</c> идёт в <c>DataProcessors/&lt;Имя&gt;/Ext/ObjectModule.bsl</c>,
/// лямбды — локальный диспетчер (runtime-модуль проекта не нужен).
/// </summary>
public class ObjectModuleKindTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-object-" + Guid.NewGuid().ToString("N"));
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

    private static IReadOnlyList<Diagnostic> Run(
        string source, ModuleKind moduleKind, string? moduleName = null)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        if (moduleName is not null) module = module with { ModuleName = moduleName };
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true, moduleKind: moduleKind)
            .Diagnostics;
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
        Assert.True(ModuleKindExtensions.TryParse("object-module", out var kind));
        Assert.Equal(ModuleKind.ObjectModule, kind);
        Assert.Equal("object-module", kind.ToKindName());
        Assert.Contains("object-module", ModuleKindExtensions.ValidKindNames);
    }

    [Fact]
    public void Kind_Is_Server_Only_Without_Directives()
    {
        Assert.Equal(MethodContext.Server, ModuleKind.ObjectModule.DefaultContext());
        Assert.False(ModuleKind.ObjectModule.EmitsDirectives());
        Assert.True(ModuleKind.ObjectModule.IsContextAllowed(MethodContext.Server));
        Assert.False(ModuleKind.ObjectModule.IsContextAllowed(MethodContext.Client));
        Assert.False(ModuleKind.ObjectModule.IsContextAllowed(MethodContext.ServerNoContext));
    }

    // ───────────── контексты ─────────────

    [Fact]
    public void Client_Directive_Is_Error()
    {
        var diags = Run("""
        &НаКлиенте
        Процедура Клиент() КонецПроцедуры
        """, ModuleKind.ObjectModule);

        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("недопустим в модуле объекта обработки"));
    }

    [Fact]
    public void Server_Directive_Is_Allowed()
    {
        var diags = Run("""
        &НаСервере
        Процедура Сервер() КонецПроцедуры
        """, ModuleKind.ObjectModule);

        Assert.DoesNotContain(diags, d => d.Message.Contains("недопустим"));
    }

    // ───────────── ЭтотОбъект ─────────────

    [Fact]
    public void ThisObject_Is_Typed_As_DataProcessorObject()
    {
        const string source = """
        Процедура Тест() Экспорт
            Х = ЭтотОбъект;
        КонецПроцедуры
        """;

        var provider = new TypeInfoProvider(
            Build(source, "Зод"),
            strict: true,
            moduleKind: ModuleKind.ObjectModule,
            objectModuleName: "Зод");

        Assert.Empty(provider.Diagnostics);
        var type = provider.GetTypeAtPosition(2, 8);
        var platform = Assert.IsType<PlatformType>(type);
        Assert.Equal("ОбработкаОбъект.Зод", platform.Name);
    }

    [Fact]
    public void ThisObject_Platform_Members_Are_Typed()
    {
        var diags = Run("""
        Функция МетаданныеОбъекта() Экспорт
            Возврат ЭтотОбъект.Метаданные();
        КонецФункции
        """, ModuleKind.ObjectModule, moduleName: "Зод");

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(diags, d => d.Message.Contains("ЭтотОбъект"));
    }

    [Fact]
    public void ThisObject_Module_Methods_And_Attributes_Do_Not_Error()
    {
        // Методы самого модуля и реквизиты обработки платформе известны только
        // в 1С: HasUnknownFields → Unknown без диагностики.
        var diags = Run("""
        Процедура Служебная() КонецПроцедуры

        Процедура Тест() Экспорт
            ЭтотОбъект.Служебная();
            Х = ЭтотОбъект.МойРеквизит;
            ЭтотОбъект.МойРеквизит = Х;
        КонецПроцедуры
        """, ModuleKind.ObjectModule, moduleName: "Зод");

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.DoesNotContain(diags, d => d.Message.Contains("ОбработкаОбъект.Зод"));
    }

    [Fact]
    public void ThisObject_Is_Not_Declared_In_Other_Kinds()
    {
        // Вне модуля объекта «ЭтотОбъект» — платформенный глобал без типа:
        // типизированной переменной модуля он не становится.
        const string source = """
        Процедура Тест() Экспорт
            Х = ЭтотОбъект;
        КонецПроцедуры
        """;

        var provider = new TypeInfoProvider(
            Build(source, "Зод"), strict: true, moduleKind: ModuleKind.ServerCommon);

        var type = provider.GetTypeAtPosition(2, 8);
        Assert.False(
            type is PlatformType pt && pt.Name.StartsWith("ОбработкаОбъект", StringComparison.Ordinal),
            $"ЭтотОбъект не должен типизироваться в {type}");
    }

    // ───────────── манифест и вывод ─────────────

    [Fact]
    public void Project_Output_Path_Is_DataProcessors_Layout()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Зод.tbsl", "name": "Зод", "kind": "object-module" }
        ] }
        """);
        p.Write("Зод.tbsl", """
        Функция Версия(): Строка Экспорт
            Возврат "1.0";
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        var module = Assert.Single(result.Modules);
        Assert.Equal("DataProcessors/Зод/Ext/ObjectModule.bsl", module.RelativePath);
    }

    [Fact]
    public void Project_Output_Path_Takes_Object_Name_From_ConfigPath()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Модуль.tbsl", "name": "МодульОбработки", "kind": "object-module",
              "config-path": "Обработка.Зод" }
        ] }
        """);
        p.Write("Модуль.tbsl", """
        Функция Версия(): Строка Экспорт
            Возврат "1.0";
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        var module = Assert.Single(result.Modules);
        Assert.Equal("DataProcessors/Зод/Ext/ObjectModule.bsl", module.RelativePath);
    }

    [Fact]
    public void Project_Semantics_See_ThisObject_With_ConfigPath_Name()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Модуль.tbsl", "name": "МодульОбработки", "kind": "object-module",
              "config-path": "DataProcessor.Зод" }
        ] }
        """);
        p.Write("Модуль.tbsl", """
        Функция МетаданныеОбъекта() Экспорт
            Возврат ЭтотОбъект.Метаданные();
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("ЭтотОбъект"));
    }

    [Fact]
    public void Codegen_Emits_No_Directives()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Зод.tbsl", "name": "Зод", "kind": "object-module" }
        ] }
        """);
        p.Write("Зод.tbsl", """
        Функция Версия(): Строка Экспорт
            Возврат "1.0";
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        var code = Assert.Single(result.Modules).Code;
        Assert.DoesNotContain("&НаСервере", code);
        Assert.DoesNotContain("&НаКлиенте", code);
    }

    [Fact]
    public void Lambdas_Use_Local_Dispatcher_Without_Runtime_Module()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Зод.tbsl", "name": "Зод", "kind": "object-module" }
        ] }
        """);
        p.Write("Зод.tbsl", """
        Функция Тест(): Число Экспорт
            Ф = Значение => Значение * 2;
            Возврат Ф(5);
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        // Runtime-модуль проекту не нужен: у модуля объекта локальный диспетчер.
        var module = Assert.Single(result.Modules);
        Assert.Equal(ModuleKind.ObjectModule, module.Kind);
        Assert.Contains("__typedbsl_invoke_1", module.Code);
        Assert.DoesNotContain("__typedbsl_runtime_server", module.Code);
    }

    [Fact]
    public void Control_Comment_Sets_Object_Module_Kind()
    {
        var source = """
        // typedbsl --module-type=object-module --module-name=Зод

        Процедура Тест() Экспорт
            Х = ЭтотОбъект;
        КонецПроцедуры
        """;

        var result = CompilationPipeline.CreateDefault()
            .Run(Build(source), isStrict: true, sourceText: source);

        Assert.Equal(ModuleKind.ObjectModule, result.ModuleKind);
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("ЭтотОбъект"));
    }

    [Fact]
    public void Single_File_Kind_Parses_From_Cli()
    {
        var parsed = ArgumentParser.Parse(new[] { "--module-type=object-module", "f.tbsl" });
        Assert.Equal(ModuleKind.ObjectModule, parsed.ModuleKind);
    }

    // ───────────── методы модуля объекта + метаданные (P-1 / P2-12) ─────────────
    //
    // С обогащением метаданными (HasUnknownFields = false) методы объекта,
    // объявленные в модуле объекта (`object-module`, `Экспорт`), должны
    // резолвиться: `Обработки.X.Создать().Инициализировать()` и
    // `ЭтотОбъект.Инициализировать()` — не ошибка, а опечатка — ошибка.

    private const string MetadataConfigXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <Configuration uuid="00000000-0000-0000-0000-000000000000">
                <Properties><Name>Zod</Name></Properties>
                <ChildObjects/>
            </Configuration>
        </MetaDataObject>
        """;

    private const string MetadataDataProcessorXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <DataProcessor uuid="11111111-2222-3333-4444-555555555555">
                <Properties><Name>Zod_Схема</Name></Properties>
                <ChildObjects>
                    <Attribute uuid="11111111-0000-0000-0000-000000000001">
                        <Properties>
                            <Name>Источник</Name>
                            <Type><v8:Type>xs:string</v8:Type></Type>
                        </Properties>
                    </Attribute>
                </ChildObjects>
            </DataProcessor>
        </MetaDataObject>
        """;

    private const string ZodObjectModule = """
        Перем Состояние: Строка;

        Процедура Инициализировать(ТипСхемы: Строка, Ошибка: Любое = Неопределено, Приведение: Булево = Ложь) Экспорт
            Состояние = ТипСхемы;
        КонецПроцедуры

        Процедура Служебная()
        КонецПроцедуры
        """;

    /// <summary>
    /// Проект из манифеста: обработка <c>Zod_Схема</c> (модуль объекта, метаданные
    /// из папки <c>md</c>) и серверный модуль <c>Zod</c> — его фасад.
    /// </summary>
    private static TempProject CreateZodProject(string objectModule, string facade)
    {
        var p = new TempProject("""
        { "version": 1, "name": "zod", "metadata": "md", "modules": [
            { "file": "Zod_Схема.tbsl", "name": "Zod_Схема", "kind": "object-module",
              "config-path": "DataProcessor.Zod_Схема" },
            { "file": "Zod.tbsl", "name": "Zod", "kind": "server-common" }
        ] }
        """);
        p.Write("Zod_Схема.tbsl", objectModule);
        p.Write("Zod.tbsl", facade);
        p.Write("md/Configuration.xml", MetadataConfigXml);
        p.Write("md/DataProcessors/Zod_Схема.xml", MetadataDataProcessorXml);
        return p;
    }

    [Fact]
    public void Project_Metadata_Exported_ObjectModule_Method_Is_Callable_From_Facade()
    {
        // `Обработки.Zod_Схема.Создать()` → ОбработкаОбъект.Zod_Схема: реквизиты
        // из XML, а `Инициализировать` — Экспорт-метод модуля объекта.
        using var p = CreateZodProject(ZodObjectModule, """
        Функция СоздатьСхему(ТипСхемы: Строка): ОбработкаОбъект.Zod_Схема
            Схема = Обработки.Zod_Схема.Создать();
            Схема.Инициализировать(ТипСхемы);
            Возврат Схема;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
    }

    [Fact]
    public void Project_Metadata_Exported_ObjectModule_Method_Is_Callable_Via_ThisObject()
    {
        using var p = CreateZodProject(ZodObjectModule + """


            Процедура Тест() Экспорт
                ЭтотОбъект.Инициализировать("Строка");
                Х = ЭтотОбъект.Источник;
            КонецПроцедуры
            """, "Функция Ф(): Число\n    Возврат 1;\nКонецФункции");

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
    }

    [Fact]
    public void Project_Metadata_Unknown_ObjectModule_Method_Is_Error()
    {
        // Реквизиты и методы объекта теперь известны полностью → опечатка в имени
        // метода даёт ошибку (а не Unknown, как без метаданных).
        using var p = CreateZodProject(ZodObjectModule, """
        Процедура Тест()
            Схема = Обработки.Zod_Схема.Создать();
            Схема.НетТакогоМетода();
        КонецПроцедуры
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("не имеет метода")
            && d.Message.Contains("НетТакогоМетода"));
    }

    [Fact]
    public void Project_Metadata_NonExported_ObjectModule_Method_Is_Not_Callable()
    {
        // Без Экспорт процедура модуля объекта методом объекта 1С не становится.
        using var p = CreateZodProject(ZodObjectModule, """
        Процедура Тест()
            Схема = Обработки.Zod_Схема.Создать();
            Схема.Служебная();
        КонецПроцедуры
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Служебная"));
    }

    [Fact]
    public void Project_Metadata_ObjectModule_Method_Arguments_Are_TypeChecked()
    {
        // Сигнатура метода объекта берётся из аннотаций модуля объекта.
        using var p = CreateZodProject(ZodObjectModule, """
        Процедура Тест()
            Схема = Обработки.Zod_Схема.Создать();
            Схема.Инициализировать(42);
        КонецПроцедуры
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("Аргумент 1: ожидается"));
    }

    // ───────────── P-15: вид объекта из config-path ─────────────
    //
    // Модуль объекта — не только у обработки: вид берётся из первого сегмента
    // config-path (`Document.Заказ` → ДокументОбъект.Заказ), а путь вывода —
    // из папки вида (`Documents/Заказ/Ext/ObjectModule.bsl`).

    [Fact]
    public void Project_Output_Path_Uses_Kind_From_ConfigPath()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Модуль.tbsl", "name": "МодульЗаказа", "kind": "object-module",
              "config-path": "Document.Заказ" }
        ] }
        """);
        p.Write("Модуль.tbsl", """
        Функция Версия(): Строка Экспорт
            Возврат "1.0";
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        var module = Assert.Single(result.Modules);
        Assert.Equal("Documents/Заказ/Ext/ObjectModule.bsl", module.RelativePath);
    }

    [Fact]
    public void Project_Output_Path_Uses_Russian_Kind_Segment()
    {
        // Первый сегмент config-path принимается и по-русски (как в 1С).
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Модуль.tbsl", "name": "МодульОтчета", "kind": "object-module",
              "config-path": "Отчет.Продажи" }
        ] }
        """);
        p.Write("Модуль.tbsl", """
        Функция Версия(): Строка Экспорт
            Возврат "1.0";
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.Equal("Reports/Продажи/Ext/ObjectModule.bsl",
            Assert.Single(result.Modules).RelativePath);
    }

    [Fact]
    public void ThisObject_Is_Typed_As_DocumentObject_By_Kind()
    {
        const string source = """
        Процедура Тест()
            Х = ЭтотОбъект;
        КонецПроцедуры
        """;

        var provider = new TypeInfoProvider(
            Build(source, "МодульЗаказа"),
            strict: true,
            moduleKind: ModuleKind.ObjectModule,
            objectModuleName: "Заказ",
            objectKind: MetadataKind.ByKind("Document"));

        Assert.Empty(provider.Diagnostics);
        var platform = Assert.IsType<PlatformType>(provider.GetTypeAtPosition(2, 8));
        Assert.Equal("ДокументОбъект.Заказ", platform.Name);
    }

    [Fact]
    public void Project_Client_Directive_Message_Names_Metadata_Kind()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Модуль.tbsl", "name": "МодульЗаказа", "kind": "object-module",
              "config-path": "Document.Заказ" }
        ] }
        """);
        p.Write("Модуль.tbsl", """
        &НаКлиенте
        Процедура Клиент() КонецПроцедуры
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("недопустим в модуле объекта документа"));
    }
}


