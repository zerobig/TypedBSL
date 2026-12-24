using System.Globalization;
using System.Text;
using System.Xml.Linq;

namespace TypedBsl.Testing;

/// <summary>
/// Отчёт о прогоне <c>typedbsl test</c> в формате JUnit XML
/// (<c>typedbsl test --junit &lt;file&gt;</c>): его читают CI-панели — GitLab
/// (<c>reports:junit</c>), GitHub Actions, Jenkins, Azure DevOps.
///
/// Схема простая и предсказуемая:
/// <code>
/// &lt;testsuites name="typedbsl test" tests=… failures=… errors=… skipped=…&gt;
///   &lt;testsuite name="smoke.os" tests=… failures=… errors=… skipped=… time="0.412"&gt;
///     &lt;testcase classname="Арифметика" name="Сложение" /&gt;
///     &lt;testcase classname="Арифметика" name="Умножение"&gt;
///       &lt;failure message="Ожидалось 6, получено 5"&gt;…&lt;/failure&gt;
///     &lt;/testcase&gt;
///     &lt;testcase classname="Арифметика" name="Пропущен"&gt;
///       &lt;skipped message="нет тестовых данных" /&gt;
///     &lt;/testcase&gt;
///   &lt;/testsuite&gt;
/// &lt;/testsuites&gt;
/// </code>
/// <c>testsuite</c> — сценарий из поля <c>tests</c>, <c>classname</c> — набор
/// (<c>== Набор</c> в выводе раннера), <c>name</c> — кейс. Время меряется на
/// сценарий (по кейсам таймеров нет), поэтому <c>time</c> есть только у
/// <c>testsuite</c>.
///
/// Сбой сценария целиком (таймаут, падение до итоговой строки раннера, ненулевой
/// код выхода без проваленных кейсов — например, отбор не совпал ни с одним
/// кейсом) — синтетический кейс <c>name="сценарий"</c> с <c>&lt;error&gt;</c> и
/// выводом сценария в тексте. Ошибка компиляции и ошибка запуска — по одному
/// <c>&lt;error&gt;</c>-кейсу в своём <c>testsuite</c>. Так CI-панель показывает
/// поломку, а не пустой зелёный отчёт.
/// </summary>
public static class JUnitReport
{
    /// <summary>Имя корневого набора в отчёте.</summary>
    public const string RootName = "typedbsl test";

    /// <summary>Имя синтетического кейса «сценарий целиком».</summary>
    public const string WholeScriptCaseName = "сценарий";

    /// <summary>Имя набора (testsuite) для ошибки компиляции.</summary>
    public const string CompileErrorSuiteName = "Компиляция";

    /// <summary>Имя набора (testsuite) для ошибки запуска.</summary>
    public const string RunErrorSuiteName = "Запуск";

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly string[] CountAttributes = { "tests", "failures", "errors", "skipped" };

    /// <summary>Записать отчёт в файл (UTF-8 без BOM; каталог создаётся, если его нет).</summary>
    public static void Write(TestProjectRun run, string path)
    {
        var full = Path.GetFullPath(path);
        var dir = Path.GetDirectoryName(full);
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        File.WriteAllText(full, Render(run), Utf8NoBom);
    }

    /// <summary>Текст отчёта (XML-декларация + дерево; переводы строк — <c>\n</c>).</summary>
    public static string Render(TestProjectRun run)
    {
        var root = new XElement("testsuites", new XAttribute("name", RootName));

        switch (run.Status)
        {
            case TestProjectRunStatus.CompileError:
                root.Add(ErrorSuite(CompileErrorSuiteName, "Проект не скомпилировался",
                    string.Join("\n", run.Diagnostics.Select(FormatDiagnostic))));
                break;
            case TestProjectRunStatus.RunError:
                root.Add(ErrorSuite(RunErrorSuiteName, "Запуск не состоялся",
                    string.Join("\n", run.Errors)));
                break;
            default:
                root.Add(run.Scripts.Select(ScriptSuite));
                break;
        }

        foreach (var attr in CountAttributes)
            root.Add(new XAttribute(attr,
                root.Elements("testsuite").Sum(s => (int?)s.Attribute(attr) ?? 0)));

        var xml = root.ToString().Replace("\r\n", "\n");
        return "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n" + xml + "\n";
    }

