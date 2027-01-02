using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Metadata;

namespace TypedBsl.Cli;

/// <summary>
/// Команда <c>typedbsl metadata &lt;глагол&gt;</c> (PKG-7h) — тонкий слой над
/// <see cref="MetadataScaffolder"/>: разбор аргументов, печать результата и код
/// выхода. Работа с файлами вклада и манифестом живёт в компиляторе, чтобы тот
/// же код могли звать LSP и расширение редактора.
///
/// Коды выхода — как у <see cref="PackageCommand"/>: <c>0</c> — успех;
/// <c>1</c> — ошибка (файл не записался, манифест не читается, тип не распознан);
/// <c>2</c> — ошибка аргументов (неизвестный глагол/вид, не хватает аргументов).
/// </summary>
public static class MetadataCommand
{
    public const int ExitOk = 0;
    public const int ExitError = 1;
    public const int ExitUsage = 2;

    /// <param name="args">Аргументы после слова <c>metadata</c> (первый — глагол).</param>
    public static int Execute(string[] args, TextWriter stdout, TextWriter stderr)
    {
        var parsed = MetadataArguments.Parse(args);
        foreach (var warning in parsed.Warnings)
            stderr.WriteLine($"Предупреждение: {warning}");

        if (parsed.Error is not null)
        {
            stderr.WriteLine($"Ошибка: {parsed.Error}");
            return ExitUsage;
        }

        if (parsed.Help)
        {
            PrintHelp(stdout);
            return ExitOk;
        }

        if (parsed.Verb is null)
        {
            PrintHelp(stdout);
            stderr.WriteLine(
                $"Ошибка: не указана команда. Команды: {string.Join(", ", MetadataArguments.Verbs)}.");
            return ExitUsage;
        }

        try
        {
            return parsed.Verb.ToLowerInvariant() switch
            {
                "add" => Add(parsed, stdout, stderr),
                "list" => List(parsed, stdout, stderr),
                "remove" => Remove(parsed, stdout, stderr),
                "set-type" => SetType(parsed, stdout, stderr),
                _ => UnknownVerb(parsed.Verb, stderr),
            };
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException
            or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            stderr.WriteLine($"Ошибка: {ex.Message}");
            return ExitError;
        }
    }

    /// <summary>Ошибка аргументов: текст в stderr и код <see cref="ExitUsage"/>.</summary>
    private static int Usage(TextWriter stderr, string message)
    {
        stderr.WriteLine($"Ошибка: {message}");
        return ExitUsage;
    }

    /// <summary>
    /// <c>--attr "Имя: Тип"</c> → запросы реквизитов. <c>false</c> — пустое имя
    /// (причина в <paramref name="error"/>).
    /// </summary>
    private static bool TryParseAttributes(
        MetadataArguments parsed,
        out IReadOnlyList<MetadataAttributeRequest> attributes,
        out string? error)
        => TryParseRequests(parsed.Attributes, "--attr", "реквизита", out attributes, out error);

    /// <summary>
    /// Флаги состава вида (<c>--attr</c>, <c>--dimension</c>, <c>--resource</c>) в
    /// одном виде: <c>"Имя: Тип"</c> → запрос. <c>false</c> — пустое имя (причина в
    /// <paramref name="error"/>, текст называет флаг и что за состав).
    /// </summary>
    private static bool TryParseRequests(
        IReadOnlyList<string> raw,
        string flag,
        string whatGen,
        out IReadOnlyList<MetadataAttributeRequest> requests,
        out string? error)
    {
        var result = new List<MetadataAttributeRequest>();
        requests = result;
        error = null;

        foreach (var item in raw)
        {
            var colon = item.IndexOf(':');
            var name = (colon < 0 ? item : item[..colon]).Trim();
            var typeText = colon < 0 ? null : item[(colon + 1)..].Trim();
            if (name.Length == 0)
            {
                error = $"{flag} \"{item}\" без имени {whatGen}.";
                return false;
            }
            result.Add(new MetadataAttributeRequest(name, typeText));
        }

        return true;
    }

    private static int UnknownVerb(string verb, TextWriter stderr)
    {
        stderr.WriteLine(
            $"Ошибка: неизвестная команда '{verb}'. Команды: {string.Join(", ", MetadataArguments.Verbs)}.");
        return ExitUsage;
    }

    // ── add ─────────────────────────────────────────────────────────────────

