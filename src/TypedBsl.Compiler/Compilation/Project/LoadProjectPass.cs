using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Packages;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Metadata;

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
            diagnostics.Add(Error($"Не удалось загрузить typedbsl.json: {ex.Message}",
                DiagnosticCodes.ManifestInvalid));
            return new ProjectPassResult(diagnostics);
        }

        if (manifest.Version > ProjectManifest.CurrentVersion)
        {
            diagnostics.Add(Error(
                $"Неподдерживаемая версия typedbsl.json: {manifest.Version} " +
                $"(поддерживаются: {ProjectManifest.MinVersion}–{ProjectManifest.CurrentVersion}). " +
                "Обновите typedbsl.", DiagnosticCodes.ManifestInvalid));
            return new ProjectPassResult(diagnostics);
        }

        // PKG-7a: обратная сторона поднятия версии — поле, которое появилось в
        // версии 3, не должно ехать под версией 1/2: иначе сам же typedbsl
        // прочитал бы манифест, но старый — молча потерял бы вклад.
        if (manifest.Provides is not null && manifest.Version < ProjectManifest.ProvidesVersion)
        {
            diagnostics.Add(Error(
                $"Поле 'provides' требует версии формата typedbsl.json " +
                $"{ProjectManifest.ProvidesVersion}, а указана {manifest.Version}: старый " +
                "typedbsl вклад метаданных не увидит. Поставьте " +
                $"\"version\": {ProjectManifest.ProvidesVersion}.",
                DiagnosticCodes.ManifestInvalid));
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
                    "runtime-модуля: нужны буквы, цифры или '_'.",
                    DiagnosticCodes.ManifestInvalid));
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
                    DiagnosticSeverity.Warning, DiagnosticCodes.MetadataPathNotFound));
            }
        }

        // PKG-7a: свой вклад метаданных — объекты, которые проект приносит в
        // конфигурацию (provides.metadata). Вклады пакетов — в LoadPackages:
        // они должны идти после своего.
        if (manifest.Provides is not null)
            AddMetadataContribution(
                context, manifest.Provides.Metadata, context.ManifestDirectory,
                "Вклад проекта", diagnostics);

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
                diagnostics.Add(Error("Элемент манифеста с пустым 'file'.",
                    DiagnosticCodes.ManifestInvalid));
                continue;
            }

            var filePath = Path.Combine(context.ManifestDirectory, entry.File);
            if (!File.Exists(filePath))
            {
                diagnostics.Add(Error($"Файл модуля не найден: {entry.File}",
                    DiagnosticCodes.ModuleNotFound));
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
                    DiagnosticSeverity.Warning, DiagnosticCodes.NestedProject));
            }

            if (ParseModule(context, entry, filePath, entry.File, diagnostics) is not { } module)
                continue;
            var (name, kind, sourceText, ast) = module;

            // Первая запись манифеста с таким именем — её номер попадёт в
            // сообщение о дубле, даже если сама запись дальше не загрузится.
            firstIndexByName.TryAdd(name, position);

            if (context.ByName.ContainsKey(name))
            {
                var first = firstIndexByName.TryGetValue(name, out var i) ? i : 0;
                var firstFile = first > 0 ? manifest.Modules[first - 1].File : "?";
                diagnostics.Add(Error(
                    $"Дублирующееся имя модуля '{name}': записи манифеста " +
                    $"№{first} ('{firstFile}') и №{position} ('{entry.File}').",
                    DiagnosticCodes.ModuleDuplicateName));
                continue;
            }

            if (entry.External) ValidateExternal(ast, entry.File, diagnostics);

            context.AddModule(new ModuleInfo(
                Name: name,
                FilePath: filePath,
                Kind: kind,
                Ast: ast,
                ConfigPath: entry.ConfigPath,
                SourceText: sourceText,
                External: entry.External,
                Target: entry.Target));
        }

        LoadPackages(context, manifest, diagnostics);

        AddSourceModules(context, diagnostics);

        return new ProjectPassResult(diagnostics);
    }

    /// <summary>
    /// Файл модуля → AST + control comment + имя и вид. Общий шаг для модулей
    /// проекта и модулей пакетов; <paramref name="displayFile"/> — имя файла в
    /// диагностиках (<c>src/Zod.tbsl</c>, <c>zod-1c/src/Zod.tbsl</c>).
    /// <c>null</c> — модуль не загрузился (диагностики уже добавлены).
    /// </summary>
    private static (string Name, ModuleKind Kind, string SourceText, ModuleAst Ast)? ParseModule(
        ProjectContext context, ModuleEntry entry, string filePath, string displayFile,
        List<Diagnostic> diagnostics)
    {
        string sourceText;
        try
        {
            sourceText = File.ReadAllText(filePath);
        }
        catch (Exception ex)
        {
            diagnostics.Add(Error($"Не удалось прочитать {displayFile}: {ex.Message}",
                DiagnosticCodes.ModuleNotFound));
            return null;
        }

        var parse = new BslParserService().Parse(sourceText);
        if (!parse.Success)
        {
            foreach (var err in parse.Errors)
                diagnostics.Add(Error($"Ошибка разбора в {displayFile}: {err}",
                    DiagnosticCodes.SyntaxError));
            // Имя из control comment (`// --module-name=X`) тоже делает модуль
            // «своим» для потребителей, хотя файл и не разобрался (P2-13).
            context.RegisterModuleName(ControlCommentParser.Parse(sourceText).ModuleName
                ?? string.Empty);
            return null;
        }

        var ast = new AstBuilder().Build(parse.Tree);

        var cc = ControlCommentParser.Parse(sourceText);
        foreach (var w in cc.Warnings)
            diagnostics.Add(new Diagnostic(
                SourceSpan.None, $"{displayFile}: {w}", DiagnosticSeverity.Warning,
                DiagnosticCodes.ControlComment));

        var name = entry.Name ?? cc.ModuleName;
        if (string.IsNullOrEmpty(name))
        {
            diagnostics.Add(Error(
                $"Не задано имя модуля для '{displayFile}'. " +
                "Добавьте 'name' в typedbsl.json или '--module-name=X' в управляющий комментарий.",
                DiagnosticCodes.ModuleNameMissing));
            return null;
        }

        ModuleKind kind;
        if (entry.Kind is not null)
        {
            if (!ModuleKindExtensions.TryParse(entry.Kind, out kind))
            {
                diagnostics.Add(Error(
                    $"Неизвестный вид модуля '{entry.Kind}' в манифесте для '{displayFile}'.",
                    DiagnosticCodes.ModuleKindUnknown));
                return null;
            }
        }
        else
        {
            kind = cc.ModuleKind ?? ModuleKind.Server;
        }

        ValidateMetadataObjectKind(kind, entry, displayFile, diagnostics);

        return (name, kind, sourceText, ast with { ModuleName = name });
    }

    /// <summary>
    /// P-16: модуль менеджера без вида объекта. Вид берётся из первого сегмента
    /// <c>config-path</c>/<c>target</c> (<c>Catalog.Товары</c> → справочник);
    /// без него неясно, в какой тип менеджера вливать экспортные методы.
    /// Только предупреждение: модуль компилируется как серверный, но методы
    /// не будут видны как <c>Справочники.Товары.МойМетод()</c>.
    /// Модули, переданные текстом (single-file <c>--module-type</c>), не
    /// проверяются: пути конфигурации у них нет по определению.
    /// </summary>
    private static void ValidateMetadataObjectKind(
        ModuleKind kind, ModuleEntry entry, string displayFile, List<Diagnostic> diagnostics)
    {
        if (kind != ModuleKind.ManagerModule) return;
        if (ModuleInfo.MetadataObjectKindOf(kind, entry.ConfigPath, entry.Target) is not null) return;

        diagnostics.Add(new Diagnostic(
            SourceSpan.None,
            $"Модуль менеджера '{displayFile}': вид объекта не распознан. " +
            "Укажите 'config-path' вида '<Вид>.<Имя>' (например, 'Catalog.Товары') — " +
            "иначе экспортные методы не попадут в '<Вид>Менеджер.<Имя>' и не будут " +
            "видны из других модулей.",
            DiagnosticSeverity.Warning, DiagnosticCodes.ManagerKindUnrecognized));
    }

    /// <summary>
    /// Валидация external-декларации: только сигнатуры, без исполняемого кода.
    /// Разметка областей (#Область / #КонецОбласти) — не код: декларации
    /// приходят из БСП с областями, и она не делает модуль исполняемым.
    /// </summary>
    private static void ValidateExternal(ModuleAst ast, string displayFile, List<Diagnostic> diagnostics)
    {
        if (ast.TopLevelStatements.Statements.Any(
                s => s is not RegionStmtAst and not EndRegionStmtAst))
            diagnostics.Add(Error(
                $"Внешний модуль '{displayFile}' не должен содержать исполняемого кода верхнего уровня.",
                DiagnosticCodes.ExternalModuleHasCode));
        foreach (var f in ast.Declarations)
        {
            if (f.Body.Statements.Count > 0)
                diagnostics.Add(Error(
                    $"Внешний модуль '{displayFile}': метод '{f.Name}' должен иметь пустое тело.",
                    DiagnosticCodes.ExternalModuleHasCode));
        }
    }

    /// <summary>
    /// Зависимости-пакеты (<see cref="DependencyResolver"/>): их модули
    /// компилируются в проект потребителя наравне со своими. Резолв оффлайновый —
    /// lock и <c>.typedbsl/packages</c>, в сеть компилятор не ходит.
    /// </summary>
    private static void LoadPackages(
        ProjectContext context, ProjectManifest manifest, List<Diagnostic> diagnostics)
    {
        var resolution = DependencyResolver.Resolve(manifest, context.ManifestDirectory);
        diagnostics.AddRange(resolution.Diagnostics);

        foreach (var package in resolution.Packages)
        {
            context.AddPackage(package);
            LoadPackageModules(context, package, diagnostics);
        }
    }

    /// <summary>
    /// Модули одного пакета. <c>publish: false</c> — служебный модуль библиотеки
    /// (пример, отладка): потребителю не поставляется. <c>metadata</c> (окружение)
    /// и <c>tests</c> пакета не читаются — у проекта потребителя они свои; вклад
    /// же (<c>provides.metadata</c>, PKG-7a) читается: это объекты, которые пакет
    /// приносит в конфигурацию потребителя.
    /// Имя модуля пакета глобально в конфигурации потребителя, поэтому конфликт
    /// имени — ошибка с указанием обеих сторон, а не тихая перезапись.
    /// </summary>
    private static void LoadPackageModules(
        ProjectContext context, ResolvedPackage package, List<Diagnostic> diagnostics)
    {
        var packageManifest = package.Manifest;
        if (packageManifest.Version > ProjectManifest.CurrentVersion)
        {
            diagnostics.Add(Error(
                $"Пакет {package.DisplayName}: неподдерживаемая версия манифеста " +
                $"{packageManifest.Version} (поддерживаются: {ProjectManifest.MinVersion}–" +
                $"{ProjectManifest.CurrentVersion}). Обновите typedbsl.",
                DiagnosticCodes.ManifestInvalid));
            return;
        }

        // Вклад читается из каталога самого пакета (.typedbsl/packages/<имя>/<версия>
        // либо path-зависимость) — как и модули, он не копируется к потребителю.
        if (packageManifest.Provides is not null)
            AddMetadataContribution(
                context, packageManifest.Provides.Metadata, package.Directory,
                $"Вклад пакета {package.DisplayName}", diagnostics);

        foreach (var entry in packageManifest.Modules)
        {
            if (entry.Publish == false) continue;
            context.RegisterModuleName(entry.Name ?? string.Empty);
        }

        foreach (var entry in packageManifest.Modules)
        {
            if (entry.Publish == false) continue;

            if (string.IsNullOrEmpty(entry.File))
            {
                diagnostics.Add(Error($"Пакет {package.DisplayName}: элемент манифеста с пустым 'file'.",
                    DiagnosticCodes.ManifestInvalid));
                continue;
            }

            // В диагностиках файл пакета — <пакет>/<путь в пакете>, а не полный
            // путь в .typedbsl/packages/<имя>/<версия>/…: так его видно в выводе.
            var displayFile = $"{package.Name}/{entry.File.Replace('\\', '/')}";
            var filePath = Path.Combine(package.Directory, entry.File);
            if (!File.Exists(filePath))
            {
                diagnostics.Add(Error(
                    $"Пакет {package.DisplayName}: файл модуля не найден: {displayFile}",
                    DiagnosticCodes.ModuleNotFound));
                continue;
            }

            if (ParseModule(context, entry, filePath, displayFile, diagnostics) is not { } module)
                continue;
            var (name, kind, sourceText, ast) = module;

            if (context.ByName.TryGetValue(name, out var existing))
            {
                var owner = existing.Package is null
                    ? $"модулем проекта '{Path.GetRelativePath(context.ManifestDirectory, existing.FilePath).Replace('\\', '/')}'"
                    : $"модулем пакета {existing.Package.DisplayName}";
                diagnostics.Add(Error(
                    $"Модуль '{name}' пакета {package.DisplayName} конфликтует с {owner}: " +
                    "имя модуля глобально в конфигурации потребителя — переименуйте один из них.",
                    DiagnosticCodes.ModuleNameConflict));
                continue;
            }

            if (entry.External) ValidateExternal(ast, displayFile, diagnostics);

            context.AddModule(new ModuleInfo(
                Name: name,
                FilePath: filePath,
                Kind: kind,
                Ast: ast,
                ConfigPath: entry.ConfigPath,
                SourceText: sourceText,
                External: entry.External,
                Target: entry.Target,
                // Линтер автора работает в его репозитории: чужой код правилами
                // потребителя не линтуем.
                Lint: false,
                Package: package.Ref));
        }
    }

    /// <summary>
    /// Вклад метаданных (<c>provides.metadata</c>, PKG-7a): объекты, которые
    /// проект (пакет) приносит в конфигурацию потребителя. Путь — только внутри
    /// своей папки: <c>..</c> и абсолютные пути — ошибка (вклад едет вместе с
    /// пакетом, а не подтягивает чужое дерево; в отличие от поля <c>metadata</c>,
    /// где <c>../Конфигурация</c> — норма). В папке вклада — раскладка выгрузки
    /// Designer без <c>Configuration.xml</c> (<c>Catalogs/*.xml</c>,
    /// <c>Documents/*.xml</c>, …); <c>Configuration.xml</c> внутри — ошибка
    /// («вклад — это объекты, а не конфигурация»), модули <c>.bsl</c> —
    /// предупреждение (код модулей даёт компилятор). Сами объекты читает
    /// <see cref="Semantics.Metadata.MetadataLoader.LoadMerged"/>.
    /// </summary>
    /// <param name="origin">
    /// Источник для диагностик и подпись вклада: «Вклад проекта», «Вклад пакета
    /// zod-1c 0.6.0».
    /// </param>
    private static void AddMetadataContribution(
        ProjectContext context, string? declaredPath, string rootDirectory, string origin,
        List<Diagnostic> diagnostics)
    {
        if (string.IsNullOrWhiteSpace(declaredPath))
        {
            diagnostics.Add(Error(
                $"{origin}: поле 'provides.metadata' не заполнено — укажите папку с " +
                "объектами (Catalogs, Documents, …) или уберите 'provides'.",
                DiagnosticCodes.MetadataContributionInvalid));
            return;
        }

        string full;
        try
        {
            var root = Path.GetFullPath(rootDirectory);
            full = Path.GetFullPath(Path.Combine(root, declaredPath));
            if (Path.IsPathRooted(declaredPath) || !IsInside(root, full))
            {
                diagnostics.Add(Error(
                    $"{origin}: путь '{declaredPath}' вне папки проекта/пакета — вклад " +
                    "объявляется только внутри неё, отдельной папкой (без '..' и " +
                    "абсолютных путей).",
                    DiagnosticCodes.MetadataContributionInvalid));
                return;
            }
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            diagnostics.Add(Error(
                $"{origin}: путь вклада '{declaredPath}' не годится: {ex.Message}",
                DiagnosticCodes.MetadataContributionInvalid));
            return;
        }

        if (!Directory.Exists(full))
        {
            diagnostics.Add(Error(
                $"{origin}: папка вклада метаданных не найдена: {declaredPath}",
                DiagnosticCodes.MetadataContributionNotFound));
            return;
        }

        if (File.Exists(Path.Combine(full, "Configuration.xml")))
        {
            diagnostics.Add(Error(
                $"{origin}: в папке вклада '{declaredPath}' лежит Configuration.xml — " +
                "вклад это папка объектов (Catalogs, Documents, …), а не выгрузка " +
                "конфигурации: выгрузку задаёт поле 'metadata' потребителя.",
                DiagnosticCodes.MetadataContributionInvalid));
            return;
        }

        // Ext/*.bsl из вклада не читаются: модули пакета и проекта компилируются
        // из .tbsl, а не из выгрузки. Файлы всё же бывают — предупреждаем.
        var bslCount = CountBslFiles(full, out var bslExample);
        if (bslCount > 0)
        {
            diagnostics.Add(new Diagnostic(
                SourceSpan.None,
                $"{origin}: в папке вклада '{declaredPath}' есть модули .bsl ({bslCount} шт., " +
                $"например '{bslExample}') — они не читаются: код модулей даёт компилятор " +
                "(модули проекта и пакета), а не выгрузка вклада.",
                DiagnosticSeverity.Warning, DiagnosticCodes.MetadataContributionCode));
        }

        context.AddMetadataContribution(new MetadataContribution(full, declaredPath, origin));
    }

    /// <summary>Путь строго внутри каталога (сам каталог — не «внутри»).</summary>
    private static bool IsInside(string root, string path)
    {
        var comparison = OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, comparison);
    }

    /// <summary>Число модулей <c>.bsl</c> в папке вклада; <paramref name="example"/> — первый (для сообщения).</summary>
    private static int CountBslFiles(string directory, out string example)
    {
        example = string.Empty;
        try
        {
            var count = 0;
            foreach (var file in Directory.EnumerateFiles(directory, "*.bsl", SearchOption.AllDirectories))
            {
                if (count == 0)
                    example = Path.GetRelativePath(directory, file).Replace('\\', '/');
                count++;
            }
            return count;
        }
        catch
        {
            // Папка не читается — про модули молчим: пустой вклад покажет LoadMerged.
            return 0;
        }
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
                diagnostics.Add(Error("Модуль без имени: у модуля, переданного текстом, должно быть имя.",
                    DiagnosticCodes.ModuleNameMissing));
                continue;
            }

            if (context.ByName.TryGetValue(extra.Name, out var existing))
            {
                diagnostics.Add(Error(
                    $"Имя модуля '{extra.Name}' уже занято ({existing.FilePath}): " +
                    "переданный текстом модуль должен иметь своё имя.",
                    DiagnosticCodes.ModuleNameConflict));
                continue;
            }

            var parse = new BslParserService().Parse(extra.SourceText);
            if (!parse.Success)
            {
                foreach (var err in parse.Errors)
                    diagnostics.Add(Error($"Ошибка разбора в {extra.Name}: {err}",
                        DiagnosticCodes.SyntaxError));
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

    private static Diagnostic Error(string message, string code)
        => new(SourceSpan.None, message, DiagnosticSeverity.Error, code);

    /// <summary>
    /// Ближайший вложенный проект файла: каталог между
    /// <paramref name="manifestDirectory"/> и файлом, где лежит свой
    /// <c>typedbsl.json</c>. <c>null</c> — файл принадлежит этому проекту.
    /// </summary>
    private static string? FindNestedProject(string manifestDirectory, string filePath)
    {
        var manifestFull = Trim(Path.GetFullPath(manifestDirectory));
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));

        // .typedbsl/… — кэш пакетов: свой typedbsl.json внутри пакета не делает
        // его вложенным проектом потребителя.
        if (IsInPackageCache(manifestFull, dir)) return null;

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

    /// <summary>
    /// Лежит ли каталог внутри кэша пакетов проекта
    /// (<c>&lt;проект&gt;/.typedbsl/…</c>): это распакованные пакеты, а не
    /// вложенные проекты, даже если у пакета свой <c>typedbsl.json</c>.
    /// </summary>
    private static bool IsInPackageCache(string manifestFull, string? directory)
    {
        if (string.IsNullOrEmpty(directory)) return false;

        var relative = Path.GetRelativePath(manifestFull, directory);
        if (relative.StartsWith("..", StringComparison.Ordinal)) return false;

        foreach (var segment in relative.Split(
                     Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment.Equals(PackageLayout.CacheDirectoryName, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }
}
