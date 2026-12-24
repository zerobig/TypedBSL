using System.Text.RegularExpressions;

namespace TypedBsl.Testing;

/// <summary>Итог одного кейса в выводе раннера <c>Тесты.tbsl</c>.</summary>
public enum TestCaseStatus
{
    Passed,
    Failed,

    /// <summary>Кейс пропущен (<c>Тесты.Пропустить</c>): не провал, код выхода 0.</summary>
    Skipped,
}

/// <summary>Результат одного кейса: набор, имя и (для провала/пропуска) текст.</summary>
public sealed record TestCaseOutcome(string Suite, string Case, TestCaseStatus Status, string Message);

/// <summary>
/// Разобранный вывод одного сценария: кейсы и итоговая строка
/// <c>Кейсов: N, провалов: M, пропущено: K</c> (часть <c>, пропущено</c> —
/// необязательна: вывод старого раннера её не содержит). <see cref="Total"/>
/// включает пропущенные кейсы, <see cref="Failed"/> — нет.
/// <see cref="Completed"/> = <c>false</c>, если итоговой строки нет: сценарий
/// упал до её печати (ошибка компиляции, исключение в коде сценария, таймаут).
/// </summary>
public sealed record TestRunReport(
    IReadOnlyList<TestCaseOutcome> Cases,
    int Total,
    int Failed,
    bool Completed,
    int Skipped = 0)
{
    public static readonly TestRunReport Empty = new([], 0, 0, false);
}

/// <summary>
/// Разбор текстового вывода раннера <c>Тесты.tbsl</c>:
/// <code>
/// == Набор
/// ok   ИмяКейса
/// FAIL ИмяКейса
///        текст ошибки
/// skip ИмяКейса
///        причина пропуска
/// Кейсов: N, провалов: M, пропущено: K
/// </code>
/// Прочие строки (вывод пользовательского кода, приветствия) игнорируются, а
/// строки после <c>FAIL</c>/<c>skip</c> до следующего маркера считаются текстом
/// ошибки (пропуска).
/// </summary>
public static class TestOutputParser
{
    private const string SuitePrefix = "== ";
    private const string PassedPrefix = "ok   ";
    private const string FailedPrefix = "FAIL ";
    private const string SkippedPrefix = "skip ";

    private static readonly Regex Summary = new(
        @"^Кейсов:\s*(\d+),\s*провалов:\s*(\d+)(?:,\s*пропущено:\s*(\d+))?",
        RegexOptions.Compiled);

    public static TestRunReport Parse(IReadOnlyList<string> lines)
    {
        var cases = new List<TestCaseOutcome>();
        var suite = "";
        string? pendingCase = null;
        var pendingStatus = TestCaseStatus.Failed;
        var message = new List<string>();
        var total = -1;
        var failed = -1;
        var skipped = -1;

        void Flush()
        {
            if (pendingCase is null) return;
            cases.Add(new TestCaseOutcome(suite, pendingCase, pendingStatus, JoinMessage()));
            pendingCase = null;
            message.Clear();
        }

        string JoinMessage() => string.Join("\n", message).Trim();

        foreach (var raw in lines)
        {
            var line = raw.TrimEnd();
            var summary = Summary.Match(line);
            if (summary.Success)
            {
                Flush();
                total = int.Parse(summary.Groups[1].Value);
                failed = int.Parse(summary.Groups[2].Value);
                skipped = summary.Groups[3].Success ? int.Parse(summary.Groups[3].Value) : 0;
                continue;
            }

            if (line.StartsWith(SuitePrefix, StringComparison.Ordinal))
            {
                Flush();
                suite = line[SuitePrefix.Length..].Trim();
                continue;
            }

            if (line.StartsWith(PassedPrefix, StringComparison.Ordinal))
            {
                Flush();
                cases.Add(new TestCaseOutcome(
                    suite, line[PassedPrefix.Length..].Trim(), TestCaseStatus.Passed, ""));
                continue;
            }

            if (line.StartsWith(FailedPrefix, StringComparison.Ordinal))
            {
                Flush();
                pendingCase = line[FailedPrefix.Length..].Trim();
                pendingStatus = TestCaseStatus.Failed;
                continue;
            }

            if (line.StartsWith(SkippedPrefix, StringComparison.Ordinal))
            {
                Flush();
                pendingCase = line[SkippedPrefix.Length..].Trim();
                pendingStatus = TestCaseStatus.Skipped;
                continue;
            }

            if (pendingCase is not null) message.Add(line);
        }
        Flush();

        if (total < 0)
            return new TestRunReport(
                cases,
                cases.Count,
                cases.Count(c => c.Status == TestCaseStatus.Failed),
                false,
                cases.Count(c => c.Status == TestCaseStatus.Skipped));

        return new TestRunReport(cases, total, failed, true, skipped < 0 ? 0 : skipped);
    }
}
