using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Читает <c>typedbsl.json</c>, парсит каждый <c>.tbsl</c>, применяет control
/// comment, формирует <see cref="ModuleInfo"/>.
///
/// Все ошибки загрузки — <c>Error</c>, накапливаются. После этого прохода
/// pipeline останавливается на любой ошибке (как парсинг в single-file).
///
/// Приоритеты атрибутов модуля:
///   name: manifest.name → control comment --module-name → error
///   kind: manifest.kind → control comment --module-type → Server (default)
///
/// Версия формата: <c>version</c> новее <see cref="ProjectManifest.CurrentVersion"/> —
/// ошибка (манифест создан более новым компилятором); отсутствие — версия 1.
/// Поле <c>metadata</c> (необязательное) задаёт каталог выгрузки конфигурации,
/// он попадает в <see cref="ProjectContext.MetadataDirectory"/>.
/// </summary>
public sealed class LoadProjectPass : IProjectPass
{
    public string Name => "Load Project";

    public ProjectPassResult Run(ProjectContext context)
    {
        var diagnostics = new List<Diagnostic>();

        var manifestPath = Path.Combine(context.ManifestDirectory, "typedbsl.json");
        ProjectManifest manifest;
        try
        {
            manifest = ProjectManifest.Load(manifestPath);
        }
        catch (Exception ex)
        {
            diagnostics.Add(Error($"Failed to load typedbsl.json: {ex.Message}"));
            return new ProjectPassResult(diagnostics);
        }

        if (manifest.Version > ProjectManifest.CurrentVersion)
        {
            diagnostics.Add(Error(
                $"Unsupported typedbsl.json version {manifest.Version} " +
                $"(supported: {ProjectManifest.CurrentVersion}). Update typedbsl."));
            return new ProjectPassResult(diagnostics);
        }

        if (!string.IsNullOrEmpty(manifest.Metadata))
        {
            // Путь относительный от каталога манифеста: выгрузка конфигурации часто
            // лежит рядом с проектом (../Конфигурация), а не внутри него.
            var metadataDirectory = Path.GetFullPath(
                Path.Combine(context.ManifestDirectory, manifest.Metadata));
            if (Directory.Exists(metadataDirectory))
            {
                context.SetMetadataDirectory(metadataDirectory);
            }
            else
            {
                diagnostics.Add(new Diagnostic(
                    SourceSpan.None,
                    $"Metadata path not found: {manifest.Metadata}",
                    DiagnosticSeverity.Warning));
            }
        }

        foreach (var entry in manifest.Modules)
        {
            if (string.IsNullOrEmpty(entry.File))
            {
                diagnostics.Add(Error("Manifest entry with empty 'file'."));
                continue;
            }

            var filePath = Path.Combine(context.ManifestDirectory, entry.File);
            if (!File.Exists(filePath))
            {
                diagnostics.Add(Error($"Module file not found: {entry.File}"));
                continue;
            }

            string sourceText;
            try
            {
                sourceText = File.ReadAllText(filePath);
            }
            catch (Exception ex)
            {
                diagnostics.Add(Error($"Failed to read {entry.File}: {ex.Message}"));
                continue;
            }

            var parse = new BslParserService().Parse(sourceText);
            if (!parse.Success)
            {
                foreach (var err in parse.Errors)
                    diagnostics.Add(Error($"Parse error in {entry.File}: {err}"));
                continue;
            }

            var ast = new AstBuilder().Build(parse.Tree);

            var cc = ControlCommentParser.Parse(sourceText);
            foreach (var w in cc.Warnings)
                diagnostics.Add(new Diagnostic(
                    SourceSpan.None, $"{entry.File}: {w}", DiagnosticSeverity.Warning));

            var name = entry.Name ?? cc.ModuleName;
            if (string.IsNullOrEmpty(name))
            {
                diagnostics.Add(Error(
                    $"Module name not defined for '{entry.File}'. " +
                    "Add 'name' to typedbsl.json or '--module-name=X' to control comment."));
                continue;
            }

            ModuleKind kind;
            if (entry.Kind is not null)
            {
                if (!ModuleKindExtensions.TryParse(entry.Kind, out kind))
                {
                    diagnostics.Add(Error(
                        $"Unknown module kind '{entry.Kind}' in manifest for '{entry.File}'."));
                    continue;
                }
            }
            else
            {
                kind = cc.ModuleKind ?? ModuleKind.Server;
            }

            if (context.ByName.TryGetValue(name, out var existing))
            {
                diagnostics.Add(Error(
                    $"Duplicate module name '{name}' (files: " +
                    $"{existing.FilePath} and {entry.File})."));
                continue;
            }

            // Валидация external-декларации: только сигнатуры, без исполняемого кода.
            // Разметка областей (#Область / #КонецОбласти) — не код: декларации
            // приходят из БСП с областями, и она не делает модуль исполняемым.
            if (entry.External)
            {
                if (ast.TopLevelStatements.Statements.Any(
                        s => s is not RegionStmtAst and not EndRegionStmtAst))
                    diagnostics.Add(Error(
                        $"External module '{entry.File}' must not have top-level statements."));
                foreach (var f in ast.Declarations)
                {
                    if (f.Body.Statements.Count > 0)
                        diagnostics.Add(Error(
                            $"External module '{entry.File}': function '{f.Name}' must have an empty body."));
                }
            }

            context.AddModule(new ModuleInfo(
                Name: name,
                FilePath: filePath,
                Kind: kind,
                Ast: ast with { ModuleName = name },
                ConfigPath: entry.ConfigPath,
                SourceText: sourceText,
                External: entry.External,
                Target: entry.Target));
        }

        return new ProjectPassResult(diagnostics);
    }

    private static Diagnostic Error(string message)
        => new(SourceSpan.None, message, DiagnosticSeverity.Error);
}
