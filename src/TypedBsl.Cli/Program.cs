using Antlr4.Runtime;
using TypedBsl.Cli;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Extern;

// ─── package mode: менеджер пакетов (подкоманда `typedbsl package …`) ───
// Ветка до ArgumentParser: у команды свои глаголы и свои коды выхода (0/1/2).
if (args.Length > 0 && string.Equals(args[0], "package", StringComparison.OrdinalIgnoreCase))
    return PackageCommand.Execute(args[1..], Console.Out, Console.Error);

// ─── metadata mode: объекты метаданных вклада (подкоманда `typedbsl metadata …`) ───
// PKG-7h: `add` создаёт XML вклада и правит манифест, `list` показывает состав.
if (args.Length > 0 && string.Equals(args[0], "metadata", StringComparison.OrdinalIgnoreCase))
    return MetadataCommand.Execute(args[1..], Console.Out, Console.Error);

var parsed = ArgumentParser.Parse(args);

// P3-19: --timings — замеры по этапам. Печатаются в stderr по завершении
// (stdout остаётся чистым: там код BSL или диагностики для --diagnostics-only).
var timings = parsed.ShowTimings ? new PipelineTimings() : null;

foreach (var w in parsed.Warnings)
    Console.Error.WriteLine($"Предупреждение: {w}");

if (parsed.Error is not null)
{
    Console.Error.WriteLine($"Ошибка: {parsed.Error}");
    return 2;
}

if (parsed.ShowVersion)
{
    Console.WriteLine($"typedbsl {ArgumentParser.Version}");
    return 0;
}

if (parsed.ShowHelp)
{
    PrintHelp();
    return 0;
}

// ─── test mode: прогон сценариев из поля tests манифеста (подкоманда `typedbsl test`) ───
if (parsed.Test)
{
    if (parsed.SourcePath is not null || parsed.OutputPath is not null
        || parsed.OutputDir is not null || parsed.GenExternInput is not null
        || parsed.Init || parsed.ShowTree || parsed.ShowTokens)
    {
        Console.Error.WriteLine(
            "Ошибка: `typedbsl test` не сочетается с исходным файлом, --out, --out-dir, " +
            "--init, --gen-extern, --tree и --tokens. Проект задаётся через --project <dir|typedbsl.json>.");
        return 2;
    }

    return Finish(TestCommand.Execute(parsed, Console.Out, Console.Error, timings));
}

// ─── watch mode: пересборка проекта при изменении файлов (подкоманда `typedbsl watch`) ───
// P5-47: dev-loop для выгрузки в 1С. Цикл бесконечный (выход — Ctrl+C),
// поэтому коды Finish() здесь не печатаются.
if (parsed.Watch)
    return WatchCommand.Execute(parsed, Console.Out, Console.Error);

// ─── init mode: создать/дополнить typedbsl.json по *.tbsl в каталоге проекта ───
if (parsed.Init)
{
    if (parsed.SourcePath is not null || parsed.OutputPath is not null
        || parsed.OutputDir is not null || parsed.GenExternInput is not null)
    {
        Console.Error.WriteLine(
            "Ошибка: --init не сочетается с исходным файлом, --out, --out-dir " +
            "и --gen-extern. Каталог манифеста задайте через --project <dir|typedbsl.json>.");
        return 2;
    }

    var manifestPath = ResolveInitManifestPath(parsed.ProjectPath);
    try
    {
        var init = ProjectInitializer.Initialize(manifestPath);

        foreach (var w in init.Warnings)
            Console.Error.WriteLine($"Предупреждение: {w}");

        if (init.Created)
            Console.WriteLine($"Инициализирован {manifestPath} (модулей: {init.Added.Count}).");
        else if (init.Added.Count > 0)
            Console.WriteLine($"Обновлён {manifestPath}: добавлено модулей — {init.Added.Count}.");
        else
            Console.WriteLine(
                $"{manifestPath} уже актуален (модулей: {init.Manifest.Modules.Count}).");

        foreach (var e in init.Added)
            Console.WriteLine($"  + {e.File} ({e.Name}{(e.External ? ", внешний" : "")})");

        return 0;
    }
    catch (Exception ex) when (ex is System.IO.IOException
        or System.Text.Json.JsonException
        or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"Ошибка: не удалось инициализировать {manifestPath}: {ex.Message}");
        return 2;
    }
}

