using System.Xml.Linq;
using TypedBsl.Cli;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Testing;
using Xunit;

/// <summary>
/// P5-37: машинный отчёт <c>typedbsl test --junit &lt;file&gt;</c>.
/// Отчёт строится из <see cref="TestProjectRun"/> (там уже всё разобрано из
/// вывода раннера), поэтому основная часть тестов — без OneScript: прогон
/// собирается руками. Сквозные — под условием <c>OscriptLocator.Find()</c>.
/// </summary>
public class JUnitReportTests
{
    // ───────────── helpers ─────────────

    private static TestCaseOutcome Passed(string suite, string name)
        => new(suite, name, TestCaseStatus.Passed, "");

    private static TestCaseOutcome Failed(string suite, string name, string message)
        => new(suite, name, TestCaseStatus.Failed, message);

    private static TestCaseOutcome Skipped(string suite, string name, string reason)
        => new(suite, name, TestCaseStatus.Skipped, reason);

    private static TestScriptRun Script(
        string name, TestRunReport report, int exitCode = 0, bool timedOut = false,
        IReadOnlyList<string>? output = null, double seconds = 0.412)
        => new(name, exitCode, output ?? Array.Empty<string>(), report, timedOut)
        {
            Duration = TimeSpan.FromSeconds(seconds),
        };

    private static TestProjectRun Run(params TestScriptRun[] scripts)
        => new(TestProjectRunStatus.Ok, [], [], [], scripts, null);

    private static XDocument Parse(string xml)
    {
        var doc = XDocument.Parse(xml);
        // CI-панели читают файл как UTF-8; декларация должна это подтверждать.
        Assert.Equal("utf-8", doc.Declaration?.Encoding);
        return doc;
    }

    // ───────────── обычный прогон ─────────────

    [Fact]
    public void Render_Passed_Cases_Gives_Testsuite_Per_Script()
    {
        var report = new TestRunReport(
            new[] { Passed("Арифметика", "Сложение"), Passed("Арифметика", "Умножение") },
            Total: 2, Failed: 0, Completed: true);
        var xml = JUnitReport.Render(Run(Script("smoke.os", report)));

        Assert.StartsWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>\n", xml);
        var root = Parse(xml).Root!;
        Assert.Equal("testsuites", root.Name.LocalName);
        Assert.Equal("typedbsl test", (string?)root.Attribute("name"));
        Assert.Equal("2", (string?)root.Attribute("tests"));
        Assert.Equal("0", (string?)root.Attribute("failures"));
        Assert.Equal("0", (string?)root.Attribute("errors"));
        Assert.Equal("0", (string?)root.Attribute("skipped"));

        var suite = Assert.Single(root.Elements("testsuite"));
        Assert.Equal("smoke.os", (string?)suite.Attribute("name"));
        Assert.Equal("2", (string?)suite.Attribute("tests"));
        // Время — на сценарий: по кейсам таймеров нет.
        Assert.Equal("0.412", (string?)suite.Attribute("time"));

        var cases = suite.Elements("testcase").ToList();
        Assert.Equal(2, cases.Count);
        Assert.Equal("Арифметика", (string?)cases[0].Attribute("classname"));
        Assert.Equal("Сложение", (string?)cases[0].Attribute("name"));
        Assert.Empty(cases[0].Elements());
        Assert.Equal("Умножение", (string?)cases[1].Attribute("name"));
    }

    [Fact]
    public void Render_Failure_Carries_First_Line_As_Message_And_Escapes_Xml()
    {
        var message = "Ожидалось <6> & \"пять\", получено 4\nподробности: 2 + 2";
        var report = new TestRunReport(
            new[] { Failed("Арифметика", "Сложение", message) },
            Total: 1, Failed: 1, Completed: true);
        var xml = JUnitReport.Render(Run(Script("smoke.os", report)));

        Assert.Contains("&lt;6&gt; &amp; \"пять\"", xml);
        var doc = Parse(xml);
        var failure = Assert.Single(doc.Descendants("failure"));
        Assert.Equal("Ожидалось <6> & \"пять\", получено 4", (string?)failure.Attribute("message"));
        Assert.Contains("подробности: 2 + 2", failure.Value);
        Assert.Equal("1", (string?)doc.Root!.Attribute("failures"));
        Assert.Equal("0", (string?)doc.Root!.Attribute("errors"));
    }

