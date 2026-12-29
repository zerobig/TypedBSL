using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.LanguageServer;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// P-1/P2-12: методы объекта, объявленные в модуле объекта проекта
/// (<c>object-module</c>, <c>Экспорт</c>), видны в редакторе на
/// <c>ОбработкаОбъект.X</c> — в completion и signature help. Метаданные
/// обогащают тип реквизитами (<c>HasUnknownFields = false</c>), поэтому методы
/// модуля обязаны быть в типе: иначе <c>Обработки.X.Создать().Метод()</c> —
/// ложная ошибка «не имеет метода».
/// </summary>
public class ObjectModuleMetadataTests
{
    private const string ConfigXml = """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <Configuration uuid="00000000-0000-0000-0000-000000000000">
                <Properties><Name>Zod</Name></Properties>
                <ChildObjects/>
            </Configuration>
        </MetaDataObject>
        """;

    private const string DataProcessorXml = """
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

    private const string ObjectModuleSource = """
        Перем Состояние: Строка;

        Процедура Инициализировать(ТипСхемы: Строка, Ошибка: Любое = Неопределено, Приведение: Булево = Ложь) Экспорт
            Состояние = ТипСхемы;
        КонецПроцедуры
        """;

    /// <summary>Проект: обработка <c>Zod_Схема</c> (модуль объекта + метаданные)
    /// и открываемый модуль-фасад <c>Zod</c>.</summary>
    private sealed class Project : IDisposable
    {
        public string Dir { get; }
        public string ModulePath { get; }
        public string ObjectModulePath { get; }
        public string Source { get; }

        public Project(string source)
        {
            Dir = Path.Combine(Path.GetTempPath(), "ls_objmeta_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(Dir, "md", "DataProcessors"));
            File.WriteAllText(Path.Combine(Dir, "typedbsl.json"), """
            { "version": 1, "name": "zod", "metadata": "md", "modules": [
                { "file": "Zod_Схема.tbsl", "name": "Zod_Схема", "kind": "object-module",
                  "config-path": "DataProcessor.Zod_Схема" },
                { "file": "Zod.tbsl", "name": "Zod", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(Dir, "md", "Configuration.xml"), ConfigXml);
            File.WriteAllText(
                Path.Combine(Dir, "md", "DataProcessors", "Zod_Схема.xml"), DataProcessorXml);
            File.WriteAllText(Path.Combine(Dir, "Zod_Схема.tbsl"), ObjectModuleSource);
            ObjectModulePath = Path.GetFullPath(Path.Combine(Dir, "Zod_Схема.tbsl"));
            Source = source;
            ModulePath = Path.GetFullPath(Path.Combine(Dir, "Zod.tbsl"));
            File.WriteAllText(ModulePath, source);
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Completion_Lists_Exported_ObjectModule_Method()
    {
        using var project = new Project("""
        Функция Ф(ТипСхемы: Строка): ОбработкаОбъект.Zod_Схема
            Схема = Обработки.Zod_Схема.Создать();
            Схема.
            Возврат Схема;
        КонецФункции
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source);

        // "    Схема." — .(9), курсор после точки (LSP 2, 10).
        var list = await h.CompletionAtAsync(2, 10);
        var labels = list.Items?.Select(i => i.Label).ToList() ?? new List<string>();

        Assert.Contains("Инициализировать", labels);
        // Реквизит из метаданных — на том же типе.
        Assert.Contains("Источник", labels);
    }

    [Fact]
    public async Task Signature_Help_Shows_ObjectModule_Method_Params()
    {
        using var project = new Project("""
        Процедура Тест()
            Схема = Обработки.Zod_Схема.Создать();
            Схема.Инициализировать()
        КонецПроцедуры
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source);

        // "    Схема.Инициализировать(" — "(" на 25, курсор внутри скобок (LSP 2, 26).
        var sig = await h.SignatureHelpAtAsync(2, 26);

        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("Инициализировать", signature!.Label);
        Assert.Contains("ТипСхемы: Строка", signature.Label);
        Assert.Contains("Ошибка: Любое", signature.Label);
        Assert.Contains("Приведение: Булево", signature.Label);
    }

    [Fact]
    public async Task Diagnostics_Are_Empty_For_Exported_ObjectModule_Method_Call()
    {
        using var project = new Project("""
        Функция СоздатьСхему(ТипСхемы: Строка): ОбработкаОбъект.Zod_Схема
            Схема = Обработки.Zod_Схема.Создать();
            Схема.Инициализировать(ТипСхемы);
            Возврат Схема;
        КонецФункции
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        var doc = h.Open(project.Source);

        var provider = h.Cache.GetOrCreate(h.Uri, doc, h.Loader.GetProject(h.Uri));
        var diagnostics = DiagnosticsHandler.MergeDiagnostics(doc, provider);

        Assert.DoesNotContain(diagnostics, d => d.Message.Contains("не имеет метода"));
    }

    private static IReadOnlyList<Location> Locations(LocationOrLocationLinks? links)
        => links is null
            ? Array.Empty<Location>()
            : links.Where(l => l.IsLocation).Select(l => l.Location!).ToList();

    [Fact]
    public async Task Definition_On_ObjectModule_Method_Jumps_To_ObjectModule_File()
    {
        using var project = new Project("""
        Процедура Тест()
            Схема = Обработки.Zod_Схема.Создать();
            Схема.Инициализировать();
        КонецПроцедуры
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source);

        // «Инициализировать» в `Схема.Инициализировать()` — LSP 2, 12.
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(2, 12)));

        Assert.Equal(project.ObjectModulePath, location.Uri.ToUri().LocalPath);
        Assert.Equal(2, location.Range.Start.Line);
        Assert.Equal(10, location.Range.Start.Character);
    }

