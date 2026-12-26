using MediatR;
using OmniSharp.Extensions.JsonRpc;
using TypedBsl.Compiler.Compilation.Project;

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
