using TypedBsl.Compiler.Semantics.Metadata;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>Запрос на реквизит объекта вклада (PKG-7h): имя и текст типа.</summary>
/// <param name="Name">Имя реквизита (идентификатор 1С).</param>
/// <param name="TypeText">
/// Тип в синтаксисе TypedBSL: <c>Строка(200)</c>, <c>Число(10,2)</c>,
/// <c>СправочникСсылка.Товары</c>, union через <c>|</c>; <c>null</c>/пусто — «Любое».
/// </param>
public sealed record MetadataAttributeRequest(string Name, string? TypeText = null);

/// <summary>Результат <see cref="MetadataScaffolder.Add"/>.</summary>
/// <param name="Created"><c>false</c> — объект уже был, файл не изменён.</param>
/// <param name="File">Путь XML объекта относительно каталога манифеста (POSIX-вид).</param>
/// <param name="ManifestChanged">Манифест изменён (<c>provides.metadata</c> и/или <c>version</c>).</param>
/// <param name="ValueType">
/// Тип значения объекта-значения (<c>Constant</c>, <c>SessionParameter</c>);
/// <c>null</c> — вид не объект-значение либо объект уже был.
/// </param>
/// <param name="Dimensions">Имена измерений регистра (пусто — у вида их не бывает).</param>
/// <param name="Resources">Имена ресурсов регистра.</param>
public sealed record MetadataAddResult(
    string Kind,
    string Name,
    string Uuid,
    string File,
    bool Created,
    string Contribution,
    bool ManifestChanged,
    IReadOnlyList<string> Attributes,
    IReadOnlyList<string> EnumValues,
    string? ValueType = null,
    IReadOnlyList<string>? Dimensions = null,
    IReadOnlyList<string>? Resources = null);

/// <summary>Состав вклада метаданных проекта (результат <see cref="MetadataScaffolder.List"/>).</summary>
/// <param name="DeclaredPath">Путь вклада из манифеста (<c>provides.metadata</c>); <c>null</c> — вклад не объявлен.</param>
/// <param name="Directory">Абсолютный путь папки вклада; <c>null</c> — не объявлен.</param>
/// <param name="Exists">Папка вклада есть на диске.</param>
public sealed record MetadataContributionView(
    string? DeclaredPath,
    string? Directory,
    bool Exists,
    IReadOnlyList<MetadataEntity> Entities);

/// <summary>
/// Создание объектов вклада метаданных одной командой (PKG-7h): то же, что
/// «создать объект в Конфигураторе и выгрузить», но без Конфигуратора —
/// <c>typedbsl metadata add catalog ЗдНастройки --attr "АдресСервиса: Строка(200)"</c>
/// пишет XML объекта в папку вклада, дописывает <c>provides.metadata</c> и
/// <c>version</c> в манифест и печатает, что получилось.
///
/// Правила (см. <c>docs/design/drafts/package-metadata.md</c> §10):
///   • <c>uuid</c> — детерминированный (<see cref="MetadataUuid"/>), иначе два
///     разработчика одного пакета получили бы разные uuid одного объекта и
///     merge дал бы <c>metadata-contribution-conflict</c>;
///   • существующий объект не перезаписывается: повторный <c>add</c> сообщает
///     «уже есть» и не меняет файл (автор мог дописать в него свои свойства);
///   • манифест правит команда — автору не нужно помнить ни имя поля, ни
///     минимальную версию формата (<see cref="ProjectManifest.ProvidesVersion"/>).
/// </summary>
public static partial class MetadataScaffolder
{
    /// <summary>Папка вклада по умолчанию — когда <c>provides.metadata</c> ещё не задан.</summary>
    public const string DefaultContributionPath = "metadata";

