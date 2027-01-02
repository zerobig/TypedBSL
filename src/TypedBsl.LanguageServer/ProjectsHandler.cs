using MediatR;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.Compiler.Semantics.Query;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer;

// ───────────── Кастомный запрос typedbsl/project/init ─────────────
//
// «TypedBSL: инициализировать проект» в VS Code: создать/дополнить
// typedbsl.json по *.tbsl выбранного каталога. Логика — та же, что у
// `typedbsl --init` (ProjectInitializer), поэтому она живёт в сервере, а не
// дублируется в TypeScript.

/// <summary>Параметры <c>typedbsl/project/init</c>: каталог проекта.</summary>
[Method("typedbsl/project/init")]
public sealed class ProjectInitParams : IRequest<ProjectInitResult>
{
    /// <summary>Каталог проекта (абсолютный путь); манифест — <c>typedbsl.json</c> в нём.</summary>
    public string Directory { get; set; } = "";
}

/// <summary>Ответ <c>typedbsl/project/init</c>.</summary>
public sealed class ProjectInitResult
{
    /// <summary>Путь к манифесту (абсолютный) — его открывает редактор.</summary>
    public string Manifest { get; set; } = "";

    /// <summary>Манифеста не было — создан с нуля.</summary>
    public bool Created { get; set; }

    /// <summary>Добавленные модули (<c>file</c> из манифеста) в порядке сканирования.</summary>
    public List<string> Added { get; set; } = new();

    /// <summary>Предупреждения и причина отказа (конфликт имён, не JSON и т.п.).</summary>
    public List<string> Warnings { get; set; } = new();

    /// <summary>Сколько модулей в манифесте после merge.</summary>
    public int Modules { get; set; }
}

/// <summary>
/// <c>typedbsl/project/init</c>: <see cref="ProjectInitializer.Initialize"/> по
/// каталогу. Файлы на диске — короткая синхронная операция (скан и запись
/// манифеста), отдельного потока не требуется; после записи проект в кэше
/// перечитывается, чтобы диагностики открытых модулей обновились сразу, а не
/// только по событию watcher'а.
/// </summary>
public sealed class ProjectInitHandler : IJsonRpcRequestHandler<ProjectInitParams, ProjectInitResult>
{
    private readonly ProjectLoader _loader;

    public ProjectInitHandler(ProjectLoader loader) => _loader = loader;

    public Task<ProjectInitResult> Handle(ProjectInitParams request, CancellationToken cancellationToken)
    {
        var result = new ProjectInitResult();
        if (string.IsNullOrWhiteSpace(request.Directory))
        {
            result.Warnings.Add("Не указан каталог проекта.");
            return Task.FromResult(result);
        }

        var manifest = Path.GetFullPath(Path.Combine(request.Directory, "typedbsl.json"));
        result.Manifest = manifest;
        try
        {
            var init = ProjectInitializer.Initialize(manifest);
            result.Created = init.Created;
            result.Added = init.Added.Select(m => m.File).ToList();
            result.Warnings = init.Warnings.ToList();
            result.Modules = init.Manifest.Modules.Count;
            _loader.ReloadManifest(manifest);
        }
        catch (Exception ex) when (ex is System.Text.Json.JsonException
            or IOException or UnauthorizedAccessException)
        {
            // Не JSON, нет прав, каталог недоступен — сообщение уходит в UI
            // расширения (тот же текст, что напечатал бы CLI).
            result.Warnings.Add(ex.Message);
        }

        return Task.FromResult(result);
    }
}

// ───────────── Кастомный запрос typedbsl/projects/list ─────────────
//
// Панель «TypedBSL: Проект» в VS Code: проекты окна → модули (имя, вид
// модуля, внешняя декларация) → Records модуля. Отдельного разбора файлов
// панель не заводит: список строится по уже загруженному
// ProjectContext (ProjectLoader — тот же кэш, что у диагностик и Ctrl+T) и
// DocumentSymbols.Compute по его AST.

/// <summary>Параметры <c>typedbsl/projects/list</c>.</summary>
[Method("typedbsl/projects/list")]
public sealed class ProjectsListParams : IRequest<ProjectsListResult>
{
    /// <summary>
    /// Манифесты проектов (абсолютные пути к <c>typedbsl.json</c>). Пусто —
    /// проекты окна, известные серверу (<see cref="WorkspaceState.Manifests"/>),
    /// как у <c>typedbsl/tests/list</c>.
    /// </summary>
    public List<string>? Manifests { get; set; }
}

