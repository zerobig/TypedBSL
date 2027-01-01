using System.Xml.Linq;

namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Загрузка метаданных из выгрузки EDT (1C:Enterprise Development Tools, P5-21):
///   /project/
///     src/
///       Configuration/Configuration.mdo
///       Catalogs/Номенклатура/Номенклатура.mdo
///       Documents/ЗаказКлиента/ЗаказКлиента.mdo
///       Enums/СтатусыЗаказов/СтатусыЗаказов.mdo
///       DefinedTypes/ПрисоединенныйФайл/ПрисоединенныйФайл.mdo
///       InformationRegisters/КурсыВалют/КурсыВалют.mdo
///       ...
///
/// От выгрузки Designer (<see cref="MetadataLoader"/>) отличается только раскладка
/// файлов и имена тегов: объект — папка <c>&lt;Имя&gt;</c> с файлом
/// <c>&lt;Имя&gt;.mdo</c>, корень файла — <c>mdclass:&lt;Вид&gt;</c> (<c>Catalog</c>,
/// <c>Document</c>, ...), реквизиты — <c>&lt;attributes&gt;</c> (а не
/// <c>ChildObjects/Attribute/Properties</c>), тип — <c>&lt;type&gt;&lt;types&gt;…&lt;/types&gt;</c>
/// (а не <c>&lt;v8:Type&gt;cfg:…&lt;/v8:Type&gt;</c>).
///
/// Индекс метаданных (<see cref="MetadataIndex"/>) получается тот же, что и у Designer:
/// по нему обогащаются платформенные типы реквизитами, разворачиваются определяемые
/// типы и берутся значения перечислений.
/// </summary>
public static class MetadataEdtLoader
{
    /// <summary>Папка исходников выгрузки EDT.</summary>
    public const string SourceFolder = "src";

    /// <summary>Признак выгрузки EDT относительно папки <c>src</c>.</summary>
    private static readonly string ConfigurationMdo =
        Path.Combine("Configuration", "Configuration.mdo");

    /// <summary>
    /// Walk-up от <paramref name="startDir"/> до папки выгрузки EDT (<c>src</c>):
    /// признак формата — <c>src/Configuration/Configuration.mdo</c>. Принимается и
    /// корень проекта EDT (папка с <c>src</c>), и сама папка <c>src</c>, и любая
    /// вложенная в них папка. <c>null</c> — выгрузка EDT не найдена.
    /// </summary>
    public static string? FindSourceRoot(string startDir)
    {
        var dir = Path.GetFullPath(startDir);
        while (dir is not null)
        {
            // startDir — уже папка src (например, поле metadata манифеста указывает на неё).
            if (File.Exists(Path.Combine(dir, ConfigurationMdo))) return dir;

            // startDir — корень проекта EDT (или вложенная в него папка).
            var src = Path.Combine(dir, SourceFolder);
            if (File.Exists(Path.Combine(src, ConfigurationMdo))) return src;

            var parent = Path.GetDirectoryName(dir);
            if (parent == dir) break;
            dir = parent;
        }
        return null;
    }

    /// <summary>Загрузить метаданные из папки <c>src</c> выгрузки EDT.</summary>
    public static MetadataIndex Load(string sourceRoot)
    {
        var index = new MetadataIndex();

        // P2-14a: определяемые типы грузим ПЕРВЫМИ — реквизиты метаданных могут
        // ссылаться на них (`DefinedType.X`), и при разборе реквизитов индекс уже
        // должен уметь разворачивать их в union подтипов.
        LoadDefinedTypes(index, Path.Combine(sourceRoot, "DefinedTypes"));

        // Папка вида и тег корня — из единой таблицы MetadataKind.All:
        // Catalogs/Catalog, Documents/Document, ..., InformationRegisters/InformationRegister.
        foreach (var kind in MetadataKind.All)
            LoadKind(index, Path.Combine(sourceRoot, kind.Folder), kind.Kind, sourceRoot);

        // Имена значений глобальных «библиотек значений»: в Designer они лежат списком
        // в Configuration.xml → ChildObjects, в EDT — папками объектов.
        LoadConfigurationNames(index, Path.Combine(sourceRoot, "CommonPictures"), "CommonPicture");
        LoadConfigurationNames(index, Path.Combine(sourceRoot, "StyleItems"), "StyleItem");

        return index;
    }

