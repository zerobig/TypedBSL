using System.Diagnostics;
using System.Xml.Linq;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Загрузка списка объектов из <c>Configuration.xml</c> (выгрузка Designer).
/// Парсит <c>Configuration/ChildObjects</c>, маппит XML-теги в 1С-корни
/// (<c>Catalog</c> → <c>Справочники</c>, <c>Document</c> → <c>Документы</c>, ...).
///
/// Только имена — реквизиты, ТЧ, измерения/ресурсы, формы — не читаем (P2-12).
/// Выгрузка EDT (<c>src/&lt;Вид&gt;/&lt;Имя&gt;/&lt;Имя&gt;.mdo</c>) читается тем же
/// контрактом (P5-21): разбор — в компиляторе (<c>MetadataEdtLoader</c>), здесь
/// только имена.
/// </summary>
public static class MetadataLoader
{
    // XML-тег → root (Справочники / Документы / ...). Namespace не важен —
    // сравнение по LocalName.
    private static readonly IReadOnlyDictionary<string, string> TagToRoot =
        new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Catalog"] = "Справочники",
            ["Document"] = "Документы",
            ["Enum"] = "Перечисления",
            ["ChartOfAccounts"] = "ПланыСчетов",
            ["ChartOfCharacteristicTypes"] = "ПланыВидовХарактеристик",
            ["ChartOfCalculationTypes"] = "ПланыВидовРасчета",
            ["InformationRegister"] = "РегистрыСведений",
            ["AccumulationRegister"] = "РегистрыНакопления",
            ["AccountingRegister"] = "РегистрыБухгалтерии",
            ["CalculationRegister"] = "РегистрыРасчета",
            ["BusinessProcess"] = "БизнесПроцессы",
            ["Task"] = "Задачи",
            ["ExchangePlan"] = "ПланыОбмена",
            ["DataProcessor"] = "Обработки",
            ["Report"] = "Отчеты",
            ["DefinedType"] = "ОпределяемыйТип",
        };

    /// <summary>
    /// Walk-up: ищет <c>Configuration.xml</c> от <paramref name="startDir"/>
    /// до корня. <c>null</c> — не найден (single-file / тестовый проект).
    /// </summary>
    public static string? FindConfigurationXml(string startDir)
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
    /// Парсит <c>Configuration.xml</c>. <c>null</c> — файл не читается или
    /// не найден <c>&lt;ChildObjects&gt;</c>. Пустой словарь — конфигурация
    /// без объектов (валидно, но бесполезно).
    /// </summary>
    public static Dictionary<string, HashSet<string>>? TryLoadFromFile(string path)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            using var stream = File.OpenRead(path);
            var doc = XDocument.Load(stream, LoadOptions.None);

            // Namespace из корня (обычно http://v8.1c.ru/8.3/MDClasses).
            // Fallback: пробуем без namespace (некоторые выгрузки).
            var ns = doc.Root?.GetDefaultNamespace() ?? XNamespace.None;
            var config = doc.Root?.Element(ns + "Configuration")
                      ?? doc.Root?.Element("Configuration");
            if (config is null) return null;

            var childObjects = config.Element(ns + "ChildObjects")
                            ?? config.Element("ChildObjects");
            if (childObjects is null) return null;

            var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var el in childObjects.Elements())
            {
                if (!TagToRoot.TryGetValue(el.Name.LocalName, out var root)) continue;
                var name = el.Value.Trim();
                if (string.IsNullOrEmpty(name)) continue;
                if (!result.TryGetValue(root, out var set))
                    result[root] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(name);
            }

            sw.Stop();
            Log($"metadata: {path}, {result.Sum(kv => kv.Value.Count)} names, {sw.ElapsedMilliseconds}ms");
            return result;
        }
        catch (Exception ex)
        {
            Log($"metadata: FAILED {path}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Имена объектов из выгрузки EDT (<c>src/&lt;Вид&gt;/&lt;Имя&gt;/&lt;Имя&gt;.mdo</c>).
    /// Разбор — общий с компилятором (<see cref="MetadataEdtLoader"/>), здесь только
    /// раскладка по 1С-корням. <c>null</c> — папка не читается или объектов нет.
    /// </summary>
    public static Dictionary<string, HashSet<string>>? TryLoadFromEdt(string sourceRoot)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            var index = MetadataEdtLoader.Load(sourceRoot);

            var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entity in index.Entities.Values)
            {
                if (!TagToRoot.TryGetValue(entity.Kind, out var root)) continue;
                if (string.IsNullOrEmpty(entity.Name)) continue;
                if (!result.TryGetValue(root, out var set))
                    result[root] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(entity.Name);
            }

            // Определяемые типы в индексе лежат отдельно от сущностей (их «вид» —
            // не объект конфигурации), а completion по «ОпределяемыйТип.» нужны.
            if (TagToRoot.TryGetValue("DefinedType", out var definedTypeRoot))
            {
                foreach (var name in index.GetDefinedTypeNames())
                {
                    if (string.IsNullOrEmpty(name)) continue;
                    if (!result.TryGetValue(definedTypeRoot, out var set))
                        result[definedTypeRoot] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                    set.Add(name);
                }
            }

            sw.Stop();
            Log($"metadata (EDT): {sourceRoot}, {result.Sum(kv => kv.Value.Count)} names, {sw.ElapsedMilliseconds}ms");
            return result.Count > 0 ? result : null;
        }
        catch (Exception ex)
        {
            Log($"metadata (EDT): FAILED {sourceRoot}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    /// <summary>
    /// Имена объектов **вклада** метаданных (PKG-7a): папки видов в раскладке
    /// выгрузки Designer, но без <c>Configuration.xml</c> (<c>Catalogs/*.xml</c>, …).
    /// Читает общий загрузчик компилятора
    /// (<see cref="TypedBsl.Compiler.Semantics.Metadata.MetadataLoader.ReadContribution"/>)
    /// — тем же путём, что и сборка проекта, — здесь только раскладка по 1С-корням.
    /// <c>null</c> — папки нет или объектов известных видов в ней нет.
    /// </summary>
    public static Dictionary<string, HashSet<string>>? TryLoadFromContribution(string directory)
    {
        var sw = Stopwatch.StartNew();
        try
        {
            if (!Directory.Exists(directory)) return null;

            var entities = TypedBsl.Compiler.Semantics.Metadata.MetadataLoader
                .ReadContribution(directory);

            var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var entity in entities)
            {
                if (!TagToRoot.TryGetValue(entity.Kind, out var root)) continue;
                if (string.IsNullOrEmpty(entity.Name)) continue;
                if (!result.TryGetValue(root, out var set))
                    result[root] = set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                set.Add(entity.Name);
            }

            sw.Stop();
            Log($"metadata (вклад): {directory}, {result.Sum(kv => kv.Value.Count)} names, {sw.ElapsedMilliseconds}ms");
            return result.Count > 0 ? result : null;
        }
        catch (Exception ex)
        {
            Log($"metadata (вклад): FAILED {directory}: {ex.GetType().Name}: {ex.Message}");
            return null;
        }
    }

    private static void Log(string message) => LspLog.Write("MetadataLoader", message);
}
