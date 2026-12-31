using MediatR;
using OmniSharp.Extensions.JsonRpc;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;

namespace TypedBsl.LanguageServer;

// ───────────── Кастомный запрос typedbsl/compile ─────────────
//
// «TypedBSL: показать сгенерированный BSL» в VS Code: редактор открывает
// результат компиляции рядом с исходником. Компиляция — на сервере, тем же
// кодом, что у CLI: модуль проекта — через ProjectPipeline (со всеми
// модулями проекта: символы, диспетчер лямбд), файл вне проекта — одиночным
// прогоном CompilationPipeline (как `typedbsl Модуль.tbsl`).

/// <summary>Параметры <c>typedbsl/compile</c>: модуль, для которого нужен BSL.</summary>
[Method("typedbsl/compile")]
public sealed class CompileParams : IRequest<CompileResult>
{
    /// <summary>URI модуля (<c>file:///…/Модуль.tbsl</c>).</summary>
    public string Uri { get; set; } = "";
}

/// <summary>Ответ <c>typedbsl/compile</c>: BSL-код модуля.</summary>
public sealed class CompileResult
{
    /// <summary>
    /// Сгенерированный BSL (пусто, если компиляция не удалась или модуль —
    /// внешняя декларация <c>.d.tbsl</c>: для неё BSL не генерируется).
    /// </summary>
    public string Code { get; set; } = "";

    /// <summary>Имя модуля (для заголовка вкладки превью).</summary>
    public string Module { get; set; } = "";

    /// <summary>
    /// Модуль скомпилирован в составе проекта (<c>typedbsl.json</c>) — как
    /// <c>typedbsl --project</c>; <c>false</c> — одиночным файлом.
    /// </summary>
    public bool FromProject { get; set; }

    /// <summary>
    /// В редакторе есть несохранённые правки: показан BSL версии с диска (её
    /// видит <c>ProjectPipeline</c> — он читает файлы манифеста).
    /// </summary>
    public bool Stale { get; set; }

    /// <summary>Ошибки компиляции в формате CLI: «Ошибка (5:10): …».</summary>
    public List<string> Errors { get; set; } = new();

    /// <summary>Предупреждения компилятора в формате CLI.</summary>
    public List<string> Warnings { get; set; } = new();
}

/// <summary>
/// <c>typedbsl/compile</c>: компилирует модуль и возвращает BSL. Ответ — тот
/// же текст, что записал бы <c>typedbsl</c> в <c>--out-dir</c>; предупреждения
/// превью не мешают, ошибки — отменяют.
/// </summary>
public sealed class CompileHandler : IJsonRpcRequestHandler<CompileParams, CompileResult>
{
    private readonly ProjectLoader _loader;
    private readonly DocumentStore _documents;

    public CompileHandler(ProjectLoader loader, DocumentStore documents)
    {
        _loader = loader;
        _documents = documents;
    }

