using System.IO.Compression;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Packages;

namespace TypedBsl.Packages;

/// <summary>Флаги <c>typedbsl package install</c>.</summary>
public sealed class InstallOptions
{
    /// <summary>
    /// <c>--locked</c>: <c>typedbsl.lock.json</c> менять нельзя (CI). Если для
    /// установки пришлось бы пересобрать lock — ошибка, файлы не трогаем.
    /// </summary>
    public bool Locked { get; init; }

    /// <summary><c>--force</c>: переустановить пакеты, даже если уже лежат на диске.</summary>
    public bool Force { get; init; }

    /// <summary>
    /// <c>--offline</c>: ни каталог, ни архивы не запрашиваются из сети —
    /// только кэш и уже установленное.
    /// </summary>
    public bool Offline { get; init; }

    /// <summary>
    /// Имена пакетов, для которых версия выбирается заново по каталогу
    /// (<c>package update</c>): их записи в <c>typedbsl.lock.json</c> не
    /// считаются источником истины. Остальные пакеты остаются как в lock.
    /// </summary>
    public IReadOnlySet<string>? Update { get; init; }
}

/// <summary>Пакет, зафиксированный в <c>typedbsl.lock.json</c>.</summary>
/// <param name="Name">Имя пакета из <c>dependencies</c>.</param>
/// <param name="Version">Зафиксированная версия.</param>
/// <param name="Commit">Коммит репозитория-источника.</param>
/// <param name="FromCatalog"><c>true</c> — версия выбрана по каталогу в этот запуск, <c>false</c> — взята из lock.</param>
public sealed record InstalledPackage(string Name, string Version, string Commit, bool FromCatalog);

/// <summary>Что сделал <see cref="PackageInstaller.Install"/>.</summary>
public sealed class InstallResult
{
    /// <summary>Записи lock в порядке <c>dependencies</c> манифеста.</summary>
    public IReadOnlyList<InstalledPackage> Packages { get; init; } = Array.Empty<InstalledPackage>();

    /// <summary>Пакеты, содержимое которых переустановлено в этот запуск.</summary>
    public IReadOnlyList<string> Changed { get; init; } = Array.Empty<string>();

    /// <summary><c>typedbsl.lock.json</c> изменился (и записан).</summary>
    public bool LockChanged { get; init; }
}

/// <summary>
/// Установка зависимостей проекта-потребителя: <c>typedbsl.json</c> →
/// каталог → архив → <c>.typedbsl/packages/&lt;имя&gt;/&lt;версия&gt;/</c> →
/// <c>typedbsl.lock.json</c>. Сеть — только здесь (компилятор и LSP читают
/// готовое). Порядок: план → проверка <c>--locked</c> → скачивание и
/// распаковка → lock и чистка лишнего.
/// </summary>
public sealed class PackageInstaller
{
    private readonly RegistryClient _registry;
    private readonly IPackageArchiveSource _archives;

    public PackageInstaller(RegistryClient registry, IPackageArchiveSource archives)
    {
        _registry = registry;
        _archives = archives;
    }

    public InstallResult Install(string projectDirectory, InstallOptions? options = null)
    {
        options ??= new InstallOptions();
        var layout = new PackageLayout(projectDirectory);
        var manifest = LoadManifest(layout);
        var oldLock = LoadLock(layout);

        var plan = BuildPlan(manifest, oldLock, options);
        var lockChanged = !LockMatches(oldLock, plan);

        // --locked проверяем до любых изменений на диске: CI должен упасть, а
        // не получить наполовину переписанный проект.
        if (options.Locked && lockChanged)
            throw new PackageException(
                "typedbsl.lock.json не соответствует typedbsl.json: нужна установка пакетов. " +
                "Выполните: typedbsl package install (без --locked), затем закоммитьте lock.");

        var changed = new List<string>();
        foreach (var item in plan)
        {
            if (!options.Force && IsInstalled(layout, item)) continue;

            if (options.Offline)
                throw new PackageException(
                    $"Пакет '{item.Name}' {item.Version} не установлен, а --offline запрещает скачивание. " +
                    "Подключите сеть или установите пакеты заранее.");

            InstallOne(layout, item);
            changed.Add(item.Name);
        }

        var newLock = BuildLock(plan);
        Cleanup(layout, newLock);

        if (lockChanged && !options.Locked)
            newLock.Save(layout.LockFilePath);

        return new InstallResult
        {
            Packages = plan.Select(i => new InstalledPackage(i.Name, i.Version, i.Source.Commit, i.FromCatalog)).ToList(),
            Changed = changed,
            LockChanged = lockChanged && !options.Locked,
        };
    }

