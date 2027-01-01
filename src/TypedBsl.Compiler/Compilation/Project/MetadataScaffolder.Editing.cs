using System.Xml.Linq;
using TypedBsl.Compiler.Semantics.Metadata;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>Что сделала правка вклада — по этому CLI и мастер выбирают текст итога.</summary>
public enum MetadataEditOperation
{
    /// <summary>Элемент состава добавлен (или уже был — см. <see cref="MetadataEditResult.Changed"/>).</summary>
    Added,

    /// <summary>Элемент состава удалён.</summary>
    Removed,

    /// <summary>Тип реквизита или тип значения заменён (или уже такой).</summary>
    TypeChanged,
}

/// <summary>Результат правки существующего объекта вклада (PKG-7h).</summary>
/// <param name="File">Путь XML объекта относительно каталога манифеста (POSIX-вид).</param>
/// <param name="Element">
/// Что изменено: <c>Attribute.АдресСервиса</c>, <c>TabularSection.Товары</c>,
/// <c>TabularSection.Товары.Количество</c>, <c>ValueType</c> (тип значения
/// константы/параметра сеанса), <c>Object</c> (удаление объекта целиком).
/// </param>
/// <param name="Changed">
/// <c>false</c> — файл не изменён: такой реквизит/ТЧ уже был либо тип уже такой.
/// </param>
public sealed record MetadataEditResult(
    string Kind,
    string Name,
    string File,
    string Element,
    bool Changed,
    MetadataEditOperation Operation = MetadataEditOperation.Added);

/// <summary>
/// Правка уже существующего объекта вклада (PKG-7h): дописать реквизит, табличную
/// часть, реквизит табличной части, удалить их (<c>Remove*</c>), сменить тип
/// реквизита или тип значения (<c>Set*Type</c>), удалить объект целиком.
/// Продолжение <see cref="MetadataScaffolder.Add"/>: сначала объект создаётся,
/// потом обрастает составом — без Конфигуратора и без переписывания файла целиком.
///
/// Файл читается как <see cref="XDocument"/> и меняется точечно: свойства, формы,
/// права и всё, что автор дописал руками, остаётся на месте (в отличие от
/// перезаписи по <see cref="MetadataObjectSpec"/>). Повторное добавление того же
/// реквизита — не ошибка и не дубль: <see cref="MetadataEditResult.Changed"/> =
/// <c>false</c>, файл не тронут; смена типа на уже действующий — тоже.
///
/// Чего правка не делает: не переименовывает реквизиты и не удаляет значения
/// перечисления — имя реквизита может быть завязано на формы и роли (это работа
/// Конфигуратора), а значения перечисления правятся вручную.
/// </summary>
public static partial class MetadataScaffolder
{
    private static readonly XNamespace Md = "http://v8.1c.ru/8.3/MDClasses";

