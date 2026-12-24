using TypedBsl.Compiler.Compilation;
using TypedBsl.Testing;

namespace TypedBsl.Cli;

/// <summary>
/// Команда <c>typedbsl test</c>: компилирует проект тем же конвейером, что и
/// <c>--project</c>, раскладывает сгенерированные модули как библиотеку OneScript
/// (<c>lib/&lt;Модуль&gt;.os</c>) и прогоняет сценарии из поля <c>tests</c>
/// манифеста. Подробности и границы — <c>tools/onescript/README.md</c>.
///
/// Сам прогон живёт в <see cref="TestProjectRunner"/> (проект TypedBsl.Testing):
/// им же пользуется LSP-сервер для Test Explorer в VS Code. Здесь — разбор
/// аргументов CLI, печать результата и код выхода.
/// </summary>
public static class TestCommand
{
    /// <summary>Код выхода: сценарий вернул не 0, снят по таймауту или отбор не совпал ни с одним кейсом.</summary>
    public const int ExitTestFailure = 1;

    /// <summary>Код выхода: запуск не состоялся (нет манифеста, пустое поле <c>tests</c>, нет сценария, не найден <c>oscript</c>).</summary>
    public const int ExitRunError = 2;

    /// <summary>Код выхода: проект не скомпилировался (диагностики — в stderr).</summary>
    public const int ExitCompileError = 3;

    /// <summary>Путь к манифесту: <c>--project</c> — каталог или файл, иначе <c>typedbsl.json</c> в текущем каталоге.</summary>
    public static string ResolveManifestPath(string? projectPath)
    {
        if (string.IsNullOrEmpty(projectPath))
            return Path.Combine(Directory.GetCurrentDirectory(), "typedbsl.json");

        var isDirectory = projectPath.EndsWith('\\') || projectPath.EndsWith('/')
            || Directory.Exists(projectPath);
        var full = Path.GetFullPath(projectPath);
        return isDirectory ? Path.Combine(full, "typedbsl.json") : full;
    }

    /// <param name="stdout">Куда печатать вывод сценариев и итог.</param>
    /// <param name="stderr">Куда печатать диагностики компилятора и ошибки команды.</param>
    /// <param name="timings">Замеры этапов компиляции (<c>null</c> — не мерить).</param>
    /// <param name="oscriptPath">Явный путь к <c>oscript</c> (тесты); <c>null</c> — поиск в <c>PATH</c>.</param>
    /// <returns>
    /// Код выхода: <c>0</c> — все сценарии прошли; <see cref="ExitTestFailure"/> — провал теста;
    /// <see cref="ExitRunError"/> — ошибка запуска; <see cref="ExitCompileError"/> — ошибка компиляции.
    /// Коды разные, чтобы CI различал «тесты упали» и «проект не собрался».
    /// </returns>
    public static int Execute(
        ParsedArgs args, TextWriter stdout, TextWriter stderr,
        PipelineTimings? timings = null, string? oscriptPath = null)
    {
        var (filterSuite, filterCase) = SplitFilter(args.TestFilter);
        var run = TestProjectRunner.Run(
            ResolveManifestPath(args.ProjectPath),
            new TestRunSettings
            {
                Strict = args.Strict,
                Lint = args.Lint,
                OscriptPath = oscriptPath,
                KeepWorkDirectory = args.Keep,
                Timings = timings,
                FilterSuite = filterSuite,
                FilterCase = filterCase,
                Timeout = args.TimeoutSeconds is { } seconds ? TimeSpan.FromSeconds(seconds) : null,
            });

        var code = Report(run, args, stdout, stderr);

        // JUnit-отчёт пишется для любого статуса: и для прогона, и для ошибок
        // компиляции/запуска (иначе CI-панель показала бы пустой зелёный отчёт).
        if (!string.IsNullOrWhiteSpace(args.JUnitPath))
        {
            try
            {
                JUnitReport.Write(run, args.JUnitPath!);
                stderr.WriteLine($"Отчёт JUnit записан: {Path.GetFullPath(args.JUnitPath!)}");
            }
            catch (Exception ex) when (ex is System.IO.IOException
                or UnauthorizedAccessException or NotSupportedException or ArgumentException)
            {
                stderr.WriteLine(
                    $"Ошибка: не удалось записать отчёт JUnit в '{args.JUnitPath}': {ex.Message}");
                return ExitRunError;
            }
        }

        return code;
    }

    /// <summary>Печать прогона (диагностики, вывод сценариев, итог) и код выхода — без JUnit-отчёта.</summary>
    private static int Report(
        TestProjectRun run, ParsedArgs args, TextWriter stdout, TextWriter stderr)
    {
        foreach (var d in run.Diagnostics)
            stderr.WriteLine(
                $"{CliFormat.SeverityText(d.Severity)} ({d.Span.Line}:{d.Span.Column}): {d.Message}");

        if (run.Status == TestProjectRunStatus.RunError)
        {
            // Запуск не состоялся: нет манифеста, нет tests, нет oscript и т.п.
            foreach (var error in run.Errors)
                stderr.WriteLine($"Ошибка: {error}");
            return ExitRunError;
        }
        if (run.Status == TestProjectRunStatus.CompileError) return ExitCompileError;

        foreach (var m in run.Modules)
        {
            if (!m.Kind.EmitsDirectives()) continue;
            stderr.WriteLine(
                $"Предупреждение: модуль '{m.Name}' ({m.Kind}) генерируется с директивами " +
                "&НаСервере/&НаКлиенте — OneScript их не разбирает. " +
                "Для прогона в OneScript объявите модуль как server-common.");
        }

        stdout.WriteLine(
            $"Сценариев: {run.Scripts.Count}, модулей в библиотеке: {run.Modules.Count}.");

        var failed = 0;
        foreach (var script in run.Scripts)
        {
            foreach (var line in script.Output)
                stdout.WriteLine(line);

            if (script.Passed)
            {
                stdout.WriteLine($"{script.ScriptName}: пройден");
            }
            else
            {
                failed++;
                stdout.WriteLine(script.TimedOut
                    ? $"{script.ScriptName}: снят по таймауту ({args.TimeoutSeconds} с)"
                    : $"{script.ScriptName}: провален (код {script.ExitCode})");
            }
        }

        stdout.WriteLine($"Итог: сценариев: {run.Scripts.Count}, провалов: {failed}.");
        if (run.WorkDirectory is not null)
            stderr.WriteLine($"Рабочий каталог сохранён: {run.WorkDirectory}");
        return failed == 0 ? 0 : ExitTestFailure;
    }

    /// <summary>
    /// <c>--filter "Набор"</c> — кейсы набора, <c>--filter "Набор/Кейс"</c> — один
    /// кейс. Отбор уходит аргументами лаунчеру (<c>Тесты.Отбор</c>): имена кейсов
    /// и наборов — это заголовки, а не идентификаторы, поэтому формат простой.
    /// </summary>
    private static (string? Suite, string? Case) SplitFilter(string? filter)
    {
        if (string.IsNullOrWhiteSpace(filter)) return (null, null);
        var slash = filter.IndexOf('/');
        if (slash < 0) return (filter, null);
        var caseName = filter[(slash + 1)..];
        return (filter[..slash], caseName.Length > 0 ? caseName : null);
    }

}