/// <summary>Ответ <c>typedbsl/projects/list</c>: проекты окна с модулями и Records.</summary>
public sealed class ProjectsListResult
{
    public List<ProjectDto> Projects { get; set; } = new();

    /// <summary>Проекты, которые не загрузились (манифест исчез, нет прав и т.п.).</summary>
    public List<string> Errors { get; set; } = new();
}

/// <summary>Проект окна (<c>typedbsl.json</c>).</summary>
public sealed class ProjectDto
{
    /// <summary>Имя проекта: поле <c>name</c> манифеста, иначе имя каталога.</summary>
    public string Name { get; set; } = "";

    /// <summary>Абсолютный путь к манифесту — узел дерева открывает его.</summary>
    public string Manifest { get; set; } = "";

    /// <summary>Каталог манифеста (описание узла проекта и относительные пути модулей).</summary>
    public string Directory { get; set; } = "";

    public List<ProjectModuleDto> Modules { get; set; } = new();

    /// <summary>
    /// Путь вклада метаданных из манифеста (<c>provides.metadata</c>);
    /// <c>null</c> — вклад не объявлен. Панель «Проект» показывает по нему
    /// группу «Метаданные вклада».
    /// </summary>
    public string? MetadataContribution { get; set; }

    /// <summary>
    /// Объекты вклада метаданных проекта (PKG-7h): тот же список, что у
    /// <c>typedbsl metadata list</c> — <see cref="MetadataScaffolder.List"/>.
    /// Пусто — вклада нет или он пуст.
    /// </summary>
    public List<ProjectMetadataDto> Metadata { get; set; } = new();

    /// <summary>
    /// Диагностики загрузки проекта (<c>LoadProjectPass</c>): битый манифест,
    /// нет файла модуля, ошибка разбора модуля. Показываются у узла проекта,
    /// чтобы пустой список модулей не выглядел нормой.
    /// </summary>
    public List<string> Errors { get; set; } = new();
}

/// <summary>Объект вклада метаданных проекта (узел панели «Проект»).</summary>
public sealed class ProjectMetadataDto
{
    /// <summary>XML-тег вида (<c>Catalog</c>).</summary>
    public string Kind { get; set; } = "";

    /// <summary>
    /// Русское имя вида в именительном падеже — то, что видно у объекта в дереве:
    /// <c>Справочник</c>, <c>Регистр сведений</c> (<see cref="Semantics.Metadata.MetadataKind.Title"/>).
    /// </summary>
    public string Title { get; set; } = "";

    /// <summary>
    /// Ветка дерева метаданных — вид во множественном числе с пробелами, как в
    /// Конфигураторе (<c>Регистры сведений</c>): панель «Проект» группирует
    /// объекты вклада по виду. У вида не из таблицы — XML-тег (<see cref="Kind"/>).
    /// </summary>
    public string Group { get; set; } = "";

    public string Name { get; set; } = "";

    /// <summary>Детерминированный uuid объекта; <c>null</c> — в XML не указан.</summary>
    public string? Uuid { get; set; }

    /// <summary>Абсолютный путь XML объекта — узел дерева открывает его.</summary>
    public string File { get; set; } = "";

    /// <summary>Реквизиты строками «Имя: Тип» (как их печатает <c>metadata list</c>).</summary>
    public List<string> Attributes { get; set; } = new();

    /// <summary>
    /// Измерения регистра строками «Имя: Тип». В панели «Проект» видны, хотя
    /// командами пока не правятся (руками в XML): без них регистр сведений
    /// выглядит пустым, а его состав — именно измерения, ресурсы и реквизиты.
    /// </summary>
    public List<string> Dimensions { get; set; } = new();

    /// <summary>Ресурсы регистра строками «Имя: Тип».</summary>
    public List<string> Resources { get; set; } = new();

    /// <summary>Значения перечисления (для вида <c>Enum</c>).</summary>
    public List<string> Values { get; set; } = new();

    /// <summary>
    /// Тип значения константы/параметра сеанса (<c>Строка</c>); пусто — вид не
    /// объект-значение либо тип «Любое». Мастер правки показывает его как
    /// текущее значение поля типа.
    /// </summary>
    public string? ValueType { get; set; }

    /// <summary>
    /// Табличные части объекта с колонками. Нужны мастеру правки
    /// (<c>typedbsl.editMetadata</c>): выбрать ТЧ или её реквизит для удаления
    /// или смены типа можно только из готового списка.
    /// </summary>
    public List<ProjectTabularSectionDto> TabularSections { get; set; } = new();

