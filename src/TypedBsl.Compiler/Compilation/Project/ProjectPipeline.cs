using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Много-модульный pipeline:
///   1. LoadProjectPass + ValidateRuntimePass + BuildProjectSymbolsPass
///      + InferProjectReturnTypesPass (P4-24a: вывод типов возврата через границу)
///   2. для каждого модуля — цепочка per-module проходов в runtime-режиме
///      (для общих модулей задаётся <c>dispatcherModuleName</c>)
///   3. RuntimeModuleGenerator — общий диспетчер, собранный из всех лямбд
///   4. codegen каждого модуля + codegen runtime-модулей
/// </summary>
public sealed class ProjectPipeline
{
    /// <param name="timings">P3-19: замеры времени по фазам и проходам
    /// (<c>null</c> — не мерить).</param>
    /// <param name="sourceModules">Модули, переданные текстом (см.
    /// <see cref="SourceModule"/>): компилируются вместе с модулями манифеста.
    /// Так <c>typedbsl test</c> подключает тестовый фреймворк TypedBsl.Testing.</param>
    public ProjectPipelineResult Run(
        string manifestPath, bool isStrict = false, bool lint = false,
        PipelineTimings? timings = null, IReadOnlyList<SourceModule>? sourceModules = null)
    {
        var fullManifestPath = Path.GetFullPath(manifestPath);
        var manifestDir = Path.GetDirectoryName(fullManifestPath)
            ?? throw new ArgumentException(
                $"Не удалось определить каталог манифеста '{manifestPath}'.", nameof(manifestPath));

        if (!File.Exists(fullManifestPath))
            return ProjectPipelineResult.Failed(new[]
            {
                new Diagnostic(
                    SourceSpan.None,
                    $"Манифест не найден: {manifestPath}",
                    DiagnosticSeverity.Error, DiagnosticCodes.ManifestNotFound),
            });

        var ctx = new ProjectContext(isStrict, manifestDir, sourceModules);
        var allDiags = new List<Diagnostic>();

        // Замер этапа: null-timings — просто вызов (без Stopwatch и аллокаций).
        T Measure<T>(string name, Func<T> action)
            => timings is null ? action() : timings.Measure(name, action);

        // ─── Phase 1: подготовка ───

        var load = Measure("Загрузка проекта", () => new LoadProjectPass().Run(ctx));
        allDiags.AddRange(load.Diagnostics);
        if (HasErrors(load.Diagnostics))
            return new ProjectPipelineResult(Array.Empty<CompiledModule>(), allDiags);

        var metadata = Measure("Метаданные", () => new LoadMetadataPass().Run(ctx));
        allDiags.AddRange(metadata.Diagnostics);
        // Metadata — не error, если Configuration.xml нет (single-file/тестовый).
        // Ошибка здесь — только конфликт вклада с выгрузкой (PKG-7b): какой из
        // двух объектов «настоящий», компилятор не решает, дальше идти нельзя.
        if (HasErrors(metadata.Diagnostics))
            return new ProjectPipelineResult(Array.Empty<CompiledModule>(), allDiags);

        var runtime = Measure("Проверка runtime", () => new ValidateRuntimePass().Run(ctx));
        allDiags.AddRange(runtime.Diagnostics);
        if (HasErrors(runtime.Diagnostics))
            return new ProjectPipelineResult(Array.Empty<CompiledModule>(), allDiags);


        var symbols = Measure("Символы проекта", () => new BuildProjectSymbolsPass().Run(ctx));
        allDiags.AddRange(symbols.Diagnostics);
        if (HasErrors(symbols.Diagnostics))
            return new ProjectPipelineResult(Array.Empty<CompiledModule>(), allDiags);

        // P4-24a: тихий fixpoint вывода типов возврата Экспорт-функций без
        // аннотации — чтобы вызов `Модуль.Ф()` из другого модуля видел настоящий
        // тип, а не Unknown (диагностик проход не даёт).
        Measure("Вывод типов возврата", () => new InferProjectReturnTypesPass().Run(ctx));

        // ─── Phase 2: per-module lowering ───

        var finalAsts = new Dictionary<string, ModuleAst>(StringComparer.OrdinalIgnoreCase);
        var moduleComments = new Dictionary<string, CommentAttachments>(StringComparer.OrdinalIgnoreCase);

        foreach (var m in ctx.Modules)
        {
            // Внешняя декларация (.d.tbsl) линтуется тоже, но только правилами
            // уровня сигнатур и bsldoc: правил про тела у неё нет (см.
            // PassContext.DeclarationsOnly). Модули, переданные текстом
            // (тестовый фреймворк), не линтуются — см. ModuleInfo.Lint.
            var (finalAst, comments, moduleDiags) =
                ProcessModule(m, ctx, lint && m.Lint, timings);
            // Диагностики модуля помечаем файлом: в проекте модулей много, и
            // CLI без имени файла не показал бы, где искать ошибку.
            allDiags.AddRange(TagFile(moduleDiags, RelativeSourcePath(m, ctx)));
            if (HasErrors(moduleDiags))
                return new ProjectPipelineResult(Array.Empty<CompiledModule>(), allDiags);
            finalAsts[m.Name] = finalAst;
            moduleComments[m.Name] = comments;
        }

        // ─── Phase 3: runtime-модули ───

        var runtimes = Measure("Runtime-модули",
            () => RuntimeModuleGenerator.Generate(ctx.Modules, finalAsts, ctx.RuntimeModuleSuffix));

        // ─── Phase 4: codegen ───

        var compiled = new List<CompiledModule>();

        // Runtime-модули — плоско в корне вывода
        foreach (var rt in runtimes)
        {
            var cg = Measure("Кодогенерация", () => new BslCodeGenerator().Generate(
                rt.Ast,
                emitDirectives: false,
                dispatcherModuleName: null));
            allDiags.AddRange(TagFile(cg.Diagnostics, rt.Name + ".bsl"));
            if (HasErrors(cg.Diagnostics))
                return new ProjectPipelineResult(compiled, allDiags);

            compiled.Add(new CompiledModule(
                rt.Name, rt.Kind, cg.Code, rt.Name + ".bsl"));
        }

        // P4-29: путь вывода — не всегда путь исходника (внешние исходники и
        // модули пакетов кладутся плоско), поэтому два разных модуля могут
        // приземлиться в один файл. Раньше это молча перезаписывало результат
        // (и карту строк вместе с ним) — теперь ошибка сборки.
        var outputOwners = new Dictionary<string, ModuleInfo>(StringComparer.OrdinalIgnoreCase);

        // User-модули — с сохранением структуры. External-декларации (.d.tbsl)
        // пропускаем: они только для анализа, BSL для них не генерируется.
        foreach (var m in ctx.Modules)
        {
            if (m.External) continue;

            var dispatcher = DispatcherFor(m.Kind, ctx);
            var cg = Measure("Кодогенерация", () => new BslCodeGenerator().Generate(
                finalAsts[m.Name],
                emitDirectives: m.Kind.EmitsDirectives(),
                dispatcherModuleName: dispatcher,
                comments: moduleComments.TryGetValue(m.Name, out var c)
                    ? c
                    : CommentAttachments.Empty,
                moduleNames: ctx.KnownModuleNames));
            allDiags.AddRange(TagFile(cg.Diagnostics, RelativeSourcePath(m, ctx)));
            if (HasErrors(cg.Diagnostics))
                return new ProjectPipelineResult(compiled, allDiags);

            var relSource = RelativeSourcePath(m, ctx);
            var relBsl = RelativeOutputPath(m, relSource);
            if (outputOwners.TryGetValue(relBsl, out var owner))
            {
                allDiags.Add(new Diagnostic(
                    SourceSpan.None,
                    $"Два модуля пишутся в один файл вывода '{relBsl}': модуль '{owner.Name}' " +
                    $"({RelativeSourcePath(owner, ctx)}) и модуль '{m.Name}' ({relSource}). " +
                    FlatHint(m, owner),
                    DiagnosticSeverity.Error, DiagnosticCodes.OutputFileConflict) with { File = relSource });
                continue;
            }
            outputOwners[relBsl] = m;

            // P5-2: карта строк «BSL → исходник» — рядом с .bsl (пишет CLI).
            compiled.Add(new CompiledModule(m.Name, m.Kind, cg.Code, relBsl, cg.Map, relSource));
        }

        return new ProjectPipelineResult(compiled, allDiags);
    }

