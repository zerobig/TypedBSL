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

    /// <summary>
    /// Русское имя вида в именительном падеже — то, что видно в списке мастера:
    /// <c>Справочник</c>, <c>Регистр сведений</c> (<see cref="Semantics.Metadata.MetadataKind.Title"/>).
    /// </summary>
    public string Title { get; set; } = "";

    /// <summary>Папка выгрузки Designer (<c>Catalogs</c>) — видна в подсказке.</summary>
    public string Folder { get; set; } = "";

    /// <summary>
    /// Состав вида — что у него бывает (<see cref="MetadataMemberKind"/> в кодах
    /// <see cref="MetadataMembers.Code"/>): <c>attribute</c>, <c>tabular-section</c>,
    /// <c>dimension</c>, <c>resource</c>, <c>enum-value</c>, <c>value-type</c>,
    /// <c>url-template</c> (метод шаблона URL — <c>url-method</c> — в составе
    /// шаблона, как реквизит ТЧ в составе табличной части).
    /// </summary>
    public List<string> Members { get; set; } = new();

    /// <summary>
    /// Что из состава вида умеют менять команды
    /// (<see cref="MetadataScaffolder.EditableMembers"/>): мастер предлагает
    /// только эти действия — «удалить табличную часть» у регистра сведений не
    /// появится.
    /// </summary>
    public List<string> Editable { get; set; } = new();

    /// <summary>
    /// Действия правки, доступные для вида: <c>add-enum-value</c>,
    /// <c>remove-enum-value</c>, <c>set-value-type</c>, … — имена те же, что
    /// принимает <c>typedbsl/metadata/edit</c>. Список выводится из таблицы
    /// членов состава (<see cref="MetadataMembers.Actions"/>): новый член
    /// состава появляется в мастере без правки TypeScript.
    /// </summary>
    public List<string> Actions { get; set; } = new();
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
                Title = kind.Title,
                Folder = kind.Folder,
                Members = kind.Members.Select(MetadataMembers.Code).ToList(),
                Editable = MetadataScaffolder.EditableMembers(kind).Select(MetadataMembers.Code).ToList(),
                Actions = MetadataMembers.Actions(kind).ToList(),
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

    /// <summary>Измерения регистра (только для видов с измерениями).</summary>
    public List<MetadataAttributeParams>? Dimensions { get; set; }

    /// <summary>Ресурсы регистра (только для видов с ресурсами).</summary>
    public List<MetadataAttributeParams>? Resources { get; set; }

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

    /// <summary>Измерения регистра строками «Имя: Тип».</summary>
    public List<string> Dimensions { get; set; } = new();

    /// <summary>Ресурсы регистра строками «Имя: Тип».</summary>
    public List<string> Resources { get; set; } = new();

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
        var dimensions = RequestsOf(request.Dimensions);
        var resources = RequestsOf(request.Resources);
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
                string.IsNullOrWhiteSpace(request.Type) ? null : request.Type!.Trim(),
                dimensions, resources);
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
                Dimensions = (added.Dimensions ?? Array.Empty<string>()).ToList(),
                Resources = (added.Resources ?? Array.Empty<string>()).ToList(),
                Values = added.EnumValues.ToList(),
                ValueType = added.ValueType,
            });
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException
            or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            return Task.FromResult(Fail(ex.Message));
        }

        static List<MetadataAttributeRequest> RequestsOf(List<MetadataAttributeParams>? members) =>
            (members ?? new List<MetadataAttributeParams>())
                .Select(a => new MetadataAttributeRequest(
                    (a.Name ?? string.Empty).Trim(),
                    string.IsNullOrWhiteSpace(a.Type) ? null : a.Type!.Trim()))
                .ToList();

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
    /// Действие: <c>&lt;операция&gt;-&lt;член состава&gt;</c> из таблицы
    /// <see cref="MetadataMembers.All"/> — <c>add-attribute</c>,
    /// <c>add-dimension</c>, <c>add-resource</c>, <c>add-tabular-section</c>,
    /// <c>add-ts-attribute</c>, <c>add-enum-value</c>, <c>add-url-template</c>,
    /// <c>add-url-method</c>, <c>set-attribute-type</c>,
    /// <c>set-dimension-type</c>, <c>set-resource-type</c>,
    /// <c>set-ts-attribute-type</c>, <c>set-value-type</c>, <c>remove-attribute</c>,
    /// <c>remove-dimension</c>, <c>remove-resource</c>, <c>remove-tabular-section</c>,
    /// <c>remove-ts-attribute</c>, <c>remove-enum-value</c>, <c>remove-url-template</c>,
    /// <c>remove-url-method</c>; плюс <c>remove</c> —
    /// объект целиком. Полный список для вида — поле <c>actions</c> ответа
    /// <c>typedbsl/metadata/kinds</c>.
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

    /// <summary>Шаблон адреса URL для <c>add-url-template</c> (<c>/package/{name}</c>).</summary>
    public string? Template { get; set; }

    /// <summary>Шаблон URL, в который добавляется метод (<c>add-url-method</c>).</summary>
    public string? UrlTemplate { get; set; }

    /// <summary>HTTP-метод шаблона URL (<c>add-url-method</c>): <c>GET</c>, <c>POST</c>, …</summary>
    public string? HttpMethod { get; set; }

    /// <summary>Обработчик метода шаблона URL (<c>add-url-method</c>) — имя метода модуля сервиса.</summary>
    public string? Handler { get; set; }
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
/// <see cref="MetadataScaffolder.AddMember"/>,
/// <see cref="MetadataScaffolder.SetMemberType"/>,
/// <see cref="MetadataScaffolder.RemoveMember"/> и
/// <see cref="MetadataScaffolder.Remove"/> по манифесту проекта — то же, что
/// <c>typedbsl metadata add|set-type|remove …</c>. Что за элемент состава и что
/// с ним можно делать — таблица <see cref="MetadataMembers.All"/>.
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
            var edited = ApplyEdit(request, manifest, kind, entityName, name, type);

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

    /// <summary>
    /// Действие → вызов <see cref="MetadataScaffolder"/>. Имя действия разбирается
    /// таблицей членов состава (<see cref="MetadataMembers.TryParseAction"/>):
    /// <c>add-&lt;код&gt;</c>, <c>remove-&lt;код&gt;</c>, <c>set-&lt;код&gt;-type</c>;
    /// плюс <c>remove</c> — удаление объекта целиком. Отдельной ветки на каждый
    /// член состава нет: <c>add-enum-value</c> и <c>add-dimension</c> идут одним
    /// путём, и новый член состава требует только строки в таблице.
    /// </summary>
    private static MetadataEditResult ApplyEdit(
        MetadataEditParams request, string manifest, MetadataKind kind,
        string entityName, string name, string? type)
    {
        var action = request.Action.Trim();
        if (action.Equals("remove", StringComparison.OrdinalIgnoreCase))
            return MetadataScaffolder.Remove(manifest, kind, entityName);

        if (!MetadataMembers.TryParseAction(action, out var operation, out var member))
            throw new InvalidOperationException(
                $"неизвестное действие '{request.Action}'. Действия: " +
                $"{string.Join(", ", MetadataMembers.AllActions())}, remove.");

        var section = string.IsNullOrWhiteSpace(request.TabularSection)
            ? null
            : request.TabularSection!.Trim();

        // Контейнер элемента: табличная часть у реквизита ТЧ, шаблон URL у метода
        // шаблона — в запросе это разные поля, в скаффолдере одно (section).
        if (member == MetadataMemberKind.UrlTemplateMethod && section is null)
            section = string.IsNullOrWhiteSpace(request.UrlTemplate) ? null : request.UrlTemplate!.Trim();

        return operation switch
        {
            MetadataMemberOps.Add => MetadataScaffolder.AddMember(
                manifest, kind, entityName, member, name, type, section, ColumnsOf(request),
                string.IsNullOrWhiteSpace(request.Template) ? null : request.Template!.Trim(),
                string.IsNullOrWhiteSpace(request.HttpMethod) ? null : request.HttpMethod!.Trim(),
                string.IsNullOrWhiteSpace(request.Handler) ? null : request.Handler!.Trim()),
            MetadataMemberOps.Remove => MetadataScaffolder.RemoveMember(
                manifest, kind, entityName, member, name, section),
            _ => MetadataScaffolder.SetMemberType(
                manifest, kind, entityName, member, name, type, section),
        };
    }

    /// <summary>Колонки новой табличной части (<c>attributes</c> запроса) → запросы состава.</summary>
    private static List<MetadataAttributeRequest> ColumnsOf(MetadataEditParams request)
        => (request.Attributes ?? new List<MetadataAttributeParams>())
            .Select(a => new MetadataAttributeRequest(
                (a.Name ?? string.Empty).Trim(),
                string.IsNullOrWhiteSpace(a.Type) ? null : a.Type!.Trim()))
            .ToList();
}


