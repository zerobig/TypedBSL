using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// P-1: в редакторе модуль объекта обработки анализируется тем же видом модуля
/// и с тем же именем объекта, что и при компиляции — неявный <c>ЭтотОбъект</c>
/// типизируется как <c>ОбработкаОбъект.&lt;Имя&gt;</c> (имя — из
/// <c>config-path</c> манифеста).
/// </summary>
public class ObjectModuleHoverTests
{
    private const string Source = """
    Процедура Тест() Экспорт
        Х = ЭтотОбъект;
    КонецПроцедуры
    """;

    private sealed class Project : IDisposable
    {
        public string Dir { get; }
        public string ModulePath { get; }

        public Project()
        {
            Dir = Path.Combine(Path.GetTempPath(), "ls_objmod_" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Dir);
            File.WriteAllText(Path.Combine(Dir, "typedbsl.json"), """
            { "version": 1, "modules": [
                { "file": "Зод.tbsl", "name": "МодульЗод", "kind": "object-module",
                  "config-path": "DataProcessor.Зод" }
            ] }
            """);
            ModulePath = Path.GetFullPath(Path.Combine(Dir, "Зод.tbsl"));
            File.WriteAllText(ModulePath, Source);
        }

        public void Dispose()
        {
            try { Directory.Delete(Dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Hover_On_ThisObject_Shows_DataProcessor_Object_Type()
    {
        using var project = new Project();
        var h = new LspTestHarness(uri: new Uri(project.ModulePath));
        h.Open(Source);

        // «ЭтотОбъект» — LSP line 1, col 8.
        var hover = await h.HoverAtAsync(1, 8);

        Assert.NotNull(hover);
        Assert.Contains("ОбработкаОбъект.Зод", hover!.Contents.MarkupContent?.Value ?? "");
    }
}
