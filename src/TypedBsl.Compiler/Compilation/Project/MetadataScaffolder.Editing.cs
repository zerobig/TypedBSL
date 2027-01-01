using System.Xml.Linq;
using TypedBsl.Compiler.Semantics.Metadata;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>Результат правки существующего объекта вклада (PKG-7h).</summary>
/// <param name="File">Путь XML объекта относительно каталога манифеста (POSIX-вид).</param>
/// <param name="Element">
/// Что изменено: <c>Attribute.АдресСервиса</c>, <c>TabularSection.Товары</c>,
/// <c>TabularSection.Товары.Количество</c>, <c>Object</c> (удаление целиком).
/// </param>
/// <param name="Changed"><c>false</c> — такой реквизит/ТЧ уже был, файл не изменён.</param>
public sealed record MetadataEditResult(
    string Kind,
    string Name,
    string File,
    string Element,
    bool Changed);

/// <summary>
/// Правка уже существующего объекта вклада (PKG-7h): дописать реквизит, табличную
/// часть, реквизит табличной части, удалить объект. Продолжение
/// <see cref="MetadataScaffolder.Add"/>: сначала объект создаётся, потом
/// обрастает составом — без Конфигуратора и без переписывания файла целиком.
///
/// Файл читается как <see cref="XDocument"/> и меняется точечно: свойства, формы,
/// права и всё, что автор дописал руками, остаётся на месте (в отличие от
/// перезаписи по <see cref="MetadataObjectSpec"/>). Повторное добавление того же
/// реквизита — не ошибка и не дубль: <see cref="MetadataEditResult.Changed"/> =
/// <c>false</c>, файл не тронут.
/// </summary>
public static partial class MetadataScaffolder
{
    private static readonly XNamespace Md = "http://v8.1c.ru/8.3/MDClasses";

    /// <summary>Реквизит объекта: дописывается в <c>ChildObjects</c> существующего файла.</summary>
    public static MetadataEditResult AddAttribute(
        string manifestPath, MetadataKind kind, string entityName, MetadataAttributeRequest attribute)
    {
        ValidateName(attribute.Name, $"Имя реквизита {entityName}");
        if (kind.HasValueType)
            throw new InvalidOperationException(
                $"У вида {kind.Prefix} ({kind.Kind}) нет реквизитов: у него одно значение — тип значения.");
        if (kind.Kind.Equals("Enum", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException(
                "У перечисления не бывает реквизитов — его состав это значения (add enum <Имя> --value …).");

        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"Attribute.{attribute.Name}";

        if (FindChild(childObjects, "Attribute", attribute.Name) is not null)
            return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: false);

        var spec = BuildAttributes([attribute], entityName, target.Uuid)[0];
        childObjects.Add(MetadataXmlWriter.AttributeElement(spec));
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: true);
    }

    /// <summary>
    /// Табличная часть объекта: пустая или сразу с колонками (<paramref name="columns"/>).
    /// Уже существующая ТЧ не переписывается — колонки в неё добавляет
    /// <see cref="AddTabularSectionAttribute"/>.
    /// </summary>
    public static MetadataEditResult AddTabularSection(
        string manifestPath, MetadataKind kind, string entityName, string sectionName,
        IReadOnlyList<MetadataAttributeRequest>? columns = null)
    {
        ValidateName(sectionName, $"Имя табличной части {entityName}");
        if (!kind.HasTabularSections)
            throw new InvalidOperationException(
                $"У вида {kind.Prefix} ({kind.Kind}) табличных частей не бывает.");

        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"TabularSection.{sectionName}";

        if (FindChild(childObjects, "TabularSection", sectionName) is not null)
            return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: false);

        // uuid ТЧ — от uuid объекта, с префиксом вида: реквизит и ТЧ с одним именем
        // не должны получить один uuid.
        var sectionUuid = MetadataUuid.Child(target.Uuid, $"TabularSection.{sectionName}");
        var section = new XElement(Md + "TabularSection",
            new XAttribute("uuid", sectionUuid),
            new XElement(Md + "Properties", new XElement(Md + "Name", sectionName)));

        var specs = BuildAttributes(columns, sectionName, sectionUuid);
        if (specs.Count > 0)
        {
            var sectionChildren = new XElement(Md + "ChildObjects");
            foreach (var column in specs)
                sectionChildren.Add(MetadataXmlWriter.AttributeElement(column));
            section.Add(sectionChildren);
        }

