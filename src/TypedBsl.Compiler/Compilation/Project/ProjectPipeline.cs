using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Lowering;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Много-модульный pipeline:
///   1. LoadProjectPass + ValidateRuntimePass + BuildProjectSymbolsPass
///   2. для каждого модуля — цепочка per-module проходов в runtime-режиме
///      (для общих модулей задаётся <c>dispatcherModuleName</c>)
///   3. RuntimeModuleGenerator — общий диспетчер, собранный из всех лямбд
///   4. codegen каждого модуля + codegen runtime-модулей
/// </summary>
public sealed class ProjectPipeline
{
    public ProjectPipelineResult Run(string manifestPath, bool isStrict = false, bool lint = false)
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
                    DiagnosticSeverity.Error),
            });

        var ctx = new ProjectContext(isStrict, manifestDir);
        var allDiags = new List<Diagnostic>();

        // ─── Phase 1: подготовка ───

        var load = new LoadProjectPass().Run(ctx);
        allDiags.AddRange(load.Diagnostics);
        if (HasErrors(load.Diagnostics))
            return new ProjectPipelineResult(Array.Empty<CompiledModule>(), allDiags);

        var metadata = new LoadMetadataPass().Run(ctx);
        allDiags.AddRange(metadata.Diagnostics);
        // Metadata — не error, если Configuration.xml нет (single-file/тестовый).

        var runtime = new ValidateRuntimePass().Run(ctx);
        allDiags.AddRange(runtime.Diagnostics);
        if (HasErrors(runtime.Diagnostics))
            return new ProjectPipelineResult(Array.Empty<CompiledModule>(), allDiags);


        var symbols = new BuildProjectSymbolsPass().Run(ctx);
        allDiags.AddRange(symbols.Diagnostics);
        if (HasErrors(symbols.Diagnostics))
            return new ProjectPipelineResult(Array.Empty<CompiledModule>(), allDiags);

        // ─── Phase 2: per-module lowering ───

        var finalAsts = new Dictionary<string, ModuleAst>(StringComparer.OrdinalIgnoreCase);
        var moduleComments = new Dictionary<string, CommentAttachments>(StringComparer.OrdinalIgnoreCase);

        foreach (var m in ctx.Modules)
        {
            // Lint — про корректность тел; у external-декларации тел нет по
            // определению, поэтому её не линтим (иначе: «объявляет возврат, но
            // в теле нет 'Возврат'» на каждой сигнатуре).
            var (finalAst, comments, moduleDiags) = ProcessModule(m, ctx, lint && !m.External);
            allDiags.AddRange(moduleDiags);
            if (HasErrors(moduleDiags))
                return new ProjectPipelineResult(Array.Empty<CompiledModule>(), allDiags);
            finalAsts[m.Name] = finalAst;
            moduleComments[m.Name] = comments;
        }

        // ─── Phase 3: runtime-модули ───

        var runtimes = RuntimeModuleGenerator.Generate(ctx.Modules, finalAsts);

        // ─── Phase 4: codegen ───

        var compiled = new List<CompiledModule>();

        // Runtime-модули — плоско в корне вывода
        foreach (var rt in runtimes)
        {
            var cg = new BslCodeGenerator().Generate(
                rt.Ast,
                emitDirectives: false,
                dispatcherModuleName: null);
            allDiags.AddRange(cg.Diagnostics);
            if (HasErrors(cg.Diagnostics))
                return new ProjectPipelineResult(compiled, allDiags);

            compiled.Add(new CompiledModule(
                rt.Name, rt.Kind, cg.Code, rt.Name + ".bsl"));
        }

        // User-модули — с сохранением структуры. External-декларации (.d.tbsl)
        // пропускаем: они только для анализа, BSL для них не генерируется.
        foreach (var m in ctx.Modules)
        {
            if (m.External) continue;

            var dispatcher = DispatcherFor(m.Kind);
            var cg = new BslCodeGenerator().Generate(
                finalAsts[m.Name],
                emitDirectives: m.Kind.EmitsDirectives(),
                dispatcherModuleName: dispatcher,
                comments: moduleComments.TryGetValue(m.Name, out var c)
                    ? c
                    : CommentAttachments.Empty);
            allDiags.AddRange(cg.Diagnostics);
            if (HasErrors(cg.Diagnostics))
                return new ProjectPipelineResult(compiled, allDiags);

            var relSource = Path.GetRelativePath(ctx.ManifestDirectory, m.FilePath);
            var relBsl = Path.ChangeExtension(relSource, ".bsl");
            compiled.Add(new CompiledModule(m.Name, m.Kind, cg.Code, relBsl));
        }

        return new ProjectPipelineResult(compiled, allDiags);
    }

    // ───────────── per-module ─────────────

    private static string? DispatcherFor(ModuleKind kind) => kind switch
    {
        ModuleKind.ServerCommon => GeneratedNames.ServerRuntimeModuleName,
        ModuleKind.ClientCommon => GeneratedNames.ClientRuntimeModuleName,
        _ => null,
    };

    private static (ModuleAst Final, CommentAttachments Comments, IReadOnlyList<Diagnostic> Diags)
        ProcessModule(ModuleInfo module, ProjectContext project, bool lint)
    {
        var passCtx = new PassContext(
            project.IsStrict,
            module.Kind,
            sourceText: module.SourceText,
            project: project,
            dispatcherModuleName: DispatcherFor(module.Kind));

        IAstPass[] passes =
        {
        new CommentCapturePass(),
        new LetDesugarPass(),
        new UfcsDesugarPass(),
        new RecordDesugarPass(),
        new ResolveModuleContextPass(),
        new SemanticAnalyzePass(project, lint: lint),
        new RecordAliasMaterializePass(),
        new MatchDesugarPass(),
        new RecordResolvePass(),
        new ContextValidatePass(),
        new RecordMethodCallDesugarPass(),
        new EscapeAnalysisPass(),
        new InlineArrayDesugarPass(),
        new InlineStructDesugarPass(),
        new DefunctionalizePass(),
        new LambdaMaterializerPass(),
        new RewriteHoFBodiesPass(),
    };

        var diags = new List<Diagnostic>();
        var current = module.Ast;
        foreach (var pass in passes)
        {
            if (HasErrors(diags) && pass is ILoweringPass)
                continue;

            PassResult result;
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
                    DiagnosticSeverity.Error));
                continue;
            }

            diags.AddRange(result.Diagnostics);
            current = result.Module;
        }

        return (current, passCtx.Get<CommentAttachments>() ?? CommentAttachments.Empty, diags);
    }

    private static bool HasErrors(IReadOnlyList<Diagnostic> diags)
        => diags.Any(d => d.Severity == DiagnosticSeverity.Error);
}