    public Task<CompileResult> Handle(CompileParams request, CancellationToken cancellationToken)
    {
        var result = new CompileResult();
        var uri = LspNavigation.ParseFileUri(request.Uri);
        if (uri is null)
        {
            result.Errors.Add("Не указан модуль для компиляции.");
            return Task.FromResult(result);
        }

        var path = uri.LocalPath;
        string diskText;
        try
        {
            if (!File.Exists(path))
            {
                result.Errors.Add($"Файл не найден: {path}");
                return Task.FromResult(result);
            }
            diskText = File.ReadAllText(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            result.Errors.Add(ex.Message);
            return Task.FromResult(result);
        }

        // Документ из редактора ищем по пути, а не по Uri: VS Code может
        // прислать то же имя файла в другом регистре/экранировании.
        var document = FindDocument(uri);

        try
        {
            var project = _loader.GetProject(uri);
            if (project is not null)
                return Task.FromResult(CompileInProject(uri, path, project, document, diskText, result));

            return Task.FromResult(CompileSingleFile(uri, path, document, diskText, result));
        }
        catch (Exception ex)
        {
            // Компилятор не должен ронять сервер: сбой — текстом в UI
            // расширения (стек — в лог сервера).
            LspLog.Write("typedbsl/compile", ex.ToString());
            result.Errors.Add(ex.Message);
            return Task.FromResult(result);
        }
    }

    /// <summary>
    /// Модуль проекта: тот же <see cref="ProjectPipeline"/>, что у
    /// <c>typedbsl --project</c> (символы проекта, диспетчер лямбд — как в
    /// реальной сборке). Pipeline читает файлы с диска, поэтому
    /// несохранённые правки в ответ не попадают — про это говорит
    /// <see cref="CompileResult.Stale"/>.
    /// </summary>
    private CompileResult CompileInProject(
        Uri uri, string path, ProjectContext project,
        DocumentStore.Entry? document, string diskText, CompileResult result)
    {
        result.FromProject = true;
        result.Module = _loader.GetModuleName(uri) ?? Path.GetFileNameWithoutExtension(path);
        result.Stale = document is not null
            && !string.Equals(document.Source, diskText, StringComparison.Ordinal);

        var manifest = Path.Combine(project.ManifestDirectory, "typedbsl.json");
        var pipeline = new ProjectPipeline().Run(manifest, isStrict: _loader.Strict);
        AddDiagnostics(result, pipeline.Diagnostics);
        if (pipeline.HasErrors) return result;

        // Внешняя декларация (.d.tbsl): BSL для неё не генерируется — как и в
        // ProjectPipeline, где такие модули пропускаются.
        foreach (var module in project.Modules)
        {
            if (!string.Equals(Path.GetFullPath(module.FilePath), Path.GetFullPath(path),
                StringComparison.OrdinalIgnoreCase)) continue;
            if (module.External) return result;
            break;
        }

        var compiled = pipeline.Modules.FirstOrDefault(
            m => string.Equals(m.Name, result.Module, StringComparison.OrdinalIgnoreCase));
        if (compiled is null)
        {
            result.Errors.Add($"Модуль «{result.Module}» не найден среди скомпилированных.");
            return result;
        }

        result.Code = compiled.Code;
        return result;
    }

    /// <summary>
    /// Файл вне проекта: одиночный прогон, как <c>typedbsl Модуль.tbsl</c> —
    /// без символов проекта (обращения к другим модулям не разрешатся) и без
    /// общего диспетчера лямбд. Текст берётся из редактора, если файл открыт,
    /// поэтому здесь превью всегда по актуальной версии.
    /// </summary>
    private CompileResult CompileSingleFile(
        Uri uri, string path, DocumentStore.Entry? document, string diskText, CompileResult result)
    {
        result.Module = _loader.GetModuleName(uri) ?? Path.GetFileNameWithoutExtension(path);

        var source = document?.Source ?? diskText;
        var parse = new BslParserService().Parse(source);
        if (!parse.Success)
        {
            foreach (var error in parse.Errors)
                result.Errors.Add(DiagnosticText.Line(new Diagnostic(
                    new Compiler.Ast.SourceSpan(error.Line, error.Column, error.Line, error.Column),
                    $"Ошибка разбора {error}", DiagnosticSeverity.Error,
                    DiagnosticCodes.SyntaxError)));
            return result;
        }

        var ast = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault().Run(
            ast, isStrict: _loader.Strict, moduleKind: ModuleKind.Server, sourceText: source);
        AddDiagnostics(result, pipeline.Diagnostics);
        if (pipeline.HasErrors) return result;

        var codegen = new BslCodeGenerator().Generate(
            pipeline.FinalModule,
            emitDirectives: pipeline.ModuleKind.EmitsDirectives());
        AddDiagnostics(result, codegen.Diagnostics);
        if (!codegen.Success) return result;

        result.Code = codegen.Code;
        return result;
    }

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

    /// <summary>
    /// Диагностики в списки ответа: ошибки — в <see cref="CompileResult.Errors"/>,
    /// остальное — в <see cref="CompileResult.Warnings"/>; текст — как в CLI,
    /// чтобы сообщение в редакторе совпадало с терминалом.
    /// </summary>
    private static void AddDiagnostics(CompileResult result, IReadOnlyList<Diagnostic> diagnostics)
    {
        foreach (var d in diagnostics)
        {
            var text = DiagnosticText.Line(d);
            if (d.Severity == DiagnosticSeverity.Error)
                result.Errors.Add(text);
            else
                result.Warnings.Add(text);
        }
    }
}
