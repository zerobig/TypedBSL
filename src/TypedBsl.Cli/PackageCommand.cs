using System.Text.Json;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Packages;
using TypedBsl.Packages;

namespace TypedBsl.Cli;

/// <summary>
/// Команда <c>typedbsl package &lt;глагол&gt;</c> — тонкий слой над
/// <c>src/TypedBsl.Packages</c> (docs/design/packages.md §4): разбор аргументов,
/// печать результата и код выхода. Вся работа с каталогом, архивами, lock и
/// распаковкой живёт в <see cref="PackageInstaller"/>/<see cref="RegistryClient"/>/
/// <see cref="PackagePublisher"/> — CLI только связывает их с флагами.
///
/// Коды выхода: <c>0</c> — успех; <c>1</c> — ошибка резолва, сети, каталога или
/// конфликт (текст в stderr); <c>2</c> — ошибка аргументов (неизвестный глагол,
/// нехватка аргументов). Коды разные, чтобы CI отличал «пакеты не встали» и
/// «команду вызвали неправильно».
/// </summary>
public static class PackageCommand
{
    public const int ExitOk = 0;

    /// <summary>Ошибка установки/сети/каталога — текст уже готов для человека.</summary>
    public const int ExitError = 1;

    /// <summary>Ошибка аргументов: неизвестная команда, лишний или недостающий аргумент.</summary>
    public const int ExitUsage = 2;

    /// <param name="args">Аргументы после слова <c>package</c> (первый — глагол).</param>
    /// <param name="stdout">Результат: таблицы, JSON записи каталога.</param>
    /// <param name="stderr">Ошибки, предупреждения, сводки по операции.</param>
    /// <param name="cacheDirectory">Корень кэша (тесты); <c>null</c> — <c>%LOCALAPPDATA%/TypedBSL</c>.</param>
    /// <param name="archives">Откуда брать архивы (тесты — локальный каталог); <c>null</c> — GitHub.</param>
    public static int Execute(
        string[] args, TextWriter stdout, TextWriter stderr,
        string? cacheDirectory = null, IPackageArchiveSource? archives = null)
    {
        var parsed = PackageArguments.Parse(args);
        foreach (var warning in parsed.Warnings)
            stderr.WriteLine($"Предупреждение: {warning}");

        if (parsed.Error is not null)
        {
            stderr.WriteLine($"Ошибка: {parsed.Error}");
            return ExitUsage;
        }

        if (parsed.Help)
        {
            PrintHelp(stdout);
            return ExitOk;
        }

        if (parsed.Verb is null)
        {
            PrintHelp(stdout);
            stderr.WriteLine(
                $"Ошибка: не указана команда. Команды: {string.Join(", ", PackageArguments.Verbs)}.");
            return ExitUsage;
        }

        try
        {
            return parsed.Verb.ToLowerInvariant() switch
            {
                "add" => Add(parsed, stdout, cacheDirectory, archives),
                "install" or "restore" => Install(parsed, stdout, cacheDirectory, archives),
                "remove" => Remove(parsed, stdout),
                "list" => List(parsed, stdout, stderr, cacheDirectory),
                "search" => Search(parsed, stdout, cacheDirectory),
                "info" => Info(parsed, stdout, cacheDirectory),
                "update" => Update(parsed, stdout, cacheDirectory, archives),
                "publish" => Publish(parsed, stdout, stderr, cacheDirectory),
                _ => UnknownVerb(parsed.Verb, stderr),
            };
        }
        catch (PackageException ex)
        {
            // Сообщения менеджера пакетов — готовый текст для человека.
            stderr.WriteLine($"Ошибка: {ex.Message}");
            return ExitError;
        }
        catch (Exception ex) when (ex is System.IO.IOException or UnauthorizedAccessException
            or JsonException or InvalidOperationException)
        {
            stderr.WriteLine($"Ошибка: {ex.Message}");
            return ExitError;
        }
    }

    private static int UnknownVerb(string verb, TextWriter stderr)
    {
        stderr.WriteLine(
            $"Ошибка: неизвестная команда '{verb}'. Команды: {string.Join(", ", PackageArguments.Verbs)}.");
        return ExitUsage;
    }

