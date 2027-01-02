using System.Xml.Linq;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Загрузка метаданных из выгрузки Designer:
///   Configuration.xml (root) + папки видов из <see cref="MetadataKind.All"/>
///   (Catalogs, Documents, Enums, ..., DataProcessors, Reports, ...).
///
/// Структура выгрузки:
///   /config/
///     Configuration.xml
///     Catalogs/Номенклатура.xml
///     Catalogs/Номенклатура/... (формы, команды — пропускаем)
///     Documents/ЗаказКлиента.xml
///     Enums/СтатусыЗаказовКлиентов.xml
///     DataProcessors/ЗагрузкаДанных.xml
///     Reports/Продажи.xml
///
/// EDT (*.mdo) — см. <see cref="MetadataEdtLoader"/> (P5-21): индекс получается тот же,
/// формат выбирается по наличию <c>Configuration.xml</c> либо
/// <c>src/Configuration/Configuration.mdo</c>.
/// </summary>
public static class MetadataLoader
{
    private static readonly XNamespace Md = "http://v8.1c.ru/8.3/MDClasses";
    private static readonly XNamespace V8 = "http://v8.1c.ru/8.1/data/core";

    /// <summary>
    /// Загрузить все метаданные из корня проекта. <c>null</c> — выгрузка не найдена
    /// (нет ни <c>Configuration.xml</c> Designer, ни <c>src/Configuration/Configuration.mdo</c> EDT).
    /// </summary>
    public static MetadataIndex? LoadFromProject(string startDir)
    {
        var configPath = FindConfigurationXml(startDir);
        if (configPath is not null) return LoadDesigner(configPath);

        // P5-21: выгрузка EDT — другая раскладка файлов (.mdo), индекс тот же.
        var edtSourceRoot = MetadataEdtLoader.FindSourceRoot(startDir);
        return edtSourceRoot is null ? null : MetadataEdtLoader.Load(edtSourceRoot);
    }

    /// <summary>Выгрузка Designer: <c>Configuration.xml</c> + папки видов.</summary>
    private static MetadataIndex LoadDesigner(string configPath)
    {
        var configDir = Path.GetDirectoryName(configPath)!;
        var index = new MetadataIndex();

        LoadConfigurationNames(index, configPath);

        // P2-14a: определяемые типы грузим ПЕРВЫМИ — реквизиты метаданных могут
        // ссылаться на них (`cfg:DefinedType.X`), и при разборе реквизитов
        // индекс уже должен уметь разворачивать их в union подтипов.
        LoadDefinedTypes(index, Path.Combine(configDir, "DefinedTypes"));

        // Папка и XML-тег каждого вида — из единой таблицы MetadataKind.All:
        // Catalogs/Catalog, Documents/Document, ..., DataProcessors/DataProcessor,
        // Reports/Report, ... Новый вид подключается одной строкой в таблице.
        foreach (var kind in MetadataKind.All)
            foreach (var entity in ReadFolder(Path.Combine(configDir, kind.Folder), kind.Kind, index))
                index.Add(entity);

        return index;
    }

    private const string BaseOrigin = "Выгрузка конфигурации";