    /// <summary>
    /// Добавляет объект метаданных в вклад проекта. Файл объекта не переписывает,
    /// если объект уже есть (тогда <see cref="MetadataAddResult.Created"/> = <c>false</c>).
    /// </summary>
    /// <param name="valueType">
    /// Тип значения для видов-объектов-значений (константа, параметр сеанса) —
    /// в синтаксисе TypedBSL (<c>Строка(200)</c>). У них тип обязателен: без него
    /// платформа не загрузит объект. Для остальных видов — ошибка (это не реквизит).
    /// </param>
    /// <param name="dimensions">
    /// Измерения регистра (<c>--dimension "Имя: Тип"</c>): у регистра сведений и
    /// накопления без измерений запись не к чему привязать. У видов без измерений
    /// (<c>MetadataKind.Members</c>) — ошибка.
    /// </param>
    /// <param name="resources">Ресурсы регистра (<c>--resource "Имя: Тип"</c>).</param>
    /// <exception cref="InvalidOperationException">
    /// Ошибка для человека: манифест — не JSON, имя не идентификатор 1С, тип
    /// реквизита не распознан, реквизит объявлен дважды.
    /// </exception>
    public static MetadataAddResult Add(
        string manifestPath,
        MetadataKind kind,
        string name,
        IReadOnlyList<MetadataAttributeRequest>? attributes = null,
        IReadOnlyList<string>? enumValues = null,
        string? valueType = null,
        IReadOnlyList<MetadataAttributeRequest>? dimensions = null,
        IReadOnlyList<MetadataAttributeRequest>? resources = null)
    {
        var fullPath = Path.GetFullPath(manifestPath);
        var manifestDir = Path.GetDirectoryName(fullPath)!;
        Directory.CreateDirectory(manifestDir);

        var existed = File.Exists(fullPath);
        var manifest = existed ? ProjectManifest.Load(fullPath) : new ProjectManifest();
        var package = PackageName(manifest, manifestDir);

        var contributionPath = string.IsNullOrWhiteSpace(manifest.Provides?.Metadata)
            ? DefaultContributionPath
            : manifest.Provides!.Metadata!;
        var contributionDir = Path.GetFullPath(Path.Combine(manifestDir, contributionPath));

        // Уже есть? Ищем по имени файла (<Prefix>.<Имя>.xml), затем — по имени
        // объекта внутри папки вида: файл мог быть назван иначе (выгрузка Designer
        // называет файл просто <Имя>.xml).
        var relativeFile = $"{ContributionPrefix(contributionPath)}{kind.Folder}/{kind.Prefix}.{name}.xml";
        var file = Path.Combine(contributionDir, kind.Folder, $"{kind.Prefix}.{name}.xml");
        var existing = FindExisting(contributionDir, kind, name, file);
        if (existing is not null)
        {
            var manifestChangedExisting = EnsureManifest(manifest, existed, contributionPath);
            if (manifestChangedExisting) manifest.Save(fullPath);
            return new MetadataAddResult(
                kind.Kind, name, existing.Value.Uuid ?? "",
                $"{ContributionPrefix(contributionPath)}{existing.Value.File}",
                Created: false, contributionPath, manifestChangedExisting,
                Array.Empty<string>(), Array.Empty<string>(),
                Dimensions: Array.Empty<string>(), Resources: Array.Empty<string>());
        }

        ValidateName(name, "Имя объекта");

        // Состав вида проверяется до записи файла: реквизит у перечисления или
        // у HTTP-сервиса раньше принимался молча и пропадал (писатель знает
        // только реквизиты и значения перечисления), а «успех» без объекта в
        // файле — худший вид ошибки: её видно только в Конфигураторе.
        if (attributes is { Count: > 0 })
            EnsureCanHave(kind, MetadataMemberKind.Attribute, AttributeHint(kind));
        if (enumValues is { Count: > 0 })
            EnsureCanHave(kind, MetadataMemberKind.EnumValue);
        if (dimensions is { Count: > 0 })
            EnsureCanHave(kind, MetadataMemberKind.Dimension);
        if (resources is { Count: > 0 })
            EnsureCanHave(kind, MetadataMemberKind.Resource);

        var valueEntries = BuildValueType(kind, valueType);

        var uuid = MetadataUuid.Entity(package, kind.Kind, name);
        var attributeSpecs = kind.HasAttributes
            ? BuildMembers(attributes, name, uuid, MetadataMemberKind.Attribute)
            : Array.Empty<MetadataAttributeSpec>();
        var dimensionSpecs = kind.HasDimensions
            ? BuildMembers(dimensions, name, uuid, MetadataMemberKind.Dimension)
            : Array.Empty<MetadataAttributeSpec>();
        var resourceSpecs = kind.HasResources
            ? BuildMembers(resources, name, uuid, MetadataMemberKind.Resource)
            : Array.Empty<MetadataAttributeSpec>();
        var valueSpecs = kind.HasEnumValues
            ? BuildEnumValues(enumValues, name, uuid)
            : Array.Empty<MetadataEnumValueSpec>();

        var xml = MetadataXmlWriter.Write(new MetadataObjectSpec(
            kind.Kind, name, uuid, attributeSpecs, valueSpecs, valueEntries,
            dimensionSpecs, resourceSpecs));
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        File.WriteAllText(file, xml);

        var manifestChanged = EnsureManifest(manifest, existed, contributionPath);
        if (manifestChanged) manifest.Save(fullPath);

        return new MetadataAddResult(
            kind.Kind, name, uuid, relativeFile, Created: true, contributionPath, manifestChanged,
            attributeSpecs.Select(a => a.Name).ToList(),
            valueSpecs.Select(v => v.Name).ToList(),
            kind.HasValueType ? valueType!.Trim() : null,
            dimensionSpecs.Select(d => d.Name).ToList(),
            resourceSpecs.Select(r => r.Name).ToList());
    }