    /// <summary>
    /// Определяемые типы (<c>DefinedTypes/&lt;Имя&gt;/&lt;Имя&gt;.mdo</c>): имя + список
    /// подтипов из <c>&lt;type&gt;&lt;types&gt;…&lt;/types&gt;</c>. Токены хранятся в
    /// нотации Designer (<see cref="MetadataTypeMapper.EdtTokenToDesigner"/>), чтобы
    /// union раскрывался тем же <see cref="MetadataIndex.ResolveDefinedType"/>.
    /// </summary>
    private static void LoadDefinedTypes(MetadataIndex index, string dir)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in EnumerateObjectFiles(dir))
        {
            try
            {
                var root = XDocument.Load(file).Root;
                if (root is null) continue;
                if (!root.Name.LocalName.Equals("DefinedType", StringComparison.OrdinalIgnoreCase))
                    continue;

                var name = ChildValue(root, "name");
                if (string.IsNullOrEmpty(name)) continue;

                var subtypes = new List<string>();
                foreach (var token in Child(root, "type")?.Elements()
                             .Where(e => e.Name.LocalName.Equals("types", StringComparison.OrdinalIgnoreCase))
                             .Select(e => e.Value.Trim())
                             .Where(v => v.Length > 0) ?? Enumerable.Empty<string>())
                {
                    subtypes.Add(MetadataTypeMapper.EdtTokenToDesigner(token) ?? token);
                }
                index.AddDefinedType(name, subtypes);
            }
            catch
            {
                // Skip: битый XML или не наш формат.
            }
        }
    }

    /// <summary>
    /// Объекты одного вида: <c>src/&lt;Папка&gt;/&lt;Имя&gt;/&lt;Имя&gt;.mdo</c>.
    /// Корень файла — <c>mdclass:&lt;Вид&gt;</c>; файлы с другим корнем (например,
    /// <c>StyleItem</c> в <c>StyleItems</c> или форма внутри папки объекта) пропускаем.
    /// </summary>
    private static void LoadKind(MetadataIndex index, string dir, string kind, string sourceRoot)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in EnumerateObjectFiles(dir))
        {
            try
            {
                var root = XDocument.Load(file).Root;
                if (root is null) continue;
                if (!root.Name.LocalName.Equals(kind, StringComparison.OrdinalIgnoreCase)) continue;

                var entity = kind.Equals("Enum", StringComparison.OrdinalIgnoreCase)
                    ? ParseEnum(root)
                    : ParseEntity(root, kind, index);
                // Файл объекта (PKG-7h): путь от корня выгрузки в POSIX-виде —
                // по нему `metadata list` и панель «Проект» показывают, что открыть.
                if (entity is not null)
                    index.Add(entity with
                    {
                        File = Path.GetRelativePath(sourceRoot, file).Replace('\\', '/'),
                    });
            }
            catch
            {
                // Skip: битый XML или не наш формат.
            }
        }
    }

    /// <summary>
    /// Файлы объектов вида: подпапка <c>&lt;Имя&gt;</c> → файл <c>&lt;Имя&gt;.mdo</c>.
    /// Формы, команды и справка лежат глубже (и в подпапках <c>Forms</c>, <c>Commands</c>)
    /// и не читаются. Если имя файла не совпало с папкой — берём единственный
    /// <c>.mdo</c> верхнего уровня папки объекта.
    /// </summary>
    private static IEnumerable<string> EnumerateObjectFiles(string dir)
    {
        string[] subdirs;
        try { subdirs = Directory.GetDirectories(dir); }
        catch { yield break; }

        foreach (var sub in subdirs)
        {
            var expected = Path.Combine(sub, Path.GetFileName(sub) + ".mdo");
            if (File.Exists(expected))
            {
                yield return expected;
                continue;
            }

            string[] top;
            try { top = Directory.GetFiles(sub, "*.mdo"); }
            catch { continue; }
            if (top.Length == 1) yield return top[0];
        }
    }

    /// <summary>
    /// Имена объектов вида, у которых в EDT нет «своего» вида метаданных в
    /// <see cref="MetadataKind.All"/> (<c>CommonPicture</c>, <c>StyleItem</c>):
    /// это имена значений глобальных «библиотек значений» (<c>БиблиотекаКартинок</c>,
    /// <c>ЦветаСтиля</c>, <c>ШрифтыСтиля</c>, <c>РамкиСтиля</c>).
    /// </summary>
    private static void LoadConfigurationNames(MetadataIndex index, string dir, string kind)
    {
        if (!Directory.Exists(dir)) return;
        foreach (var file in EnumerateObjectFiles(dir))
        {
            try
            {
                var root = XDocument.Load(file).Root;
                if (root is null) continue;
                if (!root.Name.LocalName.Equals(kind, StringComparison.OrdinalIgnoreCase)) continue;

                var name = ChildValue(root, "name");
                if (!string.IsNullOrEmpty(name)) index.AddConfigurationName(kind, name);
            }
            catch
            {
                // Skip: битый XML или не наш формат.
            }
        }
    }

    /// <summary>
    /// Объект метаданных из <c>.mdo</c>: <c>&lt;name&gt;</c>, <c>&lt;attributes&gt;</c>,
    /// <c>&lt;tabularSections&gt;</c> (с вложенными <c>&lt;attributes&gt;</c>),
    /// <c>&lt;dimensions&gt;</c> и <c>&lt;resources&gt;</c>.
    ///
    /// Блоки <c>&lt;standardAttributes&gt;</c> (Ref, Description, Order, Active, LineNumber,
    /// Recorder, Period, Posted, Number) не читаются: это платформенные стандартные
    /// реквизиты, их состав задаёт система типов платформы, а не метаданные.
    /// </summary>
    private static MetadataEntity? ParseEntity(XElement root, string kind, MetadataIndex index)
    {
        var name = ChildValue(root, "name");
        if (string.IsNullOrEmpty(name)) return null;

        var attributes = ParseAttributes(root, "attributes", index);
        var dimensions = ParseAttributes(root, "dimensions", index);
        var resources = ParseAttributes(root, "resources", index);

        var tabularSections = new List<MetadataTabularSection>();
        foreach (var ts in Children(root, "tabularSections"))
        {
            var tsName = ChildValue(ts, "name");
            if (string.IsNullOrEmpty(tsName)) continue;
            tabularSections.Add(
                new MetadataTabularSection(tsName, ParseAttributes(ts, "attributes", index)));
        }

        return new MetadataEntity(
            kind, name, attributes, Array.Empty<string>(),
            tabularSections.Count > 0 ? tabularSections : null,
            dimensions.Count > 0 ? dimensions : null,
            resources.Count > 0 ? resources : null);
    }

    /// <summary>Реквизиты блока (<c>&lt;attributes uuid&gt;</c>, <c>&lt;dimensions uuid&gt;</c>, ...): <c>&lt;name&gt;</c> + <c>&lt;type&gt;</c>.</summary>
    private static List<MetadataAttribute> ParseAttributes(XElement parent, string blockName, MetadataIndex index)
    {
        var result = new List<MetadataAttribute>();
        foreach (var node in Children(parent, blockName))
        {
            var attrName = ChildValue(node, "name");
            if (string.IsNullOrEmpty(attrName)) continue;
            var type = MetadataTypeMapper.MapEdtTypeElement(Child(node, "type"), index);
            result.Add(new MetadataAttribute(attrName, type));
        }
        return result;
    }

    /// <summary>Перечисление: имя + значения (<c>&lt;enumValues uuid&gt;</c> → <c>&lt;name&gt;</c>).</summary>
    private static MetadataEntity? ParseEnum(XElement root)
    {
        var name = ChildValue(root, "name");
        if (string.IsNullOrEmpty(name)) return null;

        var values = new List<string>();
        foreach (var ev in Children(root, "enumValues"))
        {
            var valName = ChildValue(ev, "name");
            if (!string.IsNullOrEmpty(valName)) values.Add(valName);
        }

        return new MetadataEntity("Enum", name, Array.Empty<MetadataAttribute>(), values);
    }

    /// <summary>Дочерние элементы по LocalName: в <c>.mdo</c> имена без префикса (namespace не важен).</summary>
    private static IEnumerable<XElement> Children(XElement parent, string localName)
        => parent.Elements().Where(e => e.Name.LocalName.Equals(localName, StringComparison.OrdinalIgnoreCase));

    /// <summary>Первый дочерний элемент по LocalName (<c>null</c> — нет такого).</summary>
    private static XElement? Child(XElement parent, string localName)
        => Children(parent, localName).FirstOrDefault();

    /// <summary>
    /// Текст первого дочернего элемента по LocalName. Только прямой потомок: в
    /// <c>.mdo</c> теги <c>&lt;name&gt;</c> есть и внутри <c>&lt;standardAttributes&gt;</c>,
    /// и внутри <c>&lt;tabularSections&gt;</c> — их брать нельзя.
    /// </summary>
    private static string? ChildValue(XElement parent, string localName)
        => Child(parent, localName)?.Value.Trim();
}