    /// <summary>
    /// Метаданные проекта вместе с вкладами (PKG-7b): сначала выгрузка
    /// потребителя (<see cref="LoadFromProject"/>), затем вклады по порядку —
    /// свой (<c>provides.metadata</c> проекта), потом вклады пакетов
    /// (<see cref="MetadataContribution"/>).
    ///
    /// Правило слияния: объект с тем же <c>(Kind, Name)</c> и **тем же uuid** —
    /// это тот же объект (потребитель уже загрузил прошлую сборку пакета в
    /// Конфигуратор и выгрузил обратно), молча побеждает вклад; uuid разный или
    /// не указан — <c>Error</c> с указанием обеих сторон (имена объектов
    /// конфигурации глобальны — как у имён модулей).
    ///
    /// <c>Index = null</c> — метаданных нет вовсе: ни выгрузки, ни одного
    /// непустого вклада.
    /// </summary>
    public static MetadataLoadResult LoadMerged(
        string startDir, IReadOnlyList<MetadataContribution> contributions)
    {
        var diagnostics = new List<Diagnostic>();

        var index = LoadFromProject(startDir);
        var any = index is not null;

        // (Kind.Name) → источник, из которого объект пришёл в индекс.
        var origins = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (index is not null)
            foreach (var entity in index.Entities.Values)
                origins[EntityKey(entity)] = BaseOrigin;

        foreach (var contribution in contributions)
        {
            var entities = ReadContribution(contribution.Directory, index);
            if (entities.Count == 0)
            {
                diagnostics.Add(new Diagnostic(
                    SourceSpan.None,
                    $"{contribution.Origin}: вклад метаданных пуст — в папке " +
                    $"'{contribution.DeclaredPath}' нет ни одного объекта известных видов " +
                    $"({string.Join(", ", MetadataKind.All.Select(k => k.Folder))}).",
                    DiagnosticSeverity.Warning, DiagnosticCodes.MetadataContributionEmpty));
                continue;
            }

            index ??= new MetadataIndex();
            any = true;
            foreach (var entity in entities)
                MergeEntity(index, entity, contribution.Origin, origins, diagnostics);
        }

        return new MetadataLoadResult(any ? index : null, diagnostics);
    }

    /// <summary>
    /// Объекты вклада метаданных (PKG-7a): папки видов из
    /// <see cref="MetadataKind.All"/> в <paramref name="directory"/> — вклад и
    /// есть выгрузка Designer **без** <c>Configuration.xml</c> и без определяемых
    /// типов. <paramref name="resolver"/> — индекс, по которому разворачиваются
    /// определяемые типы в реквизитах (типы потребителя).
    /// </summary>
    public static IReadOnlyList<MetadataEntity> ReadContribution(
        string directory, MetadataIndex? resolver = null)
    {
        var index = resolver ?? new MetadataIndex();
        var result = new List<MetadataEntity>();
        foreach (var kind in MetadataKind.All)
            result.AddRange(ReadFolder(Path.Combine(directory, kind.Folder), kind.Kind, index));
        return result;
    }

    private static void MergeEntity(
        MetadataIndex index, MetadataEntity entity, string origin,
        Dictionary<string, string> origins, List<Diagnostic> diagnostics)
    {
        var key = EntityKey(entity);
        if (!index.Entities.TryGetValue(key, out var existing))
        {
            index.Add(entity);
            origins[key] = origin;
            return;
        }

        // Тот же объект (uuid совпал): вклад побеждает — он новее того, что
        // потребитель успел выгрузить из Конфигуратора.
        if (existing.Uuid is not null && entity.Uuid is not null
            && existing.Uuid.Equals(entity.Uuid, StringComparison.OrdinalIgnoreCase))
        {
            index.Add(entity);
            origins[key] = origin;
            return;
        }

        diagnostics.Add(new Diagnostic(
            SourceSpan.None,
            $"Объект '{entity.Kind}.{entity.Name}' конфликтует: он уже есть в источнике " +
            $"«{origins[key]}» (uuid {UuidText(existing.Uuid)}), а «{origin}» даёт его же " +
            $"с uuid {UuidText(entity.Uuid)}. Имена объектов конфигурации глобальны — " +
            "уберите объект из одного источника или сверьте uuid.",
            DiagnosticSeverity.Error, DiagnosticCodes.MetadataContributionConflict));
    }

    private static string EntityKey(MetadataEntity entity) => $"{entity.Kind}.{entity.Name}";

    private static string UuidText(string? uuid) => uuid ?? "не указан";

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

