using TypedBsl.Cli;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Testing;
using Xunit;

/// <summary>
/// Контракт команды <c>typedbsl test</c>: раскладка прогона
/// (<see cref="OneScriptTestLayout"/>), ошибки запуска и сквозной прогон
/// сценария через OneScript. Сквозные тесты пропускаются, если <c>oscript</c>
/// не установлен (в CI без OneScript это не повод краснеть).
/// </summary>
public class OneScriptTestCommandTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-test-" + Guid.NewGuid().ToString("N"));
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

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "examples", "tests", "typedbsl.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            $"Корень репозитория не найден (искали examples/tests/typedbsl.json) от '{AppContext.BaseDirectory}'.");
    }

    private static ParsedArgs Parsed(string manifestPath, params string[] extra)
    {
        var args = new List<string> { "test", "--project", manifestPath };
        args.AddRange(extra);
        var parsed = ArgumentParser.Parse(args.ToArray());
        Assert.Null(parsed.Error);
        return parsed;
    }

    private const string ModuleSource = """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """;

    // ───────────── Раскладка: поле tests манифеста ─────────────

    [Fact]
    public void PlanScripts_Flattens_Scripts_From_Subdirectories()
    {
        using var p = new TempProject("""{ "version": 1, "modules": [] }""");
        p.Write("tests/smoke.os", "");
        p.Write("other.os", "");

        var (scripts, errors) = OneScriptTestLayout.PlanScripts(
            new[] { "tests/smoke.os", "other.os" }, p.Root);

        Assert.Empty(errors);
        Assert.Equal(new[] { "smoke.os", "other.os" }, scripts.Select(s => s.FileName));
        Assert.All(scripts, s => Assert.True(Path.IsPathRooted(s.SourcePath)));
    }

    [Fact]
    public void PlanScripts_Missing_File_Is_Error()
    {
        using var p = new TempProject("""{ "version": 1, "modules": [] }""");

        var (scripts, errors) = OneScriptTestLayout.PlanScripts(new[] { "nope.os" }, p.Root);

        Assert.Empty(scripts);
        Assert.Contains("Не найден сценарий тестов: nope.os", Assert.Single(errors));
    }

    [Fact]
    public void PlanScripts_Requires_Os_Extension()
    {
        using var p = new TempProject("""{ "version": 1, "modules": [] }""");
        p.Write("smoke.tbsl", "");

        var (scripts, errors) = OneScriptTestLayout.PlanScripts(new[] { "smoke.tbsl" }, p.Root);

        Assert.Empty(scripts);
        Assert.Contains("должен быть скриптом OneScript (.os)", Assert.Single(errors));
    }

    [Fact]
    public void PlanScripts_Duplicate_File_Names_Are_Error()
    {
        using var p = new TempProject("""{ "version": 1, "modules": [] }""");
        p.Write("a/smoke.os", "");
        p.Write("b/smoke.os", "");

        var (scripts, errors) = OneScriptTestLayout.PlanScripts(
            new[] { "a/smoke.os", "b/smoke.os" }, p.Root);

        // Первый сценарий остаётся в плане, второй отбрасывается с ошибкой.
        Assert.Single(scripts);
        Assert.Equal("smoke.os", scripts[0].FileName);
        Assert.Contains("одинаковым именем файла 'smoke.os'", Assert.Single(errors));
    }

    [Fact]
    public void PlanScripts_Empty_Entry_Is_Error()
    {
        using var p = new TempProject("""{ "version": 1, "modules": [] }""");

        var (_, errors) = OneScriptTestLayout.PlanScripts(new[] { "  " }, p.Root);

        Assert.Contains("Пустая запись в поле 'tests'", Assert.Single(errors));
    }

    [Fact]
    public void Module_File_Name_Is_Module_Name_Plus_Os()
    {
        // Сгенерированный BSL зовёт соседей по имени модуля, и OneScript ищет
        // модули каталога по имени файла — значит lib/<Модуль>.os.
        Assert.Equal("Модели.os", OneScriptTestLayout.ModuleFileName("Модели"));
    }

    // ───────────── Ошибки запуска ─────────────

    [Fact]
    public void Execute_Without_Tests_Field_Fails()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" }
        ] }
        """);
        p.Write("A.tbsl", ModuleSource);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = TestCommand.Execute(Parsed(p.ManifestPath), stdout, stderr);

        Assert.Equal(TestCommand.ExitRunError, exit);
        Assert.Contains("в манифесте нет сценариев тестов", stderr.ToString());
    }

    [Fact]
    public void Execute_Without_Manifest_Fails()
    {
        var missing = Path.Combine(
            Path.GetTempPath(), "typedbsl-test-" + Guid.NewGuid().ToString("N"), "typedbsl.json");

        var stderr = new StringWriter();
        var exit = TestCommand.Execute(Parsed(missing), new StringWriter(), stderr);

        Assert.Equal(TestCommand.ExitRunError, exit);
        Assert.Contains("не найден манифест", stderr.ToString());
    }

    [Fact]
    public void Execute_With_Missing_Script_Fails()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" }
        ], "tests": ["nope.os"] }
        """);
        p.Write("A.tbsl", ModuleSource);

        var stderr = new StringWriter();
        var exit = TestCommand.Execute(Parsed(p.ManifestPath), new StringWriter(), stderr);

        Assert.Equal(TestCommand.ExitRunError, exit);
        Assert.Contains("Не найден сценарий тестов: nope.os", stderr.ToString());
    }

    [Fact]
    public void Execute_Without_Oscript_Gives_Install_Hint()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("A.tbsl", ModuleSource);
        p.Write("smoke.os", "Сообщить(\"привет\");");

        var stderr = new StringWriter();
        var exit = TestCommand.Execute(
            Parsed(p.ManifestPath), new StringWriter(), stderr,
            oscriptPath: Path.Combine(p.Root, "no-such-oscript.exe"));

        Assert.Equal(TestCommand.ExitRunError, exit);
        Assert.Contains("не найден oscript", stderr.ToString());
    }

    [Fact]
    public void Execute_With_Compilation_Error_Returns_Three()
    {
        // Без OneScript ошибка компиляции проверяется раньше: oscript нужен
        // только для запуска.
        var oscript = OscriptLocator.Find();
        if (oscript is null) return;

        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("A.tbsl", """
        Функция Плохо(): Число Экспорт
            Возврат "строка";
        КонецФункции
        """);
        p.Write("smoke.os", "Сообщить(\"не дойдёт\");");

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = TestCommand.Execute(
            Parsed(p.ManifestPath, "--strict"), stdout, stderr, oscriptPath: oscript);

        Assert.Equal(TestCommand.ExitCompileError, exit);
        Assert.Contains("Ошибка [type-mismatch] (", stderr.ToString());
        Assert.DoesNotContain("пройден", stdout.ToString());
    }

    // ───────────── Сквозной прогон (нужен OneScript) ─────────────

    [Fact]
    public void Execute_Runs_Script_Against_Generated_Modules()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject("""
        { "version": 1, "name": "proj", "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" }
        ], "tests": ["tests/smoke.os"] }
        """);
        p.Write("A.tbsl", ModuleSource);
        p.Write("tests/smoke.os", """
        #Использовать "./lib"
        Если A.Удвоить(2) <> 4 Тогда
            ВызватьИсключение "ожидалось 4";
        КонецЕсли;
        Сообщить("удвоение работает");
        """);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = TestCommand.Execute(Parsed(p.ManifestPath), stdout, stderr);

        Assert.Equal(0, exit);
        Assert.Contains("удвоение работает", stdout.ToString());
        Assert.Contains("smoke.os: пройден", stdout.ToString());
        Assert.Contains("Итог: сценариев: 1, провалов: 0.", stdout.ToString());
    }

    [Fact]
    public void Execute_Reports_Failed_Script()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject("""
        { "version": 1, "name": "proj", "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("A.tbsl", ModuleSource);
        p.Write("smoke.os", """
        #Использовать "./lib"
        ВызватьИсключение "намеренный провал";
        """);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = TestCommand.Execute(Parsed(p.ManifestPath), stdout, stderr);

        Assert.Equal(TestCommand.ExitTestFailure, exit);
        Assert.Contains("smoke.os: провален", stdout.ToString());
        Assert.Contains("Итог: сценариев: 1, провалов: 1.", stdout.ToString());
        // Путь временного каталога из вывода oscript вычищен.
        Assert.DoesNotContain("typedbsl-test-", stdout.ToString());
    }

    // ───────────── Манифест инструмента в репозитории ─────────────

    [Fact]
    public void Repo_Onescript_Manifest_Has_Runnable_Tests()
    {
        var manifestPath = Path.Combine(RepoRoot(), "examples", "tests", "typedbsl.json");
        var manifest = ProjectManifest.Load(manifestPath);

        Assert.NotNull(manifest.Tests);
        var (scripts, errors) = OneScriptTestLayout.PlanScripts(
            manifest.Tests, Path.GetDirectoryName(manifestPath)!);

        Assert.Empty(errors);
        Assert.NotEmpty(scripts);
    }

    [Fact]
    public void Repo_Onescript_Launcher_Finds_Suites_By_Convention()
    {
        // Лаунчер общий (tools/onescript/smoke.os) и ничего не знает про
        // проект: он берёт из lib модули «Тесты<...>.os» (кроме раннера
        // «Тесты.os») и зовёт их Зарегистрировать(). Значит набор обязан
        // называться «Тесты*», а манифест — подключать именно общий лаунчер.
        var dir = Path.Combine(RepoRoot(), "examples", "tests");
        var manifest = ProjectManifest.Load(Path.Combine(dir, "typedbsl.json"));

        var suites = manifest.Modules
            .Select(m => m.Name)
            .Where(n => n is not null && n.StartsWith("Тесты", StringComparison.Ordinal))
            .ToList();
        Assert.NotEmpty(suites);
        Assert.DoesNotContain("Тесты", suites);

        var launcherPath = Path.GetFullPath(Path.Combine(dir, Assert.Single(manifest.Tests!)));
        Assert.Equal(
            Path.Combine(RepoRoot(), "tools", "onescript", "smoke.os"), launcherPath);

        var launcher = File.ReadAllText(launcherPath);
        Assert.Contains("\"Тесты*.os\"", launcher);
        Assert.Contains("Имя = \"Тесты\"", launcher);
        Assert.All(suites, name => Assert.DoesNotContain(name + ".Зарегистрировать", launcher));
    }

    [Fact]
    public void Repo_Onescript_Manifests_List_Every_Source_Module()
    {
        // Модуль, забытый в манифесте, — файл, который в прогон не попадает:
        // ни его кейсы, ни его фикстуры не компилируются и не исполняются.
        foreach (var project in new[]
        {
            Path.Combine(RepoRoot(), "examples", "src"),
            Path.Combine(RepoRoot(), "examples", "tests"),
        })
        {
            var manifestPath = Path.Combine(project, "typedbsl.json");
            var manifest = ProjectManifest.Load(manifestPath);
            var listed = manifest.Modules
                .Select(m => Path.GetFullPath(Path.Combine(project, m.File)))
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            var sources = Directory
                .EnumerateFiles(project, "*.tbsl", SearchOption.AllDirectories)
                .Where(f => !f.EndsWith(".d.tbsl", StringComparison.OrdinalIgnoreCase))
                .Select(Path.GetFullPath)
                .ToList();

            Assert.NotEmpty(sources);
            Assert.All(sources, f => Assert.Contains(f, listed));
        }
    }

    // ───────────── P5-33: тестовый фреймворк TypedBsl.Testing ─────────────

    [Fact]
    public void Framework_Ships_Assertions_And_Runner()
    {
        // Исходники фреймворка вшиты в сборку CLI: версия фреймворка всегда
        // совпадает с версией кодогенерации, отдельного пакета нет.
        Assert.Equal(new[] { "Утверждения", "Тесты" }, TestingFramework.Modules.Select(m => m.Name));
        Assert.All(TestingFramework.Modules, m => Assert.Contains("Экспорт", m.SourceText));
        Assert.All(TestingFramework.SourceModules(), m => Assert.Equal(ModuleKind.ServerCommon, m.Kind));
    }

    [Fact]
    public void Execute_With_Framework_Module_Name_Clash_Fails()
    {
        // lib — плоский каталог: модуль проекта «Тесты» затёр бы раннер фреймворка.
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "Тесты" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("A.tbsl", ModuleSource);
        p.Write("smoke.os", "Сообщить(\"не дойдёт\");");

        var stderr = new StringWriter();
        var exit = TestCommand.Execute(Parsed(p.ManifestPath), new StringWriter(), stderr);

        Assert.Equal(TestCommand.ExitRunError, exit);
        Assert.Contains("занято тестовым фреймворком", stderr.ToString());
    }

    [Fact]
    public void Execute_Lint_Skips_Framework_Modules()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject("""
        { "version": 1, "name": "proj", "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" },
            { "file": "ТестыA.tbsl", "name": "ТестыA", "kind": "server-common" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("A.tbsl", FrameworkModuleSource);
        p.Write("ТестыA.tbsl", """
        // typedbsl --module-type=server-common --module-name=ТестыA

        Процедура Зарегистрировать() Экспорт
            Тесты.Набор("A");
            Тесты.Кейс("Удвоить: удваивает", () => {
                Утверждения.Равно(4, A.Удвоить(2));
            });
        КонецПроцедуры
        """);
        p.Write("smoke.os", """
        #Использовать "./lib"
        ТестыA.Зарегистрировать();
        Тесты.Запустить();
        """);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = TestCommand.Execute(Parsed(p.ManifestPath, "--lint"), stdout, stderr);

        Assert.Equal(0, exit);
        var warnings = stderr.ToString();
        // Линтер спрашивает bsldoc с модулей проекта, но не с кода фреймворка:
        // его замечания пользователю не адресованы (SourceModule.Lint = false).
        Assert.Contains("std453", warnings);
        Assert.DoesNotContain("'Равно'", warnings);
        Assert.DoesNotContain("'Кейс'", warnings);
        Assert.Contains("Кейсов: 1, провалов: 0", stdout.ToString());
    }

    /// <summary>Модуль под тестом для кейсов фреймворка: функция + падающая функция.</summary>
    private const string FrameworkModuleSource = """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции

        Функция Падает(): Число Экспорт
            ВызватьИсключение "бум";
        КонецФункции
        """;

    [Fact]
    public void Execute_Runs_Framework_Cases()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject("""
        { "version": 1, "name": "proj", "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" },
            { "file": "ТестыA.tbsl", "name": "ТестыA", "kind": "server-common" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("A.tbsl", FrameworkModuleSource);
        p.Write("ТестыA.tbsl", """
        // typedbsl --module-type=server-common --module-name=ТестыA

        Процедура Зарегистрировать() Экспорт
            Тесты.Набор("A");
            Тесты.Кейс("Удвоить: удваивает", () => {
                Утверждения.Равно(4, A.Удвоить(2));
            });
            Тесты.Кейс("Падает: текст исключения", () => {
                Утверждения.ЕстьИсключение(() => A.Падает(), "бум");
            });
        КонецПроцедуры
        """);
        p.Write("smoke.os", """
        #Использовать "./lib"
        ТестыA.Зарегистрировать();
        Итог = Тесты.Запустить();
        Если Итог.Провалов > 0 Тогда
            ЗавершитьРаботу(1);
        КонецЕсли;
        """);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = TestCommand.Execute(Parsed(p.ManifestPath), stdout, stderr);

        Assert.Equal(0, exit);
        Assert.Empty(stderr.ToString());
        var output = stdout.ToString();
        Assert.Contains("ok   Удвоить: удваивает", output);
        Assert.Contains("ok   Падает: текст исключения", output);
        Assert.Contains("Кейсов: 2, провалов: 0", output);
        Assert.Contains("smoke.os: пройден", output);
    }

    [Fact]
    public void Execute_Reports_Failed_Framework_Case()
    {
        if (OscriptLocator.Find() is null) return;

        using var p = new TempProject("""
        { "version": 1, "name": "proj", "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" },
            { "file": "ТестыA.tbsl", "name": "ТестыA", "kind": "server-common" }
        ], "tests": ["smoke.os"] }
        """);
        p.Write("A.tbsl", FrameworkModuleSource);
        p.Write("ТестыA.tbsl", """
        // typedbsl --module-type=server-common --module-name=ТестыA

        Процедура Зарегистрировать() Экспорт
            Тесты.Набор("A");
            Тесты.Кейс("Намеренный провал", () => {
                Утверждения.Равно(1, 2, "сообщение кейса");
            });
        КонецПроцедуры
        """);
        p.Write("smoke.os", """
        #Использовать "./lib"
        ТестыA.Зарегистрировать();
        Итог = Тесты.Запустить();
        Если Итог.Провалов > 0 Тогда
            ЗавершитьРаботу(1);
        КонецЕсли;
        """);

        var stdout = new StringWriter();
        var stderr = new StringWriter();
        var exit = TestCommand.Execute(Parsed(p.ManifestPath), stdout, stderr);

        Assert.Equal(TestCommand.ExitTestFailure, exit);
        var output = stdout.ToString();
        Assert.Contains("FAIL Намеренный провал", output);
        Assert.Contains("сообщение кейса: ожидается 1, получено 2", output);
        Assert.Contains("smoke.os: провален", output);
    }
}
