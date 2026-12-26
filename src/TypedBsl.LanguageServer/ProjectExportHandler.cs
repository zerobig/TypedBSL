using MediatR;
using OmniSharp.Extensions.JsonRpc;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Extern;

namespace TypedBsl.LanguageServer;

// ───────────── Кастомный запрос typedbsl/project/export ─────────────
//
// «TypedBSL: экспортировать .d.tbsl» в VS Code: внешняя декларация модуля
// строится тем же генератором, что у `typedbsl --gen-extern` — `.tbsl` через
// TypedBslDeclarationGenerator (типы уже в AST: Record'ы, алиасы, сигнатуры),
// `.bsl` через ExternDeclarationGenerator (типы из bsldoc). В проекте
// декларация кладётся в `extern/<Имя>.d.tbsl` рядом с манифестом и
// прописывается в typedbsl.json (идемпотентно, как у CLI с `--project`);
// файл вне проекта — рядом с модулем, без манифеста.

/// <summary>Параметры <c>typedbsl/project/export</c>: модуль для декларации.</summary>
[Method("typedbsl/project/export")]
public sealed class ProjectExportParams : IRequest<ProjectExportResult>
{
    /// <summary>URI модуля (<c>file:///…/Модуль.tbsl</c>).</summary>
    public string Uri { get; set; } = "";
}

/// <summary>Ответ <c>typedbsl/project/export</c>.</summary>
public sealed class ProjectExportResult
{
    /// <summary>Путь к записанной декларации (<c>.d.tbsl</c>), абсолютный.</summary>
    public string File { get; set; } = "";

    /// <summary>Манифест (<c>typedbsl.json</c>), в который прописана декларация; пусто — модуль вне проекта.</summary>
    public string Manifest { get; set; } = "";

    /// <summary>Имя модуля (общий модуль 1С) — им декларация прописана в манифест.</summary>
    public string Module { get; set; } = "";

    /// <summary>Декларация добавлена в манифест этим вызовом; <c>false</c> — уже была прописана.</summary>
    public bool Registered { get; set; }

    /// <summary>Файл декларации уже существовал и перезаписан.</summary>
    public bool Overwritten { get; set; }

    /// <summary>Ошибки (разбор модуля, конфликт имени в манифесте, нет прав).</summary>
    public List<string> Errors { get; set; } = new();

    /// <summary>Неизвестные типы (режим BSL: параметр оставлен без аннотации) — как у CLI.</summary>
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// <c>typedbsl/project/export</c>: генерирует <c>.d.tbsl</c> для модуля и
/// (в проекте) прописывает его в <c>typedbsl.json</c>. Текст модуля берётся из
/// редактора, если файл открыт (несохранённые правки попадают в декларацию),
/// иначе с диска. После записи манифеста проект перечитывается — диагностики
/// и автодополнение видят декларацию сразу, а не после перезапуска сервера.
/// </summary>
public sealed class ProjectExportHandler : IJsonRpcRequestHandler<ProjectExportParams, ProjectExportResult>
{
    private readonly ProjectLoader _loader;
    private readonly DocumentStore _documents;

    public ProjectExportHandler(ProjectLoader loader, DocumentStore documents)
    {
        _loader = loader;
        _documents = documents;
    }

