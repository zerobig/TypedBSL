using System.Reflection;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Cli;

/// <summary>
/// Разбор аргументов CLI. Подерживает обе формы value-флагов:
///   --out file.bsl
///   --out=file.bsl
///
/// Позиционный аргумент может быть только один (sourcePath). Второй
/// позиционный — ошибка, чтобы молча не перезаписывать путь (именно на это
/// мы наткнулись: `module-type=form` без `--` принималось за второй sourcePath).
/// </summary>
public static class ArgumentParser
{
    public static ParsedArgs Parse(string[] args)
    {
        // `typedbsl test …` — подкоманда прогона тестов: первый аргумент ровно
        // "test". Остальные флаги разбираются как обычно (--project, --strict…).
        var test = args.Length > 0
            && string.Equals(args[0], "test", StringComparison.OrdinalIgnoreCase);
        // `typedbsl watch …` — то же: первый аргумент ровно "watch" (P5-47).
        var watch = args.Length > 0
            && string.Equals(args[0], "watch", StringComparison.OrdinalIgnoreCase);
        var start = test || watch ? 1 : 0;

        string? sourcePath = null;
        string? outputPath = null;
        string? projectPath = null;
        string? outputDir = null;
        string? genExternInput = null;
        var showTree = false;
        var showTokens = false;
        var diagnosticsOnly = false;
        var force = false;
        var strict = false;
        var lint = false;
        var noDirectives = false;
        var noSourceMap = false;
        var showVersion = false;
        var showHelp = false;
        var init = false;
        var showTimings = false;
        var keep = false;
        string? testFilter = null;
        int? timeoutSeconds = null;
        string? junitPath = null;
        var moduleKind = ModuleKind.Server;
        var warnings = new List<string>();

        for (int i = start; i < args.Length; i++)
        {
            var arg = args[i];
            string? inlineValue = null;

            // --flag=value
            if (arg.StartsWith("--") && arg.Contains('='))
            {
                var eq = arg.IndexOf('=');
                inlineValue = arg[(eq + 1)..];
                arg = arg[..eq];
            }

            switch (arg)
            {
                case "--out":
                    if (!TryTakeValue(args, ref i, inlineValue, out var outVal, out var err))
                        return Fail(err);
                    outputPath = outVal;
                    break;

                case "--project":
                    if (!TryTakeValue(args, ref i, inlineValue, out var projPath, out var perr))
                        return Fail(perr);
                    projectPath = projPath;
                    break;

                case "--out-dir":
                    if (!TryTakeValue(args, ref i, inlineValue, out var outDir, out var oerr))
                        return Fail(oerr);
                    outputDir = outDir;
                    break;

                case "--gen-extern":
                    if (!TryTakeValue(args, ref i, inlineValue, out var genPath, out var gerr))
                        return Fail(gerr);
                    genExternInput = genPath;
                    break;

                case "--module-type":
                    if (!TryTakeValue(args, ref i, inlineValue, out var mType, out err))
                        return Fail(err);
                    if (!ModuleKindExtensions.TryParse(mType, out moduleKind))
                        return Fail($"Неизвестный --module-type '{mType}'. " +
                                    $"Ожидается: {ModuleKindExtensions.ValidKindNames}.");
                    break;

                case "--tree":
                    RejectInlineValue(inlineValue, "--tree", warnings);
                    showTree = true;
                    break;

                case "--tokens":
                    RejectInlineValue(inlineValue, "--tokens", warnings);
                    showTokens = true;
                    break;

                case "--diagnostics-only":
                    RejectInlineValue(inlineValue, "--diagnostics-only", warnings);
                    diagnosticsOnly = true;
                    break;

                case "--force":
                    RejectInlineValue(inlineValue, "--force", warnings);
                    force = true;
                    break;

                case "--strict":
                    RejectInlineValue(inlineValue, "--strict", warnings);
                    strict = true;
                    break;

                case "--lint":
                    RejectInlineValue(inlineValue, "--lint", warnings);
                    lint = true;
                    break;

                case "--no-directives":
                    RejectInlineValue(inlineValue, "--no-directives", warnings);
                    noDirectives = true;
                    break;

                case "--no-sourcemap":
                    RejectInlineValue(inlineValue, "--no-sourcemap", warnings);
                    noSourceMap = true;
                    break;

                case "--version":
                    RejectInlineValue(inlineValue, "--version", warnings);
                    showVersion = true;
                    break;

                case "--init":
                    RejectInlineValue(inlineValue, "--init", warnings);
                    init = true;
                    break;

                case "--keep":
                    RejectInlineValue(inlineValue, "--keep", warnings);
                    keep = true;
                    break;

                case "--filter":
                    if (!TryTakeValue(args, ref i, inlineValue, out var filter, out var ferr))
                        return Fail(ferr);
                    testFilter = filter;
                    break;

                case "--timeout":
                    if (!TryTakeValue(args, ref i, inlineValue, out var timeout, out var terr))
                        return Fail(terr);
                    if (!int.TryParse(timeout, out var seconds) || seconds <= 0)
                        return Fail($"Неверное значение --timeout '{timeout}': ожидается целое число секунд > 0.");
                    timeoutSeconds = seconds;
                    break;

                case "--timings":
                    RejectInlineValue(inlineValue, "--timings", warnings);
                    showTimings = true;
                    break;

                case "--junit":
                    if (!TryTakeValue(args, ref i, inlineValue, out var junit, out var jerr))
                        return Fail(jerr);
                    junitPath = junit;
                    break;

                case "-h":
                case "--help":
                    showHelp = true;
                    break;

                default:
                    if (arg.StartsWith("--"))
                        return Fail($"Неизвестный флаг: {arg}");

                    // Позиционный аргумент
                    if (sourcePath is not null)
                        return Fail(
                            $"Несколько позиционных аргументов: '{sourcePath}' и '{arg}'. " +
                            "Укажите ровно один файл исходника. " +
                            "Не забыли ли вы '--' перед флагом? " +
                            "(например, `--module-type form`, а не `module-type=form`)");

                    if (arg.Contains('='))
                        warnings.Add(
                            $"Позиционный аргумент '{arg}' содержит '='. " +
                            "Возможно, вы имели в виду флаг '--{arg}'?");

                    sourcePath = arg;
                    break;
            }
        }

        return new ParsedArgs(
            sourcePath, outputPath, projectPath, outputDir, genExternInput,
            showTree, showTokens, diagnosticsOnly, force, strict, lint,
            noDirectives, moduleKind, showVersion, showHelp,
            warnings, null, init, showTimings, test, keep, testFilter, timeoutSeconds, junitPath,
            watch, noSourceMap);
    }

    public static string Version
    {
        get
        {
            var v = Assembly.GetExecutingAssembly()
                .GetCustomAttribute<AssemblyInformationalVersionAttribute>()
                ?.InformationalVersion;
            return v ?? "0.0.0-dev";
        }
    }

    // ───────────── helpers ─────────────

    private static bool TryTakeValue(
        string[] args, ref int i, string? inlineValue,
        out string value, out string error)
    {
        if (inlineValue is not null)
        {
            value = inlineValue;
            error = "";
            return true;
        }
        if (i + 1 < args.Length)
        {
            value = args[++i];
            error = "";
            return true;
        }
        value = "";
        error = "Не указано значение флага";
        return false;
    }

    private static void RejectInlineValue(
        string? inlineValue, string flag, List<string> warnings)
    {
        if (inlineValue is not null)
            warnings.Add($"Флаг '{flag}' не принимает значение (значение '{inlineValue}' проигнорировано).");
    }

    private static ParsedArgs Fail(string error) => new(
        null, null, null, null, null,
        false, false, false, false, false, false, false,
        ModuleKind.Server, false, false,
        Array.Empty<string>(), error);
}
