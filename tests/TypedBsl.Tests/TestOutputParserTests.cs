using TypedBsl.Testing;
using Xunit;

/// <summary>
/// Разбор вывода раннера <c>Тесты.tbsl</c> (<see cref="TestOutputParser"/>):
/// по нему Test Explorer раскрашивает кейсы, поэтому формат строк —
/// контракт между раннером и LSP-сервером.
/// </summary>
public class TestOutputParserTests
{
    [Fact]
    public void Parse_Reads_Cases_And_Summary()
    {
        var report = TestOutputParser.Parse(new[]
        {
            "",
            "== Арифметика",
            "ok   Сложение",
            "FAIL Умножение",
            "       Утверждения.Равно: ожидалось 6, получено 5",
            "",
            "Кейсов: 2, провалов: 1",
        });

        Assert.True(report.Completed);
        Assert.Equal(2, report.Total);
        Assert.Equal(1, report.Failed);
        Assert.Equal(2, report.Cases.Count);

        Assert.Equal("Арифметика", report.Cases[0].Suite);
        Assert.Equal("Сложение", report.Cases[0].Case);
        Assert.Equal(TestCaseStatus.Passed, report.Cases[0].Status);

        Assert.Equal("Умножение", report.Cases[1].Case);
        Assert.Equal(TestCaseStatus.Failed, report.Cases[1].Status);
        Assert.Contains("ожидалось 6, получено 5", report.Cases[1].Message);
    }

    [Fact]
    public void Parse_Reads_Skipped_Case_And_Summary()
    {
        // Пропуск — не провал: кейс печатается как `skip` с причиной, в итоге
        // отдельный счётчик `пропущено`, а в «Всего» пропущенные входят.
        var report = TestOutputParser.Parse(new[]
        {
            "== Импорт",
            "ok   Читает файл",
            "skip Записывает файл",
            "       нет прав на запись",
            "",
            "Кейсов: 2, провалов: 0, пропущено: 1",
        });

        Assert.True(report.Completed);
        Assert.Equal(2, report.Total);
        Assert.Equal(0, report.Failed);
        Assert.Equal(1, report.Skipped);

        Assert.Equal(TestCaseStatus.Passed, report.Cases[0].Status);
        Assert.Equal(TestCaseStatus.Skipped, report.Cases[1].Status);
        Assert.Equal("Записывает файл", report.Cases[1].Case);
        Assert.Equal("нет прав на запись", report.Cases[1].Message);
    }

    [Fact]
    public void Parse_Marks_Report_Incomplete_Without_Summary()
    {
        // Сценарий упал до итоговой строки: вердикта по кейсам нет.
        var report = TestOutputParser.Parse(new[]
        {
            "== Арифметика",
            "ok   Сложение",
            "{Модуль smoke.os / Ошибка в строке: 3}",
        });

        Assert.False(report.Completed);
        Assert.Single(report.Cases);
        Assert.Equal(0, report.Failed);
    }

    [Fact]
    public void Parse_Empty_Output_Is_Not_Completed()
    {
        var report = TestOutputParser.Parse(Array.Empty<string>());

        Assert.False(report.Completed);
        Assert.Empty(report.Cases);
        Assert.Equal(0, report.Total);
    }

    [Fact]
    public void Parse_Ignores_Foreign_Lines()
    {
        // Вывод пользовательского кода (Сообщить) в отчёт не попадает.
        var report = TestOutputParser.Parse(new[]
        {
            "Сценариев: 1, модулей в библиотеке: 12.",
            "== Набор",
            "что-то печатает тест",
            "ok   Кейс",
            "Кейсов: 1, провалов: 0",
        });

        var outcome = Assert.Single(report.Cases);
        Assert.Equal("Кейс", outcome.Case);
        Assert.Equal(TestCaseStatus.Passed, outcome.Status);
    }
}