    /// <summary>
    /// Объекты одной папки вида (<c>Catalogs/*.xml</c>, <c>Documents/*.xml</c>, …):
    /// файл → <see cref="MetadataEntity"/>. Битый XML и чужие форматы — пропуск.
    /// <paramref name="index"/> — база, по которой разворачиваются определяемые
    /// типы в реквизитах (см. <see cref="MetadataIndex.ResolveDefinedType"/>).
    /// </summary>
    private static IEnumerable<MetadataEntity> ReadFolder(string dir, string kind, MetadataIndex index)
    {
        if (!Directory.Exists(dir)) yield break;
        foreach (var file in Directory.EnumerateFiles(dir, "*.xml"))
        {
            MetadataEntity? entity = null;
            try
            {
                var doc = XDocument.Load(file);
                entity = kind == "Enum" ? ParseEnum(doc, kind) : ParseEntity(doc, kind, index);
            }
            catch
            {
                // Skip: битый XML или не наш формат.
            }
            // Файл объекта (PKG-7h): «Catalogs/Справочник.ЗдНастройки.xml» — по нему
            // `metadata list` и панель «Проект» в VS Code показывают, откуда объект
            // и что открыть. Папка вида — последний сегмент `dir`.
            if (entity is not null)
                yield return entity with
                {
                    File = $"{Path.GetFileName(TrimSeparators(dir))}/{Path.GetFileName(file)}",
                };
        }
    }

    /// <summary>Путь без завершающего разделителя каталога (<c>GetFileName</c> иначе вернёт пусто).</summary>
    private static string TrimSeparators(string dir)
        => dir.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    /// <summary>
    /// Имена объектов из <c>Configuration.xml → ChildObjects</c>, у которых нет
    /// собственных файлов метаданных: общие картинки (<c>CommonPicture</c>) и
    /// элементы стиля (<c>StyleItem</c>). Это имена значений глобальных «библиотек
    /// значений» — <c>БиблиотекаКартинок</c>, <c>ЦветаСтиля</c>, <c>ШрифтыСтиля</c>,
    /// <c>РамкиСтиля</c>. Остальные виды объектов (<c>Catalog</c>, <c>Document</c>, ...)
    /// приходят из своих файлов (<c>Catalogs/*.xml</c>, ...).
    /// </summary>
    private static void LoadConfigurationNames(MetadataIndex index, string configPath)
    {
        try
        {
            var doc = XDocument.Load(configPath);
            var config = doc.Root?.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "Configuration");
            var childObjects = config?.Elements()
                .FirstOrDefault(e => e.Name.LocalName == "ChildObjects");
            if (childObjects is null) return;

            foreach (var el in childObjects.Elements())
            {
                var kind = el.Name.LocalName;
                if (kind is not ("CommonPicture" or "StyleItem")) continue;
                index.AddConfigurationName(kind, el.Value.Trim());
            }
        }
        catch
        {
            // Skip: битый XML или не наш формат.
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

    private static MetadataEntity? ParseEntity(XDocument doc, string kind, MetadataIndex index)
    {
        var root = doc.Root?.Element(Md + kind);
        if (root is null) return null;

        var name = root.Element(Md + "Properties")?.Element(Md + "Name")?.Value;
        if (string.IsNullOrEmpty(name)) return null;

        // Константа и параметр сеанса: не реквизиты, а тип значения в Properties.
        // Пустой <Type/> («Любое») — это не тип: в индексе остаётся null, иначе
        // `metadata list` печатал бы «Неизвестно» вместо отсутствия типа.
        var valueType = MetadataKind.ByKind(kind)?.HasValueType == true
            ? MetadataTypeMapper.MapTypeElement(
                root.Element(Md + "Properties")?.Element(Md + "Type"), index)
            : null;
        if (valueType is null or UnknownType) valueType = null;

        var attributes = new List<MetadataAttribute>();
        var dimensions = new List<MetadataAttribute>();
        var resources = new List<MetadataAttribute>();
        var tabularSections = new List<MetadataTabularSection>();
        var urlTemplates = new List<MetadataUrlTemplate>();
        var childObjects = root.Element(Md + "ChildObjects");
        if (childObjects is not null)
        {
            foreach (var attr in childObjects.Elements(Md + "Attribute"))
                if (ParseAttribute(attr, index) is { } a) attributes.Add(a);

            foreach (var dim in childObjects.Elements(Md + "Dimension"))
                if (ParseAttribute(dim, index) is { } d) dimensions.Add(d);

            foreach (var res in childObjects.Elements(Md + "Resource"))
                if (ParseAttribute(res, index) is { } r) resources.Add(r);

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
                        if (ParseAttribute(col, index) is { } c) columns.Add(c);
                }
                tabularSections.Add(new MetadataTabularSection(tsName, columns));
            }

            // HTTP-сервис: шаблоны URL и их методы — тот же состав в ChildObjects,
            // только без типов: шаблон строкой адреса, метод парой «HTTP-метод +
            // обработчик».
            foreach (var ut in childObjects.Elements(Md + "URLTemplate"))
                if (ParseUrlTemplate(ut) is { } template) urlTemplates.Add(template);
        }

