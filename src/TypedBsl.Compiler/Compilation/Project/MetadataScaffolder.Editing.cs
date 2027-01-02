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
/// Правка уже существующего объекта вклада (PKG-7h): дописать элемент состава и
/// удалить его, сменить тип элемента, удалить объект целиком. Продолжение
/// <see cref="MetadataScaffolder.Add"/>: сначала объект создаётся, потом
/// обрастает составом — без Конфигуратора и без переписывания файла целиком.
///
/// Что за элементы бывают и что с ними можно делать — таблица членов состава
/// (<see cref="MetadataMembers.All"/>), а не список методов здесь: реквизит,
/// измерение, ресурс, реквизит ТЧ, табличная часть, значение перечисления,
/// тип значения. Обобщённые <see cref="AddMember"/>/<see cref="RemoveMember"/>/
/// <see cref="SetMemberType"/> принимают член состава кодом — ими пользуются
/// CLI и LSP, чтобы новый элемент состава не требовал новой ветки в каждом слое.
///
/// Файл читается как <see cref="XDocument"/> и меняется точечно: свойства, формы,
/// права и всё, что автор дописал руками, остаётся на месте (в отличие от
/// перезаписи по <see cref="MetadataObjectSpec"/>). Повторное добавление того же
/// элемента — не ошибка и не дубль: <see cref="MetadataEditResult.Changed"/> =
/// <c>false</c>, файл не тронут; смена типа на уже действующий — тоже.
///
/// Чего правка не делает: не переименовывает реквизиты и значения перечисления —
/// имя реквизита может быть завязано на формы и роли (это работа
/// Конфигуратора); значение перечисления переименовывается удалением и
/// добавлением.
/// </summary>
public static partial class MetadataScaffolder
{
    private static readonly XNamespace Md = "http://v8.1c.ru/8.3/MDClasses";

    /// <summary>
    /// Добавляет элемент состава в существующий объект вклада — точка входа для
    /// CLI и LSP: элемент приходит членом состава из таблицы
    /// <see cref="MetadataMembers.All"/>, а не отдельным методом на каждый род.
    /// Что у вида бывает — проверяет <see cref="EnsureCanOperate"/>: значение
    /// перечисления у справочника, измерение у перечисления и тип у значения —
    /// ошибка с составом вида.
    /// </summary>
    /// <param name="member">Член состава: реквизит, измерение, ресурс, значение перечисления, табличная часть, реквизит ТЧ, шаблон URL, метод шаблона URL.</param>
    /// <param name="name">Имя элемента (идентификатор 1С).</param>
    /// <param name="typeText">Тип в синтаксисе TypedBSL (<c>Строка(200)</c>); пусто — «Любое». У значения перечисления типа нет.</param>
    /// <param name="section">Табличная часть — только для реквизита ТЧ; шаблон URL — только для его метода.</param>
    /// <param name="columns">Колонки новой табличной части — только для табличной части.</param>
    /// <param name="template">Шаблон адреса URL (<c>/package/{name}</c>) — только для шаблона URL.</param>
    /// <param name="httpMethod">HTTP-метод (<c>GET</c>, <c>POST</c>, …) — только для метода шаблона URL.</param>
    /// <param name="handler">Имя метода модуля сервиса — только для метода шаблона URL.</param>
    public static MetadataEditResult AddMember(
        string manifestPath, MetadataKind kind, string entityName, MetadataMemberKind member,
        string name, string? typeText = null, string? section = null,
        IReadOnlyList<MetadataAttributeRequest>? columns = null,
        string? template = null, string? httpMethod = null, string? handler = null)
        => member switch
        {
            MetadataMemberKind.TabularSection => AddTabularSection(
                manifestPath, kind, entityName, name, columns),
            MetadataMemberKind.TabularSectionAttribute => AddTabularSectionAttribute(
                manifestPath, kind, entityName, RequireSection(section, member),
                new MetadataAttributeRequest(name, typeText)),
            MetadataMemberKind.UrlTemplate => AddUrlTemplate(
                manifestPath, kind, entityName, name, template),
            MetadataMemberKind.UrlTemplateMethod => AddUrlTemplateMethod(
                manifestPath, kind, entityName, RequireSection(section, member),
                name, httpMethod, handler),
            MetadataMemberKind.EnumValue => AddEnumValue(manifestPath, kind, entityName, name),
            _ => AddChildMember(
                manifestPath, kind, entityName, member, new MetadataAttributeRequest(name, typeText)),
        };

