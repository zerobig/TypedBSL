using System.Diagnostics;
using System.Text;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;

namespace TypedBsl.Testing;

/// <summary>
/// Параметры прогона тестов проекта. <paramref name="FilterSuite"/> и
/// <paramref name="FilterCase"/> передаются лаунчеру аргументами командной
/// строки (<c>Тесты.Отбор</c>): так Test Explorer запускает один кейс.
/// </summary>
public sealed record TestRunSettings
{
    /// <summary>Строгий режим типизации (<c>--strict</c>).</summary>
    public bool Strict { get; init; }

    /// <summary>Линт (<c>--lint</c>).</summary>
    public bool Lint { get; init; }

    /// <summary>Явный путь к <c>oscript</c>; <c>null</c> — поиск в <c>PATH</c> (<see cref="OscriptLocator"/>).</summary>
    public string? OscriptPath { get; init; }

    /// <summary>Отбор кейсов по имени набора (<c>null</c> — все наборы).</summary>
    public string? FilterSuite { get; init; }

    /// <summary>Отбор кейсов по имени (<c>null</c> — все кейсы набора).</summary>
    public string? FilterCase { get; init; }

    /// <summary>Не удалять рабочий каталог после прогона (для отладки).</summary>
    public bool KeepWorkDirectory { get; init; }

    /// <summary>Замеры времени фаз компиляции (<c>null</c> — не мерить).</summary>
    public PipelineTimings? Timings { get; init; }

    /// <summary>Предельное время одного сценария; <c>null</c> — без ограничения.</summary>
    public TimeSpan? Timeout { get; init; }
}

/// <summary>Вердикт прогона проекта целиком.</summary>
public enum TestProjectRunStatus
{
    /// <summary>Все сценарии завершились с кодом 0.</summary>
    Ok,

    /// <summary>Сценарии отработали, но хотя бы один провалился.</summary>
    TestFailure,

    /// <summary>Проект не скомпилировался (см. <see cref="TestProjectRun.Diagnostics"/>).</summary>
    CompileError,

    /// <summary>Запуск не состоялся: нет манифеста, нет <c>oscript</c>, нет сценариев и т.п.</summary>
    RunError,
}

/// <summary>Результат одного сценария из поля <c>tests</c>.</summary>
public sealed record TestScriptRun(
    string ScriptName,
    int ExitCode,
    IReadOnlyList<string> Output,
    TestRunReport Report,
    bool TimedOut)
{
    public bool Passed => ExitCode == 0 && !TimedOut;

    /// <summary>
    /// Сколько шёл процесс сценария. Нужно для атрибута <c>time</c> в
    /// JUnit-отчёте (<see cref="JUnitReport"/>): по кейсам таймеров нет.
    /// </summary>
    public TimeSpan Duration { get; init; }
}

/// <summary>Итог прогона: вердикт, диагностики компиляции, сгенерированные модули и прогоны сценариев.</summary>
public sealed record TestProjectRun(
    TestProjectRunStatus Status,
    IReadOnlyList<string> Errors,
    IReadOnlyList<Diagnostic> Diagnostics,
    IReadOnlyList<CompiledModule> Modules,
    IReadOnlyList<TestScriptRun> Scripts,
    string? WorkDirectory)
{
    /// <summary>Манифест проекта, который прогонялся.</summary>
    public string? ManifestPath { get; init; }

    public bool Passed => Status == TestProjectRunStatus.Ok;
}

