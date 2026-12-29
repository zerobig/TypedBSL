using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypedBsl.Packages;

/// <summary>
/// <c>index.json</c> каталога — сводка для <c>package search</c> и
/// <c>package list</c>: имя, последняя версия, описание, репозиторий. Файл
/// генерируется CI каталога из <c>packages/*.json</c> (одна точка правды —
/// запись пакета), поэтому подробности версии (<c>commit</c>, <c>path</c>,
/// <c>contentHash</c>) здесь не дублируются: их читает
/// <see cref="PackageEntry"/>.
/// </summary>
public sealed class RegistryIndex
{
    public const int CurrentVersion = 1;

    [JsonPropertyName("version")]
    public int Version { get; set; } = CurrentVersion;

    /// <summary>Имя пакета → сводка о нём.</summary>
    [JsonPropertyName("packages")]
    public Dictionary<string, RegistryIndexEntry> Packages { get; set; } = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static RegistryIndex Parse(string json)
        => JsonSerializer.Deserialize<RegistryIndex>(json, Options)
           ?? throw new InvalidOperationException("index.json каталога пуст.");

    public static RegistryIndex Load(string path) => Parse(File.ReadAllText(path));

    public string Serialize() => JsonSerializer.Serialize(this, Options);

    public void Save(string path)
    {
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, Serialize());
    }
}

/// <summary>Строка <c>index.json</c> по одному пакету.</summary>
public sealed class RegistryIndexEntry
{
    /// <summary>Последняя стабильная версия пакета (<c>0.5.0</c>).</summary>
    [JsonPropertyName("latest")]
    public string? Latest { get; set; }

    [JsonPropertyName("description")]
    public string? Description { get; set; }

    [JsonPropertyName("repository")]
    public string? Repository { get; set; }
}
