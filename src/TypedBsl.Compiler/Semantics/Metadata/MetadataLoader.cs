using System.Xml.Linq;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Загрузка метаданных из выгрузки Designer:
///   Configuration.xml (root) + Catalogs/*.xml + Documents/*.xml + Enums/*.xml.
///
/// Структура выгрузки:
///   /config/
///     Configuration.xml
///     Catalogs/Номенклатура.xml
///     Catalogs/Номенклатура/... (формы, команды — пропускаем)
///     Documents/ЗаказКлиента.xml
///     Enums/СтатусыЗаказовКлиентов.xml
///
/// EDT (*.mdo) — не поддерживается (P5-21).
/// </summary>
public static class MetadataLoader
{
    private static readonly XNamespace Md = "http://v8.1c.ru/8.3/MDClasses";
    private static readonly XNamespace V8 = "http://v8.1c.ru/8.1/data/core";

    /// <summary>Загрузить все метаданные из корня проекта. <c>null</c> — Configuration.xml не найден.</summary>
    public static MetadataIndex? LoadFromProject(string startDir)
    {
        var configPath = FindConfigurationXml(startDir);
        if (configPath is null) return null;

        var configDir = Path.GetDirectoryName(configPath)!;
        var index = new MetadataIndex();

        LoadDirectory(index, Path.Combine(configDir, "Catalogs"), "Catalog");
        LoadDirectory(index, Path.Combine(configDir, "Documents"), "Document");
        LoadDirectory(index, Path.Combine(configDir, "Enums"), "Enum");
        LoadDirectory(index, Path.Combine(configDir, "InformationRegisters"), "InformationRegister");
        LoadDirectory(index, Path.Combine(configDir, "AccumulationRegisters"), "AccumulationRegister");
        LoadDirectory(index, Path.Combine(configDir, "ChartsOfCharacteristicTypes"), "ChartOfCharacteristicTypes");
        LoadDefinedTypes(index, Path.Combine(configDir, "DefinedTypes"));

        return index;
    }

