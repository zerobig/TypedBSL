using System.Diagnostics;
using System.Text;
using TypedBsl.LanguageServer.Tests;
using Xunit;
using Xunit.Abstractions;

/// <summary>
/// P3-19: бюджеты «холодного старта» LSP на модуле ~3000 строк.
///
/// Что считается холодным стартом в редакторе:
///   1. <c>didOpen</c> → <see cref="LspTestHarness.Open"/>: разбор + AST;
///   2. первый запрос (hover/completion) → <c>TypeInfoProvider</c>: семантический
///      анализ всего модуля (в <c>AnalysisCache</c> создаётся лениво);
///   3. дальше запросы должны идти по кэшу — это тоже проверяется, иначе
///      «тормозит» будет на каждом движении курсора.
///
/// Бюджеты — с запасом от локального замера: тест ловит деградацию на порядок,
/// а не шум машины. Коллекция с <c>DisableParallelization</c>, чтобы замеры не
/// делили CPU с остальными тестами.
/// </summary>
[CollectionDefinition("Performance", DisableParallelization = true)]
public class PerformanceCollection
{
}

[Collection("Performance")]
public class PerformanceTests
{
    private const int Blocks = 500;              // ~3000 строк

    // Локальный замер (Debug, после прогрева): open ~100 мс, анализ ~200 мс,
    // запрос по кэшу — единицы миллисекунд.
    private const long OpenBudgetMs = 3000;
    private const long AnalyzeBudgetMs = 3000;
    private const long CachedRequestBudgetMs = 500;

    private readonly ITestOutputHelper _output;

    public PerformanceTests(ITestOutputHelper output) => _output = output;

    /// <summary>Генератор большого модуля (см. PerformanceTests в TypedBsl.Tests).</summary>
    private static string GenerateLargeModule(int blocks)
    {
        var sb = new StringBuilder();
        for (var i = 1; i <= blocks; i++)
            sb.AppendLine($"Рекорд Запись{i}(Код: Число, Имя: Строка, Цена: Число, Активен: Булево) КонецРекорда");
        sb.AppendLine();
        for (var i = 1; i <= blocks; i++)
        {
            sb.AppendLine($"Функция Обработать{i}(Строки: Массив<Запись{i}>): Число");
            sb.AppendLine("    Отфильтрованные = Строки.Фильтр(с => с.Активен);");
            sb.AppendLine("    Возврат Отфильтрованные.Свернуть((Сумма, с) => Сумма + с.Цена, 0);");
            sb.AppendLine("КонецФункции");
            sb.AppendLine();
        }
        // Точка для hover: переменная с выведенным типом.
        sb.AppendLine("Функция ПроверкаТипа(): Число");
        sb.AppendLine("    ТЗ = Новый ТаблицаЗначений<Запись1>();");
        sb.AppendLine("    Возврат ТЗ.Количество();");
        sb.AppendLine("КонецФункции");
        return sb.ToString();
    }

    [Fact]
    public async Task ColdStart_LargeModule_Open_Analyze_And_Cached_Requests_Within_Budget()
    {
        var source = GenerateLargeModule(Blocks);
        var lines = source.AsSpan().Count('\n') + 1;
        Assert.InRange(lines, 2900, 3200);

        // Прогрев JIT (разбор ANTLR + семантика) — иначе бюджет меряет dotnet.
        // knownPlatformNames замокан: реальный KnownPlatformNames на первом же
        // запросе сканирует каталог проекта, и в замер попало бы сканирование
        // файловой системы, а не компилятор.
        var warm = new LspTestHarness(knownPlatformNames: (_, _) => null);
        warm.Open("Функция Ф(X: Число): Число\n    Возврат X;\nКонецФункции\n");
        await warm.HoverAtAsync(1, 12);

        // 1. didOpen: разбор + AST.
        var harness = new LspTestHarness(knownPlatformNames: (_, _) => null);
        var sw = Stopwatch.StartNew();
        harness.Open(source);
        var openMs = sw.ElapsedMilliseconds;

        // 2. Первый запрос: ленивое создание TypeInfoProvider (семантический анализ).
        var hoverLine = lines - 3;   // строка `Возврат ТЗ.Количество();`
        sw.Restart();
        var hover = await harness.HoverAtAsync(hoverLine, 14);
        var analyzeMs = sw.ElapsedMilliseconds;
        Assert.NotNull(hover);

        // 3. Запросы по кэшу: ни разбора, ни анализа.
        sw.Restart();
        for (var i = 0; i < 5; i++)
        {
            await harness.HoverAtAsync(hoverLine, 14);
            await harness.CompletionAtAsync(hoverLine, 14);
        }
        var cachedMs = sw.ElapsedMilliseconds / 5;

        _output.WriteLine($"Модуль: {lines} строк, {Blocks} блоков");
        _output.WriteLine($"  открытие (разбор+AST)            {openMs,6} мс");
        _output.WriteLine($"  первый запрос (семантика всего)  {analyzeMs,6} мс");
        _output.WriteLine($"  запрос по кэшу (hover+completion){cachedMs,6} мс");

        Assert.True(openMs <= OpenBudgetMs,
            $"Открытие {lines} строк: {openMs} мс > бюджета {OpenBudgetMs} мс");
        Assert.True(analyzeMs <= AnalyzeBudgetMs,
            $"Первый запрос (семантический анализ {lines} строк): {analyzeMs} мс > бюджета {AnalyzeBudgetMs} мс");
        Assert.True(cachedMs <= CachedRequestBudgetMs,
            $"Запрос по кэшу: {cachedMs} мс > бюджета {CachedRequestBudgetMs} мс " +
            "(кэш TypeInfoProvider перестал работать — анализ идёт на каждый запрос?)");
    }
}