    /// <summary>
    /// P-1/P-15/P-16: путь вывода модуля в <c>--out-dir</c>. Обычные модули — как
    /// исходник (<c>.tbsl</c> → <c>.bsl</c>), а модуль объекта или менеджера — в
    /// раскладке выгрузки конфигурации 1С:
    /// <c>&lt;Каталог вида&gt;/&lt;Имя&gt;/Ext/ObjectModule.bsl</c> (обработка → тот
    /// же <c>DataProcessors/…</c>, что и в v0.8.0-beta; вид — из <c>config-path</c>,
    /// см. <see cref="ModuleInfo.MetadataObjectKind"/>),
    /// <c>&lt;Каталог вида&gt;/&lt;Имя&gt;/Ext/ManagerModule.bsl</c> или
    /// <c>HTTPServices/&lt;Имя&gt;/Ext/Module.bsl</c> (модуль HTTP-сервиса).
    /// Модуль пакета —
    /// плоско в корне вывода (<c>Zod.bsl</c>): в конфигурации 1С он живёт по имени,
    /// а не в дереве пакета.
    /// </summary>
    private static string RelativeOutputPath(ModuleInfo module, string relSource)
    {
        if (module.Kind.IsMetadataObjectModule())
        {
            var folder = module.MetadataObjectKind?.Folder;
            var fileName = module.Kind switch
            {
                ModuleKind.ObjectModule => "ObjectModule.bsl",
                // Модуль HTTP-сервиса в выгрузке конфигурации — просто Module.bsl:
                // <c>HTTPServices/&lt;Имя&gt;/Ext/Module.bsl</c>.
                ModuleKind.HttpServiceModule => "Module.bsl",
                _ => "ManagerModule.bsl",
            };
            if (folder is not null)
                return $"{folder}/{module.ObjectName}/Ext/{fileName}";
        }

        return module.Package is not null
            ? module.Name + ".bsl"
            : OutputPathForSource(module, relSource);
    }

