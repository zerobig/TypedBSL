using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

public class FoldingTests
{
    [Fact]
    public async Task Folding_Region()
    {
        var h = new LspTestHarness();
        h.Open("""
        #Область Функции

        Функция A()
            Возврат 1;
        КонецФункции

        #КонецОбласти
        """);
        var folds = await h.FoldingAsync();
        Assert.NotNull(folds);
        // Region + Function = 2 fold'а, диапазоны уникальны.
        Assert.Equal(2, folds!.Count());
        Assert.Contains(folds, f => f.StartLine == 0 && f.EndLine == 6);   // #Область..КонецОбласти
        Assert.Contains(folds, f => f.StartLine == 2 && f.EndLine == 4);   // Функция..КонецФункции
    }

    [Fact]
    public async Task Folding_Nested_Regions()
    {
        var h = new LspTestHarness();
        h.Open("""
        #Область Внешняя
        #Область Внутренняя
        X = 1;
        #КонецОбласти
        #КонецОбласти
        """);
        var folds = await h.FoldingAsync();
        var regions = folds?.Where(f => f.Kind == FoldingRangeKind.Region).ToList();
        Assert.NotNull(regions);
        Assert.Equal(2, regions!.Count);
        Assert.Contains(regions, f => f.StartLine == 0 && f.EndLine == 4);
        Assert.Contains(regions, f => f.StartLine == 1 && f.EndLine == 3);
    }

    [Fact]
    public async Task Folding_Function()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция A()
            Возврат 1;
        КонецФункции
        """);
        var folds = await h.FoldingAsync();
        Assert.NotNull(folds);
        var fold = Assert.Single(folds!);
        Assert.Equal(0, fold.StartLine);
        Assert.Equal(2, fold.EndLine);
    }

    [Fact]
    public async Task Folding_Record_With_Methods()
    {
        var h = new LspTestHarness();
        h.Open("""
        Record Point(X: Число) Экспорт {
            Функция A(): Число
                Возврат 1;
            КонецФункции

            Функция B(): Число
                Возврат 2;
            КонецФункции
        }
        """);
        var folds = await h.FoldingAsync();
        Assert.NotNull(folds);
        // Record + 2 метода
        Assert.Equal(3, folds!.Count());
        // Record: line 0..8 (с `}`)
        Assert.Contains(folds, f => f.StartLine == 0 && f.EndLine == 8);
        // Методы: A [1..3], B [5..7]
        Assert.Contains(folds, f => f.StartLine == 1 && f.EndLine == 3);
        Assert.Contains(folds, f => f.StartLine == 5 && f.EndLine == 7);
    }

    [Fact]
    public async Task Folding_No_Regions_No_Folds()
    {
        var h = new LspTestHarness();
        h.Open("""
        X = 1;
        Y = 2;
        """);
        var folds = await h.FoldingAsync();
        // Может быть null или пустой список — оба валидны
        if (folds is not null)
            Assert.Empty(folds);
    }
}