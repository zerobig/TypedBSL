using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Индекс «известных имён» платформенных объектов: <c>Справочники.X</c>,
/// <c>Документы.X</c>, <c>Перечисления.X</c> и т.п. из исходников проекта.
///
/// <b>Принципиально не symbol table.</b> bsl-language-server строит полную
/// таблицу типов и ссылок — 3-10 минут, память под завязку. Нам для completion
/// после <c>Справочники.</c> нужны только имена: <c>HashSet&lt;string&gt;</c>
/// per root, ~10-50 имён. Regex по тексту, не парсинг AST.
///
/// Lazy: scan только при первом запросе. Incremental: на didSave —
/// пере-сканировать только изменённый файл. Ограничения по размеру (skip
/// файлы >5MB, суммарно >100MB) — защита от случайных монстров.
/// </summary>
public sealed class KnownPlatformNames
{
    private static readonly string[] ScanExtensions = { ".tbsl", ".bsl" };
    private static readonly string[] SkipDirs =
    {
        "bin", "obj", "node_modules", ".git", ".svn", ".hg",
        "build", "out", "dist", "target", ".vs", ".vscode",
    };
    private const long MaxFileBytes = 5 * 1024 * 1024;         // 5MB per file
    private const long MaxTotalBytes = 100 * 1024 * 1024;      // 100MB total