    // ── план ────────────────────────────────────────────────────────────────

    /// <summary>Что должно быть установлено по <c>dependencies</c> манифеста.</summary>
    private sealed record PlanItem(
        string Name,
        string Requested,
        string Version,
        LockedPackageSource Source,
        string? ExpectedHash,
        bool FromCatalog);

    private List<PlanItem> BuildPlan(
        ProjectManifest manifest, LockFile oldLock, InstallOptions options)
    {
        var plan = new List<PlanItem>();
        if (manifest.Dependencies is null) return plan;

        foreach (var (name, dependency) in manifest.Dependencies)
        {
            if (!PackageLayout.IsValidPackageName(name))
                throw new PackageException(
                    $"Недопустимое имя пакета '{name}' в dependencies: имя становится " +
                    "каталогом в .typedbsl/packages (годятся буквы, цифры, '-', '_', '.').");

            // path-зависимость читается компилятором прямо из каталога: ни
            // каталог пакетов, ни lock для неё не нужны.
            if (dependency.IsPath) continue;

            var requested = dependency.Version ?? "";
            if (!VersionRange.TryParse(requested, out var range))
                throw new PackageException(
                    $"Зависимость '{name}': некорректный диапазон версии '{requested}' " +
                    "(ожидается 0.5.0, ^0.5.0 или ~0.5.0)." + VersionRange.PathHint(requested));

            // package update: для выбранных пакетов lock не источник истины —
            // версия подбирается заново по каталогу в пределах диапазона.
            var updating = options.Update is not null && options.Update.Contains(name);

            // Версия из lock — источник истины, пока попадает в диапазон: lock
            // коммитится, и install не должен молча поднимать версии.
            if (!updating &&
                oldLock.Packages.TryGetValue(name, out var locked) &&
                SemVer.TryParse(locked.Version, out var lockedVersion) &&
                range.IsMatch(lockedVersion) &&
                !string.IsNullOrEmpty(locked.Source.Commit))
            {
                plan.Add(new PlanItem(
                    name, requested, locked.Version, locked.Source, locked.ContentHash, FromCatalog: false));
                continue;
            }

            if (options.Offline)
                throw new PackageException(
                    $"Пакет '{name}': в typedbsl.lock.json нет подходящей записи, а для выбора " +
                    "версии по каталогу нужна сеть (--offline).");

            var entry = _registry.GetPackage(name);
            var (version, details) = SelectVersion(entry, range, name);
            plan.Add(new PlanItem(
                name,
                requested,
                version,
                new LockedPackageSource
                {
                    Type = "github",
                    Repo = RepoFromUrl(entry.Repository, name),
                    Path = details.Path,
                    Commit = details.Commit,
                },
                details.ContentHash,
                FromCatalog: true));
        }

        return plan;
    }

    /// <summary>
    /// Какая версия пакета ставится под диапазон: максимальная подходящая,
    /// при наличии стабильных — только среди них (pre-release ставится, лишь
    /// когда его требует сам диапазон).
    /// </summary>
    private static (string Version, PackageVersionEntry Details) SelectVersion(
        PackageEntry entry, VersionRange range, string name)
    {
        var candidates = new List<(SemVer Version, string Key, PackageVersionEntry Details)>();
        foreach (var (key, details) in entry.Versions)
        {
            if (SemVer.TryParse(key, out var version) && range.IsMatch(version))
                candidates.Add((version, key, details));
        }

        if (candidates.Count == 0)
            throw new PackageException(
                $"В каталоге нет версии пакета '{name}', подходящей под диапазон '{range}' " +
                $"(доступны: {string.Join(", ", entry.Versions.Keys.OrderBy(k => k, StringComparer.Ordinal))}).");

        var stable = candidates.Where(c => !c.Version.IsPreRelease).ToList();
        var pool = stable.Count > 0 ? stable : candidates;
        var best = pool[0];
        foreach (var candidate in pool)
        {
            if (candidate.Version > best.Version) best = candidate;
        }
        return (best.Key, best.Details);
    }