    public Task<ProjectExportResult> Handle(ProjectExportParams request, CancellationToken cancellationToken)
    {
        var result = new ProjectExportResult();
        if (string.IsNullOrWhiteSpace(request.Uri)
            || !Uri.TryCreate(request.Uri, UriKind.Absolute, out var uri))
        {
            result.Errors.Add("Не указан модуль для экспорта.");
            return Task.FromResult(result);
        }

        var path = Path.GetFullPath(uri.LocalPath);
        if (!File.Exists(path))
        {
            result.Errors.Add($"Файл не найден: {path}");
            return Task.FromResult(result);
        }

        // Сама внешняя декларация — уже декларация: генерировать нечего.
        if (path.EndsWith(".d.tbsl", StringComparison.OrdinalIgnoreCase))
        {
            result.Errors.Add(
                $"«{Path.GetFileName(path)}» — уже внешняя декларация: экспортировать нечего.");
            return Task.FromResult(result);
        }

        var moduleName = _loader.GetModuleName(uri) ?? Path.GetFileNameWithoutExtension(path);
        result.Module = moduleName;

        string source;
        try
        {
            source = FindDocument(uri)?.Source ?? File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Errors.Add(ex.Message);
            return Task.FromResult(result);
        }

        ExternDeclarationGenerator.Result gen;
        try
        {
            // `.tbsl` — исходник TypedBSL (типы в AST), `.bsl` — скомпилированный
            // модуль (типы из bsldoc) — как у `typedbsl --gen-extern`.
            gen = path.EndsWith(".tbsl", StringComparison.OrdinalIgnoreCase)
                ? new TypedBslDeclarationGenerator().Generate(source, moduleName)
                : new ExternDeclarationGenerator().Generate(source, moduleName);
        }
        catch (InvalidOperationException ex)
        {
            result.Errors.Add(ex.Message);
            return Task.FromResult(result);
        }

        foreach (var unknown in gen.UnknownTypes)
            result.Warnings.Add($"Неизвестный тип (оставлен без аннотации): {unknown}");

        var project = _loader.GetProject(uri);
        string target;
        if (project is not null)
        {
            // Каталог проекта: декларация — в extern/ рядом с манифестом
            // (конвенция проекта: `extern/_JSON.d.tbsl`), имя — имя модуля.
            target = Path.GetFullPath(Path.Combine(
                project.ManifestDirectory, "extern", moduleName + ".d.tbsl"));
        }
        else
        {
            // Файл вне проекта: декларация — рядом с модулем, без манифеста.
            target = Path.GetFullPath(Path.Combine(
                Path.GetDirectoryName(path)!, moduleName + ".d.tbsl"));
        }

        try
        {
            var outDir = Path.GetDirectoryName(target);
            if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
            result.Overwritten = File.Exists(target);
            File.WriteAllText(target, gen.Declaration);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Errors.Add($"Не удалось записать «{target}»: {ex.Message}");
            return Task.FromResult(result);
        }
        result.File = target;

        if (project is not null)
            RegisterInManifest(project, target, moduleName, result);

        return Task.FromResult(result);
    }

    /// <summary>
    /// Прописать декларацию в <c>typedbsl.json</c> (идемпотентно, как
    /// <c>--gen-extern --project</c>): модуль попадает в вывод типов без ручной
    /// правки манифеста. Проект после записи перечитывается.
    ///
    /// Модуль самого проекта (его файл уже в манифесте) прописать нельзя: имя
    /// занято им же, а декларация — его контракт, а не второй модуль. Это не
    /// ошибка: файл декларации записан, в манифест она не попадает (см.
    /// <see cref="ProjectExportResult.Registered"/> и предупреждение).
    /// </summary>
    private void RegisterInManifest(
        ProjectContext project, string target, string moduleName, ProjectExportResult result)
    {
        var manifestPath = Path.Combine(project.ManifestDirectory, "typedbsl.json");
        result.Manifest = manifestPath;
        try
        {
            var manifest = ProjectManifest.Load(manifestPath);
            var relFile = Path.GetRelativePath(project.ManifestDirectory, target).Replace('\\', '/');
            if (manifest.RegisterExternalDeclaration(relFile, moduleName))
            {
                manifest.Save(manifestPath);
                result.Registered = true;
            }
            _loader.ReloadManifest(manifestPath);
        }
        catch (InvalidOperationException ex)
        {
            result.Warnings.Add(
                $"Декларация записана, но в typedbsl.json не прописана: {ex.Message}");
        }
        catch (Exception ex) when (ex is IOException
            or System.Text.Json.JsonException
            or UnauthorizedAccessException)
        {
            result.Errors.Add($"Не удалось прописать модуль в typedbsl.json: {ex.Message}");
        }
    }

    /// <summary>Документ из редактора по пути (VS Code может прислать другой регистр/экранирование).</summary>
    private DocumentStore.Entry? FindDocument(Uri uri)
    {
        var direct = _documents.Get(uri);
        if (direct is not null) return direct;

        var fullPath = Path.GetFullPath(uri.LocalPath);
        foreach (var open in _documents.AllUris())
        {
            if (string.Equals(Path.GetFullPath(open.LocalPath), fullPath,
                StringComparison.OrdinalIgnoreCase))
                return _documents.Get(open);
        }
        return null;
    }
}