// ─── gen-extern mode ───
if (parsed.GenExternInput is not null)
{
    if (parsed.ProjectPath is not null && parsed.OutputPath is null)
    {
        Console.Error.WriteLine(
            "Ошибка: --project вместе с --gen-extern требует --out <file.d.tbsl>: " +
            "декларацию нужно сохранить, чтобы прописать её в typedbsl.json.");
        return 2;
    }

    var bslSource = File.ReadAllText(parsed.GenExternInput);
    var moduleName = InferModuleName(parsed.GenExternInput);
    // P-7: `.tbsl` — исходник TypedBSL (типы уже в AST: Record'ы, алиасы,
    // сигнатуры; bsldoc не нужен). `.bsl` — скомпилированный модуль, типы из
    // bsldoc-комментариев (как было).
    ExternDeclarationGenerator.Result gen;
    try
    {
        gen = parsed.GenExternInput.EndsWith(".tbsl", StringComparison.OrdinalIgnoreCase)
            ? new TypedBslDeclarationGenerator().Generate(bslSource, moduleName)
            : new ExternDeclarationGenerator().Generate(bslSource, moduleName);
    }
    catch (InvalidOperationException ex)
    {
        Console.Error.WriteLine($"Ошибка: {ex.Message}");
        return 2;
    }

    foreach (var u in gen.UnknownTypes)
        Console.Error.WriteLine($"Неизвестный тип (оставлен без аннотации): {u}");

    if (parsed.OutputPath is not null)
    {
        // Каталог декларации (например, extern/) может ещё не существовать.
        var outDir = Path.GetDirectoryName(Path.GetFullPath(parsed.OutputPath));
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        File.WriteAllText(parsed.OutputPath, gen.Declaration);
    }
    else
        Console.Write(gen.Declaration);

    // --project — сразу прописать декларацию в typedbsl.json (идемпотентно),
    // чтобы модуль участвовал в выводе типов без ручной правки манифеста.
    if (parsed.ProjectPath is not null)
    {
        try
        {
            var projectFull = Path.GetFullPath(parsed.ProjectPath);
            var manifest = ProjectManifest.Load(projectFull);
            var manifestDir = Path.GetDirectoryName(projectFull)!;
            // OutputPath не null: проверено выше (--project требует --out).
            var relFile = Path.GetRelativePath(
                manifestDir, Path.GetFullPath(parsed.OutputPath!)).Replace('\\', '/');

            if (manifest.RegisterExternalDeclaration(relFile, moduleName))
            {
                manifest.Save(projectFull);
                Console.Error.WriteLine(
                    $"Внешний модуль '{moduleName}' ({relFile}) прописан в typedbsl.json.");
            }
            else
            {
                Console.Error.WriteLine(
                    $"Внешний модуль '{moduleName}' ({relFile}) уже прописан в typedbsl.json.");
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException
            or System.Text.Json.JsonException
            or InvalidOperationException
            or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Ошибка: не удалось прописать модуль в typedbsl.json: {ex.Message}");
            return 2;
        }
    }

    return 0;
}

// ─── Project mode ───
if (parsed.ProjectPath is not null)
{
    if (parsed.SourcePath is not null)
    {
        Console.Error.WriteLine(
            "Ошибка: нельзя сочетать --project и позиционный файл исходника.");
        return 2;
    }
    if (parsed.OutputDir is null)
    {
        Console.Error.WriteLine(
            "Ошибка: с --project обязателен --out-dir.");
        return 2;
    }
    if (parsed.OutputPath is not null)
    {
        Console.Error.WriteLine(
            "Ошибка: с --project нельзя использовать --out — нужен --out-dir.");
        return 2;
    }

    var result = new ProjectPipeline().Run(
        parsed.ProjectPath, isStrict: parsed.Strict, lint: parsed.Lint, timings: timings);

    if (parsed.DiagnosticsOnly)
    {
        foreach (var d in result.Diagnostics)
            Console.WriteLine($"{CliFormat.DiagnosticLine(d)}");
        return Finish(result.HasErrors ? 1 : 0);
    }

    foreach (var d in result.Diagnostics)
        Console.Error.WriteLine($"{CliFormat.DiagnosticLine(d)}");

    if (result.HasErrors) return Finish(1);

    Directory.CreateDirectory(parsed.OutputDir);

    var runtimeModules = result.Modules
        .Where(m => m.Name.StartsWith(GeneratedNames.RuntimeModulePrefix, StringComparison.Ordinal))
        .ToList();
    var userModules = result.Modules
        .Where(m => !m.Name.StartsWith(GeneratedNames.RuntimeModulePrefix, StringComparison.Ordinal))
        .ToList();

    foreach (var m in runtimeModules)
    {
        // P4-29: путь модуля нормализуется и удерживается внутри --out-dir.
        var path = OutputPaths.Resolve(parsed.OutputDir, m.RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, m.Code);
        Console.Error.WriteLine($"Сгенерирован (runtime): {path}");
    }
    foreach (var m in userModules)
    {
        // P4-29: путь модуля нормализуется и удерживается внутри --out-dir.
        var path = OutputPaths.Resolve(parsed.OutputDir, m.RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, m.Code);
        Console.Error.WriteLine($"Сгенерирован: {path}");

        // P5-2: карта строк рядом с .bsl (Модуль.bsl.map).
        if (!parsed.NoSourceMap
            && SourceMapWriter.Write(path, m.Map, m.SourcePath, m.RelativePath) is { } mapPath)
            Console.Error.WriteLine($"Карта строк: {mapPath}");
    }

    // Подсказка по развёртыванию
    if (runtimeModules.Count > 0)
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine("Напоминание о развёртывании:");
        foreach (var rt in runtimeModules)
        {
            var flags = rt.Kind == ModuleKind.ServerCommon
                ? "Сервер = Истина, ВнешнееСоединение = Истина"
                : "Клиент (управляемое приложение) = Истина, ВнешнееСоединение = Истина";
            Console.Error.WriteLine(
                $"  • Добавьте '{rt.Name}.bsl' как общий модуль конфигурации ({flags}).");
        }
        Console.Error.WriteLine(
            "  • Runtime-модули связываются автоматически — в пользовательские модули ничего добавлять не нужно.");
        Console.Error.WriteLine(
            "  • В имени runtime-модуля — суффикс проекта (поле 'name' в typedbsl.json или имя каталога): " +
            "у библиотеки и её потребителя свои диспетчеры, в одной конфигурации они не конфликтуют.");
    }

    return Finish(0);
}