    /// <summary>
    /// P4-29: путь вывода обычного модуля. Исходник внутри каталога манифеста —
    /// как исходник (<c>Под/Модуль.tbsl</c> → <c>Под/Модуль.bsl</c>); исходник вне
    /// каталога манифеста (<c>"file": "../src/Модуль.tbsl"</c>) — плоско в корень
    /// вывода (<c>Модуль.bsl</c>). Относительный путь с <c>..</c> вывел бы файл за
    /// пределы <c>--out-dir</c> (а при <c>Path.Combine</c> ещё и мимо
    /// <c>Directory.CreateDirectory</c> — прямо в дерево исходников), ломая контракт
    /// «весь вывод в каталоге вывода»; структуру каталогов для внешних исходников
    /// сохранить нечем — их путь начинается с <c>..</c>.
    /// </summary>
    private static string OutputPathForSource(ModuleInfo module, string relSource)
        => IsOutsideManifest(relSource)
            ? Path.ChangeExtension(Path.GetFileName(module.FilePath), ".bsl")
            : Path.ChangeExtension(relSource, ".bsl");

    /// <summary>Путь относительно каталога манифеста выходит за его пределы.</summary>
    private static bool IsOutsideManifest(string relSource)
        => relSource.Equals("..", StringComparison.Ordinal)
            || relSource.StartsWith("../", StringComparison.Ordinal)
            || relSource.StartsWith("..\\", StringComparison.Ordinal);

    /// <summary>
    /// Что делать при совпадении пути вывода (P4-29). Плоско кладутся модули
    /// пакетов (по имени модуля) и исходники вне каталога манифеста (по имени
    /// файла) — от этого и зависит, что переименовывать.
    /// </summary>
    private static string FlatHint(ModuleInfo current, ModuleInfo owner)
    {
        if (current.Package is not null || owner.Package is not null)
            return "Модули пакетов выводятся плоско по имени модуля — переименуйте один из модулей " +
                   "или перенесите одноимённый исходник в подкаталог проекта.";
        if (current.Kind.IsMetadataObjectModule() || owner.Kind.IsMetadataObjectModule())
            return "Модуль объекта/менеджера/HTTP-сервиса пишется в раскладке выгрузки конфигурации " +
                   "(<Каталог вида>/<Имя>/Ext/…) — проверьте имя объекта в манифесте.";
        return "Исходники вне каталога манифеста выводятся плоско по имени файла — " +
               "переименуйте файл или перенесите исходник в каталог проекта.";
    }

