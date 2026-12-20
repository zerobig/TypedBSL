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
        var showVersion = false;
        var showHelp = false;
        var init = false;
        var moduleKind = ModuleKind.Server;
        var warnings = new List<string>();

        for (int i = 0; i < args.Length; i++)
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
                        return Fail($"Unknown --module-type '{mType}'. " +
                                    $"Expected: {ModuleKindExtensions.ValidKindNames}.");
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

                case "--version":
                    RejectInlineValue(inlineValue, "--version", warnings);
                    showVersion = true;
                    break;

                case "--init":
                    RejectInlineValue(inlineValue, "--init", warnings);
                    init = true;
                    break;

                case "-h":
                case "--help":
                    showHelp = true;
                    break;

                default:
                    if (arg.StartsWith("--"))
                        return Fail($"Unknown flag: {arg}");

                    // Позиционный аргумент
                    if (sourcePath is not null)
                        return Fail(
                            $"Multiple positional arguments: '{sourcePath}' and '{arg}'. " +
                            "Specify exactly one source file. " +
                            "Did you forget '--' before a flag? " +
                            "(e.g. `--module-type form`, not `module-type=form`)");

                    if (arg.Contains('='))
                        warnings.Add(
                            $"Positional argument '{arg}' contains '='. " +
                            "Did you mean a flag like '--{arg}'?");

                    sourcePath = arg;
                    break;
            }
        }

        return new ParsedArgs(
            sourcePath, outputPath, projectPath, outputDir, genExternInput,
            showTree, showTokens, diagnosticsOnly, force, strict, lint,
            noDirectives, moduleKind, showVersion, showHelp,
            warnings, null, init);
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
        error = "Missing value for flag";
        return false;
    }

    private static void RejectInlineValue(
        string? inlineValue, string flag, List<string> warnings)
    {
        if (inlineValue is not null)
            warnings.Add($"Flag '{flag}' does not take a value (ignored '{inlineValue}').");
    }

    private static ParsedArgs Fail(string error) => new(
        null, null, null, null, null,
        false, false, false, false, false, false, false,
        ModuleKind.Server, false, false,
        Array.Empty<string>(), error);
}