    private static int Add(MetadataArguments parsed, TextWriter stdout, TextWriter stderr)
    {
        // `add attribute|dimension|resource|tabular-section|ts-attribute|enum-value …` —
        // правка существующего объекта вклада, а не создание нового. Коды — из
        // таблицы членов состава: новый член с операцией Add получает подкоманду
        // без правки разбора.
        if (parsed.Positional.Count > 0 && IsMemberSubcommand(parsed.Positional[0], MetadataMemberOps.Add))
            return AddToExisting(parsed, stdout, stderr);

        if (parsed.Positional.Count < 2)
        {
            stderr.WriteLine(
                "Ошибка: укажите вид и имя объекта: " +
                "typedbsl metadata add <вид> <Имя> [--attr \"Имя: Тип\"]…");
            return ExitUsage;
        }

        if (parsed.Positional.Count > 2)
        {
            stderr.WriteLine(
                $"Ошибка: лишний аргумент '{parsed.Positional[2]}': у add ровно два " +
                "аргумента — вид и имя объекта.");
            return ExitUsage;
        }

        var kindArg = parsed.Positional[0];
        var kind = MetadataKind.ByConfigPathSegment(kindArg);
        if (kind is null)
        {
            stderr.WriteLine(
                $"Ошибка: неизвестный вид '{kindArg}'. Виды: " +
                $"{string.Join(", ", MetadataKind.All.Select(k => k.Kind))} " +
                "(по-русски: Справочник, Документ, Перечисление, …).");
            return ExitUsage;
        }

        if (!TryParseAttributes(parsed, out var attributes, out var attributesError))
            return Usage(stderr, attributesError!);

        if (!TryParseRequests(parsed.Dimensions, "--dimension", "измерения",
                out var dimensions, out var dimensionsError))
            return Usage(stderr, dimensionsError!);

        if (!TryParseRequests(parsed.Resources, "--resource", "ресурса",
                out var resources, out var resourcesError))
            return Usage(stderr, resourcesError!);

        if (parsed.Values.Count > 0 && !kind.HasEnumValues)
        {
            stderr.WriteLine(
                "Ошибка: --value применимо только к перечислению (add enum <Имя> --value …), " +
                $"а не к виду {kind.Kind}.");
            return ExitUsage;
        }

        // У константы и параметра сеанса тип значения обязателен и реквизитов нет:
        // перепутать --type и --attr — самая вероятная ошибка, поэтому текст сразу.
        if (!kind.HasValueType && !string.IsNullOrWhiteSpace(parsed.TypeText))
        {
            stderr.WriteLine(
                $"Ошибка: --type применим только к видам с типом значения " +
                $"({string.Join(", ", MetadataKind.All.Where(k => k.HasValueType).Select(k => k.Prefix))}), " +
                $"а не к виду {kind.Prefix} ({kind.Kind}): его состав — {kind.Composition} " +
                "(тип реквизита задаётся --attr \"Имя: Тип\").");
            return ExitUsage;
        }

        if (kind.HasValueType && string.IsNullOrWhiteSpace(parsed.TypeText))
        {
            stderr.WriteLine(
                $"Ошибка: у вида {kind.Prefix} один тип значения — укажите его: " +
                $"typedbsl metadata add {kind.Kind.ToLowerInvariant()} <Имя> --type \"Строка(200)\".");
            return ExitUsage;
        }

        // Состав вида — из таблицы MetadataKind (а не список видов здесь): реквизита
        // не бывает у перечисления, константы, параметра сеанса и HTTP-сервиса.
        if (attributes.Count > 0 && !kind.HasAttributes)
        {
            stderr.WriteLine(
                $"Ошибка: у вида {kind.Prefix} нет реквизитов — --attr не применяется. " +
                $"Его состав: {kind.Composition}." +
                (kind.HasValueType ? " Тип значения задаётся --type." : string.Empty));
            return ExitUsage;
        }

        if (dimensions.Count > 0 && !kind.HasDimensions)
        {
            stderr.WriteLine(
                $"Ошибка: у вида {kind.Prefix} нет измерений — --dimension не применяется. " +
                $"Его состав: {kind.Composition}." +
                (kind.HasAttributes ? " Тип реквизита задаётся --attr \"Имя: Тип\"." : string.Empty));
            return ExitUsage;
        }

        if (resources.Count > 0 && !kind.HasResources)
        {
            stderr.WriteLine(
                $"Ошибка: у вида {kind.Prefix} нет ресурсов — --resource не применяется. " +
                $"Его состав: {kind.Composition}." +
                (kind.HasAttributes ? " Тип реквизита задаётся --attr \"Имя: Тип\"." : string.Empty));
            return ExitUsage;
        }

        // Шаблон URL и его метод — состав существующего HTTP-сервиса: при создании
        // объекта они не задаются (сначала сервис, потом шаблоны).
        if (parsed.Template is not null || parsed.HttpMethod is not null || parsed.Handler is not null)
        {
            stderr.WriteLine(
                "Ошибка: --template, --http-method и --handler — состав существующего HTTP-сервиса: " +
                "add url-template <вид>.<Объект> <Имя> --template \"/package/{name}\".");
            return ExitUsage;
        }

        var result = MetadataScaffolder.Add(
            ManifestPath(parsed), kind, parsed.Positional[1], attributes, parsed.Values,
            parsed.TypeText, dimensions, resources);

        if (result.Created)
            PrintCreated(stdout, result, attributes, dimensions, resources);
        else
            PrintExisting(stdout, result);

        return ExitOk;
    }

