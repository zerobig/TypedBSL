using MediatR;
using OmniSharp.Extensions.JsonRpc;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Metadata;

namespace TypedBsl.LanguageServer;

// ───────────── Кастомные запросы typedbsl/metadata/* ─────────────
//
// «TypedBSL: добавить объект метаданных» в VS Code (PKG-7h): мастер в
// расширении спрашивает проект, вид, имя и реквизиты, а файл вклада, uuid и
// правку манифеста делает тот же MetadataScaffolder, что и у
// `typedbsl metadata add`. Логика живёт в компиляторе — в TypeScript её нет.
//
// Список видов (`typedbsl/metadata/kinds`) отдаёт сервер, а не расширение:
// единственный источник правды — MetadataKind.All, дублировать таблицу в
// TypeScript значило бы расхождение при добавлении вида.

/// <summary>Параметры <c>typedbsl/metadata/kinds</c> (без параметров).</summary>
[Method("typedbsl/metadata/kinds")]
public sealed class MetadataKindsParams : IRequest<MetadataKindsResult>
{
}

/// <summary>Ответ <c>typedbsl/metadata/kinds</c>: виды объектов метаданных.</summary>
public sealed class MetadataKindsResult
{
    public List<MetadataKindDto> Kinds { get; set; } = new();
}

/// <summary>
/// Вид объекта метаданных для мастера добавления и правки. Состав вида
/// передаётся списками, а не флагами «есть ТЧ»/«есть тип значения»: так
/// расширение не хардкодит, у какого вида что бывает, — у регистра сведений
/// появятся измерения и ресурсы, а «табличной части» не будет.
/// </summary>
public sealed class MetadataKindDto
{
    /// <summary>XML-тег вида (<c>Catalog</c>) — его принимает <c>metadata add</c>.</summary>
    public string Kind { get; set; } = "";

    /// <summary>Русское имя вида (<c>Справочник</c>) — то, что видно в списке.</summary>
    public string Title { get; set; } = "";

    /// <summary>Папка выгрузки Designer (<c>Catalogs</c>) — видна в подсказке.</summary>
    public string Folder { get; set; } = "";

    /// <summary>
    /// Состав вида — что у него бывает (<see cref="MetadataMemberKind"/> в кодах
    /// <see cref="MetadataMembers.Code"/>): <c>attribute</c>, <c>tabular-section</c>,
    /// <c>dimension</c>, <c>resource</c>, <c>enum-value</c>, <c>value-type</c>,
    /// <c>url-template</c>.
    /// </summary>
    public List<string> Members { get; set; } = new();

    /// <summary>
    /// Что из состава вида умеют менять команды
    /// (<see cref="MetadataScaffolder.EditableMembers"/>): мастер предлагает
    /// только эти действия — «удалить табличную часть» у регистра сведений не
    /// появится.
    /// </summary>
    public List<string> Editable { get; set; } = new();
}

/// <summary>
/// <c>typedbsl/metadata/kinds</c>: таблица <see cref="MetadataKind.All"/> в
/// виде, удобном для QuickPick расширения.
/// </summary>
public sealed class MetadataKindsHandler
    : IJsonRpcRequestHandler<MetadataKindsParams, MetadataKindsResult>
{
    public Task<MetadataKindsResult> Handle(
        MetadataKindsParams request, CancellationToken cancellationToken)
    {
        var result = new MetadataKindsResult();
        foreach (var kind in MetadataKind.All)
        {
            result.Kinds.Add(new MetadataKindDto
            {
                Kind = kind.Kind,
                Title = kind.Prefix,
                Folder = kind.Folder,
                Members = kind.Members.Select(MetadataMembers.Code).ToList(),
                Editable = MetadataScaffolder.EditableMembers(kind).Select(MetadataMembers.Code).ToList(),
            });
        }
        return Task.FromResult(result);
    }
}


// ───────────── typedbsl/metadata/add ─────────────

/// <summary>Параметры <c>typedbsl/metadata/add</c>: объект вклада проекта.</summary>
[Method("typedbsl/metadata/add")]
public sealed class MetadataAddParams : IRequest<MetadataAddResponse>
{
    /// <summary>Абсолютный путь к <c>typedbsl.json</c> проекта, куда пишем вклад.</summary>
    public string Manifest { get; set; } = "";

    /// <summary>Вид: XML-тег (<c>Catalog</c>) либо русское имя (<c>Справочник</c>).</summary>
    public string Kind { get; set; } = "";

    /// <summary>Имя объекта (идентификатор 1С).</summary>
    public string Name { get; set; } = "";