    [Fact]
    public void Render_Skipped_Case_Has_Skipped_Element_With_Reason()
    {
        var report = new TestRunReport(
            new[] { Passed("Пропуск", "Проходит"), Skipped("Пропуск", "Пропущен", "нет тестовых данных") },
            Total: 2, Failed: 0, Completed: true, Skipped: 1);
        var xml = JUnitReport.Render(Run(Script("smoke.os", report)));

        var doc = Parse(xml);
        var skipped = Assert.Single(doc.Descendants("skipped"));
        Assert.Equal("нет тестовых данных", (string?)skipped.Attribute("message"));
        Assert.Equal("1", (string?)doc.Root!.Attribute("skipped"));
        // Пропуск — не провал: failure-элементов нет.
        Assert.Empty(doc.Descendants("failure"));
    }

    // ───────────── сценарий сломался целиком ─────────────

    [Fact]
    public void Render_Script_Without_Summary_Adds_Error_Case()
    {
        var report = new TestRunReport(
            new[] { Passed("Арифметика", "Сложение") }, Total: 1, Failed: 0, Completed: false);
        var script = Script("smoke.os", report, exitCode: 1,
            output: new[] { "Ошибка в строке: 7", "деление на ноль" });
        var xml = JUnitReport.Render(Run(script));

        var doc = Parse(xml);
        var suite = Assert.Single(doc.Descendants("testsuite"));
        Assert.Equal("1", (string?)suite.Attribute("errors"));
        Assert.Equal("2", (string?)suite.Attribute("tests"));

        var error = Assert.Single(doc.Descendants("error"));
        Assert.Contains("не дошёл до итоговой строки", (string?)error.Attribute("message"));
        Assert.Contains("код выхода 1", (string?)error.Attribute("message"));
        Assert.Contains("деление на ноль", error.Value);
        Assert.Equal(JUnitReport.WholeScriptCaseName, (string?)error.Parent!.Attribute("name"));
        // Кейс до падения всё равно попал в отчёт.
        Assert.Contains(doc.Descendants("testcase"), t => (string?)t.Attribute("name") == "Сложение");
    }

    [Fact]
    public void Render_TimedOut_Script_Adds_Timeout_Error_Case()
    {
        var script = Script("smoke.os", TestRunReport.Empty, exitCode: -1, timedOut: true,
            output: new[] { "== Набор" });
        var xml = JUnitReport.Render(Run(script));

        var error = Assert.Single(Parse(xml).Descendants("error"));
        Assert.Equal("Сценарий снят по таймауту", (string?)error.Attribute("message"));
    }

    [Fact]
    public void Render_Non_Zero_Exit_Without_Failed_Cases_Adds_Error_Case()
    {
        // Например, отбор не совпал ни с одним кейсом: итоговая строка есть,
        // кейсов ноль, а код выхода 1 («пустой зелёный прогон» — тоже поломка).
        var report = new TestRunReport(Array.Empty<TestCaseOutcome>(), 0, 0, Completed: true);
        var script = Script("smoke.os", report, exitCode: 1,
            output: new[] { "Кейсов: 0, провалов: 0 — отбор не совпал ни с одним кейсом." });
        var xml = JUnitReport.Render(Run(script));

        var error = Assert.Single(Parse(xml).Descendants("error"));
        Assert.Equal("Сценарий завершился с кодом 1", (string?)error.Attribute("message"));
    }