        return new MetadataEntity(
            kind, name, attributes, Array.Empty<string>(),
            tabularSections.Count > 0 ? tabularSections : null,
            dimensions.Count > 0 ? dimensions : null,
            resources.Count > 0 ? resources : null,
            Uuid(root),
            ValueType: valueType,
            UrlTemplates: urlTemplates.Count > 0 ? urlTemplates : null);
    }

    /// <summary>
    /// Шаблон URL HTTP-сервиса (<c>ChildObjects/URLTemplate</c>): имя, шаблон и
    /// методы. <c>null</c> — у шаблона нет имени (битый XML).
    /// </summary>
    private static MetadataUrlTemplate? ParseUrlTemplate(XElement element)
    {
        var props = element.Element(Md + "Properties");
        var name = props?.Element(Md + "Name")?.Value;
        if (string.IsNullOrEmpty(name)) return null;

        var methods = new List<MetadataUrlMethod>();
        var children = element.Element(Md + "ChildObjects");
        if (children is not null)
        {
            foreach (var method in children.Elements(Md + "Method"))
            {
                var methodProps = method.Element(Md + "Properties");
                var methodName = methodProps?.Element(Md + "Name")?.Value;
                if (string.IsNullOrEmpty(methodName)) continue;

                methods.Add(new MetadataUrlMethod(
                    methodName,
                    methodProps?.Element(Md + "HTTPMethod")?.Value ?? string.Empty,
                    methodProps?.Element(Md + "Handler")?.Value ?? string.Empty));
            }
        }

        return new MetadataUrlTemplate(
            name, props?.Element(Md + "Template")?.Value ?? string.Empty, methods);
    }

    private static MetadataAttribute? ParseAttribute(XElement attr, MetadataIndex index)
    {
        var props = attr.Element(Md + "Properties");
        var attrName = props?.Element(Md + "Name")?.Value;
        if (string.IsNullOrEmpty(attrName)) return null;
        var type = MetadataTypeMapper.MapTypeElement(props?.Element(Md + "Type"), index);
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

        return new MetadataEntity(
            kind, name, Array.Empty<MetadataAttribute>(), values, Uuid: Uuid(root));
    }

    /// <summary><c>uuid="…"</c> объекта конфигурации (PKG-7b); пустой — <c>null</c>.</summary>
    private static string? Uuid(XElement root)
    {
        var value = root.Attribute("uuid")?.Value;
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}

/// <summary>
/// Результат слияния выгрузки потребителя и вкладов метаданных
/// (<see cref="MetadataLoader.LoadMerged"/>): индекс (или <c>null</c>, если
/// метаданных нет вовсе) и диагностики слияния.
/// </summary>
public sealed record MetadataLoadResult(MetadataIndex? Index, IReadOnlyList<Diagnostic> Diagnostics);