    [Fact]
    public async Task Definition_On_Chained_Create_Method_Jumps_To_ObjectModule_File()
    {
        using var project = new Project("""
        Функция Ф()
            Обработки.Zod_Схема.Создать().Инициализировать();
        КонецФункции
        """);
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(project.Source, moduleName: "Zod");

        // «Инициализировать» в `Обработки.Zod_Схема.Создать().Инициализировать()` — LSP 1, 36.
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(1, 36)));

        Assert.Equal(project.ObjectModulePath, location.Uri.ToUri().LocalPath);
        Assert.Equal(2, location.Range.Start.Line);
        Assert.Equal(10, location.Range.Start.Character);
    }

    [Fact]
    public async Task Definition_On_ThisObject_Method_Inside_ObjectModule_Jumps_To_Declaration()
    {
        const string source = """
        Процедура Инициализировать(ТипСхемы: Строка) Экспорт
        КонецПроцедуры

        Процедура Тест() Экспорт
            ЭтотОбъект.Инициализировать("");
        КонецПроцедуры
        """;
        using var project = new Project(source);
        var h = new LspTestHarness(uri: new Uri(project.ObjectModulePath));
        // Имя модуля — как его задаёт TextDocumentSyncHandler (ProjectLoader.GetModuleName):
        // иначе навигация сочтёт открытый модуль чужим и возьмёт его AST с диска.
        h.Open(source, moduleName: "Zod_Схема");

        // «Инициализировать» в `ЭтотОбъект.Инициализировать("")` — LSP 4, 17.
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(4, 17)));

        Assert.Equal(project.ObjectModulePath, location.Uri.ToUri().LocalPath);
        Assert.Equal(0, location.Range.Start.Line);
        Assert.Equal(10, location.Range.Start.Character);
    }

    [Fact]
    public async Task Completion_Via_ThisObject_Lists_ObjectModule_Methods_And_Attributes()
    {
        // `ЭтотОбъект` в модуле объекта типизирован тем же `ОбработкаОбъект.Zod_Схема`,
        // что и `Обработки.Zod_Схема.Создать()`: с реквизитами из метаданных и
        // методами модуля объекта. Раньше переменная объявлялась «сырым»
        // PlatformType — без обогащения, и после `ЭтотОбъект.` было пусто.
        const string memberLine = "    ЭтотОбъект.";
        using var project = new Project("");
        var h = new LspTestHarness(uri: new Uri(project.ObjectModulePath));
        h.Open(
            $"Процедура Тест() Экспорт\n{memberLine}\nКонецПроцедуры\n",
            moduleName: "Zod_Схема");

        var list = await h.CompletionAtAsync(1, memberLine.Length);
        var labels = list.Items?.Select(i => i.Label).ToList() ?? new List<string>();

        Assert.Contains("Инициализировать", labels);
        Assert.Contains("Источник", labels);
    }

    [Fact]
    public async Task Signature_Help_Via_ThisObject_In_ObjectModule()
    {
        const string callLine = "    ЭтотОбъект.Инициализировать(";
        using var project = new Project("");
        var h = new LspTestHarness(uri: new Uri(project.ObjectModulePath));
        h.Open(
            $"Процедура Тест() Экспорт\n{callLine})\nКонецПроцедуры\n",
            moduleName: "Zod_Схема");

        var sig = await h.SignatureHelpAtAsync(1, callLine.Length);

        Assert.NotNull(sig);
        var signature = sig!.Signatures?.First();
        Assert.NotNull(signature);
        Assert.Contains("Инициализировать", signature!.Label);
        Assert.Contains("ТипСхемы: Строка", signature.Label);
    }

    [Fact]
    public async Task Signature_Help_Via_ThisObject_In_ObjectModule_Unclosed_Paren()
    {
        // Тот же набор, но без закрывающей скобки (см.
        // SignatureHelpHandler.RepairedSignature).
        const string callLine = "    ЭтотОбъект.Инициализировать(";
        using var project = new Project("");
        var h = new LspTestHarness(uri: new Uri(project.ObjectModulePath));
        h.Open(
            $"Процедура Тест() Экспорт\n{callLine}\nКонецПроцедуры\n",
            moduleName: "Zod_Схема");

        var sig = await h.SignatureHelpAtAsync(1, callLine.Length);

        Assert.NotNull(sig);
        Assert.Contains("Инициализировать", sig!.Signatures!.First().Label);
    }

    // P2-7g: после `Процедура` в модуле объекта — имена событий типа из справки
    // 1С (`platform-types.json → events`): у `ОбработкаОбъект` это
    // `ОбработкаПроверкиЗаполнения`.
    [Fact]
    public async Task Completion_After_Procedure_Keyword_Lists_Object_Events()
    {
        const string declLine = "Процедура О";
        using var project = new Project("");
        var h = new LspTestHarness(uri: new Uri(project.ObjectModulePath));
        h.Open($"{declLine}\nКонецПроцедуры\n", moduleName: "Zod_Схема");

        var list = await h.CompletionAtAsync(0, declLine.Length);
        var labels = list.Items?.Select(i => i.Label).ToList() ?? new List<string>();

        Assert.Contains("ОбработкаПроверкиЗаполнения", labels);
    }
}