// ─── Single-file mode ───

if (parsed.SourcePath is not null)
{
    var ext = Path.GetExtension(parsed.SourcePath);
    if (string.Equals(ext, ".bsl", StringComparison.OrdinalIgnoreCase) && !parsed.Force)
    {
        Console.Error.WriteLine(
            $"Предупреждение: у '{parsed.SourcePath}' расширение '.bsl', а исходники Typed BSL обычно используют '.tbsl'.");
        Console.Error.WriteLine(
            "         Если вы уверены, что это исходник Typed BSL, запустите с --force.");
        Console.Error.WriteLine(
            "         (Подать на вход уже сгенерированный .bsl — частая ошибка.)");
        return 2;
    }
}

var source = parsed.SourcePath is not null
    ? File.ReadAllText(parsed.SourcePath)
    : """
      Перем Исходные: Массив;

      Функция УдвоитьВсе()
          Возврат Преобразовать(Исходные, x => x * 2);
      КонецФункции
      """;

var parseResult = Measure("Разбор", () => new BslParserService().Parse(source));

if (!parseResult.Success)
{
    foreach (var e in parseResult.Errors)
        Console.Error.WriteLine($"Ошибка разбора {e}");
    return Finish(1);
}

if (parsed.ShowTree) Console.WriteLine(parseResult.TreeText);
if (parsed.ShowTokens)
{
    var vocab = BSLLexer.DefaultVocabulary;
    foreach (var t in parseResult.Tokens.GetTokens())
    {
        if (t.Channel != TokenConstants.DefaultChannel) continue;
        Console.WriteLine($"{vocab.GetSymbolicName(t.Type) ?? t.Type.ToString()}: '{t.Text}'");
    }
}

var moduleAst = Measure("AST", () => new AstBuilder().Build(parseResult.Tree));
var pipeline = parsed.Lint
    ? CompilationPipeline.CreateWithLint()
    : CompilationPipeline.CreateDefault();
// `.d.tbsl` — только объявления: тел нет, поэтому --lint применяет к нему
// правила уровня сигнатур и bsldoc (иначе «нет Возврат» на каждой сигнатуре).
var declarationsOnly = parsed.SourcePath is not null
    && ProjectInitializer.IsDeclarationFile(parsed.SourcePath);
var pipelineResult = pipeline
    .Run(moduleAst,
         isStrict: parsed.Strict,
         moduleKind: parsed.ModuleKind,
         sourceText: source,
         timings: timings,
         declarationsOnly: declarationsOnly);

var effectiveKind = pipelineResult.ModuleKind;
var emitDirectives = !parsed.NoDirectives && effectiveKind.EmitsDirectives();