    /// <summary>
    /// Шаблоны URL HTTP-сервиса с их методами: дерево показывает их веткой
    /// «Шаблоны URL», мастер правки — при удалении шаблона или его метода.
    /// </summary>
    public List<ProjectUrlTemplateDto> UrlTemplates { get; set; } = new();
}

/// <summary>Шаблон URL HTTP-сервиса (узел состава в списке проектов).</summary>
public sealed class ProjectUrlTemplateDto
{
    public string Name { get; set; } = "";

    /// <summary>Шаблон адреса: <c>/package/{name}</c>.</summary>
    public string Template { get; set; } = "";

    public List<ProjectUrlMethodDto> Methods { get; set; } = new();
}

/// <summary>Метод шаблона URL: HTTP-метод и обработчик — имя метода модуля сервиса.</summary>
public sealed class ProjectUrlMethodDto
{
    public string Name { get; set; } = "";

    /// <summary><c>GET</c>, <c>POST</c>, …</summary>
    public string HttpMethod { get; set; } = "";

    /// <summary>Имя метода модуля HTTP-сервиса.</summary>
    public string Handler { get; set; } = "";
}

/// <summary>Табличная часть объекта вклада (узел состава в списке проектов).</summary>
public sealed class ProjectTabularSectionDto
{
    public string Name { get; set; } = "";

    /// <summary>Колонки строками «Имя: Тип» — как реквизиты объекта.</summary>
    public List<string> Columns { get; set; } = new();
}

/// <summary>Модуль проекта: имя в 1С, файл, вид.</summary>
public sealed class ProjectModuleDto
{
    public string Name { get; set; } = "";

    /// <summary>Абсолютный путь к файлу модуля — открывается по клику в дереве.</summary>
    public string File { get; set; } = "";

    /// <summary>Вид модуля как в манифесте: <c>server-common</c>, <c>client-common</c>, <c>object-module</c>, …</summary>
    public string Kind { get; set; } = "";

    /// <summary>Внешняя декларация (<c>.d.tbsl</c>): только для анализа, BSL не генерируется.</summary>
    public bool External { get; set; }

    /// <summary>
    /// Пакет-источник модуля (<c>zod-1c</c>); <c>null</c> — модуль самого проекта.
    /// Панель «Проект» показывает пакет и версию рядом с видом модуля.
    /// </summary>
    public string? Package { get; set; }

    /// <summary>Версия пакета (<c>0.5.0</c>); у <c>path</c>-зависимости её нет — <c>null</c>.</summary>
    public string? PackageVersion { get; set; }

    /// <summary>Records модуля в порядке объявления (по AST, без компиляции).</summary>
    public List<ProjectRecordDto> Records { get; set; } = new();
}

/// <summary>Record модуля: имя и позиция имени в файле (переход по клику).</summary>
public sealed class ProjectRecordDto
{
    public string Name { get; set; } = "";

    public Range Range { get; set; } = new(new Position(0, 0), new Position(0, 0));
}

/// <summary>
/// <c>typedbsl/projects/list</c>: проекты окна с модулями и Records — для
/// панели «TypedBSL: Проект». Контекст проекта берётся из кэша
/// <see cref="ProjectLoader"/>: если проект уже загружен диагностиками или
/// деревом тестов, ответ строится без повторного разбора.
/// </summary>
public sealed class ProjectsListHandler : IJsonRpcRequestHandler<ProjectsListParams, ProjectsListResult>
{
    private readonly ProjectLoader _loader;
    private readonly WorkspaceState _workspace;

    public ProjectsListHandler(ProjectLoader loader, WorkspaceState workspace)
    {
        _loader = loader;
        _workspace = workspace;
    }

