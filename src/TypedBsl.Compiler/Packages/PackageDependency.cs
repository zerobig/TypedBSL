using System.Text.Json;
using System.Text.Json.Serialization;

namespace TypedBsl.Compiler.Packages;

/// <summary>
/// Спецификация зависимости-пакета в <c>typedbsl.json</c>: либо диапазон версий
/// из каталога (<c>"zod-1c": "^0.5.0"</c>), либо локальный каталог пакета
/// (<c>"zod-1c": { "path": "../zod-1c/typedbsl" }</c>) — для одновременной
/// разработки библиотеки и её потребителя.
/// </summary>
[JsonConverter(typeof(PackageDependencyJsonConverter))]
public sealed record PackageDependency(string? Version = null, string? Path = null)
{
    /// <summary>
    /// Зависимость по локальному каталогу: ни каталог пакетов, ни
    /// <c>typedbsl.lock.json</c> для неё не нужны — модули берутся из
    /// каталога как есть.
    /// </summary>
    public bool IsPath => !string.IsNullOrWhiteSpace(Path);

    public static PackageDependency FromVersion(string version) => new(Version: version);

    public static PackageDependency FromPath(string path) => new(Path: path);

    public override string ToString() => IsPath ? $"path:{Path}" : Version ?? "";
}

/// <summary>
/// JSON-форма зависимости: строка — диапазон версий; объект —
/// <c>{ "version": "…" }</c> или <c>{ "path": "…" }</c> (ровно одно из двух).
///
/// Неизвестное поле в объекте — ошибка разбора манифеста: опечатка
/// (<c>"paths"</c>) иначе молча превращалась бы в зависимость без версии и
/// без пути, а сообщение об ошибке лучше показать в редакторе, чем потом
/// получить «Переменная 'Zod' не определена».
/// </summary>
public sealed class PackageDependencyJsonConverter : JsonConverter<PackageDependency>
{
    public override PackageDependency Read(
        ref Utf8JsonReader reader, System.Type typeToConvert, JsonSerializerOptions options)
    {
        switch (reader.TokenType)
        {
            case JsonTokenType.String:
                return PackageDependency.FromVersion(
                    RequireText(reader.GetString(), "диапазон версий"));

            case JsonTokenType.StartObject:
            {
                string? version = null;
                string? path = null;
                while (reader.Read())
                {
                    if (reader.TokenType == JsonTokenType.EndObject) break;
                    if (reader.TokenType != JsonTokenType.PropertyName)
                        throw new JsonException("Ожидалось имя поля зависимости-пакета.");

                    var property = reader.GetString() ?? "";
                    if (!reader.Read())
                        throw new JsonException(
                            $"Неожиданный конец объекта зависимости-пакета (поле '{property}').");

                    if (reader.TokenType != JsonTokenType.String)
                        throw new JsonException(
                            $"Поле '{property}' зависимости-пакета должно быть строкой.");
                    var value = RequireText(reader.GetString(), property);

                    if (string.Equals(property, "version", StringComparison.OrdinalIgnoreCase))
                        version = value;
                    else if (string.Equals(property, "path", StringComparison.OrdinalIgnoreCase))
                        path = value;
                    else
                        throw new JsonException(
                            $"Неизвестное поле '{property}' в зависимости-пакете " +
                            "(допустимы: 'version', 'path').");
                }

                if (version is null && path is null)
                    throw new JsonException(
                        "Зависимость-пакет должна задавать 'version' или 'path'.");
                if (version is not null && path is not null)
                    throw new JsonException(
                        "Зависимость-пакет задаёт и 'version', и 'path': оставьте одно " +
                        "(path — локальный каталог пакета).");

                return new PackageDependency(version, path);
            }

            default:
                throw new JsonException(
                    "Зависимость-пакет должна быть строкой (диапазон версий) или объектом, " +
                    $"а не {reader.TokenType}.");
        }
    }

    public override void Write(
        Utf8JsonWriter writer, PackageDependency value, JsonSerializerOptions options)
    {
        // Диапазон пишется короткой строкой (`"zod-1c": "^0.5.0"`), путь —
        // объектом: манифест читает человек, и путь не примут за версию.
        if (!value.IsPath)
        {
            writer.WriteStringValue(value.Version ?? "");
            return;
        }

        writer.WriteStartObject();
        writer.WriteString("path", value.Path);
        if (!string.IsNullOrWhiteSpace(value.Version))
            writer.WriteString("version", value.Version);
        writer.WriteEndObject();
    }

    private static string RequireText(string? value, string what)
    {
        if (string.IsNullOrWhiteSpace(value))
            throw new JsonException($"Пустое значение в зависимости-пакете ({what}).");
        return value!.Trim();
    }
}