    private static void PrintCreated(
        TextWriter stdout, MetadataAddResult result,
        IReadOnlyList<MetadataAttributeRequest> attributes,
        IReadOnlyList<MetadataAttributeRequest> dimensions,
        IReadOnlyList<MetadataAttributeRequest> resources)
    {
        stdout.WriteLine($"Создан {result.Kind}.{result.Name} → {result.File}");

        if (result.ValueType is not null)
            stdout.WriteLine($"  Тип значения: {result.ValueType}");

        if (dimensions.Count > 0)
            stdout.WriteLine($"  Измерения: {FormatRequests(dimensions)}");
        if (resources.Count > 0)
            stdout.WriteLine($"  Ресурсы: {FormatRequests(resources)}");

        if (attributes.Count > 0)
            stdout.WriteLine($"  Реквизиты: {FormatRequests(attributes)}");
        if (result.EnumValues.Count > 0)
            stdout.WriteLine($"  Значения: {string.Join(", ", result.EnumValues)}");

        stdout.WriteLine(
            $"  uuid: {result.Uuid} (детерминированный: пакет + {result.Kind}.{result.Name})");

        if (result.ManifestChanged)
            stdout.WriteLine(
                $"Манифест: typedbsl.json — provides.metadata = \"{result.Contribution}\", " +
                $"version {ProjectManifest.ProvidesVersion}");

        stdout.WriteLine("Дальше: свойства, которых нет в команде, допишите в XML; " +
                         "сборка покажет, что типы видны: " +
                         "typedbsl --project typedbsl.json --out-dir out");
    }

    private static string FormatRequests(IReadOnlyList<MetadataAttributeRequest> requests)
        => string.Join(", ", requests.Select(a => a.TypeText is null ? a.Name : $"{a.Name}: {a.TypeText}"));

    private static void PrintExisting(TextWriter stdout, MetadataAddResult result)
    {
        stdout.WriteLine($"Объект {result.Kind}.{result.Name} уже есть во вкладе → {result.File}");
        stdout.WriteLine(
            $"  uuid: {(result.Uuid.Length == 0 ? "не указан" : result.Uuid)}; файл не изменён " +
            "(реквизиты и свойства, дописанные руками, сохранены).");
    }

    // ── add <член состава> ──────────────────────────────────────────────────