if (parsed.DiagnosticsOnly)
{
    var diagnostics = new List<Diagnostic>(pipelineResult.Diagnostics);
    if (!pipelineResult.HasErrors)
    {
        var cg = Measure("Кодогенерация", () => new BslCodeGenerator().Generate(
            pipelineResult.FinalModule, emitDirectives: emitDirectives));
        diagnostics.AddRange(cg.Diagnostics);
    }
    foreach (var d in diagnostics)
        Console.WriteLine($"{CliFormat.DiagnosticLine(d)}");
    return Finish(diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ? 1 : 0);
}

foreach (var d in pipelineResult.Diagnostics)
    Console.Error.WriteLine($"{CliFormat.DiagnosticLine(d)}");

if (pipelineResult.HasErrors) return Finish(1);

var codegen = Measure("Кодогенерация", () => new BslCodeGenerator().Generate(
    pipelineResult.FinalModule, emitDirectives: emitDirectives));
foreach (var d in codegen.Diagnostics)
    Console.Error.WriteLine($"{CliFormat.DiagnosticLine(d)}");

if (!codegen.Success) return Finish(1);

if (parsed.OutputPath is not null)
{
    File.WriteAllText(parsed.OutputPath, codegen.Code);
    Console.Error.WriteLine($"BSL записан в {parsed.OutputPath}");

    // P5-2: карта строк рядом с .bsl (тот же файл + .map). Подсказки путей —
    // относительно каталога карты, как и в проектном режиме: абсолютный путь
    // исходника сделал бы карту непереносимой.
    if (!parsed.NoSourceMap
        && SourceMapWriter.Write(
            parsed.OutputPath, codegen.Map,
            source: SourceMapWriter.HintPath(
                Path.GetDirectoryName(Path.GetFullPath(parsed.OutputPath))!,
                Path.GetFullPath(parsed.SourcePath!)),
            generated: Path.GetFileName(parsed.OutputPath)) is { } mapPath)
        Console.Error.WriteLine($"Карта строк: {mapPath}");
}
else
{
    Console.Write(codegen.Code);
}

return Finish(0);

// P3-19: --timings — таблица замеров по этапам в stderr перед выходом.
int Finish(int exitCode)
{
    if (timings is not null)
        Console.Error.Write(timings.Format("Время по этапам:"));
    return exitCode;
}

// P3-19: замер этапа; без --timings (timings == null) — просто вызов.
T Measure<T>(string name, Func<T> action)
    => timings is null ? action() : timings.Measure(name, action);

static string InferModuleName(string path)
{
    // CommonModules/<Name>/Ext/Module.bsl → <Name>; иначе — имя файла без расширения.
    var parts = path.Replace('/', '\\').Split('\\');
    var idx = Array.FindIndex(
        parts, p => p.Equals("CommonModules", StringComparison.OrdinalIgnoreCase));
    if (idx >= 0 && idx + 1 < parts.Length)
        return parts[idx + 1];
    return Path.GetFileNameWithoutExtension(path);
}

static string ResolveInitManifestPath(string? projectPath)
{
    if (string.IsNullOrEmpty(projectPath))
        return Path.Combine(Directory.GetCurrentDirectory(), "typedbsl.json");

    // Для --init --project — это «куда»: каталог (тогда + typedbsl.json) или файл манифеста.
    var isDirectory = projectPath.EndsWith('\\') || projectPath.EndsWith('/')
        || Directory.Exists(projectPath);
    var full = Path.GetFullPath(projectPath);
    return isDirectory ? Path.Combine(full, "typedbsl.json") : full;
}

