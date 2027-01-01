using System.Xml.Linq;

namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>Реквизит для записи в XML вклада (PKG-7h): имя, типы и его uuid.</summary>
public sealed record MetadataAttributeSpec(
    string Name,
    IReadOnlyList<MetadataTypeEntry> Types,
    string Uuid);

/// <summary>Значение перечисления для записи в XML вклада (PKG-7h).</summary>
public sealed record MetadataEnumValueSpec(string Name, string Uuid);

/// <summary>
/// Объект метаданных для записи: вид (<c>Catalog</c>, <c>Enum</c>, …), имя,
/// <c>uuid</c> и состав (реквизиты, значения перечисления либо тип значения —
/// у константы и параметра сеанса).
/// </summary>
/// <param name="ValueTypes">
/// Части типа значения (<c>Properties/Type</c>) для видов-объектов-значений
/// (<c>Constant</c>, <c>SessionParameter</c>); пусто — «Любое».
/// </param>
public sealed record MetadataObjectSpec(
    string Kind,
    string Name,
    string Uuid,
    IReadOnlyList<MetadataAttributeSpec>? Attributes = null,
    IReadOnlyList<MetadataEnumValueSpec>? EnumValues = null,
    IReadOnlyList<MetadataTypeEntry>? ValueTypes = null);

/// <summary>
/// Объект метаданных → XML выгрузки Designer (PKG-7h): обратная сторона
/// <see cref="MetadataLoader.ParseEntity"/> — то, что читает загрузчик
/// (<c>&lt;Kind uuid&gt;</c> → <c>Properties/Name</c> → <c>ChildObjects</c>), плюс
/// ровно те элементы, которые нужны платформе для импорта выгрузки:
/// <c>&lt;v8:Type&gt;</c> и квалификаторы типа (<c>v8:StringQualifiers</c>,
/// <c>v8:NumberQualifiers</c>).
///
/// Пишется тот же минимум, что описан в <c>docs/packages.md</c>: свойства, которых
/// в спецификации нет (<c>ВидИерархии</c>, права, формы), автор дописывает в
/// файл руками — генератор их не выдумывает и не удаляет при повторных вызовах
/// (повторный <c>add</c> существующий файл не переписывает).
/// </summary>
public static class MetadataXmlWriter
{
    private static readonly XNamespace Md = "http://v8.1c.ru/8.3/MDClasses";
    private static readonly XNamespace V8 = "http://v8.1c.ru/8.1/data/core";
    private static readonly XNamespace Cfg = "http://v8.1c.ru/8.1/data/enterprise/current-config";

    /// <summary>Версия формата выгрузки — как у Designer 8.3.2x (её же ставит <c>docs/packages.md</c>).</summary>
    private const string FormatVersion = "2.18";

    /// <summary>XML объекта: декларация + <c>MetaDataObject</c> с одним объектом вида.</summary>
    public static string Write(MetadataObjectSpec spec)
    {
        // xmlns по умолчанию (MDClasses) LINQ to XML выведет сам из Md-элементов;
        // префиксы v8/cfg объявляем явно — их имена встречаются в значениях <v8:Type>.
        var root = new XElement(Md + "MetaDataObject",
            new XAttribute(XNamespace.Xmlns + "v8", V8.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "cfg", Cfg.NamespaceName),
            new XAttribute("version", FormatVersion),
            WriteObject(spec));

        var text = root.ToString();
        return "<?xml version=\"1.0\" encoding=\"UTF-8\"?>" + Environment.NewLine + text + Environment.NewLine;
    }

    private static XElement WriteObject(MetadataObjectSpec spec)
    {
        var kind = MetadataKind.ByKind(spec.Kind);
        // Что писать в ChildObjects, знает таблица видов: у перечисления — значения,
        // у остальных — реквизиты (проверку «бывает ли это у вида» делает
        // MetadataScaffolder.Add до вызова писателя).
        var isEnum = kind?.HasEnumValues == true;
        // Константа и параметр сеанса — не реквизиты, а тип значения в Properties:
        // <Properties><Name/><Type/></Properties>, ChildObjects им не нужен.
        var isValueObject = kind?.HasValueType == true;

        var properties = new XElement(Md + "Properties", new XElement(Md + "Name", spec.Name));
        if (isValueObject)
            properties.Add(TypeElement(spec.ValueTypes ?? Array.Empty<MetadataTypeEntry>()));

        var obj = new XElement(Md + spec.Kind,
            new XAttribute("uuid", spec.Uuid),
            properties);

        if (isValueObject) return obj;

        var childObjects = new XElement(Md + "ChildObjects");
        if (isEnum)
        {
            foreach (var value in spec.EnumValues ?? Array.Empty<MetadataEnumValueSpec>())
            {
                childObjects.Add(new XElement(Md + "EnumValue",
                    new XAttribute("uuid", value.Uuid),
                    new XElement(Md + "Properties",
                        new XElement(Md + "Name", value.Name))));
            }
        }
        else
        {
            foreach (var attribute in spec.Attributes ?? Array.Empty<MetadataAttributeSpec>())
                childObjects.Add(AttributeElement(attribute));
        }

        if (childObjects.HasElements) obj.Add(childObjects);
        return obj;
    }

    /// <summary>
    /// Элемент <c>Attribute</c> с типом — часть <c>ChildObjects</c> объекта или
    /// табличной части. Нужен и писателю объекта целиком (<see cref="Write"/>), и
    /// правке существующего файла (<see cref="Compilation.Project.MetadataScaffolder"/>):
    /// реквизит, дописанный в готовый объект, выглядит так же, как созданный с нуля.
    /// </summary>
    public static XElement AttributeElement(MetadataAttributeSpec spec)
        => new(Md + "Attribute",
            new XAttribute("uuid", spec.Uuid),
            new XElement(Md + "Properties",
                new XElement(Md + "Name", spec.Name),
                TypeElement(spec.Types)));

    /// <summary>
    /// <c>Properties/Type</c>: по <c>&lt;v8:Type&gt;</c> на часть типа (несколько
    /// частей — union), квалификаторы — в элементах <c>v8:StringQualifiers</c> /
    /// <c>v8:NumberQualifiers</c>. Частей нет — пустой <c>&lt;Type/&gt;</c>
    /// («Любое», как его понимает <see cref="MetadataTypeMapper"/>).
    ///
    /// Публичный: тем же элементом правка существующего объекта меняет тип
    /// реквизита (<see cref="Compilation.Project.MetadataScaffolder.SetAttributeType"/>),
    /// поэтому «созданный с нуля» и «перетипизированный» XML не отличаются.
    /// </summary>
    public static XElement TypeElement(IReadOnlyList<MetadataTypeEntry> types)
    {
        var type = new XElement(Md + "Type");
        foreach (var entry in types)
        {
            type.Add(new XElement(V8 + "Type", entry.XmlType));

            if (entry.Length is not null)
            {
                type.Add(new XElement(V8 + "StringQualifiers",
                    new XElement(V8 + "Length", entry.Length),
                    new XElement(V8 + "AllowedLength", "Variable")));
            }
            else if (entry.Precision is not null)
            {
                type.Add(new XElement(V8 + "NumberQualifiers",
                    new XElement(V8 + "Digits", entry.Precision),
                    new XElement(V8 + "FractionDigits", entry.Scale ?? 0),
                    new XElement(V8 + "AllowedSign", "Any")));
            }
        }
        return type;
    }
}