    private static string? FindConfigurationXml(string startDir)
    {
        var dir = Path.GetFullPath(startDir);
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "Configuration.xml");
            if (File.Exists(candidate)) return candidate;
            var parent = Path.GetDirectoryName(dir);
            if (parent == dir) break;
            dir = parent;
        }
        return null;
    }

    private static void LoadDirectory(MetadataIndex index, string dir, string kind)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*.xml"))
        {
            try
            {
                var doc = XDocument.Load(file);
                if (kind == "Enum")
                {
                    var enumEntity = ParseEnum(doc, kind);
                    if (enumEntity is not null) index.Add(enumEntity);
                }
                else
                {
                    var entity = ParseEntity(doc, kind);
                    if (entity is not null) index.Add(entity);
                }
            }
            catch
            {
                // Skip: битый XML или не наш формат.
            }
        }
    }

    /// <summary>
    /// Загрузка определяемых типов (<c>DefinedTypes/*.xml</c>): имя + список
    /// подтипов (<c>Properties/Type/Types</c>). Union раскрывается позже через
    /// <see cref="MetadataIndex.ResolveDefinedType"/>.
    /// </summary>
    private static void LoadDefinedTypes(MetadataIndex index, string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in Directory.EnumerateFiles(dir, "*.xml"))
        {
            try
            {
                var doc = XDocument.Load(file);
                var root = doc.Root?.Element(Md + "DefinedType");
                if (root is null) continue;

                var props = root.Element(Md + "Properties");
                var name = props?.Element(Md + "Name")?.Value;
                if (string.IsNullOrEmpty(name)) continue;

                var subtypes = new List<string>();
                var typeEl = props?.Element(Md + "Type") ?? props?.Element("Type");
                if (typeEl is not null)
                {
                    // Подтипы: <Types> (MDClasses) либо <v8:Type> — берём тексты
                    // всех дочерних элементов независимо от namespace/имени тега
                    // (устойчиво к вариациям формата выгрузки 1С).
                    foreach (var ts in typeEl.Elements())
                    {
                        var v = ts.Value?.Trim();
                        if (!string.IsNullOrEmpty(v)) subtypes.Add(v);
                    }
                }
                // Fallback: <Types> может лежать в произвольном месте <Properties>.
                if (subtypes.Count == 0 && props is not null)
                {
                    foreach (var ts in props.Descendants().Where(e => e.Name.LocalName == "Types"))
                    {
                        var v = ts.Value?.Trim();
                        if (!string.IsNullOrEmpty(v)) subtypes.Add(v);
                    }
                }
                index.AddDefinedType(name, subtypes);
            }
            catch
            {
                // Skip: битый XML или не наш формат.
            }
        }
    }

    private static MetadataEntity? ParseEntity(XDocument doc, string kind)
    {
        var root = doc.Root?.Element(Md + kind);
        if (root is null) return null;

        var name = root.Element(Md + "Properties")?.Element(Md + "Name")?.Value;
        if (string.IsNullOrEmpty(name)) return null;

        var attributes = new List<MetadataAttribute>();
        var dimensions = new List<MetadataAttribute>();
        var resources = new List<MetadataAttribute>();
        var tabularSections = new List<MetadataTabularSection>();
        var childObjects = root.Element(Md + "ChildObjects");
        if (childObjects is not null)
        {
            foreach (var attr in childObjects.Elements(Md + "Attribute"))
                if (ParseAttribute(attr) is { } a) attributes.Add(a);

            foreach (var dim in childObjects.Elements(Md + "Dimension"))
                if (ParseAttribute(dim) is { } d) dimensions.Add(d);

            foreach (var res in childObjects.Elements(Md + "Resource"))
                if (ParseAttribute(res) is { } r) resources.Add(r);

            foreach (var ts in childObjects.Elements(Md + "TabularSection"))
            {
                var props = ts.Element(Md + "Properties");
                var tsName = props?.Element(Md + "Name")?.Value;
                if (string.IsNullOrEmpty(tsName)) continue;

                var columns = new List<MetadataAttribute>();
                var tsChild = ts.Element(Md + "ChildObjects");
                if (tsChild is not null)
                {
                    foreach (var col in tsChild.Elements(Md + "Attribute"))
                        if (ParseAttribute(col) is { } c) columns.Add(c);
                }
                tabularSections.Add(new MetadataTabularSection(tsName, columns));
            }
        }

        return new MetadataEntity(
            kind, name, attributes, Array.Empty<string>(),
            tabularSections.Count > 0 ? tabularSections : null,
            dimensions.Count > 0 ? dimensions : null,
            resources.Count > 0 ? resources : null);
    }

    private static MetadataAttribute? ParseAttribute(XElement attr)
    {
        var props = attr.Element(Md + "Properties");
        var attrName = props?.Element(Md + "Name")?.Value;
        if (string.IsNullOrEmpty(attrName)) return null;
        var type = MetadataTypeMapper.MapTypeElement(props?.Element(Md + "Type"));
        return new MetadataAttribute(attrName, type);
    }

    private static MetadataEntity? ParseEnum(XDocument doc, string kind)
    {
        var root = doc.Root?.Element(Md + "Enum");
        if (root is null) return null;

        var name = root.Element(Md + "Properties")?.Element(Md + "Name")?.Value;
        if (string.IsNullOrEmpty(name)) return null;

        var values = new List<string>();
        var childObjects = root.Element(Md + "ChildObjects");
        if (childObjects is not null)
        {
            foreach (var ev in childObjects.Elements(Md + "EnumValue"))
            {
                var valName = ev.Element(Md + "Properties")?.Element(Md + "Name")?.Value;
                if (!string.IsNullOrEmpty(valName)) values.Add(valName);
            }
        }

        return new MetadataEntity(kind, name, Array.Empty<MetadataAttribute>(), values);
    }
}
