using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypedBsl.Compiler.Packages;

/// <summary>
/// Модель <c>typedbsl.lock.json</c> — единственный источник истины для
/// компилятора: какие версии пакетов зафиксированы, из какого коммита и с
/// каким содержимым. Файл пишут <c>typedbsl package add/install/update</c>,
/// он коммитится вместе с <c>typedbsl.json</c>; компилятор в сеть не ходит.
/// </summary>
public sealed class LockFile
{
    public const int CurrentVersion = 1;

    /// <summary>Версия формата lock-файла (не версия пакета).</summary>
    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    /// <summary>Имя пакета → зафиксированная версия и источник.</summary>
    [JsonPropertyName("packages")]
    public Dictionary<string, LockedPackage> Packages { get; set; } = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // Кириллица в именах пакетов — как есть: lock читают глазами в диффе.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        // Необязательные поля (`source.path`, `contentHash`) не пишем, если их нет.
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        // Lock пишет только typedbsl — опечатка в имени поля означает
        // испорченный/чужой файл: лучше ошибка загрузки, чем молча
        // проигнорированная зависимость.
        UnmappedMemberHandling = System.Text.Json.Serialization.JsonUnmappedMemberHandling.Disallow,
    };

    public static LockFile Parse(string json)
    {
        var lockFile = JsonSerializer.Deserialize<LockFile>(json, Options)
                       ?? throw new InvalidOperationException("typedbsl.lock.json пуст.");

        if (lockFile.Version > CurrentVersion)
            throw new InvalidOperationException(
                $"Неподдерживаемая версия typedbsl.lock.json: {lockFile.Version} " +
                $"(поддерживается: {CurrentVersion}). Обновите typedbsl.");

        return lockFile;
    }

    public static LockFile Load(string path) => Parse(File.ReadAllText(path));

    public string Serialize() => JsonSerializer.Serialize(this, Options);

    public void Save(string path) => File.WriteAllText(path, Serialize());
}

/// <summary>
/// Запись lock-файла по одному пакету: что просили, что зафиксировали и на
/// каком содержимом.
/// </summary>
public sealed class LockedPackage
{
    /// <summary>Диапазон из <c>dependencies</c>, как его написал автор (<c>^0.5.0</c>).</summary>
    [JsonPropertyName("requested")]
    public string Requested { get; set; } = "";

    /// <summary>Зафиксированная версия (<c>0.5.0</c>); именно она лежит в <c>.typedbsl/packages/&lt;имя&gt;/&lt;версия&gt;</c>.</summary>
    [JsonPropertyName("version")]
    public string Version { get; set; } = "";

    [JsonPropertyName("source")]
    public LockedPackageSource Source { get; set; } = new();

    /// <summary>Хеш канонического дерева пакета (<see cref="ContentHash"/>).</summary>
    [JsonPropertyName("contentHash")]
    public string? ContentHash { get; set; }
}

/// <summary>Откуда взят пакет: репозиторий, подкаталог в нём и конкретный коммит.</summary>
public sealed class LockedPackageSource
{
    /// <summary>Тип источника: пока только <c>github</c>.</summary>
    [JsonPropertyName("type")]
    public string Type { get; set; } = "github";

    /// <summary>Репозиторий-источник: <c>zerobig/zod-1c</c>.</summary>
    [JsonPropertyName("repo")]
    public string Repo { get; set; } = "";

    /// <summary>Подкаталог с <c>typedbsl.json</c> внутри репозитория; <c>null</c> — корень.</summary>
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    /// <summary>
    /// Коммит, а не тег: версия пакета прибита к содержимому, которое не
    /// перепишут под тем же тегом.
    /// </summary>
    [JsonPropertyName("commit")]
    public string Commit { get; set; } = "";
}
