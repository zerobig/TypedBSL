using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypedBsl.Packages;

/// <summary>
/// Запись пакета в каталоге (<c>packages/&lt;name&gt;.json</c>): описание,
/// репозиторий-источник и все опубликованные версии. Версия прибита к коммиту
/// (<see cref="PackageVersionEntry.Commit"/>), а не к тегу: теги в
/// репозиториях-источниках бывают любыми (<c>0.5.0</c>, <c>v1.0.0</c>).
/// </summary>
public sealed class PackageEntry
{
    [JsonPropertyName("name")]
    public string Name { get; set; } = "";

    [JsonPropertyName("description")]
    public string Description { get; set; } = "";

    /// <summary>Адрес репозитория-источника: <c>https://github.com/zerobig/zod-1c</c>.</summary>
    [JsonPropertyName("repository")]
    public string Repository { get; set; } = "";

    /// <summary>Версия (<c>0.5.0</c>) → что именно лежит в этой версии.</summary>
    [JsonPropertyName("versions")]
    public Dictionary<string, PackageVersionEntry> Versions { get; set; } = new();

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        // Кириллица в описании — как есть: запись каталога читают глазами в диффе.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    public static PackageEntry Parse(string json)
        => JsonSerializer.Deserialize<PackageEntry>(json, Options)
           ?? throw new InvalidOperationException("Запись пакета в каталоге пуста.");

    public static PackageEntry Load(string path) => Parse(File.ReadAllText(path));

    public string Serialize() => JsonSerializer.Serialize(this, Options);

    public void Save(string path)
    {
        // Запись кладётся в packages/ каталога или в --out: каталог может ещё не быть.
        var directory = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(directory)) Directory.CreateDirectory(directory);
        File.WriteAllText(path, Serialize());
    }

    /// <summary>Версия записи для конкретного номера; <c>null</c> — такой версии нет.</summary>
    public PackageVersionEntry? FindVersion(string version)
        => Versions.TryGetValue(version, out var entry) ? entry : null;
}

/// <summary>Что лежит в одной опубликованной версии пакета.</summary>
public sealed class PackageVersionEntry
{
    /// <summary>Коммит репозитория-источника, из которого собран пакет.</summary>
    [JsonPropertyName("commit")]
    public string Commit { get; set; } = "";

    /// <summary>Подкаталог с <c>typedbsl.json</c> внутри репозитория; <c>null</c> — корень.</summary>
    [JsonPropertyName("path")]
    public string? Path { get; set; }

    /// <summary>Хеш канонического дерева (<see cref="TypedBsl.Compiler.Packages.ContentHash"/>).</summary>
    [JsonPropertyName("contentHash")]
    public string? ContentHash { get; set; }

    /// <summary>Суммарный размер файлов пакета в байтах (для информации в <c>package info</c>).</summary>
    [JsonPropertyName("size")]
    public long? Size { get; set; }

    /// <summary>Число файлов пакета (для информации в <c>package info</c>).</summary>
    [JsonPropertyName("files")]
    public int? Files { get; set; }
}
