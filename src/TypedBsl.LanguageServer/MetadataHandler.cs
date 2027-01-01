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

/// <summary>Вид объекта метаданных для мастера добавления.</summary>
public sealed class MetadataKindDto
{
    /// <summary>XML-тег вида (<c>Catalog</c>) — его принимает <c>metadata add</c>.</summary>
    public string Kind { get; set; } = "";

    /// <summary>Русское имя вида (<c>Справочник</c>) — то, что видно в списке.</summary>
    public string Title { get; set; } = "";

    /// <summary>Папка выгрузки Designer (<c>Catalogs</c>) — видна в подсказке.</summary>
    public string Folder { get; set; } = "";

    /// <summary>Вид — перечисление: спрашиваем значения, а не реквизиты.</summary>
    public bool Enum { get; set; }

    /// <summary>У вида бывают табличные части (в мастер не входят — дописываются в XML).</summary>
    public bool TabularSections { get; set; }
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
                Enum = kind.Kind.Equals("Enum", StringComparison.OrdinalIgnoreCase),
                TabularSections = kind.HasTabularSections,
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

        if (values.Count > 0 && !kind.Kind.Equals("Enum", StringComparison.OrdinalIgnoreCase))
            return Task.FromResult(Fail(
                "значения (--value) применимы только к перечислению, " +
                $"а не к виду {kind.Kind}."));

        try
        {
            var added = MetadataScaffolder.Add(manifest, kind, request.Name, attributes, values);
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