    /// <summary>Реквизиты: имя и тип в синтаксисе TypedBSL (<c>Строка(200)</c>).</summary>
    public List<MetadataAttributeParams>? Attributes { get; set; }

    /// <summary>Значения перечисления (только для вида <c>Enum</c>).</summary>
    public List<string>? Values { get; set; }

    /// <summary>
    /// Тип значения (только для константы и параметра сеанса) в синтаксисе TypedBSL
    /// (<c>Строка(200)</c>). У этих видов он обязателен.
    /// </summary>
    public string? Type { get; set; }
}

/// <summary>Реквизит объекта в параметрах <c>typedbsl/metadata/add</c>.</summary>
public sealed class MetadataAttributeParams
{
    public string Name { get; set; } = "";

    /// <summary>Текст типа; пусто/<c>null</c> — «Любое».</summary>
    public string? Type { get; set; }
}

/// <summary>Ответ <c>typedbsl/metadata/add</c>: итог либо причина отказа.</summary>
public sealed class MetadataAddResponse
{
    /// <summary><c>true</c> — объект есть во вкладе (создан или уже был).</summary>
    public bool Ok { get; set; }

    /// <summary>Причина отказа для человека (<c>Ok = false</c>) — текст как у CLI.</summary>
    public string? Error { get; set; }

    public string Kind { get; set; } = "";

    public string Name { get; set; } = "";

    public string Uuid { get; set; } = "";

    /// <summary>Путь XML относительно каталога манифеста (<c>metadata/Catalogs/…</c>).</summary>
    public string File { get; set; } = "";

    /// <summary>Абсолютный путь XML — его открывает редактор.</summary>
    public string FullPath { get; set; } = "";

    /// <summary><c>false</c> — объект уже был, файл не изменён.</summary>
    public bool Created { get; set; }

    /// <summary>Манифест изменён (<c>provides.metadata</c> и/или <c>version</c>).</summary>
    public bool ManifestChanged { get; set; }

    /// <summary>Путь вклада из манифеста (<c>metadata</c>).</summary>
    public string Contribution { get; set; } = "";

    public List<string> Attributes { get; set; } = new();

    public List<string> Values { get; set; } = new();

    /// <summary>Тип значения объекта-значения (константа, параметр сеанса).</summary>
    public string? ValueType { get; set; }
}

/// <summary>
/// <c>typedbsl/metadata/add</c>: <see cref="MetadataScaffolder.Add"/> по
/// манифесту проекта. Ошибки ввода (неизвестный вид, имя не идентификатор 1С,
/// нераспознанный тип реквизита) возвращаются как <c>Ok = false</c> с текстом —
/// мастер показывает их в уведомлении, а не роняет запрос.
/// После записи проект в кэше перечитывается (<see cref="ProjectLoader.ReloadManifest"/>),
/// чтобы новые типы (<c>СправочникСсылка.ЗдНастройки</c>) стали видны в
/// редакторе сразу.
/// </summary>
public sealed class MetadataAddHandler : IJsonRpcRequestHandler<MetadataAddParams, MetadataAddResponse>
{
    private readonly ProjectLoader _loader;

    public MetadataAddHandler(ProjectLoader loader) => _loader = loader;

    public Task<MetadataAddResponse> Handle(
        MetadataAddParams request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Manifest))
            return Task.FromResult(Fail("Не указан манифест проекта (typedbsl.json)."));

        var manifest = Path.GetFullPath(request.Manifest);

        var kind = MetadataKind.ByConfigPathSegment(request.Kind);
        if (kind is null)
            return Task.FromResult(Fail(
                $"неизвестный вид '{request.Kind}'. Виды: " +
                $"{string.Join(", ", MetadataKind.All.Select(k => k.Kind))} " +
                "(по-русски: Справочник, Документ, Перечисление, …)."));

        var attributes = (request.Attributes ?? new List<MetadataAttributeParams>())
            .Select(a => new MetadataAttributeRequest(
                (a.Name ?? string.Empty).Trim(),
                string.IsNullOrWhiteSpace(a.Type) ? null : a.Type!.Trim()))
            .ToList();
        var values = (request.Values ?? new List<string>())
            .Where(v => !string.IsNullOrWhiteSpace(v))
            .Select(v => v.Trim())
            .ToList();

        // Состав вида — из таблицы MetadataKind: значения перечисления бывают
        // только у вида, у которого они есть (Enum), а не «у кого вид так назван».
        if (values.Count > 0 && !kind.HasEnumValues)
            return Task.FromResult(Fail(
                "значения (--value) применимы только к перечислению, " +
                $"а не к виду {kind.Kind}."));

        try
        {
            var added = MetadataScaffolder.Add(
                manifest, kind, request.Name, attributes, values,
                string.IsNullOrWhiteSpace(request.Type) ? null : request.Type!.Trim());
            _loader.ReloadManifest(manifest);

            // added.File уже включает путь вклада («metadata/Catalogs/…») —
            // абсолютный путь считается от каталога манифеста (как у CLI).
            var manifestDir = Path.GetDirectoryName(manifest)!;
            return Task.FromResult(new MetadataAddResponse
            {
                Ok = true,
                Kind = added.Kind,
                Name = added.Name,
                Uuid = added.Uuid,
                File = added.File,
                FullPath = Path.GetFullPath(Path.Combine(manifestDir, added.File)),
                Created = added.Created,
                ManifestChanged = added.ManifestChanged,
                Contribution = added.Contribution,
                Attributes = added.Attributes.ToList(),
                Values = added.EnumValues.ToList(),
                ValueType = added.ValueType,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException
            or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return Task.FromResult(Fail(ex.Message));
        }

        static MetadataAddResponse Fail(string error) => new() { Ok = false, Error = error };
    }
}