    // ───────────── testsuite сценария ─────────────

    private static XElement ScriptSuite(TestScriptRun script)
    {
        var cases = new List<XElement>();
        var failures = 0;
        var skipped = 0;
        var errors = 0;

        foreach (var c in script.Report.Cases)
        {
            var el = new XElement("testcase",
                new XAttribute("classname", string.IsNullOrEmpty(c.Suite) ? script.ScriptName : c.Suite),
                new XAttribute("name", c.Case));
            switch (c.Status)
            {
                case TestCaseStatus.Failed:
                    failures++;
                    el.Add(FailureElement("failure", c.Message));
                    break;
                case TestCaseStatus.Skipped:
                    skipped++;
                    el.Add(new XElement("skipped",
                        new XAttribute("message", FirstLine(c.Message))));
                    break;
            }
            cases.Add(el);
        }

        // Сценарий целиком: таймаут, падение до итоговой строки или ненулевой код
        // без проваленных кейсов (например, отбор не совпал ни с одним кейсом).
        if (script.TimedOut || !script.Report.Completed || (!script.Passed && failures == 0))
        {
            errors++;
            var (message, text) = ScriptFailure(script);
            cases.Add(new XElement("testcase",
                new XAttribute("classname", script.ScriptName),
                new XAttribute("name", WholeScriptCaseName),
                FailureElement("error", message, text)));
        }

        return new XElement("testsuite",
            new XAttribute("name", script.ScriptName),
            new XAttribute("tests", cases.Count),
            new XAttribute("failures", failures),
            new XAttribute("errors", errors),
            new XAttribute("skipped", skipped),
            new XAttribute("time", Seconds(script.Duration)),
            cases);
    }

    /// <summary>Синтетический набор из одного <c>&lt;error&gt;</c>-кейса (компиляция/запуск не удались).</summary>
    private static XElement ErrorSuite(string suiteName, string message, string text)
        => new("testsuite",
            new XAttribute("name", suiteName),
            new XAttribute("tests", 1),
            new XAttribute("failures", 0),
            new XAttribute("errors", 1),
            new XAttribute("skipped", 0),
            new XElement("testcase",
                new XAttribute("classname", suiteName),
                new XAttribute("name", RootName),
                FailureElement("error", message, text)));

    private static (string Message, string Text) ScriptFailure(TestScriptRun script)
    {
        var message = script.TimedOut
            ? "Сценарий снят по таймауту"
            : !script.Report.Completed
                ? $"Сценарий не дошёл до итоговой строки раннера (код выхода {script.ExitCode})"
                : $"Сценарий завершился с кодом {script.ExitCode}";
        return (message, string.Join("\n", script.Output).Trim());
    }

    // ───────────── мелочи ─────────────

    /// <summary>
    /// Элемент провала/ошибки: <c>message</c> — первая строка (её показывают
    /// панели CI в списке), текст элемента — сообщение целиком.
    /// </summary>
    private static XElement FailureElement(string tag, string message, string? text = null)
    {
        text ??= message;
        var el = new XElement(tag, new XAttribute("message", FirstLine(message)));
        if (!string.IsNullOrWhiteSpace(text)) el.Add(text.Trim());
        return el;
    }

    private static string FirstLine(string text)
    {
        var t = text.Trim();
        var nl = t.IndexOfAny(new[] { '\r', '\n' });
        return nl < 0 ? t : t[..nl];
    }

    private static string Seconds(TimeSpan duration)
        => duration.TotalSeconds.ToString("0.###", CultureInfo.InvariantCulture);

    /// <summary>Диагностика компилятора одной строкой — как печатает CLI.</summary>
    private static string FormatDiagnostic(Compiler.Semantics.Diagnostic d)
        => $"{(d.Severity == Compiler.Semantics.DiagnosticSeverity.Error ? "Ошибка" : "Предупреждение")} " +
           $"({d.Span.Line}:{d.Span.Column}): {d.Message}";
}
