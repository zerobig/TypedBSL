using System.Text.RegularExpressions;

namespace TypedBsl.Testing;

/// <summary>Итог одного кейса в выводе раннера <c>Тесты.tbsl</c>.</summary>
public enum TestCaseStatus
{
    Passed,
    Failed,
}

/// <summary>Результат одного кейса: набор, имя и (для провала) текст ошибки.</summary>
public sealed record TestCaseOutcome(string Suite, string Case, TestCaseStatus Status, string Message);

/// <summary>
/// Разобранный вывод одного сценария: кейсы и итоговая строка
/// <c>Кейсов: N, провалов: M</c>. <see cref="Completed"/> = <c>false</c>, если
/// итоговой строки нет: сценарий упал до её печати (ошибка компиляции,
/// исключение в коде сценария, таймаут).
/// </summary>
public sealed record TestRunReport(
    IReadOnlyList<TestCaseOutcome> Cases,
    int Total,
    int Failed,
    bool Completed)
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
/// Кейсов: N, провалов: M
/// </code>
/// Прочие строки (вывод пользовательского кода, приветствия) игнорируются, а
/// строки после <c>FAIL</c> до следующего маркера считаются текстом ошибки.
/// </summary>
public static class TestOutputParser
{
    private const string SuitePrefix = "== ";
    private const string PassedPrefix = "ok   ";
    private const string FailedPrefix = "FAIL ";

    private static readonly Regex Summary = new(
        @"^Кейсов:\s*(\d+),\s*провалов:\s*(\d+)", RegexOptions.Compiled);

    public static TestRunReport Parse(IReadOnlyList<string> lines)
    {
        var cases = new List<TestCaseOutcome>();
        var suite = "";
        string? pendingCase = null;
        var message = new List<string>();
        var total = -1;
        var failed = -1;

        void Flush()
        {
            if (pendingCase is null) return;
            cases.Add(new TestCaseOutcome(suite, pendingCase, TestCaseStatus.Failed, JoinMessage()));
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
                continue;
            }

            if (pendingCase is not null) message.Add(line);
        }
        Flush();

        if (total < 0)
            return new TestRunReport(cases, cases.Count, cases.Count(c => c.Status == TestCaseStatus.Failed), false);

        return new TestRunReport(cases, total, failed, true);
    }
}