    // ───────────── per-module ─────────────

    /// <summary>
    /// Runtime-модуль-диспетчер этого проекта (с суффиксом проекта, см.
    /// <see cref="ProjectContext.ServerRuntimeModule"/>). <c>null</c> — у модуля
    /// локальный диспетчер (single-file-режим и модули форм).
    /// </summary>
    private static string? DispatcherFor(ModuleKind kind, ProjectContext project)
        => project.DispatcherModuleName(kind);

    private static (ModuleAst Final, CommentAttachments Comments, IReadOnlyList<Diagnostic> Diags)
        ProcessModule(ModuleInfo module, ProjectContext project, bool lint, PipelineTimings? timings)
    {
        var passCtx = new PassContext(
            project.IsStrict,
            module.Kind,
            sourceText: module.SourceText,
            project: project,
            dispatcherModuleName: DispatcherFor(module.Kind, project),
            declarationsOnly: module.External);

        // P4-16: тот же список, что и в однофайловом режиме. Отличия только в
        // окружении (ProjectContext приходит через PassContext), а control
        // comments в проекте уже разобраны LoadProjectPass'ом.
        var passes = CompilationPipeline.BuildPasses(lint, controlComments: false);

        var diags = new List<Diagnostic>();
        var current = module.Ast;
        foreach (var pass in passes)
        {
            if (HasErrors(diags) && pass is ILoweringPass)
                continue;

            PassResult result;
            var sw = timings is null ? null : System.Diagnostics.Stopwatch.StartNew();
            try
            {
                result = pass.Run(current, passCtx);
            }
            catch (Exception ex)
            {
                diags.Add(new Diagnostic(
                    SourceSpan.None,
                    $"[internal] Pass '{pass.Name}' in module '{module.Name}' " +
                    $"threw {ex.GetType().Name}: {ex.Message}",
                    DiagnosticSeverity.Error, DiagnosticCodes.InternalError));
                continue;
            }
            finally
            {
                if (sw is not null) timings!.Add(pass.Name, sw.ElapsedMilliseconds);
            }

            diags.AddRange(result.Diagnostics);
            current = result.Module;
        }

        return (current, passCtx.Get<CommentAttachments>() ?? CommentAttachments.Empty, diags);
    }

    /// <summary>
    /// Путь исходника модуля относительно каталога манифеста (в выводе CLI).
    /// Слэши — прямые: так путь одинаков в манифесте, диагностиках и на всех ОС.
    /// У модуля пакета — <c>&lt;пакет&gt;/&lt;путь внутри пакета&gt;</c>: служебный
    /// <c>.typedbsl/packages/&lt;имя&gt;/&lt;версия&gt;/…</c> в выводе только мешает.
    /// </summary>
    private static string RelativeSourcePath(ModuleInfo module, ProjectContext project)
    {
        if (module.Package is { } package)
        {
            var inPackage = Path.GetRelativePath(package.Directory, module.FilePath)
                .Replace('\\', '/');
            return $"{package.Name}/{inPackage}";
        }

        return Path.GetRelativePath(project.ManifestDirectory, module.FilePath).Replace('\\', '/');
    }

    /// <summary>
    /// Проставить диагностикам имя файла модуля (<see cref="Diagnostic.File"/>):
    /// их печатает CLI, а в проекте модулей много. Явно проставленное не трогаем.
    /// </summary>
    private static IEnumerable<Diagnostic> TagFile(IReadOnlyList<Diagnostic> diags, string file)
        => diags.Select(d => d.File is null ? d with { File = file } : d);

    private static bool HasErrors(IReadOnlyList<Diagnostic> diags)
        => diags.Any(d => d.Severity == DiagnosticSeverity.Error);
}