    public Task<ProjectsListResult> Handle(ProjectsListParams request, CancellationToken cancellationToken)
    {
        var result = new ProjectsListResult();
        foreach (var manifest in Manifests(request))
        {
            var full = Path.GetFullPath(manifest);
            var context = _loader.GetProjectByManifest(full);
            if (context is null)
            {
                result.Errors.Add($"Проект не загрузился: {full}");
                continue;
            }

            var project = new ProjectDto
            {
                Name = context.ProjectName,
                Manifest = full,
                Directory = context.ManifestDirectory,
            };
            foreach (var diagnostic in context.LoadDiagnostics)
                project.Errors.Add(diagnostic.Message);

            foreach (var module in context.Modules)
            {
                var dto = new ProjectModuleDto
                {
                    Name = module.Name,
                    File = Path.GetFullPath(module.FilePath),
                    Kind = module.Kind.ToKindName(),
                    External = module.External,
                    Package = module.Package?.Name,
                    PackageVersion = module.Package?.Version,
                };
                foreach (var symbol in DocumentSymbols.Compute(module.Ast))
                {
                    if (symbol.Kind != DocumentSymbolKind.Record) continue;
                    dto.Records.Add(new ProjectRecordDto
                    {
                        Name = symbol.Name,
                        Range = LspNavigation.ToRange(symbol.NameSpan),
                    });
                }
                project.Modules.Add(dto);
            }
            AddMetadata(project, full);
            result.Projects.Add(project);
        }
        return Task.FromResult(result);
    }

    /// <summary>
    /// Объекты вклада метаданных проекта (PKG-7h): тот же список, что у
    /// <c>typedbsl metadata list</c> (<see cref="MetadataScaffolder.List"/>).
    /// Вклад не объявлен, папки нет или манифест не читается — группа
    /// «Метаданные вклада» в панели просто не появляется (ошибки манифеста уже
    /// лежат в <see cref="ProjectDto.Errors"/>).
    /// </summary>
    private static void AddMetadata(ProjectDto project, string manifest)
    {
        try
        {
            var view = MetadataScaffolder.List(manifest);
            project.MetadataContribution = view.DeclaredPath;
            if (view.Directory is null || !view.Exists) return;

            // Порядок — как в дереве Конфигуратора (таблица видов: константы,
            // справочники, документы, … регистры, HTTP-сервисы), внутри вида — по
            // имени: панель «Проект» группирует объекты в этом же порядке.
            foreach (var entity in view.Entities
                .OrderBy(e => MetadataKind.OrderOf(e.Kind))
                .ThenBy(e => e.Name, StringComparer.OrdinalIgnoreCase))
            {
                project.Metadata.Add(new ProjectMetadataDto
                {
                    Kind = entity.Kind,
                    Title = MetadataKind.ByKind(entity.Kind)?.Title ?? entity.Kind,
                    Group = MetadataKind.ByKind(entity.Kind)?.Plural ?? entity.Kind,
                    Name = entity.Name,
                    Uuid = entity.Uuid,
                    // Файл объекта — абсолютный: узел дерева открывает его в
                    // редакторе. `entity.File` в POSIX-виде, поэтому GetFullPath
                    // (а не просто Combine) — он приводит разделители к ОС.
                    File = entity.File is null
                        ? ""
                        : Path.GetFullPath(Path.Combine(view.Directory, entity.File)),
                    Attributes = entity.Attributes.Select(a => $"{a.Name}: {a.Type}").ToList(),
                    Dimensions = entity.DimensionsOrEmpty.Select(a => $"{a.Name}: {a.Type}").ToList(),
                    Resources = entity.ResourcesOrEmpty.Select(a => $"{a.Name}: {a.Type}").ToList(),
                    Values = entity.EnumValues.ToList(),
                    ValueType = entity.ValueType?.ToString(),
                    TabularSections = entity.TabularSectionsOrEmpty.Select(ts => new ProjectTabularSectionDto
                    {
                        Name = ts.Name,
                        Columns = ts.Columns.Select(c => $"{c.Name}: {c.Type}").ToList(),
                    }).ToList(),
                    UrlTemplates = entity.UrlTemplatesOrEmpty.Select(ut => new ProjectUrlTemplateDto
                    {
                        Name = ut.Name,
                        Template = ut.Template,
                        Methods = ut.Methods.Select(m => new ProjectUrlMethodDto
                        {
                            Name = m.Name,
                            HttpMethod = m.HttpMethod,
                            Handler = m.Handler,
                        }).ToList(),
                    }).ToList(),
                });
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException
            or UnauthorizedAccessException or System.Text.Json.JsonException)
        {
            // Манифест не читается — состав вклада неизвестен.
        }
    }

    private IEnumerable<string> Manifests(ProjectsListParams request)
    {
        if (request.Manifests is { Count: > 0 })
            return request.Manifests.Where(m => !string.IsNullOrWhiteSpace(m));

        // Явного списка нет — все проекты окна, о которых знает сервер
        // (initializationOptions.projects + открытые документы + watcher).
        return _workspace.Manifests;
    }
}