        childObjects.Add(section);
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: true);
    }

    /// <summary>Реквизит существующей табличной части.</summary>
    public static MetadataEditResult AddTabularSectionAttribute(
        string manifestPath, MetadataKind kind, string entityName, string sectionName,
        MetadataAttributeRequest attribute)
    {
        ValidateName(attribute.Name, $"Имя реквизита табличной части {sectionName}");
        if (!kind.HasTabularSections)
            throw new InvalidOperationException(
                $"У вида {kind.Prefix} ({kind.Kind}) табличных частей не бывает.");

        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"TabularSection.{sectionName}.{attribute.Name}";

        var section = FindChild(childObjects, "TabularSection", sectionName)
            ?? throw new InvalidOperationException(
                $"У объекта {kind.Prefix}.{entityName} нет табличной части '{sectionName}'. " +
                "Сначала создайте её: typedbsl metadata add tabular-section " +
                $"{kind.Kind.ToLowerInvariant()}.{entityName} {sectionName}");

        var sectionChildren = EnsureChildObjects(section);
        if (FindChild(sectionChildren, "Attribute", attribute.Name) is not null)
            return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: false);

        var sectionUuid = section.Attribute("uuid")?.Value ?? string.Empty;
        var spec = BuildAttributes([attribute], sectionName, sectionUuid)[0];
        sectionChildren.Add(MetadataXmlWriter.AttributeElement(spec));
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: true);
    }

    /// <summary>
    /// Удаляет объект из вклада: файл XML (и папку вида, если она опустела).
    /// Манифест не трогаем — <c>provides.metadata</c> остаётся объявленным, даже
    /// если вклад опустел: это решение автора, а не следствие удаления объекта.
    /// </summary>
    public static MetadataEditResult Remove(string manifestPath, MetadataKind kind, string entityName)
    {
        var (contributionDir, contributionPath) = ContributionOf(manifestPath);
        var expectedFile = Path.Combine(contributionDir, kind.Folder, $"{kind.Prefix}.{entityName}.xml");
        var existing = FindExisting(contributionDir, kind, entityName, expectedFile)
            ?? throw new InvalidOperationException(
                $"Объект {kind.Kind}.{entityName} во вкладе не найден — удалять нечего.");

        var fullPath = ToFullPath(contributionDir, existing.File);
        File.Delete(fullPath);

        var folder = Path.GetDirectoryName(fullPath);
        if (folder is not null && Directory.Exists(folder)
            && !Directory.EnumerateFileSystemEntries(folder).Any())
            Directory.Delete(folder);

        return new MetadataEditResult(
            kind.Kind, entityName, $"{ContributionPrefix(contributionPath)}{existing.File}",
            "Object", Changed: true);
    }

    // ───────────── общее для правок ─────────────

    /// <summary>Открытый файл объекта вклада: документ, путь и uuid объекта.</summary>
    private sealed record ObjectFile(
        XDocument Document, string FullPath, string RelativeFile, string Uuid, XElement Object);

    /// <summary>
    /// Файл существующего объекта вклада (тот же поиск, что у <see cref="Add"/>:
    /// по ожидаемому имени файла, а если файл назван иначе — по имени объекта).
    /// <see cref="InvalidOperationException"/> — объекта во вкладе нет.
    /// </summary>
    private static ObjectFile OpenExisting(string manifestPath, MetadataKind kind, string entityName)
    {
        var (contributionDir, contributionPath) = ContributionOf(manifestPath);
        var expectedFile = Path.Combine(contributionDir, kind.Folder, $"{kind.Prefix}.{entityName}.xml");
        var existing = FindExisting(contributionDir, kind, entityName, expectedFile)
            ?? throw new InvalidOperationException(
                $"Объект {kind.Kind}.{entityName} во вкладе не найден. Сначала создайте его: " +
                $"typedbsl metadata add {kind.Kind.ToLowerInvariant()} {entityName}");

        var fullPath = ToFullPath(contributionDir, existing.File);
        var document = XDocument.Load(fullPath);
        var obj = document.Root?.Elements().FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"Файл объекта {existing.File} пуст или не нашего формата.");

        return new ObjectFile(
            document, fullPath, $"{ContributionPrefix(contributionPath)}{existing.File}",
            existing.Uuid ?? string.Empty, obj);
    }

    /// <summary>Путь вклада из манифеста: каталог на диске и путь для вывода.</summary>
    private static (string Directory, string Path) ContributionOf(string manifestPath)
    {
        var fullPath = Path.GetFullPath(manifestPath);
        var manifestDir = Path.GetDirectoryName(fullPath)!;
        var manifest = File.Exists(fullPath) ? ProjectManifest.Load(fullPath) : new ProjectManifest();

        var contributionPath = string.IsNullOrWhiteSpace(manifest.Provides?.Metadata)
            ? DefaultContributionPath
            : manifest.Provides!.Metadata!;
        return (Path.GetFullPath(Path.Combine(manifestDir, contributionPath)), contributionPath);
    }

    private static string ToFullPath(string contributionDir, string relativeFile)
        => Path.Combine(contributionDir, relativeFile.Replace('/', Path.DirectorySeparatorChar));

    /// <summary><c>ChildObjects</c> объекта/ТЧ; создаётся, если его ещё нет (пустой объект).</summary>
    private static XElement EnsureChildObjects(XElement owner)
    {
        var childObjects = owner.Element(Md + "ChildObjects");
        if (childObjects is not null) return childObjects;

        childObjects = new XElement(Md + "ChildObjects");
        owner.Add(childObjects);
        return childObjects;
    }

    /// <summary>
    /// Дочерний элемент вида <paramref name="tag"/> (<c>Attribute</c>,
    /// <c>TabularSection</c>) с таким именем в <c>ChildObjects</c>. <c>null</c> — нет.
    /// </summary>
    private static XElement? FindChild(XElement childObjects, string tag, string name)
        => childObjects.Elements(Md + tag).FirstOrDefault(e => string.Equals(
            e.Element(Md + "Properties")?.Element(Md + "Name")?.Value, name,
            StringComparison.OrdinalIgnoreCase));
}