    /// <summary>
    /// <c>add attribute|dimension|resource|tabular-section|ts-attribute|enum-value …</c>:
    /// элемент состава уже существующего объекта вклада. Разбор — по таблице
    /// членов состава (<see cref="MetadataMembers.ByCode"/>): у кого есть тип,
    /// тот требует <c>--type</c>; у кого его нет (значение перечисления) — не
    /// принимает; у реквизита ТЧ перед именем идёт табличная часть.
    /// </summary>
    private static int AddToExisting(MetadataArguments parsed, TextWriter stdout, TextWriter stderr)
    {
        var sub = parsed.Positional[0].ToLowerInvariant();
        var descriptor = MetadataMembers.ByCode(sub)!;

        if (parsed.Positional.Count < 2)
            return Usage(stderr, descriptor.Kind == MetadataMemberKind.TabularSection
                ? $"укажите объект и табличную часть: add {sub} <вид>.<Объект> <Имя> [--attr …]."
                : descriptor.HasType
                    ? $"укажите объект и {descriptor.GenitiveSingular}: add {sub} <вид>.<Объект> <Имя> --type \"Строка(200)\"."
                    : $"укажите объект и {descriptor.GenitiveSingular}: add {sub} <вид>.<Объект> <Имя>.");

        if (!TryParseTarget(parsed.Positional[1], out var kind, out var entityName, out var targetError))
            return Usage(stderr, targetError!);

        var manifest = ManifestPath(parsed);

        if (descriptor.Kind == MetadataMemberKind.TabularSection)
        {
            if (parsed.Positional.Count != 3)
                return Usage(stderr,
                    $"у add {sub} два аргумента после вида: <вид>.<Объект> <Имя табличной части>.");
            if (!string.IsNullOrWhiteSpace(parsed.TypeText) || parsed.Values.Count > 0)
                return Usage(stderr,
                    "у табличной части нет типа значения: её состав — колонки (--attr \"Имя: Тип\").");

            if (!TryParseAttributes(parsed, out var columns, out var columnsError))
                return Usage(stderr, columnsError!);

            return PrintEdit(stdout, MetadataScaffolder.AddMember(
                manifest, kind!, entityName, descriptor.Kind, parsed.Positional[2], columns: columns));
        }

        // Реквизит табличной части и метод шаблона URL: <вид>.<Объект> <Контейнер> <Имя>
        // — имя последнее. Шаблон URL и остальные — <вид>.<Объект> <Имя>.
        var withSection = descriptor.Kind is MetadataMemberKind.TabularSectionAttribute
            or MetadataMemberKind.UrlTemplateMethod;
        var expected = withSection ? 4 : 3;
        if (parsed.Positional.Count != expected)
            return Usage(stderr, withSection
                ? $"у add {sub} три аргумента после вида: <вид>.<Объект> <" +
                  $"{(descriptor.Kind == MetadataMemberKind.UrlTemplateMethod ? "Шаблон URL" : "ТЧ")}> " +
                  $"<Имя {descriptor.GenitiveSingular}>."
                : $"у add {sub} два аргумента после вида: <вид>.<Объект> <Имя {descriptor.GenitiveSingular}>.");

        if (parsed.Attributes.Count > 0 || parsed.Values.Count > 0
            || parsed.Dimensions.Count > 0 || parsed.Resources.Count > 0)
            return Usage(stderr, $"у add {sub} один элемент состава: имя — аргумент, тип — --type \"Строка(200)\".");

        if (descriptor.HasType && string.IsNullOrWhiteSpace(parsed.TypeText))
            return Usage(stderr, $"укажите тип {descriptor.GenitiveSingular}: --type \"Строка(200)\".");

        if (!descriptor.HasType && !string.IsNullOrWhiteSpace(parsed.TypeText))
            return Usage(stderr, $"у {descriptor.GenitiveSingular} нет типа — --type не применяется.");

        // Шаблон URL и его метод: шаблон адреса, HTTP-метод и обработчик — свои
        // флаги; у остальных членов состава их быть не должно.
        if (descriptor.Kind == MetadataMemberKind.UrlTemplate)
        {
            if (parsed.HttpMethod is not null || parsed.Handler is not null)
                return Usage(stderr,
                    "у шаблона URL нет HTTP-метода и обработчика: они у его метода — " +
                    "add url-method <вид>.<Объект> <Шаблон> <Имя> --http-method GET --handler Обработчик.");
            if (string.IsNullOrWhiteSpace(parsed.Template))
                return Usage(stderr,
                    "укажите шаблон URL: --template \"/package/{name}\" — без него метод не по чему вызвать.");
        }
        else if (parsed.Template is not null)
        {
            return Usage(stderr,
                $"шаблон URL (--template) задаётся только у шаблона URL: add url-template <вид>.<Объект> <Имя> --template \"/…\".");
        }

        if (descriptor.Kind == MetadataMemberKind.UrlTemplateMethod)
        {
            if (string.IsNullOrWhiteSpace(parsed.HttpMethod))
                return Usage(stderr,
                    "укажите HTTP-метод: --http-method GET (GET, POST, PUT, DELETE, PATCH, MERGE, HEAD, OPTIONS, ANY).");
            if (string.IsNullOrWhiteSpace(parsed.Handler))
                return Usage(stderr,
                    "укажите обработчик: --handler ПолучитьПакет — имя метода модуля HTTP-сервиса.");
        }
        else if ((parsed.HttpMethod is not null || parsed.Handler is not null)
                 && descriptor.Kind != MetadataMemberKind.UrlTemplate)
        {
            return Usage(stderr,
                "--http-method и --handler — у метода шаблона URL: add url-method <вид>.<Объект> <Шаблон> <Имя> ….");
        }

        return PrintEdit(stdout, MetadataScaffolder.AddMember(
            manifest, kind!, entityName, descriptor.Kind,
            parsed.Positional[withSection ? 3 : 2], parsed.TypeText,
            withSection ? parsed.Positional[2] : null,
            template: parsed.Template,
            httpMethod: parsed.HttpMethod,
            handler: parsed.Handler));
    }

    /// <summary>
    /// Первый аргумент <c>add</c>/<c>remove</c> — код члена состава из таблицы
    /// <see cref="MetadataMembers.All"/>, у которого есть эта операция
    /// (<c>attribute</c>, <c>dimension</c>, <c>resource</c>, <c>tabular-section</c>,
    /// <c>ts-attribute</c>, <c>enum-value</c>). Проверка по таблице, а не списком
    /// строк: новый член состава с операцией получает подкоманду сразу.
    /// </summary>
    private static bool IsMemberSubcommand(string verb, MetadataMemberOps operation)
        => MetadataMembers.ByCode(verb.Trim()) is { } descriptor && descriptor.Ops.HasFlag(operation);

    /// <summary>
    /// <c>&lt;вид&gt;.&lt;Имя объекта&gt;</c> → вид и имя (<c>catalog.ЗдНастройки</c>).
    /// <c>false</c> — нет точки, пустая часть или вид не распознан (текст в <paramref name="error"/>).
    /// </summary>
    private static bool TryParseTarget(
        string text, out MetadataKind? kind, out string entityName, out string? error)
    {
        kind = null;
        entityName = string.Empty;
        error = null;

        var dot = text.IndexOf('.');
        if (dot <= 0 || dot == text.Length - 1)
        {
            error = $"объект указывается как <вид>.<Имя>, например catalog.ЗдНастройки, а не '{text}'.";
            return false;
        }

        kind = MetadataKind.ByConfigPathSegment(text[..dot]);
        if (kind is null)
        {
            error = $"неизвестный вид '{text[..dot]}'. Виды: " +
                    $"{string.Join(", ", MetadataKind.All.Select(k => k.Kind))}.";
            return false;
        }

        entityName = text[(dot + 1)..];
        return true;
    }