/// <summary>
/// Общий раннер прогона тестов проекта: компиляция тем же конвейером, что и
/// <c>--project</c>, раскладка модулей библиотекой OneScript
/// (<c>lib/&lt;Модуль&gt;.os</c>) и запуск сценариев из поля <c>tests</c>
/// манифеста. Им пользуются и <c>typedbsl test</c>, и LSP-сервер (Test Explorer
/// в VS Code), поэтому здесь нет печати в консоль — только данные.
/// </summary>
public static class TestProjectRunner
{
    // Кодировка, в которой oscript печатает вывод (`-encoding=utf-8`).
    private static readonly Encoding Utf8NoBom = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false);

    /// <param name="manifestPath">Путь к <c>typedbsl.json</c>.</param>
    public static TestProjectRun Run(
        string manifestPath, TestRunSettings? settings = null, CancellationToken cancel = default)
    {
        settings ??= new TestRunSettings();

        if (!File.Exists(manifestPath))
            return RunError(manifestPath,
                $"не найден манифест {manifestPath}. " +
                "Каталог проекта задайте через --project <dir|typedbsl.json>.");

        ProjectManifest manifest;
        try
        {
            manifest = ProjectManifest.Load(manifestPath);
        }
        catch (Exception ex) when (ex is System.IO.IOException
            or System.Text.Json.JsonException
            or UnauthorizedAccessException)
        {
            return RunError(manifestPath, $"не удалось прочитать {manifestPath}: {ex.Message}");
        }

        if (manifest.Tests is null || manifest.Tests.Count == 0)
            return RunError(manifestPath,
                "в манифесте нет сценариев тестов — добавьте поле " +
                "\"tests\": [\"<сценарий>.os\", ...] (пути относительно typedbsl.json).");

        // Имена модулей фреймворка заняты: `lib` — плоский каталог, и модуль проекта
        // с тем же именем затёр бы модуль фреймворка (а BSL зовёт модули по имени).
        foreach (var entry in manifest.Modules)
        {
            if (!TestingFramework.IsFrameworkModule(entry.Name)) continue;
            return RunError(manifestPath,
                $"имя модуля '{entry.Name}' занято тестовым фреймворком TypedBsl.Testing. " +
                "Переименуйте модуль в typedbsl.json (модули фреймворка: " +
                $"{string.Join(", ", TestingFramework.Modules.Select(m => m.Name))}).");
        }

        var manifestDir = Path.GetDirectoryName(Path.GetFullPath(manifestPath))!;
        var (scripts, scriptErrors) = OneScriptTestLayout.PlanScripts(manifest.Tests, manifestDir);
        if (scriptErrors.Count > 0)
            return RunError(manifestPath, scriptErrors.ToArray());

        var oscript = settings.OscriptPath ?? OscriptLocator.Find();
        if (oscript is null || !File.Exists(oscript))
            return RunError(manifestPath,
                "не найден oscript (OneScript 2.x). Установите OneScript и добавьте его в PATH: https://oscript.io");

        // Компиляция — тем же конвейером, что и --project: тесты проверяют ровно
        // тот BSL, который попадёт в конфигурацию 1С. Тестовый фреймворк
        // (Утверждения, Тесты) компилируется вместе с проектом: функциональные
        // значения создаются в модулях проекта, а вызываются из раннера, поэтому
        // диспетчер лямбд у них должен быть один — проекта.
        var result = new ProjectPipeline().Run(
            manifestPath,
            isStrict: settings.Strict,
            lint: settings.Lint,
            timings: settings.Timings,
            sourceModules: TestingFramework.SourceModules());

        if (result.HasErrors)
            return new TestProjectRun(
                TestProjectRunStatus.CompileError, [], result.Diagnostics, result.Modules, [], null)
            { ManifestPath = manifestPath };

        return Execute(manifestPath, scripts, oscript, result, settings, cancel);
    }

    private static TestProjectRun RunError(string manifestPath, params string[] errors)
        => new(TestProjectRunStatus.RunError, errors, [], [], [], null) { ManifestPath = manifestPath };

    // ───────────── раскладка и запуск ─────────────

    private static TestProjectRun Execute(
        string manifestPath, IReadOnlyList<TestScript> scripts, string oscript,
        ProjectPipelineResult result, TestRunSettings settings, CancellationToken cancel)
    {
        var workDir = Path.Combine(
            Path.GetTempPath(), "typedbsl-test-" + Guid.NewGuid().ToString("N")[..8]);
        try
        {
            var libDir = Path.Combine(workDir, OneScriptTestLayout.LibraryDirectoryName);
            Directory.CreateDirectory(libDir);

            foreach (var m in result.Modules)
            {
                var path = Path.Combine(libDir, OneScriptTestLayout.ModuleFileName(m.Name));
                File.WriteAllText(path, m.Code, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));

                // P5-2: карта строк рядом с .os — по ней отладчик OneScript (DAP)
                // вернёт строку исходника. Каталог прогона живёт ровно столько же,
                // сколько карта: без `--keep` он удаляется в finally.
                if (m.Map is { IsEmpty: false } map && m.SourcePath is { } source)
                    File.WriteAllText(
                        SourceMapFile.FileNameFor(path),
                        SourceMapFile.ToJson(
                            map, source: source,
                            generated: OneScriptTestLayout.ModuleFileName(m.Name)));
            }

            foreach (var script in scripts)
                File.Copy(script.SourcePath, Path.Combine(workDir, script.FileName), overwrite: true);

            var args = FilterArguments(settings);
            var runs = new List<TestScriptRun>(scripts.Count);
            foreach (var script in scripts)
            {
                cancel.ThrowIfCancellationRequested();
                var watch = System.Diagnostics.Stopwatch.StartNew();
                var run = RunOscript(oscript, script.FileName, workDir, args, settings.Timeout, cancel);
                watch.Stop();
                // Путь временного каталога вычищаем: OneScript печатает ошибку как
                // «{Модуль <путь> / Ошибка в строке: N / текст}», и случайный
                // typedbsl-test-a9599b2e в сообщении только мешает.
                var output = run.Output.Select(line => Sanitize(line, workDir)).ToList();
                runs.Add(new TestScriptRun(
                    script.FileName, run.ExitCode, output, TestOutputParser.Parse(output), run.TimedOut)
                {
                    Duration = watch.Elapsed,
                });
            }

            var failed = runs.Any(r => !r.Passed);
            return new TestProjectRun(
                failed ? TestProjectRunStatus.TestFailure : TestProjectRunStatus.Ok,
                [], result.Diagnostics, result.Modules, runs,
                settings.KeepWorkDirectory ? workDir : null)
            { ManifestPath = manifestPath };
        }
        finally
        {
            if (!settings.KeepWorkDirectory) DeleteDirectory(workDir);
        }
    }

    /// <summary>
    /// Отбор кейсов передаётся лаунчеру позиционными аргументами
    /// (<c>oscript smoke.os "Набор" "Кейс"</c>): он читает
    /// <c>АргументыКоманднойСтроки</c> и зовёт <c>Тесты.Отбор</c>. Без отбора
    /// аргументы не передаются вовсе — сценарий работает как обычно.
    /// </summary>
    private static IReadOnlyList<string> FilterArguments(TestRunSettings settings)
    {
        if (string.IsNullOrEmpty(settings.FilterSuite) && string.IsNullOrEmpty(settings.FilterCase))
            return Array.Empty<string>();
        return new[] { settings.FilterSuite ?? "", settings.FilterCase ?? "" };
    }

    private static string Sanitize(string line, string workDir)
        => line.Replace(workDir + Path.DirectorySeparatorChar, "");

    private static (int ExitCode, IReadOnlyList<string> Output, bool TimedOut) RunOscript(
        string oscriptPath, string scriptName, string workDir,
        IReadOnlyList<string> args, TimeSpan? timeout, CancellationToken cancel)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = oscriptPath,
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            // Кодировку вывода задаём самим oscript (`-encoding=utf-8`) и читаем
            // ровно её: по умолчанию oscript пишет в кодировке консоли (OEM 866),
            // и символы вне неё — например тире «—» в именах кейсов — теряются.
            // А по выводу раннера кейсы сопоставляются с деревом Test Explorer'а.
            StandardOutputEncoding = Utf8NoBom,
            StandardErrorEncoding = Utf8NoBom,
        };
        startInfo.ArgumentList.Add("-encoding=utf-8");
        startInfo.ArgumentList.Add(scriptName);
        foreach (var arg in args) startInfo.ArgumentList.Add(arg);

        var output = new List<string>();
        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Add(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Add(e.Data); };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();

        using var registration = cancel.Register(() => Kill(process));
        var timedOut = WaitForExit(process, timeout, cancel);
        // WaitForExit() без таймаута дочитывает асинхронный вывод.
        process.WaitForExit();
        cancel.ThrowIfCancellationRequested();

        return (process.ExitCode, output, timedOut);
    }

    /// <summary>Ждёт завершения, убивая процесс по таймауту или отмене. <c>true</c> — сработал таймаут.</summary>
    private static bool WaitForExit(Process process, TimeSpan? timeout, CancellationToken cancel)
    {
        var deadline = timeout is { } limit ? DateTime.UtcNow + limit : DateTime.MaxValue;
        while (!process.WaitForExit(100))
        {
            if (cancel.IsCancellationRequested)
            {
                Kill(process);
                return false;
            }
            if (DateTime.UtcNow >= deadline)
            {
                Kill(process);
                return true;
            }
        }
        return false;
    }

    private static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) { /* процесс уже завершился */ }
        catch (System.ComponentModel.Win32Exception) { /* нет прав/kill не удался — процесс всё равно завершится */ }
        catch (NotSupportedException) { }
    }

    private static void DeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
        }
        catch (System.IO.IOException) { /* временный каталог — не повод падать */ }
        catch (UnauthorizedAccessException) { }
    }
}
