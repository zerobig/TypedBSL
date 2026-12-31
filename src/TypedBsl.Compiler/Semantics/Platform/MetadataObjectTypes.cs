namespace TypedBsl.Compiler.Semantics.Platform;

/// <summary>
/// Тип «ОбъектМетаданных»: базовый <c>ОбъектМетаданных</c> и его виды
/// (<c>ОбъектМетаданных.Справочник</c>, <c>ОбъектМетаданных.Документ</c>, ...).
///
/// В справке 1С виды называются «<c>ОбъектМетаданных: Справочник</c>» — двоеточие
/// в синтаксисе TypedBSL недопустимо (имя типа — идентификаторы через точку),
/// поэтому генератор артефакта (<c>tools/bsl-context-dump</c>) пишет их сразу
/// через точку, как в исходнике, и реестр хранит их под этим же именем. Здесь
/// остаётся только распознавание вида — он всегда одно слово после точки
/// (<c>ОбъектМетаданных.Справочник.X</c> — не вид).
///
/// Общий (базовый) тип — <see cref="BaseName"/>: у него только члены, общие для
/// всех видов (<c>Имя</c>, <c>Синоним</c>, <c>ПолноеИмя()</c>, ...). Отдельной
/// статьи в справке для него нет — реестр синтезирует его сам
/// (см. <see cref="PlatformTypeRegistry"/>).
/// </summary>
public static class MetadataObjectTypes
{
    /// <summary>Имя базового типа в исходнике (<c>М: ОбъектМетаданных</c>).</summary>
    public const string BaseName = "ОбъектМетаданных";

    /// <summary>Префикс видов в <c>platform-types.json</c> («<c>ОбъектМетаданных.</c>»).</summary>
    public const string KindPrefix = BaseName + ".";

    /// <summary>
    /// Тип корня конфигурации — глобального свойства <c>Метаданные</c> (справка 1С).
    /// Его члены — коллекции объектов метаданных (<c>Справочники</c>, <c>Документы</c>, ...),
    /// см. P2-16c.
    /// </summary>
    public const string ConfigurationTypeName = BaseName + "Конфигурация";

    /// <summary>Это базовый тип (<c>ОбъектМетаданных</c>), а не вид?</summary>
    public static bool IsBase(string name)
        => name.Equals(BaseName, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Вид: <c>ОбъектМетаданных.Справочник</c> → «<c>Справочник</c>». <c>false</c> —
    /// это не вид: базовый тип (<c>ОбъектМетаданных</c>), другой тип или
    /// <c>ОбъектМетаданныхКонфигурация</c>.
    /// </summary>
    public static bool TryGetKind(string name, out string kind)
    {
        kind = "";
        if (name.Length <= KindPrefix.Length) return false;
        if (!name.StartsWith(KindPrefix, StringComparison.OrdinalIgnoreCase)) return false;

        var rest = name[KindPrefix.Length..];
        // Вид — одно слово: `ОбъектМетаданных.Справочник.X` не вид.
        if (rest.Length == 0 || rest.Contains('.')) return false;
        kind = rest;
        return true;
    }

    /// <summary>Имя в реестре → вид («<c>Справочник</c>»); <c>null</c> — не вид.</summary>
    public static string? KindFromRegistryName(string registryName)
        => TryGetKind(registryName, out var kind) ? kind : null;

    /// <summary>Имя из реестра → исходниковое написание (в схеме v3 они совпадают).</summary>
    public static string? FromRegistryName(string registryName)
        => TryGetKind(registryName, out var kind) ? $"{BaseName}.{kind}" : null;

    /// <summary>Имя реестра — вид объекта метаданных (а не базовый тип и не что-то ещё).</summary>
    public static bool IsKindRegistryName(string registryName)
        => TryGetKind(registryName, out _);
}
