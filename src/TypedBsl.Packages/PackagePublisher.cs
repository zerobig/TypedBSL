using TypedBsl.Compiler;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Packages;

namespace TypedBsl.Packages;

/// <summary>Что публикуем.</summary>
public sealed class PublishOptions
{
    /// <summary>Каталог пакета — там, где лежит его <c>typedbsl.json</c>.</summary>
    public required string PackageDirectory { get; init; }

    /// <summary>Версия публикуемого пакета; <c>null</c> — из тега на HEAD.</summary>
    public string? Version { get; init; }

    /// <summary>
    /// Текущая запись <c>packages/&lt;name&gt;.json</c> каталога, если уже есть:
    /// из неё берутся описание и репозиторий, а опубликованная версия с другим
    /// содержимым — ошибка (версии в каталоге неизменяемы).
    /// </summary>
    public PackageEntry? Existing { get; init; }
}

/// <summary>
/// Подготовка записи каталога для публикации пакета (<c>typedbsl package publish</c>):
/// коммит и корень репозитория — через <c>git</c>, содержимое — по
/// закоммиченным файлам (<c>git ls-files</c>), проверка разбора модулей,
/// <c>contentHash</c>/<c>size</c>/<c>files</c>. PR в каталог (и CI-валидация) —
/// отдельным шагом, здесь только готовый JSON.
/// </summary>
public sealed class PackagePublisher
{
    public PackageEntry Publish(PublishOptions options)
    {
        var directory = Path.GetFullPath(options.PackageDirectory);
        var manifestPath = Path.Combine(directory, PackageLayout.ManifestFileName);
        if (!File.Exists(manifestPath))
            throw new PackageException(
                $"В каталоге {directory} нет typedbsl.json — публиковать нечего.");

        ProjectManifest manifest;
        try
        {
            manifest = ProjectManifest.Load(manifestPath);
        }
        catch (Exception ex)
        {
            throw new PackageException($"Не удалось загрузить typedbsl.json: {ex.Message}", ex);
        }

        var name = manifest.Name?.Trim() ?? "";
        if (string.IsNullOrEmpty(name))
            throw new PackageException(
                "В typedbsl.json пакета не задано имя ('name') — по нему пакет ищется в каталоге.");
        if (!PackageLayout.IsValidPackageName(name))
            throw new PackageException(
                $"Имя пакета '{name}' не годится как имя каталога (годятся буквы, цифры, '-', '_', '.').");

        CheckModules(manifest, directory);

        var (toplevel, commit, relative) = GitContext(directory);
        EnsureCommitted(toplevel, relative);

        var files = CommittedFiles(toplevel, relative);
        var include = new HashSet<string>(files, StringComparer.Ordinal);
        var contentHash = ContentHash.Compute(directory, include.Contains);
        long size = 0;
        foreach (var file in files)
            size += new FileInfo(Path.Combine(directory, file)).Length;

        var version = ResolveVersion(options.Version, toplevel, name);
        var details = new PackageVersionEntry
        {
            Commit = commit,
            Path = relative == "." ? null : relative,
            ContentHash = contentHash,
            Size = size,
            Files = files.Count,
        };

        var existing = options.Existing;
        if (existing?.FindVersion(version) is { } published)
        {
            if (published.Commit == commit && (published.ContentHash ?? "") == contentHash)
                return existing;   // уже опубликовано ровно это — повтор не ломает каталог

            throw new PackageException(
                $"Версия {version} пакета '{name}' уже опубликована (коммит {published.Commit}, " +
                $"contentHash {published.ContentHash}), а содержимое изменилось. " +
                "Опубликуйте новую версию: версии в каталоге неизменяемы.");
        }

        var entry = new PackageEntry
        {
            Name = name,
            Description = existing?.Description ?? "",
            Repository = string.IsNullOrWhiteSpace(existing?.Repository)
                ? ResolveRepository(toplevel)
                : existing!.Repository,
        };

        var versions = new Dictionary<string, PackageVersionEntry>();
        if (existing is not null)
        {
            foreach (var (key, value) in existing.Versions) versions[key] = value;
        }
        versions[version] = details;
        entry.Versions = OrderVersions(versions);
        return entry;
    }

    // ── проверки ────────────────────────────────────────────────────────────