    private static int PrintEdit(TextWriter stdout, MetadataEditResult result)
    {
        var head = result.Operation switch
        {
            MetadataEditOperation.Removed => "Удалено",
            MetadataEditOperation.TypeChanged => result.Changed ? "Тип изменён" : "Тип уже такой",
            _ => result.Changed ? "Добавлено" : "Уже есть",
        };
        var tail = result.Changed ? string.Empty : "; файл не изменён";
        stdout.WriteLine($"{head}: {result.Element} у {result.Kind}.{result.Name} → {result.File}{tail}");
        return ExitOk;
    }

    // ── set-type ────────────────────────────────────────────────────────────

    private static int SetType(MetadataArguments parsed, TextWriter stdout, TextWriter stderr)
    {
        // set-type <вид>.<Объект> [<Реквизит> | <ТЧ>.<Реквизит>] --type "…":
        // без второго аргумента — тип значения константы/параметра сеанса.
        if (parsed.Positional.Count < 1 || parsed.Positional.Count > 2)
            return Usage(stderr,
                "укажите объект и реквизит: set-type <вид>.<Объект> [<Реквизит> | <ТЧ>.<Реквизит>] --type \"Строка(200)\".");

        if (parsed.Attributes.Count > 0 || parsed.Values.Count > 0)
            return Usage(stderr, "у set-type только один флаг — --type \"Строка(200)\".");

        if (string.IsNullOrWhiteSpace(parsed.TypeText))
            return Usage(stderr,
                "укажите новый тип: --type \"Строка(200)\" (\"Любое\" — пустой тип).");

        if (!TryParseTarget(parsed.Positional[0], out var kind, out var entityName, out var targetError))
            return Usage(stderr, targetError!);

        var manifest = ManifestPath(parsed);

        if (parsed.Positional.Count == 1)
        {
            if (!kind!.HasValueType)
                return Usage(stderr,
                    $"у вида {kind.Prefix} нет типа значения — укажите реквизит: " +
                    $"set-type {kind.Kind.ToLowerInvariant()}.{entityName} <Реквизит> --type \"…\".");

            return PrintEdit(stdout, MetadataScaffolder.SetValueType(
                manifest, kind, entityName, parsed.TypeText));
        }

        var path = parsed.Positional[1];
        var dot = path.IndexOf('.');
        if (dot <= 0)
        {
            // Реквизит объекта: «Повторов».
            return PrintEdit(stdout, MetadataScaffolder.SetAttributeType(
                manifest, kind!, entityName, path, parsed.TypeText));
        }

        if (dot == path.Length - 1)
            return Usage(stderr,
                $"пустой элемент в '{path}': укажите «<ТЧ>.<Реквизит>», «dimension.<Измерение>» или просто «<Реквизит>».");

        var head = path[..dot];
        var tail = path[(dot + 1)..];

        // У регистра то же имя может быть и измерением, и ресурсом, и реквизитом —
        // что менять, говорит тег состава: dimension/Измерение, resource/Ресурс,
        // attribute/Реквизит. Остальное — табличная часть.
        if (IsTag(head, "dimension", "Измерение"))
            return PrintEdit(stdout, MetadataScaffolder.SetDimensionType(
                manifest, kind!, entityName, tail, parsed.TypeText));

        if (IsTag(head, "resource", "Ресурс"))
            return PrintEdit(stdout, MetadataScaffolder.SetResourceType(
                manifest, kind!, entityName, tail, parsed.TypeText));

        if (IsTag(head, "attribute", "Реквизит"))
            return PrintEdit(stdout, MetadataScaffolder.SetAttributeType(
                manifest, kind!, entityName, tail, parsed.TypeText));

        return PrintEdit(stdout, MetadataScaffolder.SetTabularSectionAttributeType(
            manifest, kind!, entityName, head, tail, parsed.TypeText));

        // Тег XML, английское или русское имя состава — одно и то же (регистр не важен).
        static bool IsTag(string head, string english, string russian)
            => head.Equals(english, StringComparison.OrdinalIgnoreCase)
               || head.Equals(russian, StringComparison.OrdinalIgnoreCase);
    }

    // ── remove ──────────────────────────────────────────────────────────────