    /// <summary>Реквизит объекта: дописывается в <c>ChildObjects</c> существующего файла.</summary>
    public static MetadataEditResult AddAttribute(
        string manifestPath, MetadataKind kind, string entityName, MetadataAttributeRequest attribute)
        => AddChildMember(manifestPath, kind, entityName, MetadataMemberKind.Attribute, attribute);

    /// <summary>
    /// Измерение регистра — тот же элемент <c>ChildObjects</c>, что и реквизит, но
    /// с тегом <c>Dimension</c>: у регистра сведений/накопления это ключ записи,
    /// и без него регистр пуст. У видов без измерений — ошибка с составом вида.
    /// </summary>
    public static MetadataEditResult AddDimension(
        string manifestPath, MetadataKind kind, string entityName, MetadataAttributeRequest dimension)
        => AddChildMember(manifestPath, kind, entityName, MetadataMemberKind.Dimension, dimension);

    /// <summary>Ресурс регистра (тег <c>Resource</c>): то, что накапливает регистр.</summary>
    public static MetadataEditResult AddResource(
        string manifestPath, MetadataKind kind, string entityName, MetadataAttributeRequest resource)
        => AddChildMember(manifestPath, kind, entityName, MetadataMemberKind.Resource, resource);

    /// <summary>
    /// Значение перечисления (<c>ChildObjects/EnumValue</c>): имя и есть значение,
    /// типа у него не бывает. uuid — тот же детерминированный, что у значения,
    /// созданного вместе с перечислением, поэтому <c>add enum --value X</c> и
    /// <c>add enum-value … X</c> дают одинаковый файл.
    /// </summary>
    public static MetadataEditResult AddEnumValue(
        string manifestPath, MetadataKind kind, string entityName, string value)
    {
        var descriptor = MetadataMembers.Of(MetadataMemberKind.EnumValue);
        ValidateName(value, $"Имя {descriptor.GenitiveSingular} {entityName}");
        EnsureCanOperate(kind, MetadataMemberKind.EnumValue, MetadataMemberOps.Add);

        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"{descriptor.Tag}.{value}";

        if (FindChild(childObjects, descriptor.Tag, value) is not null)
            return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: false);

