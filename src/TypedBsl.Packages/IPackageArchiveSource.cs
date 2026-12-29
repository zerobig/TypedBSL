namespace TypedBsl.Packages;

/// <summary>
/// Откуда взять zip-архив репозитория на конкретном коммите. Абстракция нужна
/// ровно для двух вещей: <c>codeload.github.com</c> (без API-лимитов и без git
/// на машине) и тесты без сети — они подставляют архивы из локального каталога.
/// </summary>
public interface IPackageArchiveSource
{
    /// <summary>
    /// Локальный путь к zip-архиву репозитория <paramref name="repo"/>
    /// (<c>owner/name</c>) на коммите <paramref name="commit"/>. Скачанный архив
    /// остаётся в кэше — повторный вызов в сеть не идёт.
    /// </summary>
    string GetArchive(string repo, string commit);
}

/// <summary>Имя файла архива: <c>&lt;owner&gt;/&lt;repo&gt;@&lt;commit&gt;.zip</c>.</summary>
internal static class ArchiveFileName
{
    public static string For(string repo, string commit)
        => repo.Replace('\\', '/').Trim('/') + "@" + commit + ".zip";
}

/// <summary>
/// Архивы из локального каталога: <c>&lt;dir&gt;/&lt;owner&gt;/&lt;repo&gt;@&lt;commit&gt;.zip</c>.
/// Ими пользуются тесты (сеть запрещена) и зеркала внутри сети.
/// </summary>
public sealed class LocalArchiveSource : IPackageArchiveSource
{
    private readonly string _directory;

    public LocalArchiveSource(string directory) => _directory = Path.GetFullPath(directory);

    public string GetArchive(string repo, string commit)
    {
        var path = Path.Combine(
            _directory, ArchiveFileName.For(repo, commit).Replace('/', Path.DirectorySeparatorChar));
        if (!File.Exists(path))
            throw new PackageException(
                $"Архив пакета не найден: {path} (репозиторий {repo}, коммит {commit}).");
        return path;
    }
}

/// <summary>
/// Архивы с GitHub: <c>https://codeload.github.com/&lt;owner&gt;/&lt;repo&gt;/zip/&lt;commit&gt;</c>.
/// Скачанное кладётся в <c>%LOCALAPPDATA%/TypedBSL/archives/</c>: один пакет в
/// разных проектах не качается дважды.
/// </summary>
public sealed class GitHubArchiveSource : IPackageArchiveSource
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromMinutes(5) };

    private readonly HttpClient _http;
    private readonly string _cacheDirectory;

    public GitHubArchiveSource(string? cacheDirectory = null, HttpClient? http = null)
    {
        _cacheDirectory = cacheDirectory ?? PackageCachePaths.Archives;
        _http = http ?? SharedHttp;
    }

    public string GetArchive(string repo, string commit)
    {
        var path = Path.Combine(
            _cacheDirectory, ArchiveFileName.For(repo, commit).Replace('/', Path.DirectorySeparatorChar));
        if (File.Exists(path)) return path;

        var url = $"https://codeload.github.com/{repo.Trim('/')}/zip/{commit}";
        try
        {
            using var response = _http
                .GetAsync(url, HttpCompletionOption.ResponseHeadersRead).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
                throw new PackageException(
                    $"Не удалось скачать {url}: сервер ответил {(int)response.StatusCode}.");

            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            using (var stream = response.Content.ReadAsStreamAsync().GetAwaiter().GetResult())
            using (var file = File.Create(temp))
            {
                stream.CopyTo(file);
            }
            File.Move(temp, path, overwrite: true);
            return path;
        }
        catch (PackageException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PackageException($"Не удалось скачать {url}: {ex.Message}", ex);
        }
    }
}
