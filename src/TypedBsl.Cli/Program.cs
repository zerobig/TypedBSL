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

var parsed = ArgumentParser.Parse(args);

foreach (var w in parsed.Warnings)
    Console.Error.WriteLine($"Warning: {w}");

if (parsed.Error is not null)
{
    Console.Error.WriteLine($"Error: {parsed.Error}");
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

// ─── init mode: создать/дополнить typedbsl.json по *.tbsl в каталоге проекта ───
if (parsed.Init)
{
    if (parsed.SourcePath is not null || parsed.OutputPath is not null
        || parsed.OutputDir is not null || parsed.GenExternInput is not null)
    {
        Console.Error.WriteLine(
            "Error: --init cannot be combined with a source file, --out, --out-dir " +
            "or --gen-extern. Use --project <dir|typedbsl.json> to pick the manifest location.");
        return 2;
    }

    var manifestPath = ResolveInitManifestPath(parsed.ProjectPath);
    try
    {
        var init = ProjectInitializer.Initialize(manifestPath);

        foreach (var w in init.Warnings)
            Console.Error.WriteLine($"Warning: {w}");

        if (init.Created)
            Console.WriteLine($"Initialized {manifestPath} ({init.Added.Count} module(s)).");
        else if (init.Added.Count > 0)
            Console.WriteLine($"Updated {manifestPath}: {init.Added.Count} module(s) added.");
        else
            Console.WriteLine(
                $"{manifestPath} is up to date ({init.Manifest.Modules.Count} module(s)).");

        foreach (var e in init.Added)
            Console.WriteLine($"  + {e.File} ({e.Name}{(e.External ? ", external" : "")})");

        return 0;
    }
    catch (Exception ex) when (ex is System.IO.IOException
        or System.Text.Json.JsonException
        or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"Error: cannot initialize {manifestPath}: {ex.Message}");
        return 2;
    }
}

// ─── gen-extern mode ───
if (parsed.GenExternInput is not null)
{
    if (parsed.ProjectPath is not null && parsed.OutputPath is null)
    {
        Console.Error.WriteLine(
            "Error: --project with --gen-extern requires --out <file.d.tbsl>: " +
            "declaration must be saved to register it in typedbsl.json.");
        return 2;
    }

    var bslSource = File.ReadAllText(parsed.GenExternInput);
    var moduleName = InferModuleName(parsed.GenExternInput);
    var gen = new ExternDeclarationGenerator().Generate(bslSource, moduleName);

    foreach (var u in gen.UnknownTypes)
        Console.Error.WriteLine($"Unknown type (left unannotated): {u}");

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
                    $"Registered external module '{moduleName}' ({relFile}) in typedbsl.json.");
            }
            else
            {
                Console.Error.WriteLine(
                    $"External module '{moduleName}' ({relFile}) is already registered in typedbsl.json.");
            }
        }
        catch (Exception ex) when (ex is System.IO.IOException
            or System.Text.Json.JsonException
            or InvalidOperationException
            or UnauthorizedAccessException)
        {
            Console.Error.WriteLine($"Error: cannot register in typedbsl.json: {ex.Message}");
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
            "Error: Cannot mix --project and positional source file.");
        return 2;
    }
    if (parsed.OutputDir is null)
    {
        Console.Error.WriteLine(
            "Error: --out-dir is required with --project.");
        return 2;
    }
    if (parsed.OutputPath is not null)
    {
        Console.Error.WriteLine(
            "Error: Cannot use --out with --project. Use --out-dir.");
        return 2;
    }

    var result = new ProjectPipeline().Run(parsed.ProjectPath, isStrict: parsed.Strict, lint: parsed.Lint);

    if (parsed.DiagnosticsOnly)
    {
        foreach (var d in result.Diagnostics)
            Console.WriteLine($"{d.Severity} ({d.Span.Line}:{d.Span.Column}): {d.Message}");
        return result.HasErrors ? 1 : 0;
    }

    foreach (var d in result.Diagnostics)
        Console.Error.WriteLine($"{d.Severity} ({d.Span.Line}:{d.Span.Column}): {d.Message}");

    if (result.HasErrors) return 1;

    Directory.CreateDirectory(parsed.OutputDir);

    var runtimeModules = result.Modules
        .Where(m => m.Name.StartsWith(GeneratedNames.RuntimeModulePrefix, StringComparison.Ordinal))
        .ToList();
    var userModules = result.Modules
        .Where(m => !m.Name.StartsWith(GeneratedNames.RuntimeModulePrefix, StringComparison.Ordinal))
        .ToList();

    foreach (var m in runtimeModules)
    {
        var path = Path.Combine(parsed.OutputDir, m.RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, m.Code);
        Console.Error.WriteLine($"Generated (runtime): {path}");
    }
    foreach (var m in userModules)
    {
        var path = Path.Combine(parsed.OutputDir, m.RelativePath);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, m.Code);
        Console.Error.WriteLine($"Generated: {path}");
    }

    // Подсказка по развёртыванию
    if (runtimeModules.Count > 0)
    {
        Console.Error.WriteLine();
        Console.Error.WriteLine("Deploy reminder:");
        foreach (var rt in runtimeModules)
        {
            var flags = rt.Name == GeneratedNames.ServerRuntimeModuleName
                ? "Сервер = Истина, ВнешнееСоединение = Истина"
                : "Клиент (управляемое приложение) = Истина, ВнешнееСоединение = Истина";
            Console.Error.WriteLine(
                $"  • Add '{rt.Name}.bsl' as a Common Module in your config ({flags}).");
        }
        Console.Error.WriteLine(
            "  • Runtime modules are wired automatically — nothing to add to user modules.");
    }

    return 0;
}