    // ── общие хелперы ───────────────────────────────────────────────────────

    /// <summary>
    /// Каталог проекта-потребителя: <c>--project</c> — каталог (в т.ч. ещё не
    /// существующий) или путь к <c>typedbsl.json</c>; иначе текущий каталог.
    /// </summary>
    private static string ResolveProjectDirectory(string? projectPath)
    {
        if (string.IsNullOrEmpty(projectPath)) return Directory.GetCurrentDirectory();

        var isDirectory = projectPath.EndsWith('\\') || projectPath.EndsWith('/')
            || Directory.Exists(projectPath);
        var full = Path.GetFullPath(projectPath);
        return isDirectory ? full : Path.GetDirectoryName(full) ?? full;
    }

    private static RegistryClient CreateRegistry(PackageArguments args, string? cacheDirectory)
        => new(new RegistryOptions
        {
            Registry = args.Registry,
            Offline = args.Offline,
            Refresh = args.Refresh,
            CacheDirectory = cacheDirectory is null ? null : Path.Combine(cacheDirectory, "registry"),
        });

    private static PackageInstaller CreateInstaller(
        PackageArguments args, string? cacheDirectory, IPackageArchiveSource? archives)
        => new(
            CreateRegistry(args, cacheDirectory),
            archives ?? new GitHubArchiveSource(
                cacheDirectory is null ? null : Path.Combine(cacheDirectory, "archives")));