    /// <summary>
    /// Все модули манифеста на месте и разбираются парсером TypedBSL: пакет,
    /// который не собирается у автора, не должен ломать сборку потребителя.
    /// </summary>
    private static void CheckModules(ProjectManifest manifest, string directory)
    {
        var parser = new BslParserService();
        foreach (var module in manifest.Modules)
        {
            var display = string.IsNullOrWhiteSpace(module.Name) ? module.File : module.Name;
            var path = Path.Combine(directory, module.File.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path))
                throw new PackageException($"Модуль '{display}': файл не найден: {module.File}");

            var parsed = parser.Parse(File.ReadAllText(path), path);
            if (parsed.Success) continue;

            var first = parsed.Errors[0];
            throw new PackageException(
                $"Модуль '{display}' ({module.File}): ошибка разбора, строка {first.Line}, " +
                $"позиция {first.Column}: {first.Message}");
        }
    }

    // ── git ─────────────────────────────────────────────────────────────────

    /// <summary>Корень репозитория, коммит HEAD и путь пакета внутри репозитория.</summary>
    private static (string Toplevel, string Commit, string Relative) GitContext(string directory)
    {
        var toplevel = GitCli.Run(directory, "rev-parse", "--show-toplevel").Trim();
        var commit = GitCli.Run(directory, "rev-parse", "HEAD").Trim();
        var relative = Path.GetRelativePath(toplevel, directory).Replace('\\', '/');
        return (toplevel, commit, relative);
    }

    /// <summary>
    /// Версия прибита к коммиту, поэтому незакоммиченное в пакете — ошибка:
    /// иначе хеш считался бы по одному, а в архив попало бы другое.
    /// </summary>
    private static void EnsureCommitted(string toplevel, string relative)
    {
        var status = GitCli.Run(toplevel, "status", "--porcelain", "--", relative);
        var dirty = status
            .Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Take(3)
            .ToList();
        if (dirty.Count == 0) return;

        throw new PackageException(
            $"В пакете есть незакоммиченные изменения ({string.Join("; ", dirty)}). " +
            "Закоммитьте их: версия каталога прибита к коммиту, а не к рабочей копии.");
    }

    /// <summary>Файлы пакета, закоммиченные в git (пути — относительно каталога пакета).</summary>
    private static List<string> CommittedFiles(string toplevel, string relative)
    {
        var output = GitCli.Run(toplevel, "ls-files", "-z", "--", relative);
        var prefix = relative == "." ? "" : relative.TrimEnd('/') + "/";

        var files = new List<string>();
        foreach (var entry in output.Split('\0', StringSplitOptions.RemoveEmptyEntries))
        {
            var path = entry.Replace('\\', '/');
            if (prefix.Length > 0)
            {
                if (!path.StartsWith(prefix, StringComparison.Ordinal)) continue;
                path = path[prefix.Length..];
            }
            files.Add(path);
        }

        if (files.Count == 0)
            throw new PackageException("В пакете нет закоммиченных файлов — публиковать нечего.");

        return files;
    }

    // ── версия и репозиторий ────────────────────────────────────────────────

    private static string ResolveVersion(string? requested, string toplevel, string name)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            if (!SemVer.TryParse(requested, out var given))
                throw new PackageException(
                    $"Некорректная версия '{requested}' (ожидается MAJOR.MINOR.PATCH, например 0.5.0).");
            return given.ToString();
        }

        if (GitCli.TryRun(
                toplevel, new[] { "describe", "--tags", "--exact-match" },
                out var tag, out _, out var exitCode) && exitCode == 0)
        {
            var text = tag.Trim().TrimStart('v', 'V');
            if (SemVer.TryParse(text, out var tagged)) return tagged.ToString();

            throw new PackageException(
                $"Тег '{tag.Trim()}' на HEAD не похож на версию (ожидается v1.2.3 или 1.2.3). " +
                "Укажите версию явно: --version X.");
        }

        throw new PackageException(
            $"Не задана версия пакета '{name}': укажите --version X (тега на HEAD нет).");
    }

    /// <summary>Репозиторий-источник из <c>git remote get-url origin</c>.</summary>
    private static string ResolveRepository(string toplevel)
    {
        if (!GitCli.TryRun(
                toplevel, new[] { "remote", "get-url", "origin" },
                out var remote, out _, out var exitCode) || exitCode != 0 ||
            string.IsNullOrWhiteSpace(remote))
        {
            throw new PackageException(
                "Не удалось определить репозиторий пакета: в репозитории нет remote 'origin'. " +
                "Добавьте его (git remote add origin …) — каталогу нужен адрес источника.");
        }

        var url = remote.Trim();
        // git@github.com:zerobig/zod-1c.git → https://github.com/zerobig/zod-1c
        var colon = url.StartsWith("git@", StringComparison.OrdinalIgnoreCase)
            ? url.IndexOf(':')
            : -1;
        if (colon > 0)
            url = "https://" + url[4..colon] + "/" + url[(colon + 1)..];
        if (url.EndsWith(".git", StringComparison.OrdinalIgnoreCase)) url = url[..^4];
        return url.TrimEnd('/');
    }

    /// <summary>Версии в записи — по возрастанию SemVer: дифф каталога читается глазами.</summary>
    private static Dictionary<string, PackageVersionEntry> OrderVersions(
        Dictionary<string, PackageVersionEntry> versions)
    {
        return versions
            .OrderBy(pair => SemVer.TryParse(pair.Key, out _) ? 0 : 1)
            .ThenBy(pair => SemVer.TryParse(pair.Key, out var parsed) ? parsed : default)
            .ThenBy(pair => pair.Key, StringComparer.Ordinal)
            .ToDictionary(pair => pair.Key, pair => pair.Value);
    }
}