// ───────────── typedbsl/metadata/types ─────────────
//
// Тип реквизита в мастере выбирается диалогом, а не набирается строкой:
// кандидатов отдаёт сервер (<see cref="MetadataTypeChoices"/>) — примитивы и
// ссылки на объекты вклада и конфигурации. Список не дублируется в TypeScript
// по той же причине, что и виды: единственный источник — таблица компилятора.
//
// Набранный руками тип («Ввести вручную…») проверяется тем же разбором, что у
// `metadata add --attr` (<see cref="MetadataTypeText.TryParse"/>) — опечатка
// видна в поле ввода, до записи файла.

/// <summary>Параметры <c>typedbsl/metadata/types</c>.</summary>
[Method("typedbsl/metadata/types")]
public sealed class MetadataTypesParams : IRequest<MetadataTypesResult>
{
    /// <summary>
    /// Абсолютный путь к <c>typedbsl.json</c>: из индекса метаданных проекта
    /// берутся ссылочные типы (<c>СправочникСсылка.Товары</c>). Пусто —
    /// только примитивы.
    /// </summary>
    public string Manifest { get; set; } = "";
}

/// <summary>Ответ <c>typedbsl/metadata/types</c>: группы типов и схема полей квалификаторов.</summary>
public sealed class MetadataTypesResult
{
    public List<MetadataTypeGroupDto> Groups { get; set; } = new();