        childObjects.Add(MetadataXmlWriter.EnumValueElement(
            new MetadataEnumValueSpec(value, MetadataUuid.Child(target.Uuid, value))));
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: true);
    }

    /// <summary>
    /// Шаблон URL HTTP-сервиса (<c>ChildObjects/URLTemplate</c>): имя и шаблон
    /// адреса. Без шаблона URL метод вызывать не по чему — платформа такой
    /// шаблон не примет, поэтому он обязателен.
    /// </summary>
    /// <param name="template">Шаблон адреса: <c>/package/{name}</c> (ведущий «/» дописывается).</param>
    public static MetadataEditResult AddUrlTemplate(
        string manifestPath, MetadataKind kind, string entityName, string name, string? template)
    {
        var descriptor = MetadataMembers.Of(MetadataMemberKind.UrlTemplate);
        ValidateName(name, $"Имя {descriptor.GenitiveSingular} {entityName}");
        EnsureCanOperate(kind, MetadataMemberKind.UrlTemplate, MetadataMemberOps.Add);

        if (string.IsNullOrWhiteSpace(template))
            throw new InvalidOperationException(
                $"Шаблон URL '{name}' у HTTP-сервиса '{entityName}': укажите шаблон адреса — " +
                "«--template \"/package/{name}\"»: без него метод не по чему вызвать.");

        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"{descriptor.Tag}.{name}";

        if (FindChild(childObjects, descriptor.Tag, name) is not null)
            return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: false);

        childObjects.Add(MetadataXmlWriter.UrlTemplateElement(new MetadataUrlTemplateSpec(
            name, NormalizeUrlTemplate(template), UrlTemplateUuid(target.Uuid, name))));
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: true);
    }

    /// <summary>
    /// Метод шаблона URL (<c>URLTemplate/ChildObjects/Method</c>): имя,
    /// HTTP-метод и обработчик — имя метода модуля HTTP-сервиса, который
    /// платформа вызовет по этому адресу.
    /// </summary>
    /// <param name="templateName">Шаблон URL, в который добавляется метод.</param>
    /// <param name="httpMethod"><c>GET</c>, <c>POST</c>, … — регистр не важен.</param>
    /// <param name="handler">Имя метода модуля HTTP-сервиса (идентификатор 1С).</param>
    public static MetadataEditResult AddUrlTemplateMethod(
        string manifestPath, MetadataKind kind, string entityName, string templateName,
        string name, string? httpMethod, string? handler)
    {
        var descriptor = MetadataMembers.Of(MetadataMemberKind.UrlTemplateMethod);
        ValidateName(name, $"Имя {descriptor.GenitiveSingular} {entityName}");
        EnsureCanOperate(kind, MetadataMemberKind.UrlTemplate, MetadataMemberOps.Add);

        var method = NormalizeHttpMethod(httpMethod, name);
        if (string.IsNullOrWhiteSpace(handler))
            throw new InvalidOperationException(
                $"{descriptor.Noun} '{name}': укажите обработчик — имя метода модуля HTTP-сервиса " +
                "«--handler получитьПакет»: без него платформа не знает, что вызывать.");
        ValidateName(handler.Trim(), $"Имя обработчика метода '{name}'");

        var target = OpenExisting(manifestPath, kind, entityName);
        var urlTemplate = FindUrlTemplate(target, kind, entityName, templateName);
        var element = $"{MetadataMembers.Code(MetadataMemberKind.UrlTemplate)}.{templateName}." +
                      $"{descriptor.Tag}.{name}";

        var methods = EnsureChildObjects(urlTemplate);
        if (FindChild(methods, descriptor.Tag, name) is not null)
            return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: false);

        methods.Add(MetadataXmlWriter.UrlMethodElement(new MetadataUrlMethodSpec(
            name, method, handler.Trim(),
            MetadataUuid.Child(UrlTemplateUuid(target.Uuid, templateName), $"Method.{name}"))));
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: true);
    }

    /// <summary>
    /// Общее для реквизита, измерения и ресурса: элемент состава с типом в
    /// <c>ChildObjects</c> (тег, названия и uuid — из таблицы членов состава).
    /// Повторное добавление того же имени — не дубль и не ошибка:
    /// <see cref="MetadataEditResult.Changed"/> = <c>false</c>.
    /// </summary>
    private static MetadataEditResult AddChildMember(
        string manifestPath, MetadataKind kind, string entityName,
        MetadataMemberKind member, MetadataAttributeRequest request)
    {
        var descriptor = MetadataMembers.Of(member);
        ValidateName(request.Name, $"Имя {descriptor.GenitiveSingular} {entityName}");
        EnsureCanOperate(kind, member, MetadataMemberOps.Add, AttributeHint(kind));

        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"{descriptor.Tag}.{request.Name}";

        if (FindChild(childObjects, descriptor.Tag, request.Name) is not null)
            return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: false);

        var spec = BuildMembers([request], entityName, target.Uuid, member)[0];
        childObjects.Add(MetadataXmlWriter.MemberElement(descriptor.Tag, spec));
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(kind.Kind, entityName, target.RelativeFile, element, Changed: true);
    }

    /// <summary>
    /// Контейнер элемента: табличная часть для реквизита ТЧ, шаблон URL для его
    /// метода. Без него элемент не к чему привязать — ошибка с готовой командой,
    /// а не «объект не найден».
    /// </summary>
    private static string RequireSection(string? section, MetadataMemberKind member)
        => string.IsNullOrWhiteSpace(section)
            ? throw new InvalidOperationException(member == MetadataMemberKind.UrlTemplateMethod
                ? $"{MetadataMembers.Of(member).Noun} — укажите шаблон URL: " +
                  "add url-method <вид>.<Объект> <Шаблон> <Имя> --http-method GET --handler ПолучитьПакет."
                : $"{MetadataMembers.Of(member).Noun} — укажите табличную часть: " +
                  "add ts-attribute <вид>.<Объект> <ТЧ> <Имя> --type \"Строка(200)\".")
            : section.Trim();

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

        var specs = BuildMembers(columns, sectionName, sectionUuid, MetadataMemberKind.Attribute);
        if (specs.Count > 0)
        {
            var sectionChildren = new XElement(Md + "ChildObjects");
            foreach (var column in specs)
                sectionChildren.Add(MetadataXmlWriter.MemberElement("Attribute", column));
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
        var spec = BuildMembers([attribute], sectionName, sectionUuid, MetadataMemberKind.Attribute)[0];
        sectionChildren.Add(MetadataXmlWriter.MemberElement("Attribute", spec));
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
    /// Удаляет элемент состава объекта — точка входа для CLI и LSP: реквизит,
    /// измерение, ресурс, значение перечисления, табличная часть, реквизит ТЧ.
    /// Элемента нет — ошибка для человека со списком того, что в объекте есть
    /// (опечатка в имени не должна выглядеть успехом).
    /// </summary>
    public static MetadataEditResult RemoveMember(
        string manifestPath, MetadataKind kind, string entityName, MetadataMemberKind member,
        string name, string? section = null)
        => member switch
        {
            MetadataMemberKind.TabularSection => RemoveTabularSection(
                manifestPath, kind, entityName, name),
            MetadataMemberKind.TabularSectionAttribute => RemoveTabularSectionAttribute(
                manifestPath, kind, entityName, RequireSection(section, member), name),
            MetadataMemberKind.UrlTemplate => RemoveUrlTemplate(
                manifestPath, kind, entityName, name),
            MetadataMemberKind.UrlTemplateMethod => RemoveUrlTemplateMethod(
                manifestPath, kind, entityName, RequireSection(section, member), name),
            _ => RemoveChildMember(manifestPath, kind, entityName, member, name),
        };

    /// <summary>Удаляет реквизит объекта.</summary>
    public static MetadataEditResult RemoveAttribute(
        string manifestPath, MetadataKind kind, string entityName, string attributeName)
        => RemoveChildMember(manifestPath, kind, entityName, MetadataMemberKind.Attribute, attributeName);

    /// <summary>Удаляет измерение регистра.</summary>
    public static MetadataEditResult RemoveDimension(
        string manifestPath, MetadataKind kind, string entityName, string dimensionName)
        => RemoveChildMember(manifestPath, kind, entityName, MetadataMemberKind.Dimension, dimensionName);

    /// <summary>Удаляет ресурс регистра.</summary>
    public static MetadataEditResult RemoveResource(
        string manifestPath, MetadataKind kind, string entityName, string resourceName)
        => RemoveChildMember(manifestPath, kind, entityName, MetadataMemberKind.Resource, resourceName);

    /// <summary>Удаляет значение перечисления (само перечисление остаётся).</summary>
    public static MetadataEditResult RemoveEnumValue(
        string manifestPath, MetadataKind kind, string entityName, string value)
        => RemoveChildMember(manifestPath, kind, entityName, MetadataMemberKind.EnumValue, value);

    /// <summary>Удаляет шаблон URL HTTP-сервиса вместе с его методами.</summary>
    public static MetadataEditResult RemoveUrlTemplate(
        string manifestPath, MetadataKind kind, string entityName, string templateName)
    {
        var descriptor = MetadataMembers.Of(MetadataMemberKind.UrlTemplate);
        EnsureCanOperate(kind, MetadataMemberKind.UrlTemplate, MetadataMemberOps.Remove);

        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"{descriptor.Tag}.{templateName}";

        var urlTemplate = FindChild(childObjects, descriptor.Tag, templateName)
            ?? throw NotFound(kind, entityName, descriptor.GenitiveSingular, templateName,
                ListNames(childObjects, descriptor.Tag));
        urlTemplate.Remove();
        PruneChildObjects(target.Object, childObjects);
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(
            kind.Kind, entityName, target.RelativeFile, element, Changed: true,
            MetadataEditOperation.Removed);
    }

    /// <summary>Удаляет метод шаблона URL (сам шаблон остаётся).</summary>
    public static MetadataEditResult RemoveUrlTemplateMethod(
        string manifestPath, MetadataKind kind, string entityName, string templateName, string name)
    {
        var descriptor = MetadataMembers.Of(MetadataMemberKind.UrlTemplateMethod);
        EnsureCanOperate(kind, MetadataMemberKind.UrlTemplate, MetadataMemberOps.Remove);

        var target = OpenExisting(manifestPath, kind, entityName);
        var urlTemplate = FindUrlTemplate(target, kind, entityName, templateName);
        var methods = EnsureChildObjects(urlTemplate);
        var element = $"{MetadataMembers.Code(MetadataMemberKind.UrlTemplate)}.{templateName}." +
                      $"{descriptor.Tag}.{name}";

        var method = FindChild(methods, descriptor.Tag, name)
            ?? throw NotFound(kind, entityName, descriptor.GenitiveSingular, name,
                ListNames(methods, descriptor.Tag));
        method.Remove();
        PruneChildObjects(urlTemplate, methods);
        target.Document.Save(target.FullPath);

        return new MetadataEditResult(
            kind.Kind, entityName, target.RelativeFile, element, Changed: true,
            MetadataEditOperation.Removed);
    }

    /// <summary>
    /// Общее удаление элемента <c>ChildObjects</c> (реквизит, измерение, ресурс,
    /// значение перечисления): тег и названия — из таблицы членов состава.
    /// </summary>
    private static MetadataEditResult RemoveChildMember(
        string manifestPath, MetadataKind kind, string entityName,
        MetadataMemberKind member, string name)
    {
        var descriptor = MetadataMembers.Of(member);
        EnsureCanOperate(kind, member, MetadataMemberOps.Remove, AttributeHint(kind));

        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"{descriptor.Tag}.{name}";

        var child = FindChild(childObjects, descriptor.Tag, name)
            ?? throw NotFound(kind, entityName, descriptor.GenitiveSingular, name,
                ListNames(childObjects, descriptor.Tag));
        child.Remove();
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
    /// Меняет тип элемента состава — точка входа для CLI и LSP. Меняется только
    /// <c>Properties/Type</c>: <c>uuid</c>, рукописные свойства и формы остаются.
    /// Тип уже такой — файл не тронут (<see cref="MetadataEditResult.Changed"/> =
    /// <c>false</c>). У значения перечисления типа нет, а у типа значения
    /// (<see cref="MetadataMemberKind.ValueType"/>) <paramref name="name"/> не нужен.
    /// </summary>
    public static MetadataEditResult SetMemberType(
        string manifestPath, MetadataKind kind, string entityName, MetadataMemberKind member,
        string name, string? typeText, string? section = null)
        => member switch
        {
            MetadataMemberKind.TabularSectionAttribute => SetTabularSectionAttributeType(
                manifestPath, kind, entityName, RequireSection(section, member), name, typeText),
            MetadataMemberKind.ValueType => SetValueType(manifestPath, kind, entityName, typeText),
            _ => SetChildMemberType(manifestPath, kind, entityName, member, name, typeText),
        };

    /// <summary>Меняет тип реквизита объекта.</summary>
    public static MetadataEditResult SetAttributeType(
        string manifestPath, MetadataKind kind, string entityName, string attributeName, string? typeText)
        => SetChildMemberType(manifestPath, kind, entityName, MetadataMemberKind.Attribute, attributeName, typeText);

    /// <summary>Меняет тип измерения регистра.</summary>
    public static MetadataEditResult SetDimensionType(
        string manifestPath, MetadataKind kind, string entityName, string dimensionName, string? typeText)
        => SetChildMemberType(manifestPath, kind, entityName, MetadataMemberKind.Dimension, dimensionName, typeText);

    /// <summary>Меняет тип ресурса регистра.</summary>
    public static MetadataEditResult SetResourceType(
        string manifestPath, MetadataKind kind, string entityName, string resourceName, string? typeText)
        => SetChildMemberType(manifestPath, kind, entityName, MetadataMemberKind.Resource, resourceName, typeText);

    /// <summary>Общая смена типа элемента <c>ChildObjects</c> (реквизит, измерение, ресурс).</summary>
    private static MetadataEditResult SetChildMemberType(
        string manifestPath, MetadataKind kind, string entityName,
        MetadataMemberKind member, string name, string? typeText)
    {
        var descriptor = MetadataMembers.Of(member);
        EnsureCanOperate(kind, member, MetadataMemberOps.SetType, AttributeHint(kind));

        var target = OpenExisting(manifestPath, kind, entityName);
        var childObjects = EnsureChildObjects(target.Object);
        var element = $"{descriptor.Tag}.{name}";

        var child = FindChild(childObjects, descriptor.Tag, name)
            ?? throw NotFound(kind, entityName, descriptor.GenitiveSingular, name,
                ListNames(childObjects, descriptor.Tag));
        var changed = SetTypeElement(PropertiesOf(child, element),
            ParseTypes(typeText, $"Тип {descriptor.GenitiveSingular} '{name}'"));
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

    /// <summary>
    /// Шаблон URL HTTP-сервиса по имени. Его нет — ошибка с готовой командой:
    /// метод добавляется в существующий шаблон, а не в пустоту.
    /// </summary>
    private static XElement FindUrlTemplate(
        ObjectFile target, MetadataKind kind, string entityName, string templateName)
    {
        var childObjects = EnsureChildObjects(target.Object);
        return FindChild(childObjects, "URLTemplate", templateName)
            ?? throw new InvalidOperationException(
                $"У объекта {kind.Prefix}.{entityName} нет шаблона URL '{templateName}'. " +
                "Сначала создайте его: typedbsl metadata add url-template " +
                $"{kind.Kind.ToLowerInvariant()}.{entityName} {templateName} " +
                "--template \"/package/{name}\"");
    }

    /// <summary>
    /// Шаблон адреса URL в том виде, как его хранит платформа: с ведущим «/»
    /// (в Конфигураторе шаблон пишется как <c>/package/{name}</c>).
    /// </summary>
    private static string NormalizeUrlTemplate(string template)
    {
        var trimmed = template.Trim();
        return trimmed.StartsWith('/') ? trimmed : "/" + trimmed;
    }

    /// <summary>Допустимые HTTP-методы шаблона URL (как их пишет платформа).</summary>
    private static readonly string[] _httpMethods =
        { "GET", "POST", "PUT", "DELETE", "PATCH", "MERGE", "HEAD", "OPTIONS", "ANY" };

    /// <summary>
    /// HTTP-метод в том виде, как его хранит платформа (<c>GET</c>): регистр не
    /// важен, опечатка — ошибка со списком допустимых (платформа такой метод не
    /// примет, а узнать об этом из Конфигуратора — долго).
    /// </summary>
    private static string NormalizeHttpMethod(string? httpMethod, string methodName)
    {
        if (string.IsNullOrWhiteSpace(httpMethod))
            throw new InvalidOperationException(
                $"Метод '{methodName}': укажите HTTP-метод — «--http-method GET». " +
                $"Допустимы: {string.Join(", ", _httpMethods)}.");

        var upper = httpMethod.Trim().ToUpperInvariant();
        if (!_httpMethods.Contains(upper))
            throw new InvalidOperationException(
                $"Метод '{methodName}': HTTP-метод '{httpMethod.Trim()}' платформа не принимает. " +
                $"Допустимы: {string.Join(", ", _httpMethods)}.");
        return upper;
    }

    /// <summary>
    /// uuid шаблона URL — от uuid объекта, с префиксом тега: шаблон и реквизит с
    /// одним именем не должны получить один uuid (как у табличной части).
    /// </summary>
    private static string UrlTemplateUuid(string entityUuid, string templateName)
        => MetadataUuid.Child(entityUuid, $"URLTemplate.{templateName}");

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
    /// Проверка «вид это умеет» и «команда это умеет»: сначала состав вида
    /// (<see cref="EnsureCanHave"/>), потом операция из таблицы членов состава
    /// (<see cref="MetadataMemberDescriptor.Ops"/>). Вторая проверка — про сам
    /// элемент: у значения перечисления нет типа, шаблоны URL командами не
    /// правятся. Одна проверка на все операции и на все слои (CLI, LSP, мастер).
    /// </summary>
    private static void EnsureCanOperate(
        MetadataKind kind, MetadataMemberKind member, MetadataMemberOps operation, string? hint = null)
    {
        EnsureCanHave(kind, member, hint);

        var descriptor = MetadataMembers.Of(member);
        if (descriptor.Ops.HasFlag(operation)) return;

        if (operation == MetadataMemberOps.SetType && !descriptor.HasType)
            throw new InvalidOperationException(
                $"У {descriptor.GenitiveSingular} нет типа — менять нечего. Тип есть у: " +
                $"{string.Join(", ", MetadataMembers.All.Where(d => d.HasType).Select(d => d.Title))}.");

        var what = operation switch
        {
            MetadataMemberOps.Add => "добавить",
            MetadataMemberOps.Remove => "удалить",
            MetadataMemberOps.SetType => "сменить тип",
            _ => operation.ToString(),
        };
        var allowed = MetadataMembers.All
            .Where(d => d.Ops.HasFlag(operation))
            .Select(d => d.Title);
        throw new InvalidOperationException(
            $"{descriptor.Noun}: командой не {what} — правится в XML руками. " +
            $"Это умеют: {string.Join(", ", allowed)}.");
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