    private static ProjectManifest LoadManifest(string manifestPath, string projectDirectory)
    {
        if (!File.Exists(manifestPath))
            throw new PackageException(
                $"В каталоге {projectDirectory} нет typedbsl.json — это не проект TypedBSL.");

        try
        {
            return ProjectManifest.Load(manifestPath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new PackageException($"Не удалось загрузить typedbsl.json: {ex.Message}", ex);
        }
    }

    private static LockFile LoadLock(PackageLayout layout)
    {
        if (!File.Exists(layout.LockFilePath)) return new LockFile();

        try
        {
            return LockFile.Load(layout.LockFilePath);
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException)
        {
            throw new PackageException($"Не удалось загрузить typedbsl.lock.json: {ex.Message}", ex);
        }
    }

    /// <summary>Итог установки: что стоит на диске и обновился ли lock.</summary>
    private static void ReportInstall(InstallResult result, TextWriter stdout)
    {
        if (result.Packages.Count == 0)
        {
            stdout.WriteLine("Зависимостей-пакетов нет: в typedbsl.json не заполнено поле dependencies.");
            return;
        }

        foreach (var package in result.Packages)
        {
            var mark = result.Changed.Contains(package.Name) ? "  (установлен заново)" : "";
            stdout.WriteLine($"  {package.Name} {package.Version}{mark}");
        }

        stdout.WriteLine(
            $"Итого: пакетов — {result.Packages.Count}, переустановлено — {result.Changed.Count}. " +
            (result.LockChanged ? "typedbsl.lock.json обновлён." : "typedbsl.lock.json актуален."));
    }

    // ── add ─────────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>package add &lt;имя&gt;[@&lt;версия&gt;]</c>: запись в <c>dependencies</c>
    /// (<c>version</c> манифеста поднимается до 2), затем установка — lock
    /// пишется тем же <see cref="PackageInstaller"/>, что и у <c>install</c>.
    /// Без версии — последняя стабильная версия каталога и «^» (чтобы
    /// <c>package update</c> мог поднять пакет в пределах совместимости).
    /// </summary>
    private static int Add(
        PackageArguments args, TextWriter stdout, string? cacheDirectory, IPackageArchiveSource? archives)
    {
        if (args.Positional.Count == 0)
            throw new PackageException(
                "Не указан пакет: typedbsl package add <имя>[@<версия>] [--path <каталог>].");
        if (args.Positional.Count > 1)
            throw new PackageException(
                $"Лишний аргумент '{args.Positional[1]}': команда add принимает один пакет.");

        var projectDir = ResolveProjectDirectory(args.ProjectPath);
        var manifestPath = Path.Combine(projectDir, PackageLayout.ManifestFileName);
        var manifest = LoadManifest(manifestPath, projectDir);

        var spec = args.Positional[0];
        var at = spec.IndexOf('@');
        var name = at >= 0 ? spec[..at] : spec;
        var requested = at >= 0 ? spec[(at + 1)..] : null;

        if (!PackageLayout.IsValidPackageName(name))
            throw new PackageException(
                $"Недопустимое имя пакета '{name}' (годятся буквы, цифры, '-', '_', '.').");

        PackageDependency dependency;
        string written;
        if (args.Path is not null)
        {
            if (requested is not null)
                throw new PackageException(
                    "С --path версия не указывается: локальная зависимость берётся из каталога как есть.");

            // Путь в манифесте — относительно каталога манифеста: проект
            // переносят вместе с репозиторием, абсолютный путь сломался бы.
            // Сам --path тоже считается от каталога манифеста (как --path у
            // publish): при запуске из другого каталога с --project путь от
            // текущего каталога давал бы в манифесте мусор вроде
            // «../../repo/lib/x».
            var full = Path.GetFullPath(Path.Combine(projectDir, args.Path!));
            var relative = Path.GetRelativePath(projectDir, full).Replace('\\', '/');
            dependency = PackageDependency.FromPath(relative);
            written = "path:" + relative;
        }
        else
        {
            string range;
            if (requested is not null)
            {
                if (!VersionRange.TryParse(requested, out _))
                    throw new PackageException(
                        $"Некорректный диапазон версии '{requested}' в '{spec}' " +
                        "(ожидается 0.5.0, ^0.5.0 или ~0.5.0)." + VersionRange.PathHint(requested));
                range = requested;
            }
            else
            {
                var entry = CreateRegistry(args, cacheDirectory).GetPackage(name);
                range = "^" + LatestStable(entry, name);
            }
            dependency = PackageDependency.FromVersion(range);
            written = range;
        }

        manifest.Dependencies ??= new Dictionary<string, PackageDependency>();
        manifest.Dependencies[name] = dependency;
        manifest.Version = Math.Max(manifest.Version, ProjectManifest.DependenciesVersion);
        manifest.Save(manifestPath);

        stdout.WriteLine($"Пакет '{name}' добавлен в typedbsl.json: {written}.");

        // path-зависимость в сеть не ходит и в lock не попадает — установка не нужна.
        if (args.Path is not null) return ExitOk;

        var result = CreateInstaller(args, cacheDirectory, archives).Install(
            projectDir, new InstallOptions { Offline = args.Offline, Force = args.Force });
        ReportInstall(result, stdout);
        return ExitOk;
    }

    /// <summary>Последняя стабильная версия пакета в каталоге (pre-release не берём).</summary>
    private static string LatestStable(PackageEntry entry, string name)
    {
        string? best = null;
        SemVer bestVersion = default;
        foreach (var key in entry.Versions.Keys)
        {
            if (!SemVer.TryParse(key, out var version) || version.IsPreRelease) continue;
            if (best is null || version > bestVersion)
            {
                best = key;
                bestVersion = version;
            }
        }

        if (best is null)
            throw new PackageException(
                $"У пакета '{name}' в каталоге нет стабильных версий — укажите версию явно: " +
                $"{name}@<версия>.");

        return best;
    }

    // ── install / restore ───────────────────────────────────────────────────

    private static int Install(
        PackageArguments args, TextWriter stdout, string? cacheDirectory, IPackageArchiveSource? archives)
    {
        var projectDir = ResolveProjectDirectory(args.ProjectPath);
        var result = CreateInstaller(args, cacheDirectory, archives).Install(
            projectDir,
            new InstallOptions { Locked = args.Locked, Force = args.Force, Offline = args.Offline });

        ReportInstall(result, stdout);
        return ExitOk;
    }

    // ── remove ──────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>package remove &lt;имя&gt;</c>: запись из <c>dependencies</c>, из lock и
    /// распакованный каталог. Сеть не нужна — остальные пакеты не трогаем.
    /// </summary>
    private static int Remove(PackageArguments args, TextWriter stdout)
    {
        if (args.Positional.Count != 1)
            throw new PackageException("Укажите ровно один пакет: typedbsl package remove <имя>.");

        var name = args.Positional[0];
        var projectDir = ResolveProjectDirectory(args.ProjectPath);
        var manifestPath = Path.Combine(projectDir, PackageLayout.ManifestFileName);
        var manifest = LoadManifest(manifestPath, projectDir);

        if (manifest.Dependencies is null || !manifest.Dependencies.Remove(name))
            throw new PackageException($"Пакет '{name}' не указан в dependencies ({manifestPath}).");

        // Пустой словарь в манифест не пишем: «зависимостей нет» — это отсутствие поля.
        if (manifest.Dependencies.Count == 0) manifest.Dependencies = null;
        manifest.Save(manifestPath);

        var layout = new PackageLayout(projectDir);
        var lockRemoved = false;
        if (File.Exists(layout.LockFilePath))
        {
            var lockFile = LoadLock(layout);
            if (lockFile.Packages.Remove(name))
            {
                lockRemoved = true;
                if (lockFile.Packages.Count == 0) File.Delete(layout.LockFilePath);
                else lockFile.Save(layout.LockFilePath);
            }
        }

        var packageDir = Path.Combine(layout.PackagesDirectory, name);
        var cacheRemoved = Directory.Exists(packageDir);
        if (cacheRemoved) Directory.Delete(packageDir, recursive: true);

        stdout.WriteLine(
            $"Пакет '{name}' удалён из typedbsl.json" +
            (lockRemoved ? " и typedbsl.lock.json" : "") +
            (cacheRemoved ? " и .typedbsl/packages" : "") + ".");
        return ExitOk;
    }

    // ── list ────────────────────────────────────────────────────────────────

    private static readonly string[] ListHeaders =
        { "Имя", "Запрошено", "Зафиксировано", "Последняя", "Модули" };

    /// <summary>
    /// <c>package list</c>: запрошенный диапазон, зафиксированная версия, что
    /// предлагает каталог и что даёт пакет в сборку (модули-источники и
    /// декларации). <c>--outdated</c> — только пакеты, у которых в каталоге
    /// есть версия новее зафиксированной.
    /// </summary>
    private static int List(
        PackageArguments args, TextWriter stdout, TextWriter stderr, string? cacheDirectory)
    {
        var projectDir = ResolveProjectDirectory(args.ProjectPath);
        var manifest = LoadManifest(
            Path.Combine(projectDir, PackageLayout.ManifestFileName), projectDir);
        var dependencies = manifest.Dependencies;
        if (dependencies is null || dependencies.Count == 0)
        {
            stdout.WriteLine("Зависимостей нет: в typedbsl.json не заполнено поле dependencies.");
            return ExitOk;
        }

        var layout = new PackageLayout(projectDir);
        var lockFile = LoadLock(layout);

        RegistryIndex? index = null;
        try
        {
            index = CreateRegistry(args, cacheDirectory).GetIndex();
        }
        catch (PackageException ex)
        {
            if (args.Outdated)
            {
                stderr.WriteLine($"Ошибка: каталог пакетов недоступен: {ex.Message}");
                return ExitError;
            }
            stderr.WriteLine(
                $"Предупреждение: каталог пакетов недоступен ({ex.Message}) — колонка «Последняя» пустая.");
        }

        var rows = new List<string[]>();
        foreach (var (name, dependency) in dependencies)
        {
            lockFile.Packages.TryGetValue(name, out var locked);
            var latest = index is not null && index.Packages.TryGetValue(name, out var summary)
                ? summary.Latest
                : null;

            if (args.Outdated)
            {
                if (locked is null || latest is null) continue;
                if (!SemVer.TryParse(locked.Version, out var current)) continue;
                if (!SemVer.TryParse(latest, out var newest)) continue;
                if (newest <= current) continue;
            }

            rows.Add(new[]
            {
                name,
                dependency.IsPath ? "path:" + dependency.Path : dependency.Version ?? "",
                locked?.Version ?? "—",
                latest ?? "—",
                ModulesSummary(name, dependency, locked, layout),
            });
        }

        if (rows.Count == 0)
        {
            stdout.WriteLine(args.Outdated
                ? "Все пакеты актуальны: в каталоге нет версий новее зафиксированных."
                : "Зависимостей нет.");
            return ExitOk;
        }

        PrintTable(rows, stdout);
        return ExitOk;
    }

    /// <summary>
    /// Что пакет даёт в сборку: модули-источники и внешние декларации
    /// (<c>external: true</c>) его манифеста; <c>publish: false</c> не в счёт.
    /// «—» — пакет ещё не установлен (или path-каталога нет на диске).
    /// </summary>
    private static string ModulesSummary(
        string name, PackageDependency dependency, LockedPackage? locked, PackageLayout layout)
    {
        var manifestPath = dependency.IsPath
            ? Path.Combine(
                layout.ProjectDirectory,
                dependency.Path!.Replace('/', Path.DirectorySeparatorChar),
                PackageLayout.ManifestFileName)
            : locked is not null ? layout.PackageManifestPath(name, locked.Version) : null;

        if (manifestPath is null || !File.Exists(manifestPath)) return "—";

        try
        {
            var manifest = ProjectManifest.Load(manifestPath);
            var sources = 0;
            var declarations = 0;
            foreach (var module in manifest.Modules)
            {
                if (module.Publish == false) continue;
                if (module.External) declarations++;
                else sources++;
            }
            return $"{sources} источн., {declarations} декл.";
        }
        catch (Exception ex) when (ex is JsonException or InvalidOperationException or System.IO.IOException)
        {
            return "?";
        }
    }

    private static void PrintTable(List<string[]> rows, TextWriter stdout)
    {
        var widths = new int[ListHeaders.Length];
        for (var column = 0; column < ListHeaders.Length; column++)
        {
            widths[column] = ListHeaders[column].Length;
            foreach (var row in rows)
                widths[column] = Math.Max(widths[column], row[column].Length);
        }

        stdout.WriteLine(FormatRow(ListHeaders, widths));
        foreach (var row in rows)
            stdout.WriteLine(FormatRow(row, widths));
    }

    private static string FormatRow(string[] cells, int[] widths)
    {
        var parts = new string[cells.Length];
        for (var column = 0; column < cells.Length; column++)
            parts[column] = column == cells.Length - 1
                ? cells[column]
                : cells[column].PadRight(widths[column]);
        return string.Join("  ", parts).TrimEnd();
    }

    // ── search ──────────────────────────────────────────────────────────────

    /// <summary><c>package search [запрос]</c>: отбор по <c>index.json</c> — имя или описание.</summary>
    private static int Search(PackageArguments args, TextWriter stdout, string? cacheDirectory)
    {
        var query = args.Positional.Count > 0 ? string.Join(" ", args.Positional) : null;
        var index = CreateRegistry(args, cacheDirectory).GetIndex();

        var found = index.Packages
            .Where(pair => query is null
                || pair.Key.Contains(query, StringComparison.OrdinalIgnoreCase)
                || (pair.Value.Description ?? "").Contains(query, StringComparison.OrdinalIgnoreCase))
            .OrderBy(pair => pair.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (found.Count == 0)
        {
            stdout.WriteLine(query is null
                ? "Каталог пакетов пуст."
                : $"В каталоге ничего не найдено по запросу '{query}'.");
            return ExitOk;
        }

        foreach (var (name, summary) in found)
        {
            stdout.WriteLine(string.IsNullOrWhiteSpace(summary.Description)
                ? $"{name} {summary.Latest ?? "—"}"
                : $"{name} {summary.Latest ?? "—"} — {summary.Description}");
        }
        return ExitOk;
    }

    // ── info ────────────────────────────────────────────────────────────────

    /// <summary><c>package info &lt;имя&gt;</c>: описание, репозиторий и все версии пакета.</summary>
    private static int Info(PackageArguments args, TextWriter stdout, string? cacheDirectory)
    {
        if (args.Positional.Count != 1)
            throw new PackageException("Укажите имя пакета: typedbsl package info <имя>.");

        var entry = CreateRegistry(args, cacheDirectory).GetPackage(args.Positional[0]);
        stdout.WriteLine($"Пакет: {entry.Name}");
        if (!string.IsNullOrWhiteSpace(entry.Description))
            stdout.WriteLine($"Описание: {entry.Description}");
        stdout.WriteLine($"Репозиторий: {entry.Repository}");
        stdout.WriteLine("Версии:");

        foreach (var (version, details) in entry.Versions)
        {
            var commit = details.Commit.Length > 8 ? details.Commit[..8] : details.Commit;
            var path = string.IsNullOrWhiteSpace(details.Path) ? "." : details.Path;
            var parts = new List<string> { $"коммит {commit}", $"путь {path}" };
            if (details.Files is { } files) parts.Add($"файлов {files}");
            if (details.Size is { } size) parts.Add($"{size} байт");
            stdout.WriteLine($"  {version}  {string.Join(", ", parts)}");
        }
        return ExitOk;
    }

    // ── update ──────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>package update [имя…]</c>: пересборка lock в рамках объявленных
    /// диапазонов. Имена, для которых версия выбирается заново по каталогу,
    /// уходят в <see cref="InstallOptions.Update"/>: остальные пакеты остаются
    /// как в lock.
    /// </summary>
    private static int Update(
        PackageArguments args, TextWriter stdout, string? cacheDirectory, IPackageArchiveSource? archives)
    {
        var projectDir = ResolveProjectDirectory(args.ProjectPath);
        var manifest = LoadManifest(
            Path.Combine(projectDir, PackageLayout.ManifestFileName), projectDir);
        var dependencies = manifest.Dependencies;

        var available = dependencies is null
            ? new List<string>()
            : dependencies.Where(pair => !pair.Value.IsPath).Select(pair => pair.Key).ToList();

        if (available.Count == 0)
        {
            stdout.WriteLine("Зависимостей-пакетов нет: обновлять нечего.");
            return ExitOk;
        }

        var names = args.Positional.Count > 0 ? args.Positional.ToList() : available;
        foreach (var name in names)
        {
            if (available.Contains(name)) continue;
            throw new PackageException(dependencies?.ContainsKey(name) == true
                ? $"Пакет '{name}' — локальный (path): обновлять в нём нечего."
                : $"Пакет '{name}' не указан в dependencies.");
        }

        var layout = new PackageLayout(projectDir);
        var before = LoadLock(layout);
        var result = CreateInstaller(args, cacheDirectory, archives).Install(
            projectDir,
            new InstallOptions
            {
                Offline = args.Offline,
                Force = args.Force,
                Update = new HashSet<string>(names, StringComparer.Ordinal),
            });

        foreach (var package in result.Packages)
        {
            var previous = before.Packages.TryGetValue(package.Name, out var locked)
                ? locked.Version
                : null;
            var note = previous == package.Version
                ? "без изменений"
                : $"{previous ?? "—"} → {package.Version}";
            stdout.WriteLine($"  {package.Name} {note}");
        }

        stdout.WriteLine(result.LockChanged
            ? "typedbsl.lock.json обновлён."
            : "typedbsl.lock.json актуален.");
        return ExitOk;
    }

    // ── publish ─────────────────────────────────────────────────────────────

    /// <summary>
    /// <c>package publish [--version X] [--path &lt;подкаталог&gt;] [--out &lt;file&gt;]</c>:
    /// готовый JSON записи каталога (<c>packages/&lt;name&gt;.json</c>) — в stdout
    /// или в <c>--out</c>. PR в каталог и его CI-валидация — отдельным шагом,
    /// поэтому команда не пишет в сеть: каталог читается только чтобы учесть
    /// уже опубликованные версии (недоступен — собираем без них).
    /// </summary>
    private static int Publish(
        PackageArguments args, TextWriter stdout, TextWriter stderr, string? cacheDirectory)
    {
        var repositoryDir = ResolveProjectDirectory(args.ProjectPath);
        var packageDir = args.Path is null
            ? repositoryDir
            : Path.GetFullPath(Path.Combine(repositoryDir, args.Path));

        // Имя пакета знает его манифест — по нему ищем уже опубликованные версии.
        // Нет имени (или оно не годится) — пусть скажет PackagePublisher.
        var manifest = LoadManifest(
            Path.Combine(packageDir, PackageLayout.ManifestFileName), packageDir);
        var name = manifest.Name?.Trim() ?? "";

        PackageEntry? existing = null;
        if (name.Length > 0 && PackageLayout.IsValidPackageName(name))
        {
            try
            {
                existing = CreateRegistry(args, cacheDirectory).FindPackage(name);
            }
            catch (PackageException ex)
            {
                stderr.WriteLine(
                    $"Предупреждение: каталог пакетов недоступен ({ex.Message}) — " +
                    "запись собрана без учёта уже опубликованных версий.");
            }
        }

        var entry = new PackagePublisher().Publish(new PublishOptions
        {
            PackageDirectory = packageDir,
            Version = args.Version,
            Existing = existing,
        });

        if (args.OutPath is not null)
        {
            entry.Save(args.OutPath);
            stdout.WriteLine(
                $"Запись каталога сохранена: {args.OutPath} " +
                $"(пакет {entry.Name}, версий: {entry.Versions.Count}).");
        }
        else
        {
            stdout.WriteLine(entry.Serialize());
        }

        stderr.WriteLine(
            $"Дальше: положите запись в packages/{entry.Name}.json каталога-репозитория " +
            "и отправьте PR (валидация — в CI каталога).");
        return ExitOk;
    }

    // ── справка ─────────────────────────────────────────────────────────────

    private static void PrintHelp(TextWriter stdout)
    {
        stdout.WriteLine("Пакеты TypedBSL: каталог, зависимости проекта, публикация.");
        stdout.WriteLine();
        stdout.WriteLine("Использование:");
        stdout.WriteLine("  typedbsl package add <имя>[@<версия>] [--path <каталог>]");
        stdout.WriteLine("  typedbsl package install|restore [--locked] [--force] [--offline]");
        stdout.WriteLine("  typedbsl package remove <имя>");
        stdout.WriteLine("  typedbsl package list [--outdated]");
        stdout.WriteLine("  typedbsl package search [запрос]");
        stdout.WriteLine("  typedbsl package info <имя>");
        stdout.WriteLine("  typedbsl package update [имя…]");
        stdout.WriteLine("  typedbsl package publish [--version X] [--path <подкаталог>] [--out <file>]");
        stdout.WriteLine();
        stdout.WriteLine("Флаги:");
        stdout.WriteLine("  --project <dir|typedbsl.json>  Каталог проекта (по умолчанию текущий)");
        stdout.WriteLine("  --registry <dir|url>           Источник каталога (или TYPEDBSL_REGISTRY)");
        stdout.WriteLine("  --version <X>                  (publish) Версия пакета; по умолчанию — тег на HEAD");
        stdout.WriteLine("  --path <dir>                   (add) Локальная зависимость; (publish) подкаталог пакета");
        stdout.WriteLine("  --out <file>                   (publish) Записать запись каталога в файл");
        stdout.WriteLine("  --locked                       (install) Не менять typedbsl.lock.json (для CI)");
        stdout.WriteLine("  --force                        Переустановить пакеты, даже если уже на диске");
        stdout.WriteLine("  --offline                      Не обращаться к сети (только кэш)");
        stdout.WriteLine("  --refresh                      Перечитать каталог, не глядя на TTL кэша");
        stdout.WriteLine("  --outdated                     (list) Только пакеты с версией новее зафиксированной");
        stdout.WriteLine("  -h, --help                     Показать эту справку");
        stdout.WriteLine();
        stdout.WriteLine("Коды выхода: 0 — успех, 1 — ошибка резолва/сети/конфликт, 2 — ошибка аргументов.");
    }
}