    /// <summary>Путь вклада в POSIX-виде и с завершающим «/» — для путей в выводе.</summary>
    private static string ContributionPrefix(string contributionPath)
    {
        var normalized = contributionPath.Replace('\\', '/').TrimEnd('/');
        return normalized.Length == 0 ? string.Empty : normalized + "/";
    }

    /// <summary>
    /// Имя пакета для детерминированного uuid: поле <c>name</c> манифеста, иначе
    /// имя каталога манифеста (в пути на диске uuid не должен зависеть).
    /// </summary>
    private static string PackageName(ProjectManifest manifest, string directory)
        => string.IsNullOrWhiteSpace(manifest.Name)
            ? Path.GetFileName(directory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
            : manifest.Name!;

    /// <summary>
    /// Состав вклада проекта из манифеста (<c>provides.metadata</c>): объекты
    /// читаются тем же <see cref="MetadataLoader.ReadContribution"/>, что и при
    /// сборке, поэтому <c>list</c> показывает ровно то, что увидит компилятор.
    /// </summary>
    /// <exception cref="InvalidOperationException">Манифест не найден.</exception>
    public static MetadataContributionView List(string manifestPath)
    {
        var fullPath = Path.GetFullPath(manifestPath);
        if (!File.Exists(fullPath))
            throw new InvalidOperationException(
                $"Манифест не найден: {fullPath}. Создайте проект (`typedbsl --init`) " +
                "или укажите каталог флагом --project.");

        var manifest = ProjectManifest.Load(fullPath);
        var declared = manifest.Provides?.Metadata;
        if (string.IsNullOrWhiteSpace(declared))
            return new MetadataContributionView(null, null, Exists: false, Array.Empty<MetadataEntity>());

        var directory = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(fullPath)!, declared));
        if (!Directory.Exists(directory))
            return new MetadataContributionView(declared, directory, Exists: false, Array.Empty<MetadataEntity>());