    /// <summary>
    /// Поля квалификаторов по кодам (<c>length</c> — строка, <c>precision</c> —
    /// число, <c>date</c> — дата): форма рисует их у выбранных типов, не зная
    /// заранее, что спрашивать у какого примитива.
    /// </summary>
    public List<MetadataQualifierSetDto> Qualifiers { get; set; } = new();
}

/// <summary>Набор полей квалификатора: код (как в <see cref="MetadataTypeDto.Qualifier"/>) и поля.</summary>
public sealed class MetadataQualifierSetDto
{
    public string Code { get; set; } = "";

    public List<MetadataQualifierFieldDto> Fields { get; set; } = new();
}

/// <summary>
/// Поле квалификатора в форме выбора типа: длина строки, допустимый знак
/// числа, состав даты (<see cref="MetadataQualifierField"/>).
/// </summary>
public sealed class MetadataQualifierFieldDto
{
    /// <summary>Идентификатор поля: <c>length</c>, <c>allowedLength</c>, <c>digits</c>, …</summary>
    public string Id { get; set; } = "";

    /// <summary>Заголовок поля: <c>Длина</c>, <c>Допустимый знак</c>.</summary>
    public string Title { get; set; } = "";

    /// <summary><c>integer</c> — целое число, <c>choice</c> — выбор из <see cref="Options"/>.</summary>
    public string Kind { get; set; } = "integer";

    public int? Min { get; set; }

    public int? Max { get; set; }

    /// <summary>Подсказка пустого поля («не ограничена»).</summary>
    public string? Placeholder { get; set; }

    public string? Hint { get; set; }

    /// <summary>Значение по умолчанию: пустое поле означает его же.</summary>
    public string? Default { get; set; }

    public List<MetadataQualifierOptionDto>? Options { get; set; }
}

/// <summary>Вариант выбора поля-списка: <see cref="Value"/> уходит в текст типа.</summary>
public sealed class MetadataQualifierOptionDto
{
    public string Value { get; set; } = "";

    public string Title { get; set; } = "";
}

/// <summary>
/// Группа типов: «Примитивы», «Справочники», «Документы», … — заголовок ветки
/// дерева Конфигуратора (<see cref="MetadataKind.Plural"/>).
/// </summary>
public sealed class MetadataTypeGroupDto
{
    public string Title { get; set; } = "";

    public List<MetadataTypeDto> Types { get; set; } = new();
}

/// <summary>Тип-кандидат в списке мастера.</summary>
public sealed class MetadataTypeDto
{
    /// <summary>Текст типа в синтаксисе TypedBSL: <c>Строка</c>, <c>СправочникСсылка.Товары</c>.</summary>
    public string Text { get; set; } = "";

    /// <summary>
    /// Какие квалификаторы спросить после выбора: <c>length</c> (длина строки),
    /// <c>precision</c> (разрядность, дробная часть и знак), <c>date</c> (состав
    /// даты); <c>null</c> — тип полный. Поля набора — в
    /// <see cref="MetadataTypesResult.Qualifiers"/>.
    /// </summary>
    public string? Qualifier { get; set; }
}

/// <summary>
/// <c>typedbsl/metadata/types</c>: <see cref="MetadataTypeChoices.Groups"/> по
/// индексу метаданных проекта — то, что мастер показывает списком вместо поля
/// ввода типа.
/// </summary>
public sealed class MetadataTypesHandler : IJsonRpcRequestHandler<MetadataTypesParams, MetadataTypesResult>
{
    private readonly ProjectLoader _loader;