    /// <summary><c>https://github.com/zerobig/zod-1c(.git)</c> → <c>zerobig/zod-1c</c>.</summary>
    private static string RepoFromUrl(string repository, string name)
    {
        var url = (repository ?? "").Trim().TrimEnd('/');
        if (url.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) url = url[..^4];
        if (Uri.TryCreate(url, UriKind.Absolute, out var uri)) url = uri.AbsolutePath;
        var parts = url.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length < 2)
            throw new PackageException(
                $"Пакет '{name}': в каталоге некорректный repository '{repository}' " +
                "(ожидается https://github.com/<owner>/<repo>).");

        return parts[^2] + "/" + parts[^1];
    }

    // ── установка ───────────────────────────────────────────────────────────

    /// <summary>Пакет уже на диске и содержимое совпадает с ожидаемым.</summary>
    private static bool IsInstalled(PackageLayout layout, PlanItem item)
    {
        if (!File.Exists(layout.PackageManifestPath(item.Name, item.Version))) return false;
        if (item.ExpectedHash is null) return true;

        return string.Equals(
            ContentHash.Compute(layout.PackageDirectory(item.Name, item.Version)),
            item.ExpectedHash,
            StringComparison.Ordinal);
    }

    private void InstallOne(PackageLayout layout, PlanItem item)
    {
        if (string.IsNullOrEmpty(item.Source.Commit) || string.IsNullOrEmpty(item.Source.Repo))
            throw new PackageException(
                $"Пакет '{item.Name}' {item.Version}: в каталоге не заданы репозиторий или коммит.");

        var archive = _archives.GetArchive(item.Source.Repo, item.Source.Commit);
        var packageRoot = Path.Combine(layout.PackagesDirectory, item.Name);
        var tempRoot = Path.Combine(packageRoot, ".tmp-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);

        try
        {
            ZipFile.ExtractToDirectory(archive, tempRoot);
            var sourceDir = FindPackageDirectory(tempRoot, item);

            var actual = ContentHash.Compute(sourceDir);
            if (item.ExpectedHash is not null &&
                !string.Equals(actual, item.ExpectedHash, StringComparison.Ordinal))
            {
                throw new PackageException(
                    $"Пакет '{item.Name}' {item.Version}: содержимое не совпало с каталогом " +
                    $"(contentHash {actual}, ожидался {item.ExpectedHash}). Архив повреждён " +
                    "или запись в каталоге изменена — сообщите автору пакета.");
            }

            // Атомарная замена: поддерево пакета переносится на staging в
            // пределах .typedbsl/packages/<имя>/, затем каталоги переименовываются
            // (в пределах тома это одна операция файловой системы).
            var staging = Path.Combine(packageRoot, ".new-" + Guid.NewGuid().ToString("N"));
            Directory.Move(sourceDir, staging);

            var target = layout.PackageDirectory(item.Name, item.Version);
            if (Directory.Exists(target))
            {
                var old = target + ".old-" + Guid.NewGuid().ToString("N");
                Directory.Move(target, old);
                Directory.Move(staging, target);
                Directory.Delete(old, recursive: true);
            }
            else
            {
                Directory.Move(staging, target);
            }
        }
        finally
        {
            if (Directory.Exists(tempRoot)) Directory.Delete(tempRoot, recursive: true);
        }
    }

    /// <summary>
    /// Каталог пакета в распакованном архиве. Codeload GitHub кладёт всё в
    /// один верхний каталог <c>&lt;repo&gt;-&lt;commit&gt;/</c>, зеркала и
    /// самосборные архивы — без обёртки: пробуем оба варианта и берём тот, где
    /// по пути <c>path</c> из записи каталога есть <c>typedbsl.json</c>.
    /// </summary>
    private static string FindPackageDirectory(string tempRoot, PlanItem item)
    {
        var candidates = new List<string> { tempRoot };
        var dirs = Directory.GetDirectories(tempRoot);
        if (dirs.Length == 1 && Directory.GetFiles(tempRoot).Length == 0)
            candidates.Insert(0, dirs[0]);

        foreach (var candidate in candidates)
        {
            var directory = CombineWithPath(candidate, item.Source.Path, item);
            if (directory is not null &&
                File.Exists(Path.Combine(directory, PackageLayout.ManifestFileName)))
                return directory;
        }

        throw new PackageException(
            $"Пакет '{item.Name}' {item.Version}: в архиве нет typedbsl.json" +
            (string.IsNullOrWhiteSpace(item.Source.Path)
                ? "."
                : $" в подкаталоге '{item.Source.Path}'."));
    }

    /// <summary>Подставить <c>path</c> записи каталога; <c>null</c> — вывел за пределы архива.</summary>
    private static string? CombineWithPath(string baseDir, string? path, PlanItem item)
    {
        if (string.IsNullOrWhiteSpace(path)) return baseDir;

        var root = Path.GetFullPath(baseDir);
        var full = Path.GetFullPath(Path.Combine(root, path!.Replace('/', Path.DirectorySeparatorChar)));

        // path приходит из чужой записи каталога: `../..` не должен вывести за
        // пределы распакованного репозитория.
        if (!full.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new PackageException(
                $"Пакет '{item.Name}': path '{path}' указывает за пределы репозитория.");

        return full;
    }

    // ── lock и чистка ───────────────────────────────────────────────────────

    private static LockFile BuildLock(List<PlanItem> plan)
    {
        var lockFile = new LockFile();
        foreach (var item in plan)
        {
            lockFile.Packages[item.Name] = new LockedPackage
            {
                Requested = item.Requested,
                Version = item.Version,
                Source = item.Source,
                ContentHash = item.ExpectedHash,
            };
        }
        return lockFile;
    }

    /// <summary>Совпадает ли lock с планом — по всему, что влияет на сборку.</summary>
    private static bool LockMatches(LockFile oldLock, List<PlanItem> plan)
    {
        if (oldLock.Packages.Count != plan.Count) return false;

        foreach (var item in plan)
        {
            if (!oldLock.Packages.TryGetValue(item.Name, out var locked)) return false;
            if (locked.Version != item.Version) return false;
            if (locked.Requested != item.Requested) return false;
            if (locked.Source.Commit != item.Source.Commit) return false;
            if (locked.Source.Repo != item.Source.Repo) return false;
            if ((locked.Source.Path ?? "") != (item.Source.Path ?? "")) return false;
            if ((locked.ContentHash ?? "") != (item.ExpectedHash ?? "")) return false;
        }
        return true;
    }

    /// <summary>
    /// Убрать из <c>.typedbsl/packages/</c> то, чего больше нет в lock: старые
    /// версии пакета и пакеты, убранные из <c>dependencies</c>.
    /// </summary>
    private static void Cleanup(PackageLayout layout, LockFile newLock)
    {
        if (!Directory.Exists(layout.PackagesDirectory)) return;

        foreach (var packageDir in Directory.GetDirectories(layout.PackagesDirectory))
        {
            var name = Path.GetFileName(packageDir);
            if (!newLock.Packages.TryGetValue(name, out var locked))
            {
                Directory.Delete(packageDir, recursive: true);
                continue;
            }

            foreach (var versionDir in Directory.GetDirectories(packageDir))
            {
                if (Path.GetFileName(versionDir) != locked.Version)
                    Directory.Delete(versionDir, recursive: true);
            }
        }
    }

    private static ProjectManifest LoadManifest(PackageLayout layout)
    {
        var path = Path.Combine(layout.ProjectDirectory, PackageLayout.ManifestFileName);
        if (!File.Exists(path))
            throw new PackageException(
                $"В каталоге {layout.ProjectDirectory} нет typedbsl.json — это не проект TypedBSL.");

        try
        {
            return ProjectManifest.Load(path);
        }
        catch (Exception ex)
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
        catch (Exception ex)
        {
            throw new PackageException($"Не удалось загрузить typedbsl.lock.json: {ex.Message}", ex);
        }
    }
}