    // ───────────── компиляция и запуск не удались ─────────────

    [Fact]
    public void Render_Compile_Error_Gives_Error_Suite()
    {
        var run = new TestProjectRun(
            TestProjectRunStatus.CompileError, [], [
                new Diagnostic(new SourceSpan(3, 5, 3, 6), "Неизвестный тип 'Х'")
            ], [], [], null);
        var xml = JUnitReport.Render(run);

        var doc = Parse(xml);
        var suite = Assert.Single(doc.Descendants("testsuite"));
        Assert.Equal(JUnitReport.CompileErrorSuiteName, (string?)suite.Attribute("name"));
        Assert.Equal("1", (string?)doc.Root!.Attribute("tests"));
        Assert.Equal("1", (string?)doc.Root!.Attribute("errors"));

        var error = Assert.Single(doc.Descendants("error"));
        Assert.Equal("Проект не скомпилировался", (string?)error.Attribute("message"));
        Assert.Equal("Ошибка (3:5): Неизвестный тип 'Х'", error.Value);
    }

    [Fact]
    public void Render_Compile_Error_Prints_Diagnostic_Code()
    {
        // P4-30: код диагностики — часть контракта, он же в JUnit-XML, поэтому
        // правило CI `grep '[unknown-type]'` работает и по отчёту, и по логу.
        var run = new TestProjectRun(
            TestProjectRunStatus.CompileError, [], [
                new Diagnostic(new SourceSpan(3, 5, 3, 6), "Неизвестный тип 'Х'",
                    DiagnosticSeverity.Error, DiagnosticCodes.UnknownType) { File = "Модуль.tbsl" }
            ], [], [], null);
        var xml = JUnitReport.Render(run);

        var error = Assert.Single(Parse(xml).Descendants("error"));
        Assert.Equal("Ошибка [unknown-type] (Модуль.tbsl:3:5): Неизвестный тип 'Х'", error.Value);
    }

    [Fact]
    public void Render_Run_Error_Gives_Error_Suite()
    {
        var run = new TestProjectRun(
            TestProjectRunStatus.RunError,
            new[] { "не найден oscript (OneScript 2.x). Установите OneScript и добавьте его в PATH" },
            [], [], [], null);
        var xml = JUnitReport.Render(run);

        var doc = Parse(xml);
        var suite = Assert.Single(doc.Descendants("testsuite"));
        Assert.Equal(JUnitReport.RunErrorSuiteName, (string?)suite.Attribute("name"));
        var error = Assert.Single(doc.Descendants("error"));
        Assert.Equal("Запуск не состоялся", (string?)error.Attribute("message"));
        Assert.Contains("не найден oscript", error.Value);
    }

    // ───────────── запись в файл ─────────────

