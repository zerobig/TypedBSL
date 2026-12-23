using System.Diagnostics;
using System.Text;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Cli;

/// <summary>
/// Команда <c>typedbsl test</c>: компилирует проект тем же конвейером, что и
/// <c>--project</c>, раскладывает сгенерированные модули как библиотеку OneScript
/// (<c>lib/&lt;Модуль&gt;.os</c>) и прогоняет сценарии из поля <c>tests</c>
/// манифеста. Код выхода сценария — вердикт: <c>0</c> — прошёл, иначе провал.
/// Подробности и границы — <c>tools/onescript/README.md</c>.
/// </summary>
public static class TestCommand
{
    /// <summary>
    /// Ищет <c>oscript</c> в <c>PATH</c> (на Windows — с расширениями из
    /// <c>PATHEXT</c>). <c>null</c> — не найден.
    /// </summary>
    public static string? FindOscript()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
            : new[] { "" };

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (trimmed.Length == 0) continue;
            foreach (var ext in extensions)
            {
                string candidate;
                try { candidate = Path.Combine(trimmed, "oscript" + ext); }
                catch (ArgumentException) { continue; }
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        }
        return null;
    }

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
    /// <returns>Код выхода: 0 — все сценарии прошли, 1 — провал или ошибки компиляции, 2 — ошибка запуска.</returns>
    public static int Execute(
        ParsedArgs args, TextWriter stdout, TextWriter stderr,
        PipelineTimings? timings = null, string? oscriptPath = null)
    {
        var manifestPath = ResolveManifestPath(args.ProjectPath);
        if (!File.Exists(manifestPath))
        {
            stderr.WriteLine(
                $"Ошибка: не найден манифест {manifestPath}. " +
                "Каталог проекта задайте через --project <dir|typedbsl.json>.");
            return 2;
        }

        ProjectManifest manifest;
        try
        {
            manifest = ProjectManifest.Load(manifestPath);
        }
        catch (Exception ex) when (ex is System.IO.IOException
            or System.Text.Json.JsonException
            or UnauthorizedAccessException)
        {
            stderr.WriteLine($"Ошибка: не удалось прочитать {manifestPath}: {ex.Message}");
            return 2;
        }

        if (manifest.Tests is null || manifest.Tests.Count == 0)
        {
            stderr.WriteLine(
                "Ошибка: в манифесте нет сценариев тестов — добавьте поле " +
                "\"tests\": [\"<сценарий>.os\", ...] (пути относительно typedbsl.json).");
            return 2;
        }

        // Имена модулей фреймворка заняты: `lib` — плоский каталог, и модуль проекта
        // с тем же именем затёр бы модуль фреймворка (а BSL зовёт модули по имени).
        foreach (var entry in manifest.Modules)
        {
            if (!TestingFramework.IsFrameworkModule(entry.Name)) continue;
            stderr.WriteLine(
                $"Ошибка: имя модуля '{entry.Name}' занято тестовым фреймворком TypedBsl.Testing. " +
                "Переименуйте модуль в typedbsl.json (модули фреймворка: " +
                $"{string.Join(", ", TestingFramework.Modules.Select(m => m.Name))}).");
            return 2;
        }

        var manifestDir = Path.GetDirectoryName(manifestPath)!;
        var (scripts, scriptErrors) = OneScriptTestLayout.PlanScripts(manifest.Tests, manifestDir);
        if (scriptErrors.Count > 0)
        {
            foreach (var error in scriptErrors)
                stderr.WriteLine($"Ошибка: {error}");
            return 2;
        }

        var oscript = oscriptPath ?? FindOscript();
        if (oscript is null || !File.Exists(oscript))
        {
            stderr.WriteLine(
                "Ошибка: не найден oscript (OneScript 2.x). Установите OneScript и добавьте его в PATH: https://oscript.io");
            return 2;
        }

        // Компиляция — тем же конвейером, что и --project: тесты проверяют ровно
        // тот BSL, который попадёт в конфигурацию 1С. Тестовый фреймворк
        // (Утверждения, Тесты) компилируется вместе с проектом: функциональные
        // значения создаются в модулях проекта, а вызываются из раннера, поэтому
        // диспетчер лямбд у них должен быть один — проекта.
        var result = new ProjectPipeline().Run(
            manifestPath, isStrict: args.Strict, lint: args.Lint, timings: timings,
            sourceModules: TestingFramework.SourceModules());

        foreach (var d in result.Diagnostics)
            stderr.WriteLine(
                $"{CliFormat.SeverityText(d.Severity)} ({d.Span.Line}:{d.Span.Column}): {d.Message}");
        if (result.HasErrors) return 1;

        foreach (var m in result.Modules)
        {
            if (!m.Kind.EmitsDirectives()) continue;
            stderr.WriteLine(
                $"Предупреждение: модуль '{m.Name}' ({m.Kind}) генерируется с директивами " +
                "&НаСервере/&НаКлиенте — OneScript их не разбирает. " +
                "Для прогона в OneScript объявите модуль как server-common.");
        }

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
            }

            foreach (var script in scripts)
                File.Copy(script.SourcePath, Path.Combine(workDir, script.FileName), overwrite: true);

            stdout.WriteLine(
                $"Сценариев: {scripts.Count}, модулей в библиотеке: {result.Modules.Count}.");

            var failed = 0;
            foreach (var script in scripts)
            {
                var run = RunOscript(oscript, script.FileName, workDir);
                foreach (var line in run.Output)
                    stdout.WriteLine(Sanitize(line, workDir));

                if (run.ExitCode == 0)
                {
                    stdout.WriteLine($"{script.FileName}: пройден");
                }
                else
                {
                    failed++;
                    stdout.WriteLine($"{script.FileName}: провален (код {run.ExitCode})");
                }
            }

            stdout.WriteLine($"Итог: сценариев: {scripts.Count}, провалов: {failed}.");
            return failed == 0 ? 0 : 1;
        }
        finally
        {
            if (args.Keep)
                stderr.WriteLine($"Рабочий каталог сохранён: {workDir}");
            else
                DeleteDirectory(workDir);
        }
    }

    /// <summary>
    /// Убирает из вывода сценария путь временного каталога: OneScript печатает
    /// ошибку как <c>{Модуль &lt;путь&gt; / Ошибка в строке: N / текст}</c>, и
    /// случайный <c>typedbsl-test-a9599b2e</c> в сообщении только мешает.
    /// </summary>
    private static string Sanitize(string line, string workDir)
    {
        var prefix = workDir + Path.DirectorySeparatorChar;
        return line.Replace(prefix, "");
    }

    private static (int ExitCode, IReadOnlyList<string> Output) RunOscript(
        string oscriptPath, string scriptName, string workDir)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = oscriptPath,
            WorkingDirectory = workDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            // Кодировку вывода не навязываем: oscript пишет в кодировке консоли
            // (UTF-8 в терминале с CP 65001, OEM 866 без неё), а по умолчанию
            // Process берёт ровно Console.OutputEncoding — то же самое.
            StandardOutputEncoding = Console.OutputEncoding,
            StandardErrorEncoding = Console.OutputEncoding,
        };
        startInfo.ArgumentList.Add(scriptName);

        var output = new List<string>();
        using var process = new Process { StartInfo = startInfo };
        process.OutputDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Add(e.Data); };
        process.ErrorDataReceived += (_, e) => { if (e.Data is not null) lock (output) output.Add(e.Data); };

        process.Start();
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        process.WaitForExit();
        return (process.ExitCode, output);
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

