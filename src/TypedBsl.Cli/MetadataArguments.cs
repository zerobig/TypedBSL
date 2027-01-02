namespace TypedBsl.Cli;

/// <summary>
/// Разобранные аргументы <c>typedbsl metadata …</c> (PKG-7h): чистый record без
/// I/O, разбор тестируется отдельно от команд — как <see cref="PackageArguments"/>.
///
/// Первый позиционный аргумент — глагол (<c>add</c>, <c>list</c>), остальные —
/// его аргументы (<c>&lt;вид&gt; &lt;Имя&gt;</c> у <c>add</c>). Флаги: <c>--attr
/// "Имя: Тип"</c> (повторяемый), <c>--dimension "Имя: Тип"</c> и
/// <c>--resource "Имя: Тип"</c> (состав регистра, повторяемые), <c>--value Имя</c>
/// (значение перечисления, повторяемый), <c>--type "Строка(200)"</c> (тип значения
/// константы/параметра сеанса), <c>--template "/package/{name}"</c> (шаблон URL
/// HTTP-сервиса), <c>--http-method GET</c> и <c>--handler ПолучитьПакет</c>
/// (метод шаблона URL), <c>--project dir|typedbsl.json</c>.
/// </summary>
public sealed record MetadataArguments(
    string? Verb,
    IReadOnlyList<string> Positional,
    IReadOnlyList<string> Attributes,
    IReadOnlyList<string> Values,
    string? TypeText,
    string? ProjectPath,
    bool Help,
    IReadOnlyList<string> Warnings,
    string? Error,
    IReadOnlyList<string> Dimensions,
    IReadOnlyList<string> Resources,
    string? Template = null,
    string? HttpMethod = null,
    string? Handler = null)
{
    /// <summary>Глаголы команды — для справки и сообщения о неизвестной команде.</summary>
    public static readonly string[] Verbs = { "add", "list", "remove", "set-type" };

    public static MetadataArguments Parse(string[] args)
    {
        string? verb = null;
        var positional = new List<string>();
        var attributes = new List<string>();
        var values = new List<string>();
        var dimensions = new List<string>();
        var resources = new List<string>();
        string? typeText = null;
        string? template = null;
        string? httpMethod = null;
        string? handler = null;
        string? projectPath = null;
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
                case "--attr":
                    if (!TryTakeValue(args, ref i, inlineValue, out var attr, out var attrError))
                        return Fail(attrError!);
                    attributes.Add(attr!);
                    break;

                case "--dimension":
                    if (!TryTakeValue(args, ref i, inlineValue, out var dimension, out var dimError))
                        return Fail(dimError!);
                    dimensions.Add(dimension!);
                    break;

                case "--resource":
                    if (!TryTakeValue(args, ref i, inlineValue, out var resource, out var resError))
                        return Fail(resError!);
                    resources.Add(resource!);
                    break;

                case "--value":
                    if (!TryTakeValue(args, ref i, inlineValue, out var value, out var valueError))
                        return Fail(valueError!);
                    values.Add(value!);
                    break;

                case "--type":
                    if (!TryTakeValue(args, ref i, inlineValue, out var typeValue, out var typeError))
                        return Fail(typeError!);
                    typeText = typeValue;
                    break;

                case "--template":
                    if (!TryTakeValue(args, ref i, inlineValue, out var templateValue, out var templateError))
                        return Fail(templateError!);
                    template = templateValue;
                    break;

                case "--http-method":
                    if (!TryTakeValue(args, ref i, inlineValue, out var methodValue, out var methodError))
                        return Fail(methodError!);
                    httpMethod = methodValue;
                    break;

                case "--handler":
                    if (!TryTakeValue(args, ref i, inlineValue, out var handlerValue, out var handlerError))
                        return Fail(handlerError!);
                    handler = handlerValue;
                    break;

                case "--project":
                    if (!TryTakeValue(args, ref i, inlineValue, out var proj, out var projError))
                        return Fail(projError!);
                    projectPath = proj;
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

        return new MetadataArguments(
            verb, positional, attributes, values, typeText, projectPath, help, warnings, null,
            dimensions, resources, template, httpMethod, handler);

        static MetadataArguments Fail(string error)
            => new(null, Array.Empty<string>(), Array.Empty<string>(), Array.Empty<string>(),
                null, null, false, Array.Empty<string>(), error,
                Array.Empty<string>(), Array.Empty<string>());
    }

    private static bool TryTakeValue(
        string[] args, ref int i, string? inlineValue, out string? value, out string? error)
    {
        error = null;
        if (inlineValue is not null)
        {
            value = inlineValue;
            return true;
        }

        if (i + 1 >= args.Length)
        {
            value = null;
            error = $"Флаг {args[i]} требует значения.";
            return false;
        }

        value = args[++i];
        return true;
    }
}
