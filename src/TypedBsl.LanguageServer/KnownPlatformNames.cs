using System.Collections.Concurrent;
using System.Diagnostics;
using System.Text.RegularExpressions;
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

    // Root → set of names, union across files.
    private readonly Dictionary<string, HashSet<string>> _byRoot =
        new(StringComparer.OrdinalIgnoreCase);

    // File → имена, которые файл добавил (для incremental remove на rescan).
    private readonly ConcurrentDictionary<string, IReadOnlyDictionary<string, HashSet<string>>> _perFile
        = new(StringComparer.OrdinalIgnoreCase);

    private readonly object _scanLock = new();
    //private volatile bool _scanned;
    //private string? _scannedRoot;

    public KnownPlatformNames()
    {
        foreach (var root in RootRegexes.Keys)
            _byRoot[root] = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>Известные имена для root (<c>Справочники</c>, ...). Может быть пустым.</summary>
    public IReadOnlyCollection<string> GetNames(string root)
        => _byRoot.TryGetValue(root, out var set)
            ? (IReadOnlyCollection<string>)set.ToArray()
            : Array.Empty<string>();

    /// <summary>Есть ли root в индексе (для special-case в completion).</summary>
    public bool IsKnownRoot(string root) => RootRegexes.ContainsKey(root);

    /// <summary>
    /// Имена сущностей для type-префикса (<c>СправочникСсылка</c> → имена каталогов,
    /// <c>ДокументОбъект</c> → имена документов, ...). <c>null</c> — не type-префикс.
    /// </summary>
    public IReadOnlyCollection<string>? GetTypePrefixNames(string prefix)
        => TypePrefixToRoot.TryGetValue(prefix, out var root) ? GetNames(root) : null;

    /// <summary>Является ли имя type-префиксом платформенного типа.</summary>
    public bool IsTypePrefix(string prefix) => TypePrefixToRoot.ContainsKey(prefix);

    private readonly object _initLock = new();
    private volatile bool _initialized;
    private string? _source;
    private string? _root;

    /// <summary>
    /// Lazy init: при первом вызове — <c>Configuration.xml</c> (приоритет),
    /// fallback — scan <c>.tbsl</c>/<c>.bsl</c>. Повторные вызовы с тем же
    /// корнем — no-op. Смена корня (манифест перечитан, поле <c>metadata</c>
    /// указывает на другую выгрузку) — индекс пересобирается с нуля.
    /// </summary>
    public void EnsureInitialized(string projectRoot, CancellationToken ct = default)
    {
        var root = Path.GetFullPath(projectRoot);
        if (_initialized && IsInitializedFrom(root)) return;
        lock (_initLock)
        {
            if (_initialized && IsInitializedFrom(root)) return;
            // Иначе имена старой конфигурации остались бы в индексе навсегда
            // (объединение с новыми, а не замена).
            if (_initialized) ResetIndex();

            // 1. Metadata — точный список всех объектов конфигурации.
            var configPath = MetadataLoader.FindConfigurationXml(root);
            if (configPath is not null
                && MetadataLoader.TryLoadFromFile(configPath) is { Count: > 0 } meta)
            {
                MergeFromMetadata(meta);
                _source = "metadata:" + configPath;
                _root = root;
                _initialized = true;
                Log($"init: {_source}, {_byRoot.Sum(kv => kv.Value.Count)} names");
                return;
            }

            // 2. Fallback — scan использований в коде.
            RunScan(root, ct);
            _source = "scan:" + root;
            _root = root;
            _initialized = true;
            Log($"init: {_source}, {_byRoot.Sum(kv => kv.Value.Count)} names");
        }
    }

    private bool IsInitializedFrom(string root)
        => _root is not null && string.Equals(_root, root, StringComparison.OrdinalIgnoreCase);

    /// <summary>Сброс индекса перед пересборкой из другого корня.</summary>
    private void ResetIndex()
    {
        foreach (var set in _byRoot.Values) set.Clear();
        _perFile.Clear();
        _source = null;
        _root = null;
        _initialized = false;
    }

    private void MergeFromMetadata(Dictionary<string, HashSet<string>> meta)
    {
        foreach (var (root, set) in meta)
        {
            if (_byRoot.TryGetValue(root, out var target))
                target.UnionWith(set);
        }
    }

    /// <summary>Старая EnsureScanned — вынести тело скана в RunScan.</summary>
    private void RunScan(string root, CancellationToken ct)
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
                    _perFile[file] = names;
                    MergeIntoByRoot(names);
                }
                totalBytes += size;
                fileCount++;
            }
        }
        catch (OperationCanceledException) { return; }
        sw.Stop();
        Log($"scan: {fileCount} files, {totalBytes / 1024}KB, {sw.ElapsedMilliseconds}ms");
    }

    /// <summary>
    /// На didSave (или didChange с сохранением): пере-сканировать только этот файл.
    /// Убрать старые имена файла из индекса, добавить новые.
    /// </summary>
    public void UpdateFile(string filePath, CancellationToken ct = default)
    {
        // Metadata-режим: список объектов не меняется от правки .tbsl/.bsl.
        // Scan-режим: пере-сканировать изменённый файл.
        if (!_initialized || _source?.StartsWith("metadata:") == true) return;

        var normalized = NormalizePath(filePath);
        var (names, _) = ScanFile(normalized, ct);

        lock (_scanLock)
        {
            if (_perFile.TryRemove(normalized, out var old))
                RemoveFromByRoot(old);
            if (names is not null)
            {
                _perFile[normalized] = names;
                MergeIntoByRoot(names);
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

    private void MergeIntoByRoot(IReadOnlyDictionary<string, HashSet<string>> names)
    {
        foreach (var (root, set) in names)
        {
            if (!_byRoot.TryGetValue(root, out var target)) continue;
            target.UnionWith(set);
        }
    }

    private void RemoveFromByRoot(IReadOnlyDictionary<string, HashSet<string>> names)
    {
        // MVP: удаляем только те имена, которых больше нет ни в одном файле.
        // O(files × names) на каждое удаление — приемлемо (didSave редок).
        foreach (var (root, set) in names)
        {
            if (!_byRoot.TryGetValue(root, out var target)) continue;
            foreach (var name in set)
            {
                var stillPresent = false;
                foreach (var perFile in _perFile.Values)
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

    private static void Log(string message) => LspLog.Write("KnownNames", message);
}
