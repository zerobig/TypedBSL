using System.Diagnostics;
using System.Text;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using Xunit.Abstractions;

/// <summary>
/// Генератор «большого модуля» для замеров производительности (P3-19):
/// N рекордов + N функций с лямбдами. Один блок — 6 строк, поэтому
/// <c>Generate(500)</c> — это модуль ~3000 строк, на котором и жаловались
/// («на файле ~3000 строк тормозит, и непонятно, где»).
///
/// Код осмысленный: объявления, типизированные параметры, UFCS-цепочки,
/// лямбды — то есть проходы реально работают, а не пропускают пустоту.
/// </summary>
public static class LargeModuleSource
{
    public static string Generate(int blocks)
    {
        var sb = new StringBuilder();
        for (var i = 1; i <= blocks; i++)
            sb.AppendLine(
                $"Рекорд Запись{i}(Код: Число, Имя: Строка, Цена: Число, Активен: Булево) КонецРекорда");
        sb.AppendLine();

        for (var i = 1; i <= blocks; i++)
        {
            sb.AppendLine($"Функция Обработать{i}(Строки: Массив<Запись{i}>): Число");
            sb.AppendLine("    Отфильтрованные = Строки.Фильтр(с => с.Активен);");
            sb.AppendLine("    Возврат Отфильтрованные.Свернуть((Сумма, с) => Сумма + с.Цена, 0);");
            sb.AppendLine("КонецФункции");
            sb.AppendLine();
        }
        return sb.ToString();
    }

    public static int Lines(string source) => source.AsSpan().Count('\n') + 1;
}

/// <summary>
/// P3-19: бюджеты производительности конвейера на модуле ~3000 строк.
///
/// Тест не про точные миллисекунды, а про «этап не деградировал на порядок»:
/// бюджеты взяты с запасом от локального замера (разбор ~300–800 мс,
/// конвейер ~250 мс), чтобы не шуметь на медленной машине. Когда тест падает,
/// в сообщении — таблица этапов (её же печатает CLI по <c>--timings</c>), так
/// что сразу видно, кто именно вырос: разбор, проход или кодогенерация.
///
/// Коллекция с <c>DisableParallelization</c>: замеры не должны делить CPU с
/// остальными тестами, иначе бюджет меряет загрузку машины.
/// </summary>
[CollectionDefinition("Performance", DisableParallelization = true)]
public class PerformanceCollection
{
}

[Collection("Performance")]
public class PerformanceTests
{
    private const int Blocks = 500;              // ~3000 строк

    // Локальный замер (Debug, после прогрева JIT):
    //   разбор ~260 мс, AST ~30 мс, конвейер ~230 мс, кодогенерация ~10 мс.
    private const long ParseBudgetMs = 3000;
    private const long AstBudgetMs = 1500;
    private const long PipelineBudgetMs = 3000;
    private const long CodegenBudgetMs = 1500;

    private readonly ITestOutputHelper _output;

    public PerformanceTests(ITestOutputHelper output) => _output = output;

    [Fact]
    public void LargeModule_Pipeline_Stays_Within_Budget()
    {
        var source = LargeModuleSource.Generate(Blocks);
        var lines = LargeModuleSource.Lines(source);
        Assert.InRange(lines, 2900, 3200);

        // Прогрев JIT: без него в «разбор» попадает компиляция самого рантайма
        // ANTLR, и бюджет меряет скорость dotnet, а не компилятора.
        WarmUp();

        var total = Stopwatch.StartNew();

        var sw = Stopwatch.StartNew();
        var parse = new BslParserService().Parse(source);
        var parseMs = sw.ElapsedMilliseconds;
        Assert.True(parse.Success, string.Join("; ", parse.Errors.Take(5)));

        sw.Restart();
        var ast = new AstBuilder().Build(parse.Tree);
        var astMs = sw.ElapsedMilliseconds;

        var timings = new PipelineTimings();
        sw.Restart();
        var pipeline = CompilationPipeline.CreateDefault()
            .Run(ast, isStrict: true, sourceText: source, timings: timings);
        var pipelineMs = sw.ElapsedMilliseconds;
        Assert.Empty(pipeline.Diagnostics);

        sw.Restart();
        var codegen = new BslCodeGenerator().Generate(pipeline.FinalModule);
        var codegenMs = sw.ElapsedMilliseconds;
        Assert.True(codegen.Success, string.Join("; ", codegen.Diagnostics.Take(5)));

        total.Stop();

        var table = timings.Format("Этапы конвейера:");
        _output.WriteLine($"Модуль: {lines} строк, {Blocks} блоков");
        _output.WriteLine($"  Разбор (BslParserService)    {parseMs,6} мс");
        _output.WriteLine($"  AST (AstBuilder)             {astMs,6} мс");
        _output.WriteLine($"  Кодогенерация                {codegenMs,6} мс");
        _output.WriteLine($"  Итого разбор→кодогенерация   {total.ElapsedMilliseconds,6} мс");
        _output.WriteLine(table);

        Assert.True(parseMs <= ParseBudgetMs,
            $"Разбор {lines} строк: {parseMs} мс > бюджета {ParseBudgetMs} мс");
        Assert.True(astMs <= AstBudgetMs,
            $"Построение AST: {astMs} мс > бюджета {AstBudgetMs} мс");
        Assert.True(pipelineMs <= PipelineBudgetMs,
            $"Конвейер проходов: {pipelineMs} мс > бюджета {PipelineBudgetMs} мс\n{table}");
        Assert.True(codegenMs <= CodegenBudgetMs,
            $"Кодогенерация: {codegenMs} мс > бюджета {CodegenBudgetMs} мс");
    }

