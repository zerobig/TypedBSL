using System.Diagnostics;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Testing;
using Xunit;

/// <summary>
/// Кросс-проектный диспетчер: значение функции, созданное в одном TypedBSL-проекте
/// (библиотека), вызывается из другого (потребитель) — и наоборот.
///
/// Таблица диспетчера знает только лямбды своего проекта, поэтому значение несёт
/// поле <c>Dispatcher</c> — имя runtime-модуля проекта-создателя, и чужой
/// диспетчер передаёт вызов туда (поздним связыванием через <c>Вычислить</c>).
/// </summary>
public class CrossProjectDispatcherTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-xproj-" + Guid.NewGuid().ToString("N"));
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

    private static string N(string s) => s.Replace("\r\n", "\n");


    // ───────────── Библиотека и потребитель ─────────────

    /// <summary>
    /// Библиотека: экспортные функции работы со значениями-функциями.
    /// <c>Применить</c> зовёт переданную лямбду (значение из чужого проекта),
    /// <c>Пятёрка</c> возвращает свою лямбду, <c>Удвоитель</c> — лямбду с двумя
    /// параметрами (её зовут с одним аргументом: недостающий слот — Неопределено).
    /// </summary>
    private const string LibraryModule = """
        Функция Применить(Ф: (Число) => Число, X: Число): Число Экспорт
            Возврат Ф(X);
        КонецФункции

        Функция Пятёрка(): () => Число Экспорт
            Возврат () => 5;
        КонецФункции

        Функция Удвоитель(): (Число, Число) => Число Экспорт
            Возврат (А, Б) => А * 2;
        КонецФункции
        """;

    /// <summary>Декларация библиотеки в проекте-потребителе.</summary>
    private const string LibraryDeclaration = """
        Функция Применить(Ф: (Число) => Число, X: Число): Число Экспорт
        КонецФункции

        Функция Пятёрка(): () => Число Экспорт
        КонецФункции

        Функция Удвоитель(): (Число, Число) => Число Экспорт
        КонецФункции
        """;

    /// <summary>
    /// Потребитель: свою лямбду отдаёт в библиотеку, лямбды библиотеки зовёт сам.
    /// Итог: 5*2 + 5 + 1*2 = 17.
    /// </summary>
    private const string ConsumerModule = """
        Функция Тест(): Число Экспорт
            Перем Р: Число;
            Перем Ф: () => Число;
            Перем Д: (Число, Число) => Число;
            Р = Схемы.Применить(З => З * 2, 5);
            Ф = Схемы.Пятёрка();
            Д = Схемы.Удвоитель();
            Возврат Р + Ф() + Д(1);
        КонецФункции
        """;

    private static TempProject LibProject()
    {
        var p = new TempProject("""
        { "version": 1, "name": "zod-1c", "modules": [
            { "file": "Схемы.tbsl", "name": "Схемы", "kind": "server-common" }
        ] }
        """);
        p.Write("Схемы.tbsl", LibraryModule);
        return p;
    }

    private static TempProject AppProject()
    {
        var p = new TempProject("""
        { "version": 1, "name": "app", "modules": [
            { "file": "Потребитель.tbsl", "name": "Потребитель", "kind": "server-common" },
            { "file": "extern/Схемы.d.tbsl", "name": "Схемы", "external": true }
        ] }
        """);
        p.Write("Потребитель.tbsl", ConsumerModule);
        p.Write("extern/Схемы.d.tbsl", LibraryDeclaration);
        return p;
    }

    // ───────────── ABI значения ─────────────

    [Fact]
    public void Lambda_Value_Carries_Dispatcher_Of_Creator_Project()
    {
        using var app = AppProject();

        var result = new ProjectPipeline().Run(app.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var consumer = result.Modules.Single(m => m.Name == "Потребитель");
        // Значение помнит runtime-модуль проекта-создателя: по нему чужой
        // диспетчер найдёт, кому передать вызов.
        Assert.Contains(
            "Новый Структура(\"Module, Name, Dispatcher\", \"Потребитель\", " +
            "\"__typedbsl_lambda_Потребитель__0\", \"__typedbsl_runtime_server_app\")",
            consumer.Code);
    }

    [Fact]
    public void Client_Lambda_Value_Carries_Client_Dispatcher()
    {
        // Клиентский контекст устроен так же: свой runtime-модуль
        // (__typedbsl_runtime_client_<проект>) и своё значение с Dispatcher.
        using var p = new TempProject("""
        { "version": 1, "name": "app", "modules": [
            { "file": "Cli.tbsl", "name": "Cli", "kind": "client-common" }
        ] }
        """);
        p.Write("Cli.tbsl", """
        Функция Тест(X: Число): Число Экспорт
            Ф = З => З * 2;
            Возврат Ф(X);
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var cli = result.Modules.Single(m => m.Name == "Cli");
        Assert.Contains(
            "Новый Структура(\"Module, Name, Dispatcher\", \"Cli\", " +
            "\"__typedbsl_lambda_Cli__0\", \"__typedbsl_runtime_client_app\")",
            cli.Code);
    }

    // ───────────── Fallback диспетчера ─────────────

    [Fact]
    public void Dispatcher_Delegates_Foreign_Lambda_To_Creator_Project()
    {
        using var lib = LibProject();

        var result = new ProjectPipeline().Run(lib.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var runtime = result.Modules.Single(m => m.Name == "__typedbsl_runtime_server_zod_1c");
        var code = N(runtime.Code);

        // Своя таблица не нашла лямбду → зовём диспетчер проекта из значения.
        Assert.Contains(
            "Возврат Вычислить(__lambda.Dispatcher + \".__typedbsl_invoke_1(__lambda, __a_0)\");",
            code);
        Assert.Contains(
            "Возврат Вычислить(__lambda.Dispatcher + \".__typedbsl_invoke_0(__lambda)\");",
            code);
        // Свой же модуль и имена не из runtime-пространства — исключение, а не
        // рекурсия: таблица устарела либо значение подделано.
        Assert.Contains("Если __lambda.Dispatcher = \"__typedbsl_runtime_server_zod_1c\"", code);
        Assert.Contains("НЕ СтрНачинаетсяС(__lambda.Dispatcher, \"__typedbsl_runtime_\")", code);
        // Значение без поля Dispatcher (форма, модуль объекта, single-file).
        Assert.Contains("но создана без runtime-диспетчера", code);
    }

    [Fact]
    public void Runtime_Dispatcher_Has_Every_Arity_From_Zero()
    {
        // Лямбда с двумя параметрами, вызываемая с одним аргументом, требует
        // диспетчера арности 1 в проекте-создателе — даже если сам он такой
        // вызов не пишет. Поэтому арности 0..max строятся всегда.
        using var lib = LibProject();

        var result = new ProjectPipeline().Run(lib.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var runtime = result.Modules.Single(m => m.Name == "__typedbsl_runtime_server_zod_1c").Code;
        Assert.Contains("Функция __typedbsl_invoke_0(__lambda) Экспорт", runtime);
        Assert.Contains(
            "Функция __typedbsl_invoke_1(__lambda, __a_0 = Неопределено) Экспорт", runtime);
        Assert.Contains(
            "Функция __typedbsl_invoke_2(__lambda, __a_0 = Неопределено, __a_1 = Неопределено) Экспорт",
            runtime);
    }

    // ───────────── Сквозной прогон (нужен OneScript) ─────────────

    [Fact]
    public void Cross_Project_Lambdas_Work_In_Both_Directions()
    {
        var oscript = OscriptLocator.Find();
        if (oscript is null) return;

        using var lib = LibProject();
        using var app = AppProject();

        var libResult = new ProjectPipeline().Run(lib.ManifestPath);
        Assert.False(libResult.HasErrors, string.Join("; ", libResult.Diagnostics));
        var appResult = new ProjectPipeline().Run(app.ManifestPath);
        Assert.False(appResult.HasErrors, string.Join("; ", appResult.Diagnostics));

        // Слияние двух отдельно скомпилированных проектов в одну конфигурацию 1С:
        // модули обоих лежат в одной библиотеке, runtime-модули — разные.
        var run = Path.Combine(Path.GetTempPath(), "typedbsl-xproj-run-" + Guid.NewGuid().ToString("N"));
        var libraryDir = Path.Combine(run, OneScriptTestLayout.LibraryDirectoryName);
        Directory.CreateDirectory(libraryDir);
        try
        {
            foreach (var m in libResult.Modules.Concat(appResult.Modules))
            {
                Assert.EndsWith(".bsl", m.RelativePath);
                File.WriteAllText(
                    Path.Combine(libraryDir, OneScriptTestLayout.ModuleFileName(m.Name)),
                    m.Code);
            }

            var script = Path.Combine(run, "run.os");
            File.WriteAllText(script, """
                #Использовать "./lib"
                Сообщить(Потребитель.Тест());
                """);

            var (exit, stdout, stderr) = RunOscript(oscript, script, run);

            Assert.Equal(0, exit);
            Assert.Equal("17", stdout.Trim());
            Assert.Empty(stderr.Trim());
        }
        finally
        {
            try { Directory.Delete(run, recursive: true); } catch { }
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunOscript(
        string oscriptPath, string scriptPath, string runDir)
    {
        var psi = new ProcessStartInfo(oscriptPath)
        {
            WorkingDirectory = runDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        psi.ArgumentList.Add(scriptPath);

        using var process = Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }
    }
