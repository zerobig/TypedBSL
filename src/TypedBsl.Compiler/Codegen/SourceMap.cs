using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypedBsl.Compiler.Codegen;

/// <summary>
/// P5-2: одна строка карты — строка сгенерированного BSL и строка исходника
/// TypedBSL, из которой она получилась (нумерация с 1, как в редакторах).
/// </summary>
public sealed record SourceMapEntry(int GeneratedLine, int SourceLine);

/// <summary>
/// P5-2: карта строк «сгенерированный BSL → исходник TypedBSL».
///
/// Гранулярность — оператор: каждая строка вывода, порождённая оператором
/// (или объявлением), ссылается на строку исходного узла. Строки, которые
/// генерируются «из ничего» (заголовок модуля, разделитель, `#Область`,
/// inline-хелперы, runtime-модули), в карту не попадают: для них соответствия
/// нет. Вложенные операторы перекрывают родителя, поэтому `ИначеЕсли`/`Иначе`
/// и `КонецЕсли;` относятся к строке своего `Если`, а строки тела — к своим
/// операторам.
///
/// Карта — только по строкам: колонок нет (кодогенерация переписывает выражения
/// целиком, позиция внутри строки смысла не несёт). Само назначение — отладка
/// (P5-3) и обратный переход «BSL → исходник».
/// </summary>
public sealed record SourceMap(IReadOnlyList<SourceMapEntry> Lines)
{
    /// <summary>Пустая карта (нечего сопоставлять: runtime-модуль, только хелперы).</summary>
    public static readonly SourceMap Empty = new(Array.Empty<SourceMapEntry>());

    public bool IsEmpty => Lines.Count == 0;

    /// <summary>
    /// Строка исходника для строки сгенерированного BSL (<c>null</c> — строка
    /// сгенерирована, соответствия нет). Линейный поиск: карта читается
    /// отладчиком, а не в горячем цикле компилятора.
    /// </summary>
    public int? SourceLineOf(int generatedLine)
    {
        foreach (var e in Lines)
            if (e.GeneratedLine == generatedLine) return e.SourceLine;
        return null;
    }

    /// <summary>
    /// Строки исходника, из которых получилась строка BSL, — с обратной стороны
    /// карты: обратный переход знает только сгенерированную строку.
    /// </summary>
    public int? GeneratedLineOf(int sourceLine)
    {
        foreach (var e in Lines)
            if (e.SourceLine == sourceLine) return e.GeneratedLine;
        return null;
    }
}

/// <summary>
/// P5-2: файл карты рядом с <c>.bsl</c> — <c>&lt;имя&gt;.bsl.map</c> (JSON).
///
/// Формат (версия 1):
/// <code>
/// {
///   "version": 1,
///   "source": "common/Модуль.tbsl",
///   "generated": "common/Модуль.bsl",
///   "mappings": [[12, 7], [13, 8]]
/// }
/// </code>
/// <c>mappings</c> — пары <c>[строка BSL, строка исходника]</c> по возрастанию
/// строки BSL; строки без соответствия отсутствуют. <c>source</c>/<c>generated</c>
/// — пути относительно каталога, где лежит карта (подсказка читателю карты), на
/// разбор не влияют. Файл пишется без BOM (UTF-8), как и отчёт <c>--junit</c>.
/// </summary>
public static class SourceMapFile
{
    /// <summary>Расширение файла карты: <c>Модуль.bsl</c> → <c>Модуль.bsl.map</c>.</summary>
    public const string Extension = ".map";

    /// <summary>Версия формата карты (растёт при несовместимом изменении файла).</summary>
    public const int FormatVersion = 1;

    public static string FileNameFor(string bslPath) => bslPath + Extension;

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        // Кириллица в путях — как есть, а не \uXXXX: карту читает человек и DAP.
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingDefault,
    };

    /// <summary>Текст файла карты. <paramref name="source"/>/<paramref name="generated"/>
    /// — подсказки путей (опускаются, если <c>null</c>). Пары <c>mappings</c>
    /// пишутся в одну строку: файл читает и человек (глазами по номерам строк),
    /// и машина.</summary>
    public static string ToJson(SourceMap map, string? source = null, string? generated = null)
    {
        var sb = new StringBuilder();
        sb.Append("{\n");
        sb.Append("  \"version\": ").Append(FormatVersion).Append(",\n");
        if (source is not null)
            sb.Append("  \"source\": ").Append(JsonString(source)).Append(",\n");
        if (generated is not null)
            sb.Append("  \"generated\": ").Append(JsonString(generated)).Append(",\n");
        sb.Append("  \"mappings\": [");
        for (var i = 0; i < map.Lines.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            var e = map.Lines[i];
            sb.Append('[').Append(e.GeneratedLine).Append(", ").Append(e.SourceLine).Append(']');
        }
        sb.Append("]\n}\n");
        return sb.ToString();
    }

    private static string JsonString(string value)
        => JsonSerializer.Serialize(value, Options);

    /// <summary>Разбор файла карты. <c>null</c> — не карта (битый JSON, чужая версия).</summary>
    public static SourceMap? Parse(string json)
    {
        Dto? dto;
        try
        {
            dto = JsonSerializer.Deserialize<Dto>(json, Options);
        }
        catch (JsonException)
        {
            return null;
        }
        if (dto is null || dto.Version != FormatVersion || dto.Mappings is null) return null;

        var lines = new List<SourceMapEntry>(dto.Mappings.Count);
        foreach (var pair in dto.Mappings)
        {
            if (pair is not { Length: 2 }) continue;
            lines.Add(new SourceMapEntry(pair[0], pair[1]));
        }
        return new SourceMap(lines);
    }

    private sealed class Dto
    {
        [JsonPropertyName("version")] public int Version { get; set; }
        [JsonPropertyName("source")] public string? Source { get; set; }
        [JsonPropertyName("generated")] public string? Generated { get; set; }
        [JsonPropertyName("mappings")] public List<int[]>? Mappings { get; set; }
    }
}