    /// <summary>
    /// Root → паттерны «платформенного имени»: сам root (<c>Справочники</c>) и все
    /// его type-префиксы (<c>СправочникСсылка</c>, <c>СправочникОбъект</c>, ...).
    /// Все они в коде предваряют имя сущности (<c>Справочники.X</c>,
    /// <c>СправочникСсылка.X</c>), поэтому для completion дают один и тот же список
    /// entity-имён.
    /// </summary>
    private static readonly IReadOnlyDictionary<string, string[]> RootPatterns =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["Справочники"] = new[] { "Справочники", "СправочникСсылка", "СправочникОбъект", "СправочникМенеджер", "СправочникВыборка" },
            ["Документы"] = new[] { "Документы", "ДокументСсылка", "ДокументОбъект", "ДокументМенеджер", "ДокументВыборка" },
            ["Перечисления"] = new[] { "Перечисления", "ПеречислениеСсылка", "ПеречислениеМенеджер" },
            ["ПланыСчетов"] = new[] { "ПланыСчетов", "ПланСчетовСсылка", "ПланСчетовОбъект", "ПланСчетовМенеджер" },
            ["ПланыВидовХарактеристик"] = new[] { "ПланыВидовХарактеристик", "ПланВидовХарактеристикСсылка", "ПланВидовХарактеристикОбъект", "ПланВидовХарактеристикМенеджер" },
            ["ПланыВидовРасчета"] = new[] { "ПланыВидовРасчета", "ПланВидовРасчетаСсылка", "ПланВидовРасчетаОбъект", "ПланВидовРасчетаМенеджер" },
            ["РегистрыСведений"] = new[] { "РегистрыСведений", "РегистрСведенийМенеджер", "РегистрСведенийНаборЗаписей", "РегистрСведенийКлючЗаписи" },
            ["РегистрыНакопления"] = new[] { "РегистрыНакопления", "РегистрНакопленияМенеджер", "РегистрНакопленияНаборЗаписей", "РегистрНакопленияКлючЗаписи" },
            ["РегистрыБухгалтерии"] = new[] { "РегистрыБухгалтерии", "РегистрБухгалтерииМенеджер", "РегистрБухгалтерииНаборЗаписей", "РегистрБухгалтерииКлючЗаписи" },
            ["РегистрыРасчета"] = new[] { "РегистрыРасчета", "РегистрРасчетаМенеджер", "РегистрРасчетаНаборЗаписей", "РегистрРасчетаКлючЗаписи" },
            ["БизнесПроцессы"] = new[] { "БизнесПроцессы", "БизнесПроцессСсылка", "БизнесПроцессОбъект", "БизнесПроцессМенеджер" },
            ["Задачи"] = new[] { "Задачи", "ЗадачаСсылка", "ЗадачаОбъект", "ЗадачаМенеджер" },
            ["ПланыОбмена"] = new[] { "ПланыОбмена", "ПланОбменаСсылка", "ПланОбменаОбъект", "ПланОбменаМенеджер" },
            ["Обработки"] = new[] { "Обработки", "ОбработкаОбъект", "ОбработкаМенеджер" },
            ["Отчеты"] = new[] { "Отчеты", "ОтчетОбъект", "ОтчетМенеджер" },
            ["ОпределяемыйТип"] = new[] { "ОпределяемыйТип" },
        };

    /// <summary>Root → precompiled regex'ы (root + type-префиксы). Captures первая группа = имя.</summary>
    private static readonly IReadOnlyDictionary<string, Regex[]> RootRegexes =
        RootPatterns.ToDictionary(
            kv => kv.Key,
            kv => kv.Value.Select(BuildRegex).ToArray(),
            StringComparer.OrdinalIgnoreCase);

    /// <summary>Type-префикс → root (<c>СправочникСсылка</c> → <c>Справочники</c>).</summary>
    private static readonly IReadOnlyDictionary<string, string> TypePrefixToRoot =
        BuildTypePrefixToRoot();

    private static IReadOnlyDictionary<string, string> BuildTypePrefixToRoot()
    {
        var map = RootPatterns
            .SelectMany(kv => kv.Value.Skip(1).Select(p => (Prefix: p, Root: kv.Key)))
            .ToDictionary(x => x.Prefix, x => x.Root, StringComparer.OrdinalIgnoreCase);
        // ОпределяемыйТип — единственное слово, которое является и root'ом, и
        // type-префиксом (у него нет отдельных префиксов вида «XСсылка»).
        map["ОпределяемыйТип"] = "ОпределяемыйТип";
        return map;
    }

    private static Regex BuildRegex(string pattern) => new(
        @"\b" + Regex.Escape(pattern) + @"\.([A-Za-zА-Яа-яЁё_][A-Za-zА-Яа-яЁё0-9_]*)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    /// <summary>
    /// Индекс «известных имён» одного проекта. Ключ — каталог метаданных
    /// (выгрузка конфигурации из поля <c>metadata</c> манифеста, иначе корень
    /// проекта; см. <c>ProjectLoader.GetMetadataSources</c>) **плюс состав
    /// вкладов метаданных** (<see cref="BuildKey"/>): в рабочей области может
    /// быть несколько <c>typedbsl.json</c>, и имена объектов конфигурации
    /// одного проекта не должны попадать в completion соседнего.
    /// </summary>
    private sealed class ProjectIndex
    {
        /// <summary>Root → set of names, union across files.</summary>
        public Dictionary<string, HashSet<string>> ByRoot { get; } =
            new(StringComparer.OrdinalIgnoreCase);

        /// <summary>File → имена, которые файл добавил (для incremental remove на rescan).</summary>
        public ConcurrentDictionary<string, IReadOnlyDictionary<string, HashSet<string>>> PerFile { get; }
            = new(StringComparer.OrdinalIgnoreCase);

        public object InitLock { get; } = new();
        public object ScanLock { get; } = new();

        public volatile bool Initialized;
        public string? Source;

        public ProjectIndex()
        {
            foreach (var root in RootRegexes.Keys)
                ByRoot[root] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private readonly ConcurrentDictionary<string, ProjectIndex> _indexes =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Известные имена для root (<c>Справочники</c>, ...) по всем проектам.
    /// Может быть пустым. Для файла конкретного проекта используйте
    /// <see cref="GetNames(string, string)"/> — иначе в подсказку попадут имена
    /// чужих конфигураций.
    /// </summary>
    public IReadOnlyCollection<string> GetNames(string root)
    {
        var result = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var index in _indexes.Values)
        {
            if (index.ByRoot.TryGetValue(root, out var set))
                result.UnionWith(set);
        }
        return result;
    }

    /// <summary>
    /// Известные имена для root в одном проекте. <paramref name="indexKey"/> —
    /// тот же ключ, с которым вызывался <see cref="EnsureInitialized(string, string, IReadOnlyList{string}, CancellationToken)"/>
    /// (<see cref="BuildKey"/>: каталог метаданных + состав вкладов). Индекса этого
    /// проекта ещё нет — пустой список: имена соседнего проекта не подмешиваем.
    /// </summary>
    public IReadOnlyCollection<string> GetNames(string indexKey, string root)
    {
        if (!_indexes.TryGetValue(NormalizeKey(indexKey), out var index))
            return Array.Empty<string>();
        return index.ByRoot.TryGetValue(root, out var set)
            ? (IReadOnlyCollection<string>)set.ToArray()
            : Array.Empty<string>();
    }

    /// <summary>
    /// Сбросить индекс проекта: файлы метаданных (XML выгрузки и вклада)
    /// изменились на диске (PKG-7h) — имена объектов теперь другие, а ключ
    /// индекса (<see cref="BuildKey"/>) от содержимого не зависит (в нём только
    /// пути и штамп папки вклада). Следующий запрос пересканирует каталоги.
    /// </summary>
    public void Invalidate(string indexKey)
    {
        if (string.IsNullOrEmpty(indexKey)) return;
        _indexes.TryRemove(NormalizeKey(indexKey), out _);
    }

    /// <summary>Есть ли root в индексе (для special-case в completion).</summary>
    public bool IsKnownRoot(string root) => RootRegexes.ContainsKey(root);

    /// <summary>
    /// Имена сущностей для type-префикса (<c>СправочникСсылка</c> → имена каталогов,
    /// <c>ДокументОбъект</c> → имена документов, ...). <c>null</c> — не type-префикс.
    /// Без проекта — объединение по всем известным проектам.
    /// </summary>
    public IReadOnlyCollection<string>? GetTypePrefixNames(string prefix)
        => TypePrefixToRoot.TryGetValue(prefix, out var root) ? GetNames(root) : null;

    /// <summary>
    /// Имена сущностей для type-префикса в одном проекте
    /// (<paramref name="metadataRoot"/> — см. <see cref="GetNames(string, string)"/>).
    /// </summary>
    public IReadOnlyCollection<string>? GetTypePrefixNames(string metadataRoot, string prefix)
        => TypePrefixToRoot.TryGetValue(prefix, out var root)
            ? GetNames(metadataRoot, root)
            : null;

    /// <summary>Является ли имя type-префиксом платформенного типа.</summary>
    public bool IsTypePrefix(string prefix) => TypePrefixToRoot.ContainsKey(prefix);

    /// <summary>
    /// Ключ индекса: каталог метаданных + состав вкладов метаданных (PKG-7b).
    /// Два проекта окна с одной и той же выгрузкой конфигурации, но разными
    /// пакетами (`provides.metadata`) получают **разные** ключи — имена объектов
    /// вклада не «прилипают» к соседнему проекту и наоборот. В ключ входит
    /// версия пакета (она в пути `.typedbsl/packages/&lt;имя&gt;/&lt;версия&gt;`) и
    /// штамп изменения папки вклада (обновление «на месте» пересоберёт индекс).
    /// Вкладов нет — ключ равен каталогу метаданных (как было до PKG-7b).
    /// </summary>
    public static string BuildKey(string? metadataRoot, IReadOnlyList<MetadataContribution>? contributions)
    {
        var key = string.IsNullOrEmpty(metadataRoot) ? "" : NormalizeRoot(metadataRoot);
        if (contributions is null || contributions.Count == 0) return key;

        foreach (var contribution in contributions)
        {
            string dir;
            try { dir = NormalizeRoot(contribution.Directory); }
            catch { continue; }

            long stamp;
            try { stamp = Directory.GetLastWriteTimeUtc(dir).Ticks; }
            catch { stamp = 0; }
            key += "|" + dir + "@" + stamp;
        }
        return key;
    }

    /// <summary>
    /// Lazy init: при первом вызове для данного корня — <c>Configuration.xml</c>
    /// (приоритет), fallback — scan <c>.tbsl</c>/<c>.bsl</c>. Повторный вызов с
    /// тем же корнем — no-op. Корни независимы: переключение между файлами двух
    /// проектов не пересобирает индекс и не смешивает имена.
    /// </summary>
    public void EnsureInitialized(string projectRoot, CancellationToken ct = default)
        => EnsureInitialized(projectRoot, projectRoot, Array.Empty<string>(), ct);

    /// <summary>
    /// То же с вкладами метаданных (PKG-7b): <paramref name="indexKey"/> — ключ
    /// индекса (<see cref="BuildKey"/>), <paramref name="metadataRoot"/> — каталог
    /// выгрузки потребителя, <paramref name="contributionRoots"/> — папки вкладов
    /// (<c>provides.metadata</c> своего проекта и пакетов, в порядке слияния).
    /// Имена вкладов добавляются к именам выгрузки: у вклада нет своего
    /// <c>Configuration.xml</c>, поэтому читаются папки видов (тем же загрузчиком,
    /// что и в сборке).
    /// </summary>
    public void EnsureInitialized(
        string indexKey, string metadataRoot, IReadOnlyList<string> contributionRoots,
        CancellationToken ct = default)
    {
        var key = NormalizeKey(indexKey);
        var index = _indexes.GetOrAdd(key, _ => new ProjectIndex());
        if (index.Initialized) return;
        lock (index.InitLock)
        {
            if (index.Initialized) return;

            var sources = new List<string>();

            // 1. Metadata — точный список всех объектов конфигурации
            // (Designer: Configuration.xml, EDT: src/<Вид>/<Имя>/<Имя>.mdo).
            var configPath = MetadataLoader.FindConfigurationXml(metadataRoot);
            if (configPath is not null
                && MetadataLoader.TryLoadFromFile(configPath) is { Count: > 0 } meta)
            {
                MergeFromMetadata(index, meta);
                sources.Add("metadata:" + configPath);
            }
            else
            {
                // 1b. Выгрузка EDT (P5-21).
                var edtRoot = MetadataEdtLoader.FindSourceRoot(metadataRoot);
                if (edtRoot is not null
                    && MetadataLoader.TryLoadFromEdt(edtRoot) is { Count: > 0 } edtMeta)
                {
                    MergeFromMetadata(index, edtMeta);
                    sources.Add("metadata-edt:" + edtRoot);
                }
            }

            // 1c. Вклады метаданных (PKG-7b): объекты, которые приносят пакеты и
            // сам проект. Объекты вклада есть и в полном индексе проекта
            // (`ProjectContext.Metadata`), но этот индекс — только имена, поэтому
            // вклад читаем здесь же.
            foreach (var contributionRoot in contributionRoots)
            {
                var contributed = MetadataLoader.TryLoadFromContribution(contributionRoot);
                if (contributed is null) continue;
                MergeFromMetadata(index, contributed);
                sources.Add("вклад:" + contributionRoot);
            }

            if (sources.Count > 0)
            {
                index.Source = string.Join("+", sources);
                index.Initialized = true;
                Log($"init: {index.Source}, {index.ByRoot.Sum(kv => kv.Value.Count)} names");
                return;
            }

            // 2. Fallback — scan использований в коде. Отменённый скан не
            // помечаем готовым: следующий запрос досканирует с нуля.
            if (!RunScan(index, metadataRoot, ct)) return;
            index.Source = "scan:" + metadataRoot;
            index.Initialized = true;
            Log($"init: {index.Source}, {index.ByRoot.Sum(kv => kv.Value.Count)} names");
        }
    }

    private void MergeFromMetadata(ProjectIndex index, Dictionary<string, HashSet<string>> meta)
    {
        foreach (var (root, set) in meta)
        {
            if (index.ByRoot.TryGetValue(root, out var target))
                target.UnionWith(set);
        }
    }

    /// <summary>Скан кода проекта на использования платформенных имён. <c>false</c> — отменили.</summary>
    private bool RunScan(ProjectIndex index, string root, CancellationToken ct)
    {
        var sw = Stopwatch.StartNew();
        long totalBytes = 0;
        var fileCount = 0;
        try
        {
            foreach (var file in EnumerateSourceFiles(root))
            {
                ct.ThrowIfCancellationRequested();
                if (totalBytes >= MaxTotalBytes) break;
                var (names, size) = ScanFile(file, ct);
                if (names is not null)
                {
                    index.PerFile[file] = names;
                    MergeIntoByRoot(index, names);
                }
                totalBytes += size;
                fileCount++;
            }
        }
        catch (OperationCanceledException) { return false; }
        sw.Stop();
        Log($"scan: {fileCount} files, {totalBytes / 1024}KB, {sw.ElapsedMilliseconds}ms");
        return true;
    }

    /// <summary>
    /// На didSave (или didChange с сохранением): пере-сканировать только этот файл.
    /// Убрать старые имена файла из индекса, добавить новые. Обновляется только
    /// тот проект, который этот файл сканировал: имена файла не должны попадать
    /// в индекс чужого проекта.
    /// </summary>
    public void UpdateFile(string filePath, CancellationToken ct = default)
    {
        var normalized = NormalizePath(filePath);
        foreach (var index in _indexes.Values)
        {
            // Metadata-режим: список объектов не меняется от правки .tbsl/.bsl.
            if (!index.Initialized || index.Source?.StartsWith("metadata:") == true) continue;
            if (!index.PerFile.ContainsKey(normalized)) continue;

            var (names, _) = ScanFile(normalized, ct);
            lock (index.ScanLock)
            {
                if (index.PerFile.TryRemove(normalized, out var old))
                    RemoveFromByRoot(index, old);
                if (names is not null)
                {
                    index.PerFile[normalized] = names;
                    MergeIntoByRoot(index, names);
                }
            }
        }
    }

    // ───────────── scan ─────────────

    private static (IReadOnlyDictionary<string, HashSet<string>>? Names, long Size) ScanFile(
        string path, CancellationToken ct)
    {
        try
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length > MaxFileBytes) return (null, 0);

            ct.ThrowIfCancellationRequested();
            var text = File.ReadAllText(path);
            var result = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var (root, regexes) in RootRegexes)
            {
                var set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var regex in regexes)
                {
                    var matches = regex.Matches(text);
                    foreach (Match m in matches)
                        if (m.Groups.Count > 1) set.Add(m.Groups[1].Value);
                }
                if (set.Count > 0) result[root] = set;
            }
            return (result, info.Length);
        }
        catch
        {
            return (null, 0);
        }
    }

    private static IEnumerable<string> EnumerateSourceFiles(string root)
    {
        var queue = new Queue<string>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var dir = queue.Dequeue();
            IEnumerable<string> subdirs;
            IEnumerable<string> files;
            try
            {
                subdirs = Directory.EnumerateDirectories(dir);
                files = Directory.EnumerateFiles(dir);
            }
            catch { continue; }

            foreach (var sub in subdirs)
            {
                var name = Path.GetFileName(sub);
                if (SkipDirs.Contains(name, StringComparer.OrdinalIgnoreCase)) continue;
                queue.Enqueue(sub);
            }
            foreach (var f in files)
            {
                var ext = Path.GetExtension(f);
                if (ScanExtensions.Contains(ext, StringComparer.OrdinalIgnoreCase))
                    yield return f;
            }
        }
    }

    // ───────────── merge ─────────────

    private static void MergeIntoByRoot(
        ProjectIndex index, IReadOnlyDictionary<string, HashSet<string>> names)
    {
        foreach (var (root, set) in names)
        {
            if (!index.ByRoot.TryGetValue(root, out var target)) continue;
            target.UnionWith(set);
        }
    }

    private static void RemoveFromByRoot(
        ProjectIndex index, IReadOnlyDictionary<string, HashSet<string>> names)
    {
        // MVP: удаляем только те имена, которых больше нет ни в одном файле.
        // O(files × names) на каждое удаление — приемлемо (didSave редок).
        foreach (var (root, set) in names)
        {
            if (!index.ByRoot.TryGetValue(root, out var target)) continue;
            foreach (var name in set)
            {
                var stillPresent = false;
                foreach (var perFile in index.PerFile.Values)
                {
                    if (perFile.TryGetValue(root, out var s) && s.Contains(name))
                    { stillPresent = true; break; }
                }
                if (!stillPresent) target.Remove(name);
            }
        }
    }

    // ───────────── helpers ─────────────

    private static string NormalizePath(string p) => Path.GetFullPath(p);
    private static string NormalizeRoot(string r) => Path.GetFullPath(r);

    /// <summary>
    /// Ключ индекса к каноническому виду: без вкладов это путь (как раньше),
    /// с вкладами — части <c>путь@штамп</c> через <c>|</c>, нормализуется каждая
    /// часть отдельно. Пустой ключ (проекта нет) — пустая строка: индекса с таким
    /// ключом не бывает, имена не подмешиваются.
    /// </summary>
    private static string NormalizeKey(string key)
    {
        if (string.IsNullOrEmpty(key)) return "";
        if (!key.Contains('|')) return NormalizeRoot(key);
        return string.Join("|", key.Split('|').Select(NormalizeKeyPart));
    }

    private static string NormalizeKeyPart(string part)
    {
        var at = part.LastIndexOf('@');
        var path = at > 0 ? part[..at] : part;
        var suffix = at > 0 ? part[at..] : "";
        try { return NormalizeRoot(path) + suffix; }
        catch { return part; }
    }

    private static void Log(string message) => LspLog.Write("KnownNames", message);
}