        return new MetadataContributionView(
            declared, directory, Exists: true, MetadataLoader.ReadContribution(directory));
    }

    /// <summary>
    /// Что из состава вида умеют менять команды (<c>metadata add|set-type|remove</c>
    /// и мастер в VS Code): состав вида (<see cref="MetadataKind.Members"/>) без
    /// тех членов, у которых в таблице членов состава нет ни одной операции
    /// (<see cref="MetadataMemberDescriptor.Ops"/>). Интерфейс не должен
    /// предлагать действие, которого нет («удалить табличную часть» у регистра
    /// сведений, «добавить реквизит» у перечисления), а новый член состава
    /// получает действия сразу, без правки мастера.
    ///
    /// Члены состава контейнеров (реквизит табличной части, метод шаблона URL) в
    /// список не входят — как и в <see cref="MetadataKind.Members"/>: мастер
    /// решает по наличию контейнера, а команды проверяют его же
    /// (<c>RequireSection</c>).
    /// </summary>
    public static IReadOnlyList<MetadataMemberKind> EditableMembers(MetadataKind kind)
        => kind.Members.Where(member => MetadataMembers.Of(member).Editable).ToList();

    /// <summary>
    /// Объект с тем же видом и именем уже лежит во вкладе: по ожидаемому пути
    /// файла либо (файл назван иначе) — по имени объекта внутри папки вида.
    /// <c>null</c> — такого объекта нет.
    /// </summary>
    private static (string? Uuid, string File)? FindExisting(
        string contributionDir, MetadataKind kind, string name, string expectedFile)
    {
        if (File.Exists(expectedFile))
        {
            return (ReadObjectUuid(expectedFile), $"{kind.Folder}/{Path.GetFileName(expectedFile)}");
        }

        var folder = Path.Combine(contributionDir, kind.Folder);
        if (!Directory.Exists(folder)) return null;

        foreach (var entity in MetadataLoader.ReadContribution(contributionDir))
        {
            if (!entity.Kind.Equals(kind.Kind, StringComparison.OrdinalIgnoreCase)
                || !entity.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                continue;

            var match = Directory.EnumerateFiles(folder, "*.xml")
                .FirstOrDefault(f => ReadObjectName(f) is { } n
                    && n.Equals(name, StringComparison.OrdinalIgnoreCase));
            var file = match is null
                ? $"{kind.Folder}/{kind.Prefix}.{name}.xml"
                : $"{kind.Folder}/{Path.GetFileName(match)}";
            return (entity.Uuid, file);
        }

        return null;
    }

    /// <summary><c>uuid</c> корневого объекта вида из XML вклада; <c>null</c> — нет/битый.</summary>
    private static string? ReadObjectUuid(string path)
    {
        try
        {
            var doc = System.Xml.Linq.XDocument.Load(path);
            return doc.Root?.Elements().FirstOrDefault()?.Attribute("uuid")?.Value;
        }
        catch
        {
            return null;
        }
    }

    /// <summary><c>Properties/Name</c> корневого объекта вида из XML вклада; <c>null</c> — нет/битый.</summary>
    private static string? ReadObjectName(string path)
    {
        try
        {
            var doc = System.Xml.Linq.XDocument.Load(path);
            var root = doc.Root?.Elements().FirstOrDefault();
            return root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Properties")
                ?.Elements().FirstOrDefault(e => e.Name.LocalName == "Name")?.Value;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>
    /// Манифест объявляет вклад и версию формата, в которой это поле появилось
    /// (<see cref="ProjectManifest.ProvidesVersion"/>). <c>true</c> — манифест
    /// изменён (его нужно сохранить).
    /// </summary>
    private static bool EnsureManifest(ProjectManifest manifest, bool existed, string contributionPath)
    {
        var changed = !existed;

        manifest.Provides ??= new ProvidesSpec();
        if (string.IsNullOrWhiteSpace(manifest.Provides.Metadata))
        {
            manifest.Provides.Metadata = contributionPath;
            changed = true;
        }

        if (manifest.Version < ProjectManifest.ProvidesVersion)
        {
            manifest.Version = ProjectManifest.ProvidesVersion;
            changed = true;
        }

        return changed;
    }

    /// <summary>
    /// Запросы элементов состава с типом (реквизит, измерение, ресурс, колонка
    /// ТЧ) → спецификации для писателя: имя, типы, детерминированный uuid.
    /// Тег и названия — из таблицы членов состава
    /// (<see cref="MetadataMembers.Of"/>): ошибки говорят «Измерение 'X' у
    /// объекта 'Y' объявлено дважды», а не пересказывают это в каждом вызове.
    /// </summary>
    private static IReadOnlyList<MetadataAttributeSpec> BuildMembers(
        IReadOnlyList<MetadataAttributeRequest>? requests, string entityName, string entityUuid,
        MetadataMemberKind member)
    {
        var descriptor = MetadataMembers.Of(member);
        var result = new List<MetadataAttributeSpec>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var request in requests ?? Array.Empty<MetadataAttributeRequest>())
        {
            ValidateName(request.Name, $"Имя {descriptor.GenitiveSingular} {entityName}");
            if (!seen.Add(request.Name))
                throw new InvalidOperationException(
                    $"{descriptor.Noun} '{request.Name}' у объекта '{entityName}' объявлено дважды.");

            if (!MetadataTypeText.TryParse(request.TypeText, out var types, out var error))
                throw new InvalidOperationException($"{descriptor.Noun} '{request.Name}': {error}");

            result.Add(new MetadataAttributeSpec(
                request.Name, types, MemberUuid(entityUuid, descriptor.Tag, request.Name)));
        }

        return result;
    }

    /// <summary>
    /// uuid элемента состава — от uuid объекта. У реквизита он считается по
    /// одному имени (так уже выпущены пакеты: менять нельзя — разъедется
    /// <c>metadata-contribution-conflict</c>), а измерение/ресурс с тем же
    /// именем, что реквизит, получает свой: в ключ входит тег состава.
    /// </summary>
    private static string MemberUuid(string entityUuid, string tag, string name)
        => MetadataUuid.Child(entityUuid, tag == "Attribute" ? name : $"{tag}.{name}");

    /// <summary>
    /// Тип значения объекта-значения (константа, параметр сеанса). У этих видов нет
    /// ни реквизитов, ни значений перечисления, зато тип обязателен: константа без
    /// типа не загрузится платформой. <c>null</c> — вид не объект-значение.
    /// </summary>
    private static IReadOnlyList<MetadataTypeEntry>? BuildValueType(MetadataKind kind, string? valueType)
    {
        if (!kind.HasValueType)
        {
            if (!string.IsNullOrWhiteSpace(valueType))
                throw new InvalidOperationException(
                    "Тип значения (--type) задаётся только у вида с типом значения " +
                    $"({string.Join(", ", MetadataKind.All.Where(k => k.HasValueType).Select(k => k.Prefix))}), " +
                    $"а не у вида {kind.Prefix} ({kind.Kind}): его состав — {kind.Composition} " +
                    "(тип реквизита задаётся --attr \"Имя: Тип\").");
            return null;
        }

        if (string.IsNullOrWhiteSpace(valueType))
            throw new InvalidOperationException(
                $"Вид {kind.Prefix}: укажите тип значения — --type \"Строка(200)\" " +
                "(без типа объект не загрузится платформой).");

        if (!MetadataTypeText.TryParse(valueType, out var entries, out var error))
            throw new InvalidOperationException($"Тип значения '{valueType}': {error}");

        return entries;
    }

    private static IReadOnlyList<MetadataEnumValueSpec> BuildEnumValues(
        IReadOnlyList<string>? values, string entityName, string entityUuid)
    {
        var descriptor = MetadataMembers.Of(MetadataMemberKind.EnumValue);
        var result = new List<MetadataEnumValueSpec>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var value in values ?? Array.Empty<string>())
        {
            ValidateName(value, $"Имя {descriptor.GenitiveSingular} {entityName}");
            if (!seen.Add(value))
                throw new InvalidOperationException(
                    $"{descriptor.Noun} '{value}' у объекта '{entityName}' объявлено дважды.");

            result.Add(new MetadataEnumValueSpec(value, MetadataUuid.Child(entityUuid, value)));
        }

        return result;
    }

    /// <summary>
    /// Имя объекта/реквизита — идентификатор 1С: буква (кириллица или латиница)
    /// либо подчёркивание, затем буквы, цифры, подчёркивания. Проверяем здесь, а
    /// не в платформе: <c>metadata add catalog 1Справочник</c> должен падать сразу
    /// и с понятным текстом, а не давать объект, который потом не соберётся в 1С.
    /// </summary>
    private static void ValidateName(string name, string what)
    {
        if (string.IsNullOrWhiteSpace(name))
            throw new InvalidOperationException($"{what}: пустое имя.");

        var first = name[0];
        if (!(char.IsLetter(first) || first == '_'))
            throw new InvalidOperationException(
                $"{what} '{name}': имя должно начинаться с буквы или подчёркивания.");

        foreach (var c in name)
        {
            if (!(char.IsLetterOrDigit(c) || c == '_'))
                throw new InvalidOperationException(
                    $"{what} '{name}': допустимы только буквы, цифры и подчёркивание.");
        }
    }
}