// ─── Single-file mode ───

if (parsed.SourcePath is not null)
{
    var ext = Path.GetExtension(parsed.SourcePath);
    if (string.Equals(ext, ".bsl", StringComparison.OrdinalIgnoreCase) && !parsed.Force)
    {
        Console.Error.WriteLine(
            $"Warning: '{parsed.SourcePath}' has extension '.bsl', but Typed BSL sources usually use '.tbsl'.");
        Console.Error.WriteLine(
            "         If you're sure this is a Typed BSL source, re-run with --force.");
        Console.Error.WriteLine(
            "         (Feeding an already-generated .bsl back into the compiler is a common mistake.)");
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

var parseResult = new BslParserService().Parse(source);

if (!parseResult.Success)
{
    foreach (var e in parseResult.Errors)
        Console.Error.WriteLine($"Parse error {e}");
    return 1;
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

var moduleAst = new AstBuilder().Build(parseResult.Tree);
var pipeline = parsed.Lint
    ? CompilationPipeline.CreateWithLint()
    : CompilationPipeline.CreateDefault();
var pipelineResult = pipeline
    .Run(moduleAst,
         isStrict: parsed.Strict,
         moduleKind: parsed.ModuleKind,
         sourceText: source);

var effectiveKind = pipelineResult.ModuleKind;
var emitDirectives = !parsed.NoDirectives && effectiveKind.EmitsDirectives();

if (parsed.DiagnosticsOnly)
{
    var diagnostics = new List<Diagnostic>(pipelineResult.Diagnostics);
    if (!pipelineResult.HasErrors)
    {
        var cg = new BslCodeGenerator().Generate(
            pipelineResult.FinalModule, emitDirectives: emitDirectives);
        diagnostics.AddRange(cg.Diagnostics);
    }
    foreach (var d in diagnostics)
        Console.WriteLine($"{d.Severity} ({d.Span.Line}:{d.Span.Column}): {d.Message}");
    return diagnostics.Any(d => d.Severity == DiagnosticSeverity.Error) ? 1 : 0;
}

foreach (var d in pipelineResult.Diagnostics)
    Console.Error.WriteLine($"{d.Severity} ({d.Span.Line}:{d.Span.Column}): {d.Message}");

if (pipelineResult.HasErrors) return 1;

var codegen = new BslCodeGenerator().Generate(
    pipelineResult.FinalModule, emitDirectives: emitDirectives);
foreach (var d in codegen.Diagnostics)
    Console.Error.WriteLine($"{d.Severity} ({d.Span.Line}:{d.Span.Column}): {d.Message}");

if (!codegen.Success) return 1;

if (parsed.OutputPath is not null)
{
    File.WriteAllText(parsed.OutputPath, codegen.Code);
    Console.Error.WriteLine($"Generated BSL written to {parsed.OutputPath}");
}
else
{
    Console.Write(codegen.Code);
}

return 0;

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
    Console.WriteLine("TypedBsl compiler — type-checked BSL with lambdas, generics and higher-order functions.");
    Console.WriteLine();
    Console.WriteLine("Usage:");
    Console.WriteLine("  typedbsl [options] [input.tbsl]");
    Console.WriteLine("  typedbsl --project typedbsl.json --out-dir <dir> [options]");
    Console.WriteLine("  typedbsl --init [--project <dir|typedbsl.json>]");
    Console.WriteLine();
    Console.WriteLine("Options:");
    Console.WriteLine("  --out <path>          Single-file mode: write generated BSL to file");
    Console.WriteLine("  --out-dir <dir>       Project mode: output directory (required with --project)");
    Console.WriteLine("  --project <path>      Project mode: path to typedbsl.json");
    Console.WriteLine("                        (with --init: target directory or manifest path)");
    Console.WriteLine("  --init                Create or extend typedbsl.json from *.tbsl/*.d.tbsl");
    Console.WriteLine("                        found in the project directory (existing entries kept)");
    Console.WriteLine("  --gen-extern <file>   Generate .d.tbsl declaration from a BSL module (reads bsldoc)");
    Console.WriteLine("                        With --out and --project also registers it in typedbsl.json");
    Console.WriteLine($"  --module-type <t>     {ModuleKindExtensions.ValidKindNames}");
    Console.WriteLine("                        (default: server). Single-file only.");
    Console.WriteLine("                        In project mode, kind comes from manifest/control comment.");
    Console.WriteLine("  --no-directives       Never emit &НаКлиенте/&НаСервере (single-file only)");
    Console.WriteLine("  --strict              Fail on type mismatches (default: warn)");
    Console.WriteLine("  --lint                Enable correctness lint checks (unused type params,");
    Console.WriteLine("                        function without return type, declared return without 'Возврат')");
    Console.WriteLine("  --tree                Print ANTLR parse tree (debug, single-file only)");
    Console.WriteLine("  --tokens              Print lexer tokens (debug, single-file only)");
    Console.WriteLine("  --diagnostics-only    Print diagnostics and exit");
    Console.WriteLine("  --force               Bypass .tbsl extension check (single-file only)");
    Console.WriteLine("  --version             Print version and exit");
    Console.WriteLine("  -h, --help            Show help");
    Console.WriteLine();
    Console.WriteLine("Flag forms:");
    Console.WriteLine("  --out file.bsl        two arguments (space)");
    Console.WriteLine("  --out=file.bsl        one argument (equals)");
    Console.WriteLine();
    Console.WriteLine("Input convention:");
    Console.WriteLine("  .tbsl — Typed BSL source (you write this)");
    Console.WriteLine("  .bsl  — generated standard BSL (do not feed back)");
}
