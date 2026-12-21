using TypedBsl.Compiler;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// P3-19: замеры времени по этапам (<see cref="PipelineTimings"/>) и их сборка
/// конвейерами. Сами миллисекунды здесь не проверяются (они плавают) — важно,
/// что этапы вообще появляются в замерах: иначе <c>--timings</c> молча покажет
/// пустую таблицу и «непонятно, на каком этапе» останется неотвеченным.
/// </summary>
public class PipelineTimingsTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-timings-" + Guid.NewGuid().ToString("N"));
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

    [Fact]
    public void Add_Merges_Same_Names()
    {
        var timings = new PipelineTimings();
        timings.Add("Разбор", 10);
        timings.Add("Разбор", 5);
        timings.Add("AST", 7);

        Assert.Equal(2, timings.Stages.Count);
        var parse = timings.Stages.Single(s => s.Name == "Разбор");
        Assert.Equal(15, parse.Milliseconds);
        Assert.Equal(2, parse.Count);
        Assert.Equal(22, timings.TotalMs);
    }

    [Fact]
    public void Measure_Records_Stage_Even_When_Action_Throws()
    {
        var timings = new PipelineTimings();

        Assert.Throws<InvalidOperationException>(
            () => timings.Measure<int>("Бум", () => throw new InvalidOperationException()));

        Assert.Equal("Бум", Assert.Single(timings.Stages).Name);
    }

    [Fact]
    public void Format_Shows_Stages_Count_And_Total()
    {
        var timings = new PipelineTimings();
        timings.Add("Разбор", 120);
        timings.Add("Semantic Analyze", 30);
        timings.Add("Semantic Analyze", 20);

        var text = timings.Format("Время по этапам:");

        Assert.Contains("Время по этапам:", text);
        Assert.Contains("Разбор", text);
        Assert.Contains("120", text);
        Assert.Contains("Semantic Analyze", text);
        Assert.Contains("50", text);
        Assert.Contains("x2", text);
        Assert.Contains("Итого", text);
        Assert.Contains("170", text);
    }

    [Fact]
    public void SingleFilePipeline_Records_Passes()
    {
        var source = """
        Функция Удвоить(X: Число): Число
            Возврат X * 2;
        КонецФункции
        """;
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var ast = new AstBuilder().Build(parse.Tree);

        var timings = new PipelineTimings();
        CompilationPipeline.CreateDefault()
            .Run(ast, isStrict: true, sourceText: source, timings: timings);

        var names = timings.Stages.Select(s => s.Name).ToList();
        Assert.Contains("Semantic Analyze", names);
        Assert.Contains("Lambda Materializer", names);
        Assert.True(timings.TotalMs >= 0);
    }

    [Fact]
    public void ProjectPipeline_Records_Phases_And_Passes()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" },
            { "file": "B.tbsl", "name": "B" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);
        p.Write("B.tbsl", """
        Функция Учетверить(X: Число): Число Экспорт
            Возврат A.Удвоить(A.Удвоить(X));
        КонецФункции
        """);

        var timings = new PipelineTimings();
        var result = new ProjectPipeline().Run(p.ManifestPath, timings: timings);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var names = timings.Stages.Select(s => s.Name).ToList();
        Assert.Contains("Загрузка проекта", names);
        Assert.Contains("Символы проекта", names);
        Assert.Contains("Semantic Analyze", names);
        Assert.Contains("Кодогенерация", names);

        // Проход идёт по каждому модулю — в таблице одна строка со счётчиком.
        var semantic = timings.Stages.Single(s => s.Name == "Semantic Analyze");
        Assert.Equal(2, semantic.Count);
    }
}