    /// <summary>Реквизит объекта: дописывается в <c>ChildObjects</c> существующего файла.</summary>
    public static MetadataEditResult AddAttribute(
        string manifestPath, MetadataKind kind, string entityName, MetadataAttributeRequest attribute)
    {
        ValidateName(attribute.Name, $"Имя реквизита {entityName}");
        EnsureCanHave(kind, MetadataMemberKind.Attribute, AttributeHint(kind));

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
        EnsureCanHave(kind, MetadataMemberKind.TabularSection);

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
        EnsureCanHave(kind, MetadataMemberKind.TabularSection);

        var target = OpenExisting(manifestPath, kind, entityName);
        var element = $"TabularSection.{sectionName}.{attribute.Name}";

        var section = FindSection(target, kind, entityName, sectionName);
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
            "Object", Changed: true, MetadataEditOperation.Removed);
    }

    // ───────────── удаление из состава ─────────────

    /// <summary>
    /// Удаляет реквизит объекта. Реквизита нет — ошибка для человека со списком
    /// того, что в объекте есть (опечатка в имени не должна выглядеть успехом).
    /// </summary>
    public static MetadataEditResult RemoveAttribute(
        string manifestPath, MetadataKind kind, string entityName, string attributeName)
    {
        EnsureCanHave(kind, MetadataMemberKind.Attribute, AttributeHint(kind));
        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"Attribute.{attributeName}";

        var attribute = FindChild(childObjects, "Attribute", attributeName)
            ?? throw NotFound(kind, entityName, "реквизита", attributeName, ListNames(childObjects, "Attribute"));
        attribute.Remove();
        PruneChildObjects(target.Object, childObjects);
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(
            kind.Kind, entityName, target.RelativeFile, element, Changed: true,
            MetadataEditOperation.Removed);
    }

    /// <summary>Удаляет табличную часть вместе с её реквизитами.</summary>
    public static MetadataEditResult RemoveTabularSection(
        string manifestPath, MetadataKind kind, string entityName, string sectionName)
    {
        EnsureCanHave(kind, MetadataMemberKind.TabularSection);
        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"TabularSection.{sectionName}";

        var section = FindChild(childObjects, "TabularSection", sectionName)
            ?? throw NotFound(kind, entityName, "табличной части", sectionName,
                ListNames(childObjects, "TabularSection"));
        section.Remove();
        PruneChildObjects(target.Object, childObjects);
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(
            kind.Kind, entityName, target.RelativeFile, element, Changed: true,
            MetadataEditOperation.Removed);
    }

    /// <summary>Удаляет реквизит табличной части (сама ТЧ остаётся).</summary>
    public static MetadataEditResult RemoveTabularSectionAttribute(
        string manifestPath, MetadataKind kind, string entityName, string sectionName,
        string attributeName)
    {
        EnsureCanHave(kind, MetadataMemberKind.TabularSection);
        var target = OpenExisting(manifestPath, kind, entityName);
        var section = FindSection(target, kind, entityName, sectionName);
        var sectionChildren = EnsureChildObjects(section);
        var element = $"TabularSection.{sectionName}.{attributeName}";

        var column = FindChild(sectionChildren, "Attribute", attributeName)
            ?? throw NotFound(kind, entityName, $"реквизита табличной части {sectionName}",
                attributeName, ListNames(sectionChildren, "Attribute"));
        column.Remove();
        PruneChildObjects(section, sectionChildren);
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(
            kind.Kind, entityName, target.RelativeFile, element, Changed: true,
            MetadataEditOperation.Removed);
    }

    // ───────────── смена типа ─────────────

    /// <summary>
    /// Меняет тип реквизита объекта. Меняется только <c>Properties/Type</c>:
    /// <c>uuid</c>, рукописные свойства и формы остаются. Тип уже такой — файл не
    /// тронут (<see cref="MetadataEditResult.Changed"/> = <c>false</c>).
    /// </summary>
    public static MetadataEditResult SetAttributeType(
        string manifestPath, MetadataKind kind, string entityName, string attributeName, string? typeText)
    {
        EnsureCanHave(kind, MetadataMemberKind.Attribute, AttributeHint(kind));
        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"Attribute.{attributeName}";

        var attribute = FindChild(childObjects, "Attribute", attributeName)
            ?? throw NotFound(kind, entityName, "реквизита", attributeName, ListNames(childObjects, "Attribute"));
        var changed = SetTypeElement(PropertiesOf(attribute, element),
            ParseTypes(typeText, $"Тип реквизита '{attributeName}'"));
        if (changed) target.Document.Save(target.FullPath);

        return new MetadataEditResult(
            kind.Kind, entityName, target.RelativeFile, element, changed,
            MetadataEditOperation.TypeChanged);
    }

    /// <summary>Меняет тип реквизита табличной части (сама ТЧ не меняется).</summary>
    public static MetadataEditResult SetTabularSectionAttributeType(
        string manifestPath, MetadataKind kind, string entityName, string sectionName,
        string attributeName, string? typeText)
    {
        EnsureCanHave(kind, MetadataMemberKind.TabularSection);
        var target = OpenExisting(manifestPath, kind, entityName);
        var section = FindSection(target, kind, entityName, sectionName);
        var sectionChildren = EnsureChildObjects(section);
        var element = $"TabularSection.{sectionName}.{attributeName}";

        var column = FindChild(sectionChildren, "Attribute", attributeName)
            ?? throw NotFound(kind, entityName, $"реквизита табличной части {sectionName}",
                attributeName, ListNames(sectionChildren, "Attribute"));
        var changed = SetTypeElement(PropertiesOf(column, element),
            ParseTypes(typeText, $"Тип реквизита '{attributeName}'"));
        if (changed) target.Document.Save(target.FullPath);

        return new MetadataEditResult(
            kind.Kind, entityName, target.RelativeFile, element, changed,
            MetadataEditOperation.TypeChanged);
    }

    /// <summary>
    /// Меняет тип значения константы или параметра сеанса
    /// (<c>Properties/Type</c> самого объекта). Единственный способ поправить
    /// константу, созданную с неверным <c>--type</c>.
    /// </summary>
    public static MetadataEditResult SetValueType(
        string manifestPath, MetadataKind kind, string entityName, string? typeText)
    {
        EnsureCanHave(kind, MetadataMemberKind.ValueType,
            $"Тип меняется у реквизита: typedbsl metadata set-type " +
            $"{kind.Kind.ToLowerInvariant()}.{entityName} <Реквизит> --type \"…\".");

        var target = OpenExisting(manifestPath, kind, entityName);
        var properties = target.Object.Element(Md + "Properties")
            ?? throw new InvalidOperationException(
                $"У {kind.Kind}.{entityName} в файле нет Properties — файл не нашего формата.");

        var changed = SetTypeElement(properties, ParseTypes(typeText, $"Тип значения '{entityName}'"));
        if (changed) target.Document.Save(target.FullPath);

        return new MetadataEditResult(
            kind.Kind, entityName, target.RelativeFile, "ValueType", changed,
            MetadataEditOperation.TypeChanged);
    }

    /// <summary>
    /// Приводит <c>Properties/Type</c> к данному типу. <c>true</c> — элемент
    /// изменён (или дописан). Сравнение — по сгенерированному дереву
    /// (<see cref="System.Xml.Linq.XNode.DeepEquals"/>): повторный
    /// <c>set-type</c> с тем же типом файл не трогает.
    /// </summary>
    private static bool SetTypeElement(XElement properties, IReadOnlyList<MetadataTypeEntry> types)
    {
        var generated = MetadataXmlWriter.TypeElement(types);
        var existing = properties.Element(Md + "Type");

        if (existing is not null)
        {
            if (System.Xml.Linq.XNode.DeepEquals(existing, generated)) return false;
            existing.ReplaceWith(generated);
            return true;
        }

        // <Type> не было (рукописный XML) — ставим сразу после <Name>, как у писателя.
        var name = properties.Element(Md + "Name");
        if (name is not null) name.AddAfterSelf(generated);
        else properties.AddFirst(generated);
        return true;
    }

    private static IReadOnlyList<MetadataTypeEntry> ParseTypes(string? typeText, string what)
    {
        if (!MetadataTypeText.TryParse(typeText, out var types, out var error))
            throw new InvalidOperationException($"{what}: {error}");
        return types;
    }

    private static XElement PropertiesOf(XElement owner, string element)
        => owner.Element(Md + "Properties")
           ?? throw new InvalidOperationException($"У {element} в файле нет Properties — файл не нашего формата.");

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

    /// <summary>
    /// Табличная часть объекта. Её нет — ошибка с готовой командой: автор чаще
    /// забывает создать ТЧ, чем ошибается в её имени.
    /// </summary>
    private static XElement FindSection(
        ObjectFile target, MetadataKind kind, string entityName, string sectionName)
    {
        var childObjects = EnsureChildObjects(target.Object);
        return FindChild(childObjects, "TabularSection", sectionName)
            ?? throw new InvalidOperationException(
                $"У объекта {kind.Prefix}.{entityName} нет табличной части '{sectionName}'. " +
                "Сначала создайте её: typedbsl metadata add tabular-section " +
                $"{kind.Kind.ToLowerInvariant()}.{entityName} {sectionName}");
    }

    /// <summary>Имена детей вида <paramref name="tag"/> — для подсказки «есть: …».</summary>
    private static IReadOnlyList<string> ListNames(XElement childObjects, string tag)
        => childObjects.Elements(Md + tag)
            .Select(e => e.Element(Md + "Properties")?.Element(Md + "Name")?.Value)
            .Where(n => !string.IsNullOrEmpty(n))
            .Select(n => n!)
            .ToList();

    /// <summary>
    /// «Не найден» с перечислением того, что есть: опечатка в имени реквизита
    /// должна показывать, из чего выбирать.
    /// </summary>
    private static InvalidOperationException NotFound(
        MetadataKind kind, string entityName, string what, string name, IReadOnlyList<string> available)
        => new($"У объекта {kind.Prefix}.{entityName} нет {what} '{name}'." +
               (available.Count == 0 ? " Состав пуст." : $" Есть: {string.Join(", ", available)}."));

    /// <summary>
    /// Опустевший <c>ChildObjects</c> убираем: писатель (<see cref="MetadataXmlWriter"/>)
    /// пустой элемент не пишет, и файл после удаления последнего реквизита должен
    /// выглядеть так же, как созданный с нуля.
    /// </summary>
    private static void PruneChildObjects(XElement owner, XElement childObjects)
    {
        if (!childObjects.HasElements) childObjects.Remove();
    }

    /// <summary>
    /// Элемент состава, которого у вида не бывает: у перечисления нет реквизитов,
    /// у регистра сведений — табличных частей, у константы — ни того, ни другого
    /// (у неё тип значения). Проверка одна на все команды и выведена из состава
    /// вида (<see cref="MetadataKind.Members"/>), а не из списка видов рядом с
    /// каждой командой: новый вид описывается одной строкой таблицы, и проверки
    /// получает сразу.
    ///
    /// Сообщение говорит, из чего вид состоит: «У вида РегистрСведений
    /// (InformationRegister) не бывает табличных частей. Его состав: измерения,
    /// ресурсы, реквизиты.»
    /// </summary>
    private static void EnsureCanHave(MetadataKind kind, MetadataMemberKind member, string? hint = null)
    {
        if (kind.Has(member)) return;

        var message = $"У вида {kind.Prefix} ({kind.Kind}) не бывает {MetadataMembers.Genitive(member)}. " +
                      $"Его состав: {kind.Composition}.";
        throw new InvalidOperationException(hint is null ? message : $"{message} {hint}");
    }

    /// <summary>
    /// Подсказка к отказу в реквизите: у константы и параметра сеанса вместо
    /// реквизитов тип значения — сказать, какой командой его менять.
    /// </summary>
    private static string? AttributeHint(MetadataKind kind)
        => kind.HasValueType
            ? $"Тип значения меняется командой typedbsl metadata set-type " +
              $"{kind.Kind.ToLowerInvariant()}.<Объект> --type \"…\"."
            : null;
}
