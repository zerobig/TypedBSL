using System.Text.RegularExpressions;

namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Ссылка на объект метаданных в XML выгрузки Designer (PKG-7h):
/// <c>&lt;v8:Type&gt;cfg:CatalogRef.Товары&lt;/v8:Type&gt;</c> — вид
/// (<c>Catalog</c>), имя объекта и позиция в тексте файла (для диагностики и
/// быстрой правки, поэтому строка и колонка считаются по исходнику).
/// </summary>
public sealed record MetadataReference(
    string Kind,
    string Name,
    string Text,
    int Line,
    int Column,
    int Length)
{
    /// <summary>
    /// Текст ссылки с другим именем объекта: <c>cfg:CatalogRef.Номенклатура</c> →
    /// <c>cfg:CatalogRef.Товары</c> (префикс и квалификаторы не трогаются).
    /// </summary>
    public string WithName(string name) => Text[..^Name.Length] + name;
}

/// <summary>
/// Поиск ссылок <c>cfg:*</c> в XML метаданных (PKG-7h).
///
/// Ссылки в выгрузке Designer записаны **по имени**, а не по uuid
/// (<c>cfg:CatalogRef.Номенклатура</c>): правка <c>&lt;Name&gt;</c> объекта
/// делает ссылки на него битыми. В Конфигураторе 1С их чинит сама платформа
/// (переименование там — команда), в файлах — никто.
///
/// Таблица «cfg-префикс → вид» собирается из
/// <see cref="MetadataTypeText.ReferenceTypePrefixes"/> и
/// <see cref="MetadataKind.ByTypePrefix"/>: своя копия префиксов разошлась бы с
/// разбором типов при первом же новом виде.
/// </summary>
public static class MetadataReferences
{
    /// <summary><c>CatalogRef</c> → <c>Catalog</c> (вид метаданных индекса).</summary>
    private static readonly Dictionary<string, string> CfgPrefixToKind = BuildCfgPrefixToKind();

    private static Dictionary<string, string> BuildCfgPrefixToKind()
    {
        var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (typePrefix, cfgPrefix) in MetadataTypeText.ReferenceTypePrefixes)
        {
            if (MetadataKind.ByTypePrefix(typePrefix, out _) is { } kind)
                map[cfgPrefix] = kind.Kind;
        }
        return map;
    }

    /// <summary>
    /// <c>cfg:&lt;префикс&gt;.&lt;имя&gt;</c>. Имя — как у объекта конфигурации
    /// (кириллица, цифры, подчёркивание), префикс — латиница выгрузки.
    /// </summary>
    private static readonly Regex Link = new(
        @"cfg:(?<prefix>[A-Za-z]+)\.(?<name>[A-Za-zА-Яа-яЁё_][A-Za-zА-Яа-яЁё0-9_]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Все ссылки на объекты метаданных в тексте XML в порядке появления.
    /// Ссылки неизвестных префиксов (<c>cfg:Language.Русский</c>,
    /// <c>cfg:DefinedType.X</c>) пропускаются: вида метаданных у них нет.
    /// </summary>
    public static IReadOnlyList<MetadataReference> Find(string xml)
    {
        var result = new List<MetadataReference>();
        if (string.IsNullOrEmpty(xml)) return result;

        var line = 0;
        var start = 0;
        while (start <= xml.Length)
        {
            var end = xml.IndexOf('\n', start);
            var length = end < 0 ? xml.Length - start : end - start;
            var text = xml.Substring(start, length);

            foreach (Match match in Link.Matches(text))
            {
                if (!CfgPrefixToKind.TryGetValue(match.Groups["prefix"].Value, out var kind))
                    continue;
                result.Add(new MetadataReference(
                    kind,
                    match.Groups["name"].Value,
                    match.Value,
                    line,
                    match.Index,
                    match.Length));
            }

            if (end < 0) break;
            line++;
            start = end + 1;
        }
        return result;
    }

    /// <summary>
    /// Ссылки, объектов которых нет в индексе метаданных: <c>cfg:CatalogRef.X</c>,
    /// когда справочника <c>X</c> в конфигурации нет (переименован или удалён).
    /// </summary>
    public static IReadOnlyList<MetadataReference> Broken(string xml, MetadataIndex index)
        => Find(xml).Where(r => !index.HasEntity(r.Kind, r.Name)).ToList();
}