    [Fact]
    public void Write_Creates_Directory_And_File_Without_Bom()
    {
        var root = Path.Combine(Path.GetTempPath(), "typedbsl-junit-" + Guid.NewGuid().ToString("N"));
        try
        {
            var path = Path.Combine(root, "reports", "junit.xml");
            JUnitReport.Write(Run(Script("smoke.os",
                new TestRunReport(new[] { Passed("Арифметика", "Сложение") }, 1, 0, true))), path);

            Assert.True(File.Exists(path));
            var bytes = File.ReadAllBytes(path);
            Assert.Equal((byte)'<', bytes[0]);   // без BOM: сразу XML-декларация
            Parse(File.ReadAllText(path));
        }
        finally
        {
            try { if (Directory.Exists(root)) Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // ───────────── CLI: --junit ─────────────

    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-junit-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            File.WriteAllText(ManifestPath, manifest);
        }

        public void Write(string rel, string content)
        {
            var full = Path.Combine(Root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ArgParser_Accepts_Junit_Path()
    {
        var spaced = ArgumentParser.Parse(new[] { "test", "--junit", "out/junit.xml" });
        Assert.Null(spaced.Error);
        Assert.Equal("out/junit.xml", spaced.JUnitPath);

        var inline = ArgumentParser.Parse(new[] { "test", "--junit=out/junit.xml" });
        Assert.Equal("out/junit.xml", inline.JUnitPath);

        // Без флага отчёт не пишется.
        Assert.Null(ArgumentParser.Parse(new[] { "test" }).JUnitPath);

        // Значение обязательно (как у --out/--filter).
        Assert.NotNull(ArgumentParser.Parse(new[] { "test", "--junit" }).Error);
    }

    [Fact]
    public void Execute_Writes_JUnit_On_Compile_Error()
    {
        var oscript = OscriptLocator.Find();
        if (oscript is null) return;

        using var p = new TempProject("""
        { "version": 1, "name": "proj", "modules": [
            { "file": "Сломанный.tbsl", "kind": "server-common", "name": "Сломанный" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("Сломанный.tbsl", """
        Функция Плохая(): Число Экспорт
            Возврат "строка";
        КонецФункции
        """);
        p.Write("smoke.os", "Сообщить(\"не дойдёт\");");
        var junit = Path.Combine(p.Root, "reports", "junit.xml");

        var args = ArgumentParser.Parse(new[]
        {
            "test", "--project", p.ManifestPath, "--strict", "--junit", junit,
        });
        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var code = TestCommand.Execute(args, stdout, stderr, oscriptPath: oscript);

        Assert.Equal(TestCommand.ExitCompileError, code);
        Assert.True(File.Exists(junit));
        var doc = Parse(File.ReadAllText(junit));
        var error = Assert.Single(doc.Descendants("error"));
        Assert.Equal("Проект не скомпилировался", (string?)error.Attribute("message"));
        Assert.Matches(@"Ошибка \[[a-z][a-z0-9-]+\] \(", error.Value);
        Assert.Contains("Отчёт JUnit записан", stderr.ToString());
    }

    [Fact]
    public void Execute_Writes_JUnit_After_Run()
    {
        var oscript = OscriptLocator.Find();
        if (oscript is null) return;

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
                Тесты.Пропустить("нет тестовых данных");
            });
        КонецПроцедуры
        """);
        File.Copy(
            Path.Combine(RepoRoot(), "tools", "onescript", "smoke.os"),
            Path.Combine(p.Root, "smoke.os"));
        var junit = Path.Combine(p.Root, "junit.xml");

        var args = ArgumentParser.Parse(new[] { "test", "--project", p.ManifestPath, "--junit", junit });
        var code = TestCommand.Execute(
            args, new StringWriter(), new StringWriter(), oscriptPath: oscript);

        Assert.Equal(0, code);
        var doc = Parse(File.ReadAllText(junit));
        var root = doc.Root!;
        Assert.Equal("2", (string?)root.Attribute("tests"));
        Assert.Equal("0", (string?)root.Attribute("failures"));
        Assert.Equal("0", (string?)root.Attribute("errors"));
        Assert.Equal("1", (string?)root.Attribute("skipped"));

        var cases = doc.Descendants("testcase").ToList();
        Assert.Equal(2, cases.Count);
        Assert.Equal("Пропуск", (string?)cases[0].Attribute("classname"));
        Assert.Equal("Проходит", (string?)cases[0].Attribute("name"));
        Assert.Empty(cases[0].Elements());
        Assert.Equal("Пропущен", (string?)cases[1].Attribute("name"));
        Assert.Equal("нет тестовых данных",
            (string?)Assert.Single(cases[1].Elements("skipped")).Attribute("message"));

        var suite = Assert.Single(doc.Descendants("testsuite"));
        Assert.Equal("smoke.os", (string?)suite.Attribute("name"));
        // Время сценария настоящее: число с точкой (InvariantCulture).
        Assert.Matches(@"^\d+(\.\d+)?$", (string?)suite.Attribute("time"));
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
}