// ───────────── typedbsl/metadata/edit ─────────────

/// <summary>
/// Параметры <c>typedbsl/metadata/edit</c>: правка уже существующего объекта
/// вклада — реквизит, табличная часть, реквизит ТЧ, удаление объекта.
/// </summary>
[Method("typedbsl/metadata/edit")]
public sealed class MetadataEditParams : IRequest<MetadataEditResponse>
{
    /// <summary>Абсолютный путь к <c>typedbsl.json</c> проекта.</summary>
    public string Manifest { get; set; } = "";

    /// <summary>
    /// Действие: <c>add-attribute</c>, <c>add-tabular-section</c>,
    /// <c>add-ts-attribute</c>, <c>set-attribute-type</c>,
    /// <c>set-ts-attribute-type</c>, <c>set-value-type</c>,
    /// <c>remove-attribute</c>, <c>remove-tabular-section</c>,
    /// <c>remove-ts-attribute</c>, <c>remove</c> (объект целиком).
    /// </summary>
    public string Action { get; set; } = "";

    /// <summary>Вид: XML-тег (<c>Catalog</c>) либо русское имя (<c>Справочник</c>).</summary>
    public string Kind { get; set; } = "";

    /// <summary>Имя существующего объекта вклада.</summary>
    public string Object { get; set; } = "";

    /// <summary>
    /// Имя реквизита (<c>add-attribute</c>/<c>add-ts-attribute</c>) либо
    /// табличной части (<c>add-tabular-section</c>).
    /// </summary>
    public string? Name { get; set; }

    /// <summary>Тип реквизита в синтаксисе TypedBSL (<c>Строка(200)</c>).</summary>
    public string? Type { get; set; }

    /// <summary>Табличная часть для <c>add-ts-attribute</c>.</summary>
    public string? TabularSection { get; set; }

    /// <summary>Колонки новой табличной части (<c>add-tabular-section</c>).</summary>
    public List<MetadataAttributeParams>? Attributes { get; set; }
}

/// <summary>Ответ <c>typedbsl/metadata/edit</c>: итог либо причина отказа.</summary>
public sealed class MetadataEditResponse
{
    public bool Ok { get; set; }

    /// <summary>Причина отказа для человека (<c>Ok = false</c>) — текст как у CLI.</summary>
    public string? Error { get; set; }

    public string Kind { get; set; } = "";

    public string Object { get; set; } = "";

    /// <summary>Что изменено: <c>Attribute.X</c>, <c>TabularSection.X</c>, <c>ValueType</c>, <c>Object</c>.</summary>
    public string Element { get; set; } = "";

    /// <summary>Путь XML относительно каталога манифеста (<c>metadata/…</c>).</summary>
    public string File { get; set; } = "";

    /// <summary>Абсолютный путь XML — его открывает редактор.</summary>
    public string FullPath { get; set; } = "";

    /// <summary><c>false</c> — файл не изменён: элемент уже был либо тип уже такой.</summary>
    public bool Changed { get; set; }
}

