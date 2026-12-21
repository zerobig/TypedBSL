namespace TypedBsl.Compiler.Semantics.Platform;

/// <summary>
/// Тип «ОбъектМетаданных»: базовый <c>ОбъектМетаданных</c> и его виды
/// (<c>ОбъектМетаданных.Справочник</c>, <c>ОбъектМетаданных.Документ</c>, ...).
///
/// В <c>platform-types.json</c> (из hbk) виды записаны как
/// «<c>ОбъектМетаданных: Справочник</c>» — двоеточие в синтаксисе TypedBSL
/// недопустимо (имя типа — идентификаторы через точку), поэтому в исходнике вид
/// пишется через точку: <c>М: ОбъектМетаданных.Справочник</c>. Этот класс —
/// единственное место, где переводятся два написания: реестр нормализует имя в
/// <see cref="PlatformTypeRegistry.TryGet"/>, а <c>TypeConversion.MapNamed</c>
/// отдаёт в систему типов уже исходниковое имя (его же показывают hover и
/// диагностики).
///
/// Общий (базовый) тип — <see cref="BaseName"/>: у него только члены, общие для
/// всех видов (<c>Имя</c>, <c>Синоним</c>, <c>ПолноеИмя()</c>, ...). Отдельной
/// статьи в hbk для него нет — реестр синтезирует его сам.
/// </summary>
public static class MetadataObjectTypes
{
    /// <summary>Имя базового типа в исходнике (<c>М: ОбъектМетаданных</c>).</summary>
    public const string BaseName = "ОбъектМетаданных";

    /// <summary>Префикс записей видов в <c>platform-types.json</c> («<c>ОбъектМетаданных:</c>»).</summary>
    public const string RegistryPrefix = "ОбъектМетаданных:";

    /// <summary>Это базовый тип (<c>ОбъектМетаданных</c>), а не вид?</summary>
    public static bool IsBase(string name)
        => name.Equals(BaseName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Вид в исходниковом написании: <c>ОбъектМетаданных.Справочник</c> →
    /// «<c>Справочник</c>». <c>false</c> — это не вид: базовый тип
    /// (<c>ОбъектМетаданных</c>), другой тип или <c>ОбъектМетаданныхКонфигурация</c>.
    /// </summary>
    public static bool TryGetKind(string name, out string kind)
    {
        kind = "";
        if (name.Length <= BaseName.Length + 1) return false;
        if (!name.StartsWith(BaseName, StringComparison.OrdinalIgnoreCase)) return false;
        if (name[BaseName.Length] != '.') return false;

        var rest = name[(BaseName.Length + 1)..];
        // Вид — одно слово: `ОбъектМетаданных.Справочник.X` не вид.
        if (rest.Length == 0 || rest.Contains('.')) return false;
        kind = rest;
        return true;
    }

    /// <summary>Исходниковое написание вида → ключ реестра; <c>null</c> — не вид.</summary>
    public static string? ToRegistryName(string name)
        => TryGetKind(name, out var kind) ? $"{RegistryPrefix} {kind}" : null;

    /// <summary>Ключ реестра («<c>ОбъектМетаданных: Справочник</c>») → вид («<c>Справочник</c>»).</summary>
    public static string? KindFromRegistryName(string registryName)
    {
        if (!registryName.StartsWith(RegistryPrefix, StringComparison.OrdinalIgnoreCase)) return null;
        var kind = registryName[RegistryPrefix.Length..].Trim();
        if (kind.Length == 0 || kind.Contains('.') || kind.Contains('<')) return null;
        return kind;
    }

    /// <summary>Ключ реестра («<c>ОбъектМетаданных: Справочник</c>») → исходниковое написание.</summary>
    public static string? FromRegistryName(string registryName)
        => KindFromRegistryName(registryName) is { } kind ? $"{BaseName}.{kind}" : null;

    /// <summary>Ключ реестра — вид объекта метаданных (а не базовый тип и не что-то ещё).</summary>
    public static bool IsKindRegistryName(string registryName)
        => FromRegistryName(registryName) is not null;
}