    public MetadataTypesHandler(ProjectLoader loader) => _loader = loader;

    public Task<MetadataTypesResult> Handle(
        MetadataTypesParams request, CancellationToken cancellationToken)
    {
        var result = new MetadataTypesResult();
        foreach (var group in MetadataTypeChoices.Groups(IndexOf(_loader, request.Manifest)))
        {
            result.Groups.Add(new MetadataTypeGroupDto
            {
                Title = group.Title,
                Types = group.Types.Select(t => new MetadataTypeDto
                {
                    Text = t.Text,
                    Qualifier = QualifierCode(t.Qualifier),
                }).ToList(),
            });
        }

        foreach (var qualifier in new[]
        {
            MetadataTypeQualifier.Length, MetadataTypeQualifier.Precision,
            MetadataTypeQualifier.Date,
        })
        {
            result.Qualifiers.Add(new MetadataQualifierSetDto
            {
                Code = QualifierCode(qualifier) ?? "",
                Fields = MetadataTypeChoices.Fields(qualifier).Select(FieldDto).ToList(),
            });
        }
        return Task.FromResult(result);
    }

    /// <summary>Поле квалификатора — в форму: числа, варианты выбора, подсказки.</summary>
    private static MetadataQualifierFieldDto FieldDto(MetadataQualifierField field)
        => new()
        {
            Id = field.Id,
            Title = field.Title,
            Kind = field.Kind == MetadataQualifierFieldKind.Choice ? "choice" : "integer",
            Min = field.Min,
            Max = field.Max,
            Placeholder = field.Placeholder,
            Hint = field.Hint,
            Default = field.Default,
            Options = field.Options?.Select(o => new MetadataQualifierOptionDto
            {
                Value = o.Value,
                Title = o.Title,
            }).ToList(),
        };

    /// <summary>
    /// Индекс метаданных проекта (вклад + конфигурация). Манифест не указан
    /// либо проект не загрузился — <c>null</c>: диалог покажет одни примитивы,
    /// это не ошибка мастера.
    /// </summary>
    internal static MetadataIndex? IndexOf(ProjectLoader loader, string manifest)
    {
        if (string.IsNullOrWhiteSpace(manifest)) return null;
        try
        {
            return loader.GetProjectByManifest(Path.GetFullPath(manifest))?.Metadata;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Код квалификатора для мастера: <c>length</c> | <c>precision</c> | <c>date</c> | <c>null</c>.</summary>
    internal static string? QualifierCode(MetadataTypeQualifier qualifier) => qualifier switch
    {
        MetadataTypeQualifier.Length => "length",
        MetadataTypeQualifier.Precision => "precision",
        MetadataTypeQualifier.Date => "date",
        _ => null,
    };
}

// ───────────── typedbsl/metadata/check-type ─────────────

/// <summary>Параметры <c>typedbsl/metadata/check-type</c>: текст типа, как его набрал человек.</summary>
[Method("typedbsl/metadata/check-type")]
public sealed class MetadataTypeCheckParams : IRequest<MetadataTypeCheckResult>
{
    /// <summary>Текст типа в синтаксисе TypedBSL (<c>Строка(200)</c>, <c>Строка | Число(10,2)</c>).</summary>
    public string Text { get; set; } = "";
}

/// <summary>Ответ <c>typedbsl/metadata/check-type</c>: примет ли тип скаффолдер.</summary>
public sealed class MetadataTypeCheckResult
{
    /// <summary><c>true</c> — тип разобран; пустой текст — «Любое».</summary>
    public bool Ok { get; set; }

    /// <summary>Причина отказа для человека (<c>Ok = false</c>) — тот же текст, что у CLI.</summary>
    public string? Error { get; set; }
}

/// <summary>
/// <c>typedbsl/metadata/check-type</c>: проверка типа разбором
/// <see cref="MetadataTypeText.TryParse"/> — для поля «ввести вручную» в
/// мастере. Разбор тот же, что у <c>typedbsl metadata add --attr</c>, поэтому
/// «сервер принял» в поле ввода означает «файл запишется».
/// </summary>
public sealed class MetadataTypeCheckHandler
    : IJsonRpcRequestHandler<MetadataTypeCheckParams, MetadataTypeCheckResult>
{
    public Task<MetadataTypeCheckResult> Handle(
        MetadataTypeCheckParams request, CancellationToken cancellationToken)
    {
        var ok = MetadataTypeText.TryParse(request.Text, out _, out var error);
        return Task.FromResult(new MetadataTypeCheckResult { Ok = ok, Error = error });
    }
}
