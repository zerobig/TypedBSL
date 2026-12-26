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
            diagnostics.Add(Error($"Не удалось загрузить typedbsl.json: {ex.Message}"));
            return new ProjectPassResult(diagnostics);
        }

        if (manifest.Version > ProjectManifest.CurrentVersion)
        {
            diagnostics.Add(Error(
                $"Неподдерживаемая версия typedbsl.json: {manifest.Version} " +
                $"(поддерживается: {ProjectManifest.CurrentVersion}). Обновите typedbsl."));
            return new ProjectPassResult(diagnostics);
        }

        // Имя проекта → суффикс имён runtime-модулей. Без суффикса два отдельно
        // скомпилированных проекта (библиотека и её потребитель) в одной
        // конфигурации 1С претендуют на один общий модуль-диспетчер.
        if (!string.IsNullOrWhiteSpace(manifest.Name))
        {
            var explicitSuffix = GeneratedNames.ProjectSuffix(manifest.Name);
            if (explicitSuffix.Length == 0)
            {
                diagnostics.Add(Error(
                    $"Поле 'name' манифеста ('{manifest.Name}') не годится для имени " +
                    "runtime-модуля: нужны буквы, цифры или '_'."));
                return new ProjectPassResult(diagnostics);
            }
            context.SetRuntimeModuleSuffix(explicitSuffix);
            context.SetProjectName(manifest.Name!);
        }
        else
        {
            // Явного имени нет — берём имя каталога проекта. Если два проекта лежат
            // в каталогах-тёзках, суффиксы совпадут: в библиотеках имя лучше задать.
            var directoryName = Path.GetFileName(
                context.ManifestDirectory.TrimEnd(
                    Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
            context.SetRuntimeModuleSuffix(GeneratedNames.ProjectSuffix(directoryName));
            context.SetProjectName(directoryName);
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
                    $"Путь к метаданным не найден: {manifest.Metadata}",
                    DiagnosticSeverity.Warning));
            }
        }

        // P2-13: имена модулей известны заранее — из манифеста. Модуль, который
        // не загрузился (ошибка разбора), всё равно остаётся «модулем проекта»:
        // иначе в потребителях `Модуль.Ф(...)` даёт ложное «Переменная не
        // определена» вместо честного «не экспортная» (или тишины — см.
        // HandleCrossModuleCall).
        foreach (var entry in manifest.Modules)
            context.RegisterModuleName(entry.Name ?? string.Empty);

        // Записи нумеруются с 1 — как в списке "modules" манифеста: номер
        // попадает в сообщение о дубле имени, чтобы было видно, какие записи
        // списка конфликтуют, не сверяя файлы глазами.
        var firstIndexByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        for (var index = 0; index < manifest.Modules.Count; index++)
        {
            var entry = manifest.Modules[index];
            var position = index + 1;
            if (string.IsNullOrEmpty(entry.File))
            {
                diagnostics.Add(Error("Элемент манифеста с пустым 'file'."));
                continue;
            }

            var filePath = Path.Combine(context.ManifestDirectory, entry.File);
            if (!File.Exists(filePath))
            {
                diagnostics.Add(Error($"Файл модуля не найден: {entry.File}"));
                continue;
            }

            // Файл из вложенного проекта (в подкаталоге свой typedbsl.json):
            // у него свой владелец, и в этом проекте модуль лишний.
            if (FindNestedProject(context.ManifestDirectory, filePath) is { } nested)
            {
                diagnostics.Add(new Diagnostic(
                    SourceSpan.None,
                    $"Файл '{entry.File}' лежит во вложенном проекте " +
                    $"'{Path.GetFileName(nested)}' (там свой typedbsl.json): " +
                    "модуль попадает в два проекта — оставьте его только в одном манифесте.",
                    DiagnosticSeverity.Warning));
            }

            string sourceText;
            try
            {
                sourceText = File.ReadAllText(filePath);
            }
            catch (Exception ex)
            {
                diagnostics.Add(Error($"Не удалось прочитать {entry.File}: {ex.Message}"));
                continue;
            }

            var parse = new BslParserService().Parse(sourceText);
            if (!parse.Success)
            {
                foreach (var err in parse.Errors)
                    diagnostics.Add(Error($"Ошибка разбора в {entry.File}: {err}"));
                // Имя из control comment (`// --module-name=X`) тоже делает модуль
                // «своим» для потребителей, хотя файл и не разобрался (P2-13).
                context.RegisterModuleName(ControlCommentParser.Parse(sourceText).ModuleName
                    ?? string.Empty);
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
                    $"Не задано имя модуля для '{entry.File}'. " +
                    "Добавьте 'name' в typedbsl.json или '--module-name=X' в управляющий комментарий."));
                continue;
            }

            // Первая запись манифеста с таким именем — её номер попадёт в
            // сообщение о дубле, даже если сама запись дальше не загрузится.
            firstIndexByName.TryAdd(name, position);

            ModuleKind kind;
            if (entry.Kind is not null)
            {
                if (!ModuleKindExtensions.TryParse(entry.Kind, out kind))
                {
                    diagnostics.Add(Error(
                        $"Неизвестный вид модуля '{entry.Kind}' в манифесте для '{entry.File}'."));
                    continue;
                }
            }
            else
            {
                kind = cc.ModuleKind ?? ModuleKind.Server;
            }

            if (context.ByName.ContainsKey(name))
            {
                var first = firstIndexByName.TryGetValue(name, out var i) ? i : 0;
                var firstFile = first > 0 ? manifest.Modules[first - 1].File : "?";
                diagnostics.Add(Error(
                    $"Дублирующееся имя модуля '{name}': записи манифеста " +
                    $"№{first} ('{firstFile}') и №{position} ('{entry.File}')."));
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
                        $"Внешний модуль '{entry.File}' не должен содержать исполняемого кода верхнего уровня."));
                foreach (var f in ast.Declarations)
                {
                    if (f.Body.Statements.Count > 0)
                        diagnostics.Add(Error(
                            $"Внешний модуль '{entry.File}': метод '{f.Name}' должен иметь пустое тело."));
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

        AddSourceModules(context, diagnostics);

        return new ProjectPassResult(diagnostics);
    }

    /// <summary>
    /// Модули, переданные текстом (а не файлом манифеста): для остальной
    /// компиляции они — обычные модули проекта, но имени файла на диске у них
    /// нет. Их разбор «чистый» — без control comment и атрибутов файла: имя и
    /// вид задаёт тот, кто модуль передал.
    /// </summary>
    private static void AddSourceModules(ProjectContext context, List<Diagnostic> diagnostics)
    {
        foreach (var extra in context.SourceModules)
        {
            if (string.IsNullOrEmpty(extra.Name))
            {
                diagnostics.Add(Error("Модуль без имени: у модуля, переданного текстом, должно быть имя."));
                continue;
            }

            if (context.ByName.TryGetValue(extra.Name, out var existing))
            {
                diagnostics.Add(Error(
                    $"Имя модуля '{extra.Name}' уже занято ({existing.FilePath}): " +
                    "переданный текстом модуль должен иметь своё имя."));
                continue;
            }

            var parse = new BslParserService().Parse(extra.SourceText);
            if (!parse.Success)
            {
                foreach (var err in parse.Errors)
                    diagnostics.Add(Error($"Ошибка разбора в {extra.Name}: {err}"));
                continue;
            }

            context.AddModule(new ModuleInfo(
                Name: extra.Name,
                FilePath: extra.Name + ".tbsl",
                Kind: extra.Kind,
                Ast: new AstBuilder().Build(parse.Tree) with { ModuleName = extra.Name },
                ConfigPath: null,
                SourceText: extra.SourceText,
                External: false,
                Target: null,
                Lint: extra.Lint));
        }
    }

    private static Diagnostic Error(string message)
        => new(SourceSpan.None, message, DiagnosticSeverity.Error);

    /// <summary>
    /// Ближайший вложенный проект файла: каталог между
    /// <paramref name="manifestDirectory"/> и файлом, где лежит свой
    /// <c>typedbsl.json</c>. <c>null</c> — файл принадлежит этому проекту.
    /// </summary>
    private static string? FindNestedProject(string manifestDirectory, string filePath)
    {
        var manifestFull = Trim(Path.GetFullPath(manifestDirectory));
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (!string.IsNullOrEmpty(dir))
        {
            if (string.Equals(Trim(dir), manifestFull, StringComparison.OrdinalIgnoreCase))
                return null;
            if (File.Exists(Path.Combine(dir, "typedbsl.json")))
                return dir;
            var parent = Path.GetDirectoryName(dir);
            if (string.Equals(parent, dir, StringComparison.OrdinalIgnoreCase)) break;
            dir = parent;
        }
        return null;

        static string Trim(string path)
            => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
    }
}
