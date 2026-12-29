namespace TypedBsl.Cli;

/// <summary>
/// Разобранные аргументы <c>typedbsl package …</c> (docs/design/packages.md §4):
/// чистый record без I/O, поэтому разбор тестируется отдельно от команд.
/// Первый позиционный аргумент — глагол (<c>add</c>, <c>install</c>, …),
/// остальные позиционные — его аргументы (<c>&lt;имя&gt;[@&lt;версия&gt;]</c>,
/// <c>&lt;имя&gt;</c>, запрос поиска). Флаги — тех же двух форм, что у
/// компилятора: <c>--project dir</c> и <c>--project=dir</c>.
/// </summary>
public sealed record PackageArguments(
    string? Verb,
    IReadOnlyList<string> Positional,
    string? ProjectPath,
    string? Registry,
    string? Version,
    string? Path,
    string? OutPath,
    bool Locked,
    bool Force,
    bool Offline,
    bool Refresh,
    bool Outdated,
    bool Help,
    IReadOnlyList<string> Warnings,
    string? Error)
{
    /// <summary>Глаголы команды — для справки и сообщения о неизвестной команде.</summary>
    public static readonly string[] Verbs =
    {
        "add", "install", "restore", "remove", "list", "search", "info", "update", "publish",
    };

    public static PackageArguments Parse(string[] args)
    {
        string? verb = null;
        var positional = new List<string>();
        string? projectPath = null;
        string? registry = null;
        string? version = null;
        string? path = null;
        string? outPath = null;
        var locked = false;
        var force = false;
        var offline = false;
        var refresh = false;
        var outdated = false;
        var help = false;
        var warnings = new List<string>();

        for (var i = 0; i < args.Length; i++)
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
                case "--project":
                    if (!TryTakeValue(args, ref i, inlineValue, out var proj, out var perr))
                        return Fail(perr);
                    projectPath = proj;
                    break;

                case "--registry":
                    if (!TryTakeValue(args, ref i, inlineValue, out var reg, out var rerr))
                        return Fail(rerr);
                    registry = reg;
                    break;

                case "--version":
                    if (!TryTakeValue(args, ref i, inlineValue, out var ver, out var verr))
                        return Fail(verr);
                    version = ver;
                    break;

                case "--path":
                    if (!TryTakeValue(args, ref i, inlineValue, out var dir, out var dirErr))
                        return Fail(dirErr);
                    path = dir;
                    break;

                case "--out":
                    if (!TryTakeValue(args, ref i, inlineValue, out var outFile, out var oerr))
                        return Fail(oerr);
                    outPath = outFile;
                    break;

                case "--locked":
                    RejectInlineValue(inlineValue, "--locked", warnings);
                    locked = true;
                    break;

                case "--force":
                    RejectInlineValue(inlineValue, "--force", warnings);
                    force = true;
                    break;

                case "--offline":
                    RejectInlineValue(inlineValue, "--offline", warnings);
                    offline = true;
                    break;

                case "--refresh":
                    RejectInlineValue(inlineValue, "--refresh", warnings);
                    refresh = true;
                    break;

                case "--outdated":
                    RejectInlineValue(inlineValue, "--outdated", warnings);
                    outdated = true;
                    break;

                case "-h":
                case "--help":
                    help = true;
                    break;

                default:
                    if (arg.StartsWith("--"))
                        return Fail($"Неизвестный флаг: {arg}");

                    if (verb is null) verb = arg;
                    else positional.Add(arg);
                    break;
            }
        }

        return new PackageArguments(
            verb, positional, projectPath, registry, version, path, outPath,
            locked, force, offline, refresh, outdated, help, warnings, null);
    }

    // ───────────── helpers ─────────────

    private static bool TryTakeValue(
        string[] args, ref int i, string? inlineValue, out string value, out string error)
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

    private static void RejectInlineValue(string? inlineValue, string flag, List<string> warnings)
    {
        if (inlineValue is not null)
            warnings.Add($"Флаг '{flag}' не принимает значение (значение '{inlineValue}' проигнорировано).");
    }

    private static PackageArguments Fail(string error) => new(
        null, Array.Empty<string>(), null, null, null, null, null,
        false, false, false, false, false, false,
        Array.Empty<string>(), error);
}
