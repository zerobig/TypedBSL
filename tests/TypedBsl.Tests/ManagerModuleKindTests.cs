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
/// P-16: вид модуля <c>manager-module</c> — модуль менеджера 1С
/// (<c>Catalogs/&lt;Имя&gt;/Ext/ManagerModule.bsl</c>).
///
/// Контракт: правила контекста те же, что у модуля объекта (директивы не
/// эмитятся, разрешён только серверный контекст), но неявной переменной
/// <c>ЭтотОбъект</c> нет — в 1С модуль менеджера её не объявляет. Экспортные
/// методы модуля менеджера вливаются в тип <c>&lt;Вид&gt;Менеджер.&lt;Имя&gt;</c>,
/// поэтому <c>Справочники.X.Метод()</c> типизируется (и проверяет аргументы)
/// из любого модуля проекта.
/// </summary>
public class ManagerModuleKindTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-manager-" + Guid.NewGuid().ToString("N"));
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
        Assert.True(ModuleKindExtensions.TryParse("manager-module", out var kind));
        Assert.Equal(ModuleKind.ManagerModule, kind);
        Assert.Equal("manager-module", kind.ToKindName());
        Assert.Contains("manager-module", ModuleKindExtensions.ValidKindNames);
    }

    [Fact]
    public void Kind_Is_Server_Only_Without_Directives()
    {
        Assert.Equal(MethodContext.Server, ModuleKind.ManagerModule.DefaultContext());
        Assert.False(ModuleKind.ManagerModule.EmitsDirectives());
        Assert.True(ModuleKind.ManagerModule.IsContextAllowed(MethodContext.Server));
        Assert.False(ModuleKind.ManagerModule.IsContextAllowed(MethodContext.Client));
        Assert.False(ModuleKind.ManagerModule.IsContextAllowed(MethodContext.ServerNoContext));
    }

    [Fact]
    public void Single_File_Kind_Parses_From_Cli()
    {
        var parsed = ArgumentParser.Parse(new[] { "--module-type=manager-module", "f.tbsl" });
        Assert.Equal(ModuleKind.ManagerModule, parsed.ModuleKind);
    }

    // ───────────── контексты ─────────────

    [Fact]
    public void Client_Directive_Is_Error()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Товары.tbsl", "name": "МодульТоваров", "kind": "manager-module",
              "config-path": "Catalog.Товары" }
        ] }
        """);
        p.Write("Товары.tbsl", """
        &НаКлиенте
        Процедура Клиент() КонецПроцедуры
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("недопустим в модуле менеджера справочника"));
    }

    [Fact]
    public void Server_Directive_Is_Allowed()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Товары.tbsl", "name": "МодульТоваров", "kind": "manager-module",
              "config-path": "Catalog.Товары" }
        ] }
        """);
        p.Write("Товары.tbsl", """
        &НаСервере
        Процедура Сервер() КонецПроцедуры
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("недопустим"));
    }

    // ───────────── вывод ─────────────

    [Fact]
    public void Project_Output_Path_Is_ManagerModule_Layout()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Товары.tbsl", "name": "МодульТоваров", "kind": "manager-module",
              "config-path": "Catalog.Товары" }
        ] }
        """);
        p.Write("Товары.tbsl", """
        Функция Версия(): Строка Экспорт
            Возврат "1.0";
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        var module = Assert.Single(result.Modules);
        Assert.Equal("Catalogs/Товары/Ext/ManagerModule.bsl", module.RelativePath);
    }

    [Fact]
    public void Codegen_Emits_No_Directives()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Товары.tbsl", "name": "МодульТоваров", "kind": "manager-module",
              "config-path": "Catalog.Товары" }
        ] }
        """);
        p.Write("Товары.tbsl", """
        Функция Версия(): Строка Экспорт
            Возврат "1.0";
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        var code = Assert.Single(result.Modules).Code;

        Assert.DoesNotContain("&НаСервере", code);
        Assert.DoesNotContain("&НаКлиенте", code);
    }

    // ───────────── нет неявного ЭтотОбъект ─────────────

    [Fact]
    public void ThisObject_Is_Not_Declared_In_ManagerModule()
    {
        // Модуль менеджера не объявляет `ЭтотОбъект`: в platform-types.json у
        // `<Вид>Менеджер` такого свойства нет, поэтому типизированной переменной
        // модуля `ЭтотОбъект` не становится.
        const string source = """
        Процедура Тест() Экспорт
            Х = ЭтотОбъект;
        КонецПроцедуры
        """;

        var provider = new TypeInfoProvider(
            Build(source, "МодульТоваров"),
            strict: false,
            moduleKind: ModuleKind.ManagerModule,
            objectModuleName: "Товары",
            objectKind: MetadataKind.ByKind("Catalog"));

        var type = provider.GetTypeAtPosition(2, 8);
        Assert.IsType<UnknownType>(type);
    }

    [Fact]
    public void ThisObject_Is_Typed_In_ObjectModule_Of_Same_Catalog()
    {
        // Контраст к предыдущему тесту: тот же справочник, тот же `ЭтотОбъект`,
        // но вид модуля — `object-module` → переменная типизируется как
        // `СправочникОбъект.Товары`.
        const string source = """
        Процедура Тест() Экспорт
            Х = ЭтотОбъект;
        КонецПроцедуры
        """;

        var provider = new TypeInfoProvider(
            Build(source, "МодульОбъектаТоваров"),
            strict: false,
            moduleKind: ModuleKind.ObjectModule,
            objectModuleName: "Товары",
            objectKind: MetadataKind.ByKind("Catalog"));

        var type = Assert.IsType<PlatformType>(provider.GetTypeAtPosition(2, 8));
        Assert.Equal("СправочникОбъект.Товары", type.Name);
    }

    // ───────────── методы модуля менеджера + метаданные ─────────────

    private const string MetadataConfigXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <Configuration uuid="00000000-0000-0000-0000-000000000000">
                <Properties><Name>Test</Name></Properties>
                <ChildObjects/>
            </Configuration>
        </MetaDataObject>
        """;

    private const string MetadataCatalogXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                        xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
            <Catalog uuid="11111111-1111-1111-1111-111111111111">
                <Properties><Name>Товары</Name></Properties>
                <ChildObjects>
                    <Attribute uuid="22222222-2222-2222-2222-222222222222">
                        <Properties>
                            <Name>Артикул</Name>
                            <Type><v8:Type>xs:string</v8:Type></Type>
                        </Properties>
                    </Attribute>
                </ChildObjects>
            </Catalog>
        </MetaDataObject>
        """;

    private const string ManagerModuleSource = """
        Функция ЦенаСНДС(Цена: Число): Число Экспорт
            Возврат Цена * 1.2;
        КонецФункции

        Процедура Служебная()
        КонецПроцедуры
        """;

    /// <summary>
    /// Проект из манифеста: справочник <c>Товары</c> (модуль менеджера, метаданные
    /// из папки <c>md</c>) и серверный модуль <c>Фасад</c> — его потребитель.
    /// </summary>
    private static TempProject CreateGoodsProject(string facade)
    {
        var p = new TempProject("""
        { "version": 1, "name": "goods", "metadata": "md", "modules": [
            { "file": "Товары.tbsl", "name": "МодульТоваров", "kind": "manager-module",
              "config-path": "Catalog.Товары" },
            { "file": "Фасад.tbsl", "name": "Фасад", "kind": "server-common" }
        ] }
        """);
        p.Write("Товары.tbsl", ManagerModuleSource);
        p.Write("Фасад.tbsl", facade);
        p.Write("md/Configuration.xml", MetadataConfigXml);
        p.Write("md/Catalogs/Товары.xml", MetadataCatalogXml);
        return p;
    }

    [Fact]
    public void Project_Metadata_Exported_ManagerModule_Method_Is_Callable_From_Outside()
    {
        using var p = CreateGoodsProject("""
        Функция Цена(Цена: Число): Число
            Возврат Справочники.Товары.ЦенаСНДС(Цена);
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("не имеет метода"));
    }

    [Fact]
    public void Project_Metadata_ManagerModule_Method_Arguments_Are_TypeChecked()
    {
        // Сигнатура метода менеджера берётся из аннотаций модуля менеджера:
        // без слияния методов `Справочники.Товары.ЦенаСНДС("дорого")` не проверился бы
        // (у типа менеджера HasUnknownFields: true).
        using var p = CreateGoodsProject("""
        Процедура Тест()
            Х = Справочники.Товары.ЦенаСНДС("дорого");
        КонецПроцедуры
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("Аргумент 1: ожидается"));
    }

    [Fact]
    public void Project_Metadata_ManagerModule_Method_Return_Type_Is_Known()
    {
        using var p = CreateGoodsProject("""
        Функция Цена(Цена: Число): Число
            Возврат Справочники.Товары.ЦенаСНДС(Цена);
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        // Возврат метода менеджера — Число, а не Unknown: иначе strict ругался бы
        // на несовпадение типов возврата.
        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Project_Manager_And_Object_Module_Of_Same_Catalog_Do_Not_Collide()
    {
        // У одного проекта могут быть оба модуля справочника: `object-module`
        // (`СправочникОбъект.Товары`) и `manager-module` (`СправочникМенеджер.Товары`).
        // Методы первого в тип менеджера не попадают, второго — в тип объекта.
        using var p = new TempProject("""
        { "version": 1, "name": "goods", "metadata": "md", "modules": [
            { "file": "Товары.tbsl", "name": "МодульТоваров", "kind": "manager-module",
              "config-path": "Catalog.Товары" },
            { "file": "ТоварыОбъект.tbsl", "name": "МодульОбъектаТоваров", "kind": "object-module",
              "config-path": "Catalog.Товары" },
            { "file": "Фасад.tbsl", "name": "Фасад", "kind": "server-common" }
        ] }
        """);
        p.Write("Товары.tbsl", ManagerModuleSource);
        p.Write("ТоварыОбъект.tbsl", """
        Процедура ПередЗаписью(Отказ: Булево) Экспорт
        КонецПроцедуры
        """);
        p.Write("Фасад.tbsl", """
        Функция Цена(Цена: Число): Число
            Возврат Справочники.Товары.ЦенаСНДС(Цена);
        КонецФункции

        Процедура Записать()
            Объект = Справочники.Товары.СоздатьЭлемент();
            Объект.ПередЗаписью(Ложь);
        КонецПроцедуры
        """);
        p.Write("md/Configuration.xml", MetadataConfigXml);
        p.Write("md/Catalogs/Товары.xml", MetadataCatalogXml);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
    }

    [Fact]
    public void ManagerModule_Without_ConfigPath_Warns()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Товары.tbsl", "name": "МодульТоваров", "kind": "manager-module" }
        ] }
        """);
        p.Write("Товары.tbsl", """
        Функция ЦенаСНДС(Цена: Число): Число
            Возврат Цена * 1.2;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("Модуль менеджера") &&
            d.Message.Contains("Catalog.Товары"));
    }
}