    private static int Remove(MetadataArguments parsed, TextWriter stdout, TextWriter stderr)
    {
        // `remove attribute|dimension|resource|tabular-section|ts-attribute|enum-value …` —
        // из состава объекта, `remove <вид> <Имя>` — объект целиком.
        if (parsed.Positional.Count > 0 && IsMemberSubcommand(parsed.Positional[0], MetadataMemberOps.Remove))
            return RemoveFromExisting(parsed, stdout, stderr);

        if (parsed.Positional.Count != 2)
            return Usage(stderr, "укажите вид и имя объекта: typedbsl metadata remove <вид> <Имя>.");

        var kind = MetadataKind.ByConfigPathSegment(parsed.Positional[0]);
        if (kind is null)
            return Usage(stderr,
                $"неизвестный вид '{parsed.Positional[0]}'. Виды: " +
                $"{string.Join(", ", MetadataKind.All.Select(k => k.Kind))}.");

        var result = MetadataScaffolder.Remove(ManifestPath(parsed), kind, parsed.Positional[1]);
        stdout.WriteLine(
            $"Удалён {result.Kind}.{result.Name} → {result.File} " +
            "(файл удалён; typedbsl.json не менялся — вклад остаётся объявленным).");
        return ExitOk;
    }

    // ── remove <член состава> ───────────────────────────────────────────────

    /// <summary>
    /// <c>remove attribute|dimension|resource|tabular-section|ts-attribute|enum-value …</c>:
    /// элемент состава существующего объекта. Как и у <c>add</c>, разбор — по
    /// таблице членов состава: у реквизита ТЧ перед именем идёт табличная часть.
    /// </summary>
    private static int RemoveFromExisting(MetadataArguments parsed, TextWriter stdout, TextWriter stderr)
    {
        var sub = parsed.Positional[0].ToLowerInvariant();
        var descriptor = MetadataMembers.ByCode(sub)!;

        if (parsed.Positional.Count < 2)
            return Usage(stderr, descriptor.Kind is MetadataMemberKind.TabularSectionAttribute
                or MetadataMemberKind.UrlTemplateMethod
                ? $"укажите объект, {(descriptor.Kind == MetadataMemberKind.UrlTemplateMethod ? "шаблон URL" : "табличную часть")} " +
                  $"и {descriptor.GenitiveSingular}: remove {sub} <вид>.<Объект> <" +
                  $"{(descriptor.Kind == MetadataMemberKind.UrlTemplateMethod ? "Шаблон" : "ТЧ")}> <Имя>."
                : $"укажите объект и {descriptor.GenitiveSingular}: remove {sub} <вид>.<Объект> <Имя>.");

        if (!TryParseTarget(parsed.Positional[1], out var kind, out var entityName, out var targetError))
            return Usage(stderr, targetError!);

        if (!string.IsNullOrWhiteSpace(parsed.TypeText) || parsed.Attributes.Count > 0 || parsed.Values.Count > 0)
            return Usage(stderr, "у remove нет флагов: удаляется то, что названо в аргументах.");

        var withSection = descriptor.Kind is MetadataMemberKind.TabularSectionAttribute
            or MetadataMemberKind.UrlTemplateMethod;
        var needed = withSection ? 4 : 3;
        if (parsed.Positional.Count != needed)
            return Usage(stderr, withSection
                ? $"у remove {sub} два аргумента после вида: " +
                  $"<{(descriptor.Kind == MetadataMemberKind.UrlTemplateMethod ? "Шаблон" : "ТЧ")}> " +
                  $"<Имя {descriptor.GenitiveSingular}>."
                : $"у remove {sub} один аргумент после вида: <Имя {descriptor.GenitiveSingular}>.");

        return PrintEdit(stdout, MetadataScaffolder.RemoveMember(
            ManifestPath(parsed), kind!, entityName, descriptor.Kind,
            parsed.Positional[withSection ? 3 : 2],
            withSection ? parsed.Positional[2] : null));
    }

    // ── list ────────────────────────────────────────────────────────────────