/// <summary>
/// <c>typedbsl/metadata/edit</c>: правка состава объекта вклада —
/// <see cref="MetadataScaffolder.AddAttribute"/>,
/// <see cref="MetadataScaffolder.AddTabularSection"/>,
/// <see cref="MetadataScaffolder.AddTabularSectionAttribute"/>,
/// <see cref="MetadataScaffolder.SetAttributeType"/>,
/// <see cref="MetadataScaffolder.SetTabularSectionAttributeType"/>,
/// <see cref="MetadataScaffolder.SetValueType"/>,
/// <see cref="MetadataScaffolder.RemoveAttribute"/>,
/// <see cref="MetadataScaffolder.RemoveTabularSection"/>,
/// <see cref="MetadataScaffolder.RemoveTabularSectionAttribute"/> и
/// <see cref="MetadataScaffolder.Remove"/> по манифесту проекта — то же, что
/// <c>typedbsl metadata add|set-type|remove …</c>.
/// </summary>
public sealed class MetadataEditHandler : IJsonRpcRequestHandler<MetadataEditParams, MetadataEditResponse>
{
    private readonly ProjectLoader _loader;

    public MetadataEditHandler(ProjectLoader loader) => _loader = loader;

    public Task<MetadataEditResponse> Handle(
        MetadataEditParams request, CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(request.Manifest))
            return Task.FromResult(Fail("Не указан манифест проекта (typedbsl.json)."));

        var kind = MetadataKind.ByConfigPathSegment(request.Kind);
        if (kind is null)
            return Task.FromResult(Fail(
                $"неизвестный вид '{request.Kind}'. Виды: " +
                $"{string.Join(", ", MetadataKind.All.Select(k => k.Kind))}."));

        var manifest = Path.GetFullPath(request.Manifest);
        var entityName = (request.Object ?? string.Empty).Trim();
        var name = (request.Name ?? string.Empty).Trim();
        var type = string.IsNullOrWhiteSpace(request.Type) ? null : request.Type!.Trim();

        try
        {
            var edited = request.Action.Trim().ToLowerInvariant() switch
            {
                "add-attribute" => MetadataScaffolder.AddAttribute(
                    manifest, kind, entityName, new MetadataAttributeRequest(name, type)),

                "add-tabular-section" => MetadataScaffolder.AddTabularSection(
                    manifest, kind, entityName, name,
                    (request.Attributes ?? new List<MetadataAttributeParams>())
                        .Select(a => new MetadataAttributeRequest(
                            (a.Name ?? string.Empty).Trim(),
                            string.IsNullOrWhiteSpace(a.Type) ? null : a.Type!.Trim()))
                        .ToList()),

                "add-ts-attribute" => MetadataScaffolder.AddTabularSectionAttribute(
                    manifest, kind, entityName, (request.TabularSection ?? string.Empty).Trim(),
                    new MetadataAttributeRequest(name, type)),

                "set-attribute-type" => MetadataScaffolder.SetAttributeType(
                    manifest, kind, entityName, name, type),

                "set-ts-attribute-type" => MetadataScaffolder.SetTabularSectionAttributeType(
                    manifest, kind, entityName, (request.TabularSection ?? string.Empty).Trim(),
                    name, type),

                "set-value-type" => MetadataScaffolder.SetValueType(
                    manifest, kind, entityName, type),

                "remove-attribute" => MetadataScaffolder.RemoveAttribute(
                    manifest, kind, entityName, name),

                "remove-tabular-section" => MetadataScaffolder.RemoveTabularSection(
                    manifest, kind, entityName, name),

                "remove-ts-attribute" => MetadataScaffolder.RemoveTabularSectionAttribute(
                    manifest, kind, entityName, (request.TabularSection ?? string.Empty).Trim(), name),

                "remove" => MetadataScaffolder.Remove(manifest, kind, entityName),

                _ => throw new InvalidOperationException(
                    $"неизвестное действие '{request.Action}'. Действия: " +
                    "add-attribute, add-tabular-section, add-ts-attribute, " +
                    "set-attribute-type, set-ts-attribute-type, set-value-type, " +
                    "remove-attribute, remove-tabular-section, remove-ts-attribute, remove."),
            };

            _loader.ReloadManifest(manifest);

            var manifestDir = Path.GetDirectoryName(manifest)!;
            return Task.FromResult(new MetadataEditResponse
            {
                Ok = true,
                Kind = edited.Kind,
                Object = edited.Name,
                Element = edited.Element,
                File = edited.File,
                FullPath = Path.GetFullPath(Path.Combine(manifestDir, edited.File)),
                Changed = edited.Changed,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException
            or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return Task.FromResult(Fail(ex.Message));
        }

        static MetadataEditResponse Fail(string error) => new() { Ok = false, Error = error };
    }
}
