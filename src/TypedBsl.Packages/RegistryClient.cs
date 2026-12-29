using TypedBsl.Compiler.Packages;

namespace TypedBsl.Packages;

/// <summary>
/// Настройки доступа к каталогу пакетов: откуда читать (<c>--registry</c> или
/// env <c>TYPEDBSL_REGISTRY</c>), где кэш и разрешена ли сеть.
/// </summary>
public sealed class RegistryOptions
{
    /// <summary>Каталог по умолчанию — репозиторий <c>zerobig/TypedBSL.registry</c>.</summary>
    public const string DefaultRegistryUrl =
        "https://raw.githubusercontent.com/zerobig/TypedBSL.registry/main/";

    /// <summary>Переменная окружения — корпоративное зеркало или тестовый каталог.</summary>
    public const string RegistryEnvironmentVariable = "TYPEDBSL_REGISTRY";

    /// <summary>
    /// Адрес каталога: локальный каталог (<c>dir</c>), URL (<c>https://…</c>).
    /// <c>null</c> — env <c>TYPEDBSL_REGISTRY</c>, иначе <see cref="DefaultRegistryUrl"/>.
    /// </summary>
    public string? Registry { get; init; }

    /// <summary>Каталог кэша каталога; по умолчанию <c>%LOCALAPPDATA%/TypedBSL/registry</c>.</summary>
    public string? CacheDirectory { get; init; }

    /// <summary>Не ходить в сеть: только кэш (и локальный каталог — он и так на диске).</summary>
    public bool Offline { get; init; }

    /// <summary>Перечитать каталог, даже если кэш свежий.</summary>
    public bool Refresh { get; init; }

    /// <summary>Сколько живёт кэш каталога (docs/design/packages.md §2.3: сутки).</summary>
    public TimeSpan CacheTtl { get; init; } = TimeSpan.FromHours(24);

    /// <summary>Готовый <see cref="HttpClient"/> (тесты, прокси); <c>null</c> — общий.</summary>
    public HttpClient? Http { get; init; }
}

/// <summary>
/// Чтение каталога пакетов: <c>index.json</c> и <c>packages/&lt;name&gt;.json</c>.
/// Источник — локальный каталог-фикстура (тесты и корпоративные зеркала) или
/// URL; для URL файлы кладутся в кэш с TTL, поэтому <c>package install</c>
/// без новых зависимостей в сеть не ходит.
/// </summary>
public sealed class RegistryClient
{
    private static readonly HttpClient SharedHttp = new() { Timeout = TimeSpan.FromSeconds(30) };

    private readonly RegistryOptions _options;
    private readonly string _source;
    private readonly string? _localDirectory;
    private readonly string _cacheDirectory;

    public RegistryClient(RegistryOptions? options = null)
    {
        _options = options ?? new RegistryOptions();

        var source = _options.Registry
                     ?? Environment.GetEnvironmentVariable(RegistryOptions.RegistryEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(source)) source = RegistryOptions.DefaultRegistryUrl;
        _source = source!.Trim();

        _localDirectory = ResolveLocalDirectory(_source);
        _cacheDirectory = _options.CacheDirectory ?? DefaultCacheDirectory();
    }

    /// <summary>Адрес каталога, с которым работает клиент (для сообщений).</summary>
    public string Source => _source;

    private HttpClient Http => _options.Http ?? SharedHttp;

    public RegistryIndex GetIndex()
        => RegistryIndex.Parse(
            ReadOrNull("index.json")
            ?? throw new PackageException($"В каталоге пакетов ({_source}) нет 'index.json'."));

    public PackageEntry GetPackage(string name)
        => FindPackage(name)
           ?? throw new PackageException($"Пакет '{name}' не найден в каталоге ({_source}).");

    /// <summary>
    /// Запись пакета или <c>null</c>, если в каталоге её ещё нет: для
    /// <c>package publish</c> отсутствие записи — первая публикация, а не ошибка.
    /// </summary>
    public PackageEntry? FindPackage(string name)
    {
        if (!PackageLayout.IsValidPackageName(name))
            throw new PackageException(
                $"Недопустимое имя пакета '{name}' (годятся буквы, цифры, '-', '_', '.').");

        var text = ReadOrNull($"packages/{name}.json");
        return text is null ? null : PackageEntry.Parse(text);
    }

    /// <summary>
    /// Текст файла каталога: из локального каталога как есть, из URL — через
    /// кэш (<c>--offline</c> — только кэш, <c>--refresh</c> — мимо кэша).
    /// <c>null</c> — такого файла в каталоге нет.
    /// </summary>
    private string? ReadOrNull(string relative)
    {
        if (_localDirectory is not null)
        {
            var path = Path.Combine(_localDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
            if (!File.Exists(path)) return null;
            return File.ReadAllText(path);
        }

        var cached = Path.Combine(_cacheDirectory, relative.Replace('/', Path.DirectorySeparatorChar));
        if (!_options.Refresh && File.Exists(cached) && (_options.Offline || IsFresh(cached)))
            return File.ReadAllText(cached);

        if (_options.Offline)
            throw new PackageException(
                $"Каталог пакетов недоступен в --offline: в кэше нет '{relative}'. " +
                "Подключите сеть или выполните команду без --offline.");

        var url = _source.TrimEnd('/') + "/" + relative;
        string text;
        try
        {
            using var response = Http.GetAsync(url).GetAwaiter().GetResult();
            if (!response.IsSuccessStatusCode)
            {
                if (response.StatusCode == System.Net.HttpStatusCode.NotFound) return null;
                throw new PackageException(
                    $"Не удалось получить {url}: сервер ответил {(int)response.StatusCode}.");
            }
            text = response.Content.ReadAsStringAsync().GetAwaiter().GetResult();
        }
        catch (PackageException)
        {
            throw;
        }
        catch (Exception ex)
        {
            throw new PackageException($"Не удалось получить {url}: {ex.Message}", ex);
        }

        SaveCache(cached, text);
        return text;
    }

    private bool IsFresh(string path)
        => DateTime.UtcNow - File.GetLastWriteTimeUtc(path) < _options.CacheTtl;

    /// <summary>Пишем через временный файл: прерванная запись не оставит битый кэш.</summary>
    private static void SaveCache(string path, string text)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            var temp = path + ".tmp";
            File.WriteAllText(temp, text);
            File.Move(temp, path, overwrite: true);
        }
        catch (IOException)
        {
            // Кэш — не цель операции: не записали (нет прав, гонка) — прочитаем
            // из сети в следующий раз, но текущий ответ уже есть.
        }
    }

    private static string? ResolveLocalDirectory(string source)
    {
        if (source.StartsWith("file://", StringComparison.OrdinalIgnoreCase))
            return Path.GetFullPath(new Uri(source).LocalPath);

        // http(s) — сеть; всё остальное считаем каталогом: `--registry <dir>` —
        // основной способ тестов без сети и корпоративных зеркал.
        if (source.StartsWith("http://", StringComparison.OrdinalIgnoreCase) ||
            source.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            return null;

        return Path.GetFullPath(source);
    }

    private static string DefaultCacheDirectory() => PackageCachePaths.Registry;
}