    [Fact]
    public void LargeModule_With_Comments_Stays_Within_Budget()
    {
        // Комментарии — отдельная ветка: CommentCapturePass перечитывает исходник
        // лексером и разворачивает блочные `/* … */` в `//`-строки (P3-17).
        // Замер отдельный, потому что «голый» модуль этот проход почти не грузит.
        var sb = new StringBuilder();
        sb.AppendLine("Рекорд Запись(Код: Число, Цена: Число, Активен: Булево) КонецРекорда");
        sb.AppendLine();
        for (var i = 1; i <= 200; i++)
        {
            sb.AppendLine($"// Функция номер {i}: сумма по активным строкам");
            sb.AppendLine($"Функция Считать{i}(Строки: Массив<Запись>): Число");
            sb.AppendLine("    /* Активные строки: фильтр, затем свёртка. */");
            sb.AppendLine("    Возврат Строки.Фильтр(с => с.Активен)");
            sb.AppendLine("        .Свернуть((Сумма, с) => Сумма + с.Цена, 0);");
            sb.AppendLine("КонецФункции");
            sb.AppendLine();
        }
        var source = sb.ToString();

        WarmUp();

        var sw = Stopwatch.StartNew();
        var parse = new BslParserService().Parse(source);
        var parseMs = sw.ElapsedMilliseconds;
        Assert.True(parse.Success, string.Join("; ", parse.Errors.Take(5)));

        var ast = new AstBuilder().Build(parse.Tree);
        var timings = new PipelineTimings();
        sw.Restart();
        var pipeline = CompilationPipeline.CreateDefault()
            .Run(ast, isStrict: true, sourceText: source, timings: timings);
        var pipelineMs = sw.ElapsedMilliseconds;
        Assert.Empty(pipeline.Diagnostics);

        var capture = timings.Stages.Single(s => s.Name == "Comment Capture");
        _output.WriteLine(
            $"Комментарии: строк {LargeModuleSource.Lines(source)}, разбор {parseMs} мс, " +
            $"Comment Capture {capture.Milliseconds} мс, конвейер {pipelineMs} мс");
        _output.WriteLine(timings.Format());

        Assert.True(parseMs <= ParseBudgetMs,
            $"Разбор модуля с комментариями: {parseMs} мс > бюджета {ParseBudgetMs} мс");
        Assert.True(pipelineMs <= PipelineBudgetMs,
            $"Конвейер (с комментариями): {pipelineMs} мс > бюджета {PipelineBudgetMs} мс");
    }

    /// <summary>Разогрев JIT на маленьком модуле: мерим компилятор, а не dotnet.</summary>
    private static void WarmUp()
    {
        var source = """
        Рекорд Точка(X: Число, Y: Число) КонецРекорда

        Функция Сумма(Точки: Массив<Точка>): Число
            Возврат Точки.Свернуть((Акк, т) => Акк + т.X + т.Y, 0);
        КонецФункции
        """;
        var parse = new BslParserService().Parse(source);
        var ast = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault()
            .Run(ast, isStrict: true, sourceText: source);
        new BslCodeGenerator().Generate(result.FinalModule);
    }
}