static void PrintHelp()
{
    Console.WriteLine("Компилятор TypedBsl — BSL с проверкой типов, лямбдами, обобщениями и функциями высшего порядка.");
    Console.WriteLine();
    Console.WriteLine("Использование:");
    Console.WriteLine("  typedbsl [опции] [input.tbsl]");
    Console.WriteLine("  typedbsl --project typedbsl.json --out-dir <dir> [опции]");
    Console.WriteLine("  typedbsl --init [--project <dir|typedbsl.json>]");
    Console.WriteLine("  typedbsl metadata add <вид> <Имя> [--attr \"Имя: Тип\"]… [--project <dir>]");
    Console.WriteLine("  typedbsl metadata list [--project <dir|typedbsl.json>]");
    Console.WriteLine("  typedbsl test [--project <dir|typedbsl.json>] [--strict] [--lint] [--keep]");
    Console.WriteLine("                [--filter <Набор[/Кейс]>] [--timeout <сек>] [--junit <file>]");
    Console.WriteLine("  typedbsl watch --project <dir|typedbsl.json> --out-dir <dir> [--strict] [--lint]");
    Console.WriteLine("                (пересборка .bsl при изменении файлов проекта; выход — Ctrl+C)");
    Console.WriteLine();
    Console.WriteLine("Опции:");
    Console.WriteLine("  --out <path>          Режим одного файла: записать сгенерированный BSL в файл");
    Console.WriteLine("  --out-dir <dir>       Режим проекта: каталог вывода (обязателен с --project)");
    Console.WriteLine("  --project <path>      Режим проекта: путь к typedbsl.json");
    Console.WriteLine("                        (с --init: целевой каталог или путь манифеста)");
    Console.WriteLine("  --init                Создать или дополнить typedbsl.json по *.tbsl/*.d.tbsl");
    Console.WriteLine("                        в каталоге проекта (существующие записи сохраняются)");
    Console.WriteLine("  --keep                (test) Не удалять временный каталог прогона (путь печатается)");
    Console.WriteLine("  --filter <Набор[/Кейс]>  (test) Прогнать кейсы одного набора или один кейс");
    Console.WriteLine("  --timeout <сек>       (test) Снять сценарий, если он идёт дольше указанного времени");
    Console.WriteLine("                        Коды выхода test: 0 — прошло, 1 — провал теста,");
    Console.WriteLine("                        2 — ошибка запуска, 3 — ошибка компиляции");
    Console.WriteLine("  --junit <file>        (test) Записать отчёт о прогоне в формате JUnit XML (для CI)");
    Console.WriteLine("  --gen-extern <file>   Декларация .d.tbsl: из .tbsl (типы из исходника), из .bsl (из bsldoc)");
    Console.WriteLine("                        Вместе с --out и --project прописывает её в typedbsl.json");
    Console.WriteLine($"  --module-type <t>     {ModuleKindExtensions.ValidKindNames}");
    Console.WriteLine("                        (по умолчанию: server). Только режим одного файла.");
    Console.WriteLine("                        В режиме проекта kind берётся из манифеста/control comment.");
    Console.WriteLine("                        object-module/manager-module — модули объекта и менеджера 1С");
    Console.WriteLine("                        (вид и имя — из config-path манифеста: Document.Заказ).");

    Console.WriteLine("  --no-directives       Не выводить &НаКлиенте/&НаСервере (только один файл)");
    Console.WriteLine("  --no-sourcemap        Не писать карту строк рядом с .bsl (Модуль.bsl.map, P5-2)");
    Console.WriteLine("  --strict              Считать несовпадение типов ошибкой (по умолчанию: предупреждение)");
    Console.WriteLine("  --lint                Включить проверки корректности (43 правила: функция без типа");
    Console.WriteLine("                        возврата, объявленный возврат без 'Возврат', недостижимый код,");
    Console.WriteLine("                        X = X, пустой 'Исключение', дубли условий/веток, СтрШаблон,");
    Console.WriteLine("                        сравнение с Истина/Неопределено, тернарники, пустой блок,");
    Console.WriteLine("                        ЭтотОбъект, Перейти, вложенность, много Возврат, bsldoc и др.;");
    Console.WriteLine("                        реестр — docs/lint-rules.md)");
    Console.WriteLine("                        Подавление на месте: // typedbsl-lint-disable-next-line <код>");
    Console.WriteLine("  --tree                Напечатать дерево разбора ANTLR (отладка, только один файл)");
    Console.WriteLine("  --tokens              Напечатать токены лексера (отладка, только один файл)");
    Console.WriteLine("  --diagnostics-only    Напечатать диагностики и выйти");
    Console.WriteLine("  --timings             Время по этапам: разбор -> AST -> проходы -> кодогенерация");
    Console.WriteLine("  --force               Не проверять расширение .tbsl (только один файл)");
    Console.WriteLine("  --version             Напечатать версию и выйти");
    Console.WriteLine("  -h, --help            Показать справку");
    Console.WriteLine();
    Console.WriteLine("Формы флагов:");
    Console.WriteLine("  --out file.bsl        два аргумента (через пробел)");
    Console.WriteLine("  --out=file.bsl        один аргумент (через =)");
    Console.WriteLine();
    Console.WriteLine("Соглашение об именах файлов:");
    Console.WriteLine("  .tbsl — исходник Typed BSL (вы пишете его)");
    Console.WriteLine("  .bsl  — сгенерированный обычный BSL (не подавайте его на вход)");
}