    private static int List(MetadataArguments parsed, TextWriter stdout, TextWriter stderr)
    {
        var view = MetadataScaffolder.List(ManifestPath(parsed));

        if (view.DeclaredPath is null)
        {
            stdout.WriteLine("Вклад метаданных не объявлен (поля provides.metadata в typedbsl.json нет).");
            stdout.WriteLine("Первый объект создаётся командой: typedbsl metadata add catalog <Имя>");
            return ExitOk;
        }

        if (!view.Exists)
        {
            stderr.WriteLine(
                $"Предупреждение: папка вклада '{view.DeclaredPath}' не найдена " +
                $"(ожидается {view.Directory}).");
            return ExitOk;
        }

        if (view.Entities.Count == 0)
        {
            stdout.WriteLine($"Вклад '{view.DeclaredPath}' пуст — объектов известных видов в нём нет.");
            return ExitOk;
        }

        stdout.WriteLine($"Вклад метаданных: {view.DeclaredPath} (объектов: {view.Entities.Count})");
        foreach (var entity in view.Entities.OrderBy(e => e.Kind).ThenBy(e => e.Name))
        {
            // Файл объекта — чтобы было видно, что править руками (свойства,
            // которых нет в команде) и откуда объект взялся. `entity.File`
            // относителен корня вклада, поэтому путь вклада добавляем здесь —
            // в выводе это путь от каталога проекта (`metadata/Catalogs/…xml`).
            var file = entity.File is null
                ? string.Empty
                : $"  {view.DeclaredPath!.TrimEnd('/')}/{entity.File}";
            stdout.WriteLine($"  {entity.Kind}.{entity.Name}  uuid {entity.Uuid ?? "не указан"}{file}");

            if (entity.ValueType is not null)
                stdout.WriteLine($"    Тип значения: {entity.ValueType}");
            if (entity.Attributes.Count > 0)
                stdout.WriteLine($"    Реквизиты: {FormatAttributes(entity.Attributes)}");
            // Измерения и ресурсы — состав регистра: тот же ChildObjects, что и
            // реквизиты, только с тегами Dimension/Resource. Без них регистр
            // сведений выглядит пустым, хотя платформа читает именно их.
            if (entity.DimensionsOrEmpty.Count > 0)
                stdout.WriteLine($"    Измерения: {FormatAttributes(entity.DimensionsOrEmpty)}");
            if (entity.ResourcesOrEmpty.Count > 0)
                stdout.WriteLine($"    Ресурсы: {FormatAttributes(entity.ResourcesOrEmpty)}");
            foreach (var ts in entity.TabularSectionsOrEmpty)
            {
                stdout.WriteLine(ts.Columns.Count > 0
                    ? $"    Табличная часть {ts.Name}: {FormatAttributes(ts.Columns)}"
                    : $"    Табличная часть {ts.Name} (без колонок)");
            }
            // HTTP-сервис: шаблоны URL и их методы — то, по чему платформа находит
            // обработчик; без них сервис выглядит объявленным впустую.
            foreach (var ut in entity.UrlTemplatesOrEmpty)
            {
                stdout.WriteLine($"    Шаблон URL {ut.Name}: {ut.Template}");
                foreach (var method in ut.Methods)
                    stdout.WriteLine($"      Метод {method.Name}: {method.HttpMethod} → {method.Handler}");
            }
            if (entity.EnumValues.Count > 0)
                stdout.WriteLine($"    Значения: {string.Join(", ", entity.EnumValues)}");
        }

        return ExitOk;

        static string FormatAttributes(IReadOnlyList<MetadataAttribute> list)
            => string.Join(", ", list.Select(a => $"{a.Name}: {a.Type}"));
    }

    // ── общее ───────────────────────────────────────────────────────────────

