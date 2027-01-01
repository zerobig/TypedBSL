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

    private static int UnknownVerb(string verb, TextWriter stderr)
    {
        stderr.WriteLine(
            $"Ошибка: неизвестная команда '{verb}'. Команды: {string.Join(", ", MetadataArguments.Verbs)}.");
        return ExitUsage;
    }

    // ── add ─────────────────────────────────────────────────────────────────

    private static int Add(MetadataArguments parsed, TextWriter stdout, TextWriter stderr)
    {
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

        var attributes = new List<MetadataAttributeRequest>();
        foreach (var raw in parsed.Attributes)
        {
            var colon = raw.IndexOf(':');
            var attrName = (colon < 0 ? raw : raw[..colon]).Trim();
            var typeText = colon < 0 ? null : raw[(colon + 1)..].Trim();
            if (attrName.Length == 0)
            {
                stderr.WriteLine($"Ошибка: --attr \"{raw}\" без имени реквизита.");
                return ExitUsage;
            }
            attributes.Add(new MetadataAttributeRequest(attrName, typeText));
        }

        if (parsed.Values.Count > 0 && !kind.Kind.Equals("Enum", StringComparison.OrdinalIgnoreCase))
        {
            stderr.WriteLine(
                "Ошибка: --value применимо только к перечислению (add enum <Имя> --value …), " +
                $"а не к виду {kind.Kind}.");
            return ExitUsage;
        }

        var result = MetadataScaffolder.Add(
            ManifestPath(parsed), kind, parsed.Positional[1], attributes, parsed.Values);

        if (result.Created)
            PrintCreated(stdout, result, attributes);
        else
            PrintExisting(stdout, result);

        return ExitOk;
    }

    private static void PrintCreated(
        TextWriter stdout, MetadataAddResult result, IReadOnlyList<MetadataAttributeRequest> attributes)
    {
        stdout.WriteLine($"Создан {result.Kind}.{result.Name} → {result.File}");

        if (attributes.Count > 0)
        {
            var list = attributes.Select(a => a.TypeText is null ? a.Name : $"{a.Name}: {a.TypeText}");
            stdout.WriteLine($"  Реквизиты: {string.Join(", ", list)}");
        }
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

    private static void PrintExisting(TextWriter stdout, MetadataAddResult result)
    {
        stdout.WriteLine($"Объект {result.Kind}.{result.Name} уже есть во вкладе → {result.File}");
        stdout.WriteLine(
            $"  uuid: {(result.Uuid.Length == 0 ? "не указан" : result.Uuid)}; файл не изменён " +
            "(реквизиты и свойства, дописанные руками, сохранены).");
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

            if (entity.Attributes.Count > 0)
                stdout.WriteLine($"    Реквизиты: {FormatAttributes(entity.Attributes)}");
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
              add <вид> <Имя> [--attr "Имя: Тип"]… [--value Имя]…
                  создать объект метаданных: XML в папке вклада, детерминированный
                  uuid, provides.metadata и version 3 в typedbsl.json
              list
                  что во вкладе: вид, имя, uuid, реквизиты

            Флаги:
              --project <каталог|typedbsl.json>   проект (по умолчанию — текущий каталог)
              -h, --help                          эта справка

            Виды: {{string.Join(", ", MetadataKind.All.Select(k => k.Kind))}}
            (принимаются и русские имена: Справочник, Документ, Перечисление, …)

            Типы реквизитов (--attr "Имя: Тип"):
              Строка, Строка(200), Число, Число(10,2), Булево, Дата,
              ХранилищеЗначения, УникальныйИдентификатор, СправочникСсылка.Товары,
              ДокументСсылка.Заказ, ПеречислениеСсылка.Статусы; union — через "|",
              «Любое» — без типа или Неопределено.

            Примеры:
              typedbsl metadata add catalog ЗдНастройки --attr "АдресСервиса: Строка(200)"
              typedbsl metadata add enum Зд_ВидыОбработки --value Чтение --value Запись
              typedbsl metadata list
            """);
    }
}
