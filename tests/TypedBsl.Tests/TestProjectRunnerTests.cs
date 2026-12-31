using TypedBsl.Compiler.Codegen;
using TypedBsl.Testing;
using Xunit;

/// <summary>
/// Общий раннер прогона (<see cref="TestProjectRunner"/>) — один и тот же для
/// <c>typedbsl test</c> и для Test Explorer'а (LSP). Здесь — ошибки запуска и
/// сквозной прогон фреймворка <c>Тесты.tbsl</c> в OneScript (пропускается, если
/// <c>oscript</c> не установлен).
/// </summary>
public class TestProjectRunnerTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-runner-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            File.WriteAllText(ManifestPath, manifest);
        }

        public void Write(string relativePath, string content)
        {
            var full = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "tools", "onescript", "smoke.os")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            $"Корень репозитория не найден (искали tools/onescript/smoke.os) от '{AppContext.BaseDirectory}'.");
    }

    private const string SuiteSource = """
        Процедура Зарегистрировать() Экспорт
            Тесты.Набор("Арифметика");
            Тесты.Кейс("Сложение", () => {
                Утверждения.Равно(4, 2 + 2);
            });
            Тесты.Кейс("Умножение", () => {
                Утверждения.Равно(6, 2 * 3);
            });
        КонецПроцедуры
        """;

    // ───────────── Ошибки запуска ─────────────

    [Fact]
    public void Run_Without_Manifest_Is_RunError()
    {
        var run = TestProjectRunner.Run(
            Path.Combine(Path.GetTempPath(), "no-such-" + Guid.NewGuid().ToString("N"), "typedbsl.json"));

        Assert.Equal(TestProjectRunStatus.RunError, run.Status);
        Assert.Contains(run.Errors, e => e.Contains("не найден манифест"));
    }

    [Fact]
    public void Run_Without_Tests_Field_Is_RunError()
    {
        using var p = new TempProject("""{ "version": 1, "modules": [] }""");

        var run = TestProjectRunner.Run(p.ManifestPath);

        Assert.Equal(TestProjectRunStatus.RunError, run.Status);
        Assert.Contains(run.Errors, e => e.Contains("нет сценариев тестов"));
    }

    [Fact]
    public void Run_Rejects_Module_Named_As_Framework_Module()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Тесты.tbsl", "kind": "server-common", "name": "Тесты" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("Тесты.tbsl", "Процедура Зарегистрировать() Экспорт КонецПроцедуры");
        p.Write("smoke.os", "Сообщить(\"не дойдёт\");");

        var run = TestProjectRunner.Run(p.ManifestPath);

        Assert.Equal(TestProjectRunStatus.RunError, run.Status);
        Assert.Contains(run.Errors, e => e.Contains("занято тестовым фреймворком"));
    }

    [Fact]
    public void Run_With_Unknown_Oscript_Is_RunError()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [], "tests": ["smoke.os"] }
        """);
        p.Write("smoke.os", "Сообщить(\"не дойдёт\");");

        var run = TestProjectRunner.Run(p.ManifestPath, new TestRunSettings
        {
            OscriptPath = Path.Combine(p.Root, "no-such-oscript.exe"),
        });

        Assert.Equal(TestProjectRunStatus.RunError, run.Status);
        Assert.Contains(run.Errors, e => e.Contains("не найден oscript"));
    }

    // ───────────── Сквозной прогон (нужен OneScript) ─────────────

    private static TempProject FrameworkProject()
    {
        var p = new TempProject("""
        { "version": 1, "name": "proj", "modules": [
            { "file": "ТестыАрифметика.tbsl", "kind": "server-common", "name": "ТестыАрифметика" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("ТестыАрифметика.tbsl", SuiteSource);
        // Тот же лаунчер, что и в репозитории: он читает аргументы отбора.
        File.Copy(
            Path.Combine(RepoRoot(), "tools", "onescript", "smoke.os"),
            Path.Combine(p.Root, "smoke.os"));
        return p;
    }

    [Fact]
    public void Run_Executes_Framework_Cases()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = FrameworkProject();

        var run = TestProjectRunner.Run(p.ManifestPath);

        Assert.Equal(TestProjectRunStatus.Ok, run.Status);
        var script = Assert.Single(run.Scripts);
        Assert.True(script.Passed);
        Assert.True(script.Report.Completed);
        Assert.Equal(2, script.Report.Total);
        Assert.Equal(new[] { "Сложение", "Умножение" }, script.Report.Cases.Select(c => c.Case));
        Assert.All(script.Report.Cases, c => Assert.Equal(TestCaseStatus.Passed, c.Status));
    }

    [Fact]
    public void Run_Reports_Skipped_Case()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject("""
        { "version": 1, "name": "proj", "modules": [
            { "file": "ТестыПропуск.tbsl", "kind": "server-common", "name": "ТестыПропуск" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("ТестыПропуск.tbsl", """
        Процедура Зарегистрировать() Экспорт
            Тесты.Набор("Пропуск");
            Тесты.Кейс("Проходит", () => {
                Утверждения.Равно(2, 1 + 1);
            });
            Тесты.Кейс("Пропущен", () => {
                ЕстьДанные: Булево = Ложь;
                Если Не ЕстьДанные Тогда
                    Тесты.Пропустить("нет тестовых данных");
                КонецЕсли;
                Утверждения.Равно(1, 2);
            });
        КонецПроцедуры
        """);
        File.Copy(
            Path.Combine(RepoRoot(), "tools", "onescript", "smoke.os"),
            Path.Combine(p.Root, "smoke.os"));

        var run = TestProjectRunner.Run(p.ManifestPath);

        // Пропуск — не провал: сценарий завершается с кодом 0, провалов нет.
        Assert.Equal(TestProjectRunStatus.Ok, run.Status);
        var script = Assert.Single(run.Scripts);
        Assert.True(script.Passed);
        Assert.True(script.Report.Completed);
        Assert.Equal(2, script.Report.Total);
        Assert.Equal(0, script.Report.Failed);
        Assert.Equal(1, script.Report.Skipped);
        Assert.Equal(TestCaseStatus.Passed, script.Report.Cases[0].Status);
        var skipped = script.Report.Cases[1];
        Assert.Equal(TestCaseStatus.Skipped, skipped.Status);
        Assert.Equal("нет тестовых данных", skipped.Message);
    }

    [Fact]
    public void Run_Filters_By_Suite_And_Case()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = FrameworkProject();

        var run = TestProjectRunner.Run(p.ManifestPath, new TestRunSettings
        {
            FilterSuite = "Арифметика",
            FilterCase = "Сложение",
        });

        Assert.Equal(TestProjectRunStatus.Ok, run.Status);
        var script = Assert.Single(run.Scripts);
        Assert.Equal(1, script.Report.Total);
        Assert.Equal("Сложение", Assert.Single(script.Report.Cases).Case);
    }

    [Fact]
    public void Run_Keeps_Case_Names_Outside_Oem_Encoding()
    {
        // По выводу раннера Test Explorer сопоставляет кейсы с деревом: имена
        // обязаны доходить без искажений. В OEM 866 (кодировка консоли по
        // умолчанию) тире «—» и «ё» терялись, поэтому oscript запускается с
        // `-encoding=utf-8`.
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject("""
        { "version": 1, "name": "proj", "modules": [
            { "file": "ТестыТире.tbsl", "kind": "server-common", "name": "ТестыТире" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("ТестыТире.tbsl", """
        Процедура Зарегистрировать() Экспорт
            Тесты.Набор("Скидки: расчёт");
            Тесты.Кейс("Крупная сумма — 10%, ещё «ё»", () => {
                Утверждения.Равно(100, 100);
            });
        КонецПроцедуры
        """);
        File.Copy(
            Path.Combine(RepoRoot(), "tools", "onescript", "smoke.os"),
            Path.Combine(p.Root, "smoke.os"));

        var run = TestProjectRunner.Run(p.ManifestPath);

        Assert.Equal(TestProjectRunStatus.Ok, run.Status);
        var script = Assert.Single(run.Scripts);
        Assert.Equal("Скидки: расчёт", Assert.Single(script.Report.Cases).Suite);
        Assert.Equal("Крупная сумма — 10%, ещё «ё»", Assert.Single(script.Report.Cases).Case);
    }

    [Fact]
    public void Run_Reports_Compilation_Error()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "kind": "server-common", "name": "A" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("A.tbsl", """
        Функция Плохо(): Число Экспорт
            Возврат "строка";
        КонецФункции
        """);
        p.Write("smoke.os", "Сообщить(\"не дойдёт\");");

        var run = TestProjectRunner.Run(p.ManifestPath, new TestRunSettings { Strict = true });

        Assert.Equal(TestProjectRunStatus.CompileError, run.Status);
        Assert.Contains(
            run.Diagnostics,
            d => d.Severity == TypedBsl.Compiler.Semantics.DiagnosticSeverity.Error);
    }

    [Fact]
    public void Run_Writes_SourceMap_Next_To_Lib_Module()
    {
        // P5-2: карта строк пишется рядом с lib/<Модуль>.os — отладчик OneScript
        // (DAP) получает путь к модулю и находит карту по соглашению об имени.
        if (OscriptLocator.Find() is null) return;

        using var p = FrameworkProject();

        var run = TestProjectRunner.Run(
            p.ManifestPath, new TestRunSettings { KeepWorkDirectory = true });

        Assert.Equal(TestProjectRunStatus.Ok, run.Status);
        var workDir = run.WorkDirectory;
        Assert.NotNull(workDir);
        try
        {
            var osPath = Path.Combine(
                workDir!, OneScriptTestLayout.LibraryDirectoryName,
                OneScriptTestLayout.ModuleFileName("ТестыАрифметика"));
            var mapPath = SourceMapFile.FileNameFor(osPath);
            Assert.True(File.Exists(mapPath), $"Нет карты рядом с {osPath}");

            var map = SourceMapFile.Parse(File.ReadAllText(mapPath));
            Assert.NotNull(map);
            // Строка кейса в сгенерированном модуле ссылается на свою строку исходника.
            var generated = File.ReadAllText(osPath).Replace("\r\n", "\n").Split('\n');
            var line = Array.FindIndex(
                generated, l => l.Contains("Утверждения.Равно(4, 2 + 2);", StringComparison.Ordinal)) + 1;
            Assert.True(line > 0);
            var sourceLine = SuiteSource.Replace("\r\n", "\n").Split('\n')
                .ToList().FindIndex(l => l.Contains("Утверждения.Равно(4, 2 + 2);", StringComparison.Ordinal)) + 1;
            Assert.Equal(sourceLine, map!.SourceLineOf(line));

            // Подсказка source — путь исходника в проекте, а не путь машины.
            var json = File.ReadAllText(mapPath);
            Assert.Contains("\"source\": \"ТестыАрифметика.tbsl\"", json);
            Assert.Contains("\"generated\": \"ТестыАрифметика.os\"", json);
        }
        finally
        {
            try { Directory.Delete(workDir!, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Run_Kills_Script_On_Timeout()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject("""
        { "version": 1, "modules": [], "tests": ["smoke.os"] }
        """);
        p.Write("smoke.os", "Приостановить(10000);");

        var run = TestProjectRunner.Run(p.ManifestPath, new TestRunSettings
        {
            Timeout = TimeSpan.FromMilliseconds(500),
        });

        // Зависший сценарий снимается по таймауту — команда не висит.
        Assert.Equal(TestProjectRunStatus.TestFailure, run.Status);
        Assert.True(Assert.Single(run.Scripts).TimedOut);
    }
}