    /// <summary>
    /// Путь к манифесту: <c>--project</c> — каталог либо сам <c>typedbsl.json</c>;
    /// без флага — <c>typedbsl.json</c> текущего каталога.
    /// </summary>
    private static string ManifestPath(MetadataArguments parsed)
    {
        if (string.IsNullOrWhiteSpace(parsed.ProjectPath))
            return Path.Combine(Directory.GetCurrentDirectory(), "typedbsl.json");

        var full = Path.GetFullPath(parsed.ProjectPath);
        if (File.Exists(full) || full.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            return full;
        return Path.Combine(full, "typedbsl.json");
    }

    private static void PrintHelp(TextWriter stdout)
    {
        stdout.WriteLine(
            $$"""
            typedbsl metadata — объекты метаданных вклада проекта.

            Команды:
              add <вид> <Имя> [--attr "Имя: Тип"]… [--value Имя]… [--dimension …] [--resource …]
                  создать объект метаданных: XML в папке вклада, детерминированный
                  uuid, provides.metadata и version 3 в typedbsl.json
              add constant|session-parameter <Имя> --type "Строка(200)"
                  константа или параметр сеанса: у них не реквизиты, а тип значения
                  (он обязателен — без него объект не загрузится платформой)
              add attribute <вид>.<Объект> <Имя> --type "Строка(200)"
                  реквизит уже существующего объекта вклада
              add dimension <вид>.<Объект> <Имя> --type "Строка(50)"
                  измерение регистра (у регистра сведений и накопления — ключ записи)
              add resource <вид>.<Объект> <Имя> --type "Число(15,2)"
                  ресурс регистра — то, что регистр накапливает
              add tabular-section <вид>.<Объект> <Имя> [--attr "Имя: Тип"]…
                  табличная часть существующего объекта (сразу с колонками или пустая)
              add ts-attribute <вид>.<Объект> <ТЧ> <Имя> --type "Число(10,2)"
                  реквизит существующей табличной части
              add enum-value <вид>.<Объект> <Имя>
                  значение перечисления (имя и есть значение; типа у него нет)
              add url-template <вид>.<Объект> <Имя> --template "/package/{name}"
                  шаблон URL HTTP-сервиса (без шаблона адреса метод не по чему вызвать)
              add url-method <вид>.<Объект> <Шаблон> <Имя> --http-method GET --handler ПолучитьПакет
                  метод шаблона URL: HTTP-метод и метод модуля сервиса-обработчик
              set-type <вид>.<Объект> [<Реквизит> | dimension.<Измерение> | resource.<Ресурс> | <ТЧ>.<Реквизит>] --type "Строка(500)"
                  сменить тип реквизита, измерения или ресурса (без элемента — тип
                  значения константы или параметра сеанса); меняется только Properties/Type
              remove <вид> <Имя>
                  удалить объект из вклада (файл XML; typedbsl.json не меняется)
              remove attribute <вид>.<Объект> <Имя>
                  удалить реквизит объекта
              remove dimension <вид>.<Объект> <Имя>
                  удалить измерение регистра
              remove resource <вид>.<Объект> <Имя>
                  удалить ресурс регистра
              remove tabular-section <вид>.<Объект> <Имя>
                  удалить табличную часть вместе с её реквизитами
              remove ts-attribute <вид>.<Объект> <ТЧ> <Имя>
                  удалить реквизит табличной части
              remove enum-value <вид>.<Объект> <Имя>
                  удалить значение перечисления
              remove url-template <вид>.<Объект> <Имя>
                  удалить шаблон URL HTTP-сервиса вместе с его методами
              remove url-method <вид>.<Объект> <Шаблон> <Имя>
                  удалить метод шаблона URL
              list
                  что во вкладе: вид, имя, uuid, реквизиты, табличные части и тип значения

            Флаги:
              --attr "Имя: Тип"                   реквизит объекта (повторяемый)
              --dimension "Имя: Тип"              измерение регистра (повторяемый)
              --resource "Имя: Тип"               ресурс регистра (повторяемый)
              --value Имя                         значение перечисления (повторяемый)
              --type "Строка(200)"                тип значения константы/параметра сеанса
              --template "/package/{name}"        шаблон URL HTTP-сервиса (add url-template)
              --http-method GET                   HTTP-метод шаблона URL (add url-method): GET, POST,
                                                  PUT, DELETE, PATCH, MERGE, HEAD, OPTIONS, ANY
              --handler ПолучитьПакет             обработчик метода — имя метода модуля сервиса
              --project <каталог|typedbsl.json>   проект (по умолчанию — текущий каталог)
              -h, --help                          эта справка

            Виды: {{string.Join(", ", MetadataKind.All.Select(k => k.Kind))}}
            (принимаются и русские имена: Справочник, Документ, Перечисление, …)

            Типы (--attr "Имя: Тип", --type "Тип"):
              Строка, Строка(200), Число, Число(10,2), Булево, Дата,
              ХранилищеЗначения, УникальныйИдентификатор, СправочникСсылка.Товары,
              ДокументСсылка.Заказ, ПеречислениеСсылка.Статусы; union — через "|",
              «Любое» — без типа или Неопределено.

            Примеры:
              typedbsl metadata add catalog ЗдНастройки --attr "АдресСервиса: Строка(200)"
              typedbsl metadata add enum Зд_ВидыОбработки --value Чтение --value Запись
              typedbsl metadata add constant ЗдАдресСервиса --type "Строка(200)"
              typedbsl metadata add session-parameter ЗдРежим --type "Строка(50)"
              typedbsl metadata add http-service ЗдAPI
              typedbsl metadata add url-template http-service.ЗдAPI Пакет --template "/package/{name}"
              typedbsl metadata add url-method http-service.ЗдAPI Пакет Получить --http-method GET --handler получитьПакет
              typedbsl metadata add information-register ЗдКурсы --dimension "Валюта: Строка(3)" --resource "Курс: Число(15,4)"
              typedbsl metadata add dimension information-register.ЗдКурсы Дата --type "Дата"
              typedbsl metadata set-type information-register.ЗдКурсы resource.Курс --type "Число(15,4)"
              typedbsl metadata remove resource information-register.ЗдКурсы Курс
              typedbsl metadata add attribute catalog.ЗдНастройки Повторов --type "Число(3,0)"
              typedbsl metadata add tabular-section catalog.ЗдНастройки Товары --attr "Номенклатура: Строка(100)"
              typedbsl metadata add ts-attribute catalog.ЗдНастройки Товары Количество --type "Число(10,2)"
              typedbsl metadata set-type catalog.ЗдНастройки Повторов --type "Число(5,0)"
              typedbsl metadata set-type catalog.ЗдНастройки Товары.Количество --type "Число(15,2)"
              typedbsl metadata set-type constant.ЗдАдресСервиса --type "Строка(500)"
              typedbsl metadata remove attribute catalog.ЗдНастройки Повторов
              typedbsl metadata remove ts-attribute catalog.ЗдНастройки Товары Количество
              typedbsl metadata remove tabular-section catalog.ЗдНастройки Товары
              typedbsl metadata remove catalog.ЗдНастройки
              typedbsl metadata list
            """);

        // Состав видов — из той же таблицы MetadataKind, что и проверки команд:
        // «у регистра сведений нет табличных частей» не надо помнить по видам.
        stdout.WriteLine();
        stdout.WriteLine("Состав видов (что у вида бывает):");
        foreach (var kind in MetadataKind.All)
            stdout.WriteLine($"  {kind.Prefix} ({kind.Kind}): {kind.Composition}");
    }
}
