using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Packages;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Testing;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Загружает ProjectContext по walk-up от файла до `typedbsl.json`
/// (как `tsconfig.json` в TS / `package.json` в Node).
///
/// Кэш по полному пути manifest'а. `Rebuild(uri)` инвалидирует кэш —
/// вызывается на didSave. На didChange — не пересчитываем (local-only
/// diagnostics работают и на unsaved).
///
/// Манифест перечитывается и сам, без перезапуска сервера: в кэше хранятся
/// штампы файлов (mtime + размер), и если `typedbsl.json` или
/// `typedbsl.lock.json` изменились на диске (правка в редакторе,
/// `typedbsl --init` в терминале, `typedbsl package install`/`update`, git
/// checkout) — контекст перезагружается на следующем же запросе, а подписчики
/// <see cref="ProjectReloaded"/> сбрасывают производные кэши. Lock в штампе
/// обязателен: установка пакета меняет только `typedbsl.lock.json` (он в git)
/// и `.typedbsl/packages/` (кэш, в git не попадает) — сам манифест не трогается.
///
/// Ограничение (MVP): свежий unsaved модуль даёт локальные типы в hover,
/// но его экспорты не видны из других модулей до didSave.
/// </summary>
public sealed class ProjectLoader
{
    /// <summary>Кэш проекта + штампы манифеста и lock-файла на момент загрузки
    /// (по ним определяется, что файлы изменились на диске).</summary>
    private sealed record CacheEntry(
        ProjectContext Context, DateTime WrittenUtc, long Length,
        DateTime LockWrittenUtc, long LockLength);

    private readonly Dictionary<string, CacheEntry> _cache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private volatile bool _strict;
    private readonly MetadataRenames? _renames;

    /// <param name="renames">
    /// Память имён объектов метаданных по <c>uuid</c> (PKG-7h): без неё не
    /// отличить переименование объекта от удаления и создания нового. Сервер
    /// передаёт её синглтоном; в тестах загрузчика она не нужна.
    /// </param>
    public ProjectLoader(MetadataRenames? renames = null) => _renames = renames;

    /// <summary>
    /// Строгий режим проверок типов в загружаемых <see cref="ProjectContext"/>
    /// (как <c>--strict</c> в CLI). Ставится из настроек клиента
    /// (<c>typedbsl.strict</c>); по умолчанию <c>false</c> — как у CLI.
    /// </summary>
    public bool Strict => _strict;

    /// <summary>
    /// Сменить строгий режим. Флаг зашит в <see cref="ProjectContext.IsStrict"/>
    /// на момент загрузки, поэтому кэш проектов сбрасывается, а подписчики
    /// <see cref="ProjectReloaded"/> (кэш <c>TypeInfoProvider</c>'ов и
    /// diagnostics) пересчитывают всё заново с новым режимом.
    /// </summary>
    public void SetStrict(bool strict)
    {
        if (_strict == strict) return;
        _strict = strict;
        lock (_lock)
        {
            _cache.Clear();
        }
        ProjectReloaded?.Invoke();
    }

    /// <summary>
    /// Проект перечитан, потому что <c>typedbsl.json</c> изменился на диске
    /// (правка в редакторе, <c>typedbsl --init</c> в терминале, git). didSave по
    /// <c>.tbsl</c> идёт другим путём — <see cref="Rebuild"/>. Событие
    /// поднимается вне блокировки; подписчики сбрасывают производные кэши
    /// (<c>TypeInfoProvider</c>) и переопубликовывают diagnostics.
    /// </summary>
    public event Action? ProjectReloaded;

    /// <summary>ProjectContext для URI или null, если manifest не найден
    /// (single-file режим).</summary>
    public ProjectContext? GetProject(Uri uri)
    {
        var manifestPath = FindManifest(uri.LocalPath);
        if (manifestPath is not null)
            return GetOrLoad(manifestPath);

        // Single-file (без typedbsl.json): грузим только метаданные из
        // Configuration.xml (walk-up), чтобы определяемые типы (P2-14) резолвились
        // и без project-манифеста. Modules пуст — cross-module резолв недоступен,
        // но локальная типизация (и DefinedType) работает.
        var configDir = FindConfigDir(uri.LocalPath);
        if (configDir is null) return null;

        var key = "config:" + configDir;
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var cached))
                return cached.Context;
        }

        var ctx = new ProjectContext(isStrict: _strict, configDir);
        var sw = System.Diagnostics.Stopwatch.StartNew();
        new LoadMetadataPass().Run(ctx);
        _renames?.Observe(MetadataRenames.ProjectKey(ctx), ctx.Metadata);
        sw.Stop();
        LspLog.Stage("ProjectLoader", "метаданные (без манифеста)", sw.ElapsedMilliseconds,
            $"каталог: {configDir}");
        lock (_lock)
        {
            _cache[key] = new CacheEntry(ctx, DateTime.MinValue, -1, DateTime.MinValue, -1);
        }
        return ctx;
    }

    /// <summary>Кэш по штампу манифеста: не изменился — отдаём контекст, изменился —
    /// перечитываем и поднимаем <see cref="ProjectReloaded"/>.</summary>
    private ProjectContext GetOrLoad(string manifestPath)
    {
        // Штампы читаем ДО загрузки: если файл изменится между снимком штампа и
        // чтением, в кэше останется устаревший штамп → перечитаем на следующем
        // запросе. Обратный порядок навсегда закэшировал бы старый контекст.
        var (writtenUtc, length) = ReadStamp(manifestPath);
        var (lockWrittenUtc, lockLength) = ReadStamp(LockPathFor(manifestPath));

        bool wasCached;
        lock (_lock)
        {
            wasCached = _cache.TryGetValue(manifestPath, out var entry);
            if (wasCached && entry!.WrittenUtc == writtenUtc && entry.Length == length
                && entry.LockWrittenUtc == lockWrittenUtc && entry.LockLength == lockLength)
                return entry.Context;
        }

        var loaded = Load(manifestPath);
        lock (_lock)
        {
            _cache[manifestPath] = new CacheEntry(
                loaded, writtenUtc, length, lockWrittenUtc, lockLength);
        }

        // Событие — только для «перечитывания» (был кэш, стал неактуален);
        // первичная загрузка подписчиков не дёргает.
        if (wasCached) ProjectReloaded?.Invoke();
        return loaded;
    }

    private static (DateTime WrittenUtc, long Length) ReadStamp(string path)
    {
        try
        {
            var info = new FileInfo(path);
            return info.Exists ? (info.LastWriteTimeUtc, info.Length) : (DateTime.MinValue, -1);
        }
        catch
        {
            return (DateTime.MinValue, -1);
        }
    }

    /// <summary>Путь к <c>typedbsl.lock.json</c> рядом с манифестом. Файла нет —
    /// штамп будет «пустой» (<see cref="ReadStamp"/>), это нормально: проект без
    /// зависимостей lock не имеет.</summary>
    private static string LockPathFor(string manifestPath)
    {
        var dir = Path.GetDirectoryName(manifestPath);
        return string.IsNullOrEmpty(dir)
            ? PackageLayout.LockFileName
            : Path.Combine(dir, PackageLayout.LockFileName);
    }

    private static string? FindConfigDir(string filePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Configuration.xml"))) return dir;
            var parent = Path.GetDirectoryName(dir);
            if (parent == dir) break;
            dir = parent;
        }
        return null;
    }

    /// <summary>Имя модуля для URI: из manifest (по FilePath) либо
    /// fallback — имя файла без `.tbsl`.</summary>
    public string? GetModuleName(Uri uri)
    {
        var path = uri.LocalPath;
        var ctx = GetProject(uri);
        if (ctx is not null)
        {
            var fullPath = Path.GetFullPath(path);
            foreach (var m in ctx.Modules)
            {
                if (string.Equals(Path.GetFullPath(m.FilePath), fullPath,
                    StringComparison.OrdinalIgnoreCase))
                    return m.Name;
            }
        }
        // Fallback: filename without .tbsl
        var name = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>Проект по пути манифеста (<c>typedbsl.json</c>) — для
    /// <c>workspace/symbol</c>, где нет открытого документа-точки отсчёта.
    /// Кэш и перечитывание при изменении файла — как в <see cref="GetProject"/>.</summary>
    public ProjectContext? GetProjectByManifest(string manifestPath)
    {
        if (string.IsNullOrEmpty(manifestPath) || !File.Exists(manifestPath)) return null;
        return GetOrLoad(manifestPath);
    }

    /// <summary>Сбросить кэш для проекта, содержащего URI. Вызывается на didSave.</summary>
    public void Rebuild(Uri uri)
    {
        var manifestPath = FindManifest(uri.LocalPath);
        if (manifestPath is null) return;
        lock (_lock)
        {
            _cache.Remove(manifestPath);
        }
    }

    /// <summary>
    /// Манифест изменился на диске вне редактора документов (клиент прислал
    /// <c>workspace/didChangeWatchedFiles</c>: <c>typedbsl.json</c> — не
    /// <c>.tbsl</c>, <c>didSave</c> по нему серверу не приходит). Сбрасываем
    /// кэш проекта и сразу поднимаем <see cref="ProjectReloaded"/>, чтобы
    /// diagnostics открытых модулей переопубликовались, а не ждали следующего
    /// запроса (правка в редакторе, <c>typedbsl --init</c> в терминале,
    /// git checkout). Проекта ещё нет в кэше — будить некого: первичная
    /// загрузка прочитает файл как есть.
    /// </summary>
    public void ReloadManifest(string manifestPath)
    {
        if (string.IsNullOrEmpty(manifestPath)) return;
        var key = Path.GetFullPath(manifestPath);
        bool wasCached;
        lock (_lock)
        {
            wasCached = _cache.Remove(key);
        }
        if (wasCached) ProjectReloaded?.Invoke();
    }

    /// <summary>
    /// Файл метаданных (XML выгрузки Designer или вклада, <c>.mdo</c> EDT)
    /// изменили на диске (<c>workspace/didChangeWatchedFiles</c>, см.
    /// <see cref="WatchedFilesHandler"/>): метаданные входят в
    /// <see cref="ProjectContext"/>, поэтому проект перечитывается целиком — как
    /// при правке манифеста. Без этого правка <c>&lt;Name&gt;</c> в XML не
    /// доходила бы до типизации и diagnostics открытых модулей, пока в них
    /// что-нибудь не изменишь.
    /// </summary>
    public void ReloadMetadata(string filePath)
    {
        var manifestPath = FindManifest(filePath);
        if (manifestPath is not null)
        {
            ReloadManifest(manifestPath);
            return;
        }

        // Single-file режим: контекст без манифеста (`config:<каталог выгрузки>`).
        var configDir = FindConfigDir(filePath);
        if (configDir is null) return;
        bool wasCached;
        lock (_lock)
        {
            wasCached = _cache.Remove("config:" + configDir);
        }
        if (wasCached) ProjectReloaded?.Invoke();
    }

    /// <summary>
    /// Корень для поиска метаданных: каталог выгрузки конфигурации из поля
    /// <c>metadata</c> манифеста (если задан и существует — см.
    /// <see cref="ProjectContext.MetadataDirectory"/>), иначе — корень проекта.
    /// </summary>
    public string GetMetadataRoot(Uri uri)
    {
        var ctx = GetProject(uri);
        return ctx?.MetadataDirectory ?? GetProjectRoot(uri);
    }

    /// <summary>
    /// Источники метаданных проекта для индекса <see cref="KnownPlatformNames"/>
    /// (PKG-7b): ключ индекса (<see cref="KnownPlatformNames.BuildKey"/> — каталог
    /// метаданных плюс состав вкладов), сам каталог метаданных и папки вкладов
    /// (<c>provides.metadata</c> своего проекта и пакетов). Два проекта окна с
    /// одной выгрузкой, но разными пакетами получают разные ключи.
    /// </summary>
    public (string Key, string MetadataRoot, IReadOnlyList<string> Contributions)
        GetMetadataSources(Uri uri)
    {
        var ctx = GetProject(uri);
        var metadataRoot = ctx?.MetadataDirectory ?? GetProjectRoot(uri);
        var contributions = ctx?.MetadataContributions;
        var directories = contributions is null || contributions.Count == 0
            ? (IReadOnlyList<string>)Array.Empty<string>()
            : contributions.Select(c => c.Directory).ToList();
        return (KnownPlatformNames.BuildKey(metadataRoot, contributions), metadataRoot, directories);
    }

    /// <summary>
    /// Ключ индекса <see cref="KnownPlatformNames"/> для файла — тот же, что
    /// <see cref="GetMetadataSources"/> отдаёт для инициализации. Им же пользуется
    /// completion по type-префиксу (<c>СправочникСсылка.|</c>).
    /// </summary>
    public string GetMetadataIndexKey(Uri uri) => GetMetadataSources(uri).Key;

    /// <summary>
    /// Корень проекта для файла: walk-up до первого маркера
    /// (<c>typedbsl.json</c>, <c>Configuration.xml</c>, <c>.sln</c>, <c>.git</c>).
    /// Fallback — директория файла (single-file).
    /// </summary>
    public string GetProjectRoot(Uri uri)
    {
        var manifestPath = FindManifest(uri.LocalPath);
        if (manifestPath is not null)
            return Path.GetDirectoryName(manifestPath)!;

        var fileDir = Path.GetDirectoryName(uri.LocalPath);
        if (fileDir is null) return Path.GetTempPath();

        var dir = Path.GetFullPath(fileDir);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Configuration.xml"))
                || File.Exists(Path.Combine(dir, "Configuration.mdo"))
                || Directory.Exists(Path.Combine(dir, ".git"))
                || Directory.EnumerateFiles(dir, "*.sln").Any())
            {
                return dir;
            }
            var parent = Path.GetDirectoryName(dir);
            if (parent == dir) break;
            dir = parent;
        }
        return fileDir;
    }

    // ───────────── internals ─────────────

    private static string? FindManifest(string filePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (dir is not null)
        {
            // `.typedbsl/…` — кэш пакетов: у распакованного пакета свой
            // typedbsl.json, но отдельным проектом он не является. Walk-up идёт
            // выше и находит манифест потребителя — файл пакета открывается в
            // его контексте (там модули пакета уже загружены LoadProjectPass).
            if (!PackageLayout.IsInsideCache(dir))
            {
                var candidate = Path.Combine(dir, "typedbsl.json");
                if (File.Exists(candidate)) return candidate;
            }
            var parent = Path.GetDirectoryName(dir);
            if (parent == dir) break;  // root
            dir = parent;
        }
        return null;
    }

    private ProjectContext Load(string manifestPath)
    {
        // P3-19: загрузка проекта — разбор ВСЕХ модулей манифеста + метаданные
        // конфигурации + таблица символов. Это второй по величине вклад в
        // холодный старт LSP после семантического анализа.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var manifestDir = Path.GetDirectoryName(manifestPath)!;
        var ctx = new ProjectContext(isStrict: _strict, manifestDir, TestingProjectModules(manifestPath));
        // Результат прохода загрузки нужен не только компилятору: в редакторе
        // он иначе терялся бы, и битый манифест (или ошибка разбора модуля)
        // выглядел бы как молча пустой проект — см. ProjectContext.LoadDiagnostics.
        ctx.SetLoadDiagnostics(new LoadProjectPass().Run(ctx).Diagnostics);
        new LoadMetadataPass().Run(ctx);
        // Имена объектов метаданных по uuid: объект с тем же uuid, но другим
        // именем — переименован (нужно для правки битых ссылок, PKG-7h).
        _renames?.Observe(MetadataRenames.ProjectKey(ctx), ctx.Metadata);
        new BuildProjectSymbolsPass().Run(ctx);
        // P4-24a: без этого тихого fixpoint'а `Модуль.Ф()` у Экспорт-функции без
        // аннотации возврата в редакторе получал бы Unknown, хотя компилятор
        // (тот же проход в ProjectPipeline) видит выведенный тип.
        new InferProjectReturnTypesPass().Run(ctx);
        sw.Stop();

        LspLog.Stage("ProjectLoader", "загрузка проекта", sw.ElapsedMilliseconds,
            $"модулей: {ctx.Modules.Count}, метаданные: {ctx.MetadataDirectory ?? "—"}");
        return ctx;
    }

    /// <summary>
    /// Модули тестового фреймворка для редактора: в проекте с наборами
    /// (<c>Тесты&lt;...&gt;</c> в манифесте или поле <c>tests</c>) анализ без них
    /// ругался бы на каждой строке набора — «Тесты» и «Утверждения» не найдены,
    /// хотя <c>typedbsl test</c> и Test Explorer компилируют проект вместе с
    /// фреймворком (см. <see cref="TestingFramework"/>).
    /// Собственные модули проекта с теми же именами приоритетнее: фреймворк —
    /// то, чего в проекте нет.
    /// </summary>
    private static IReadOnlyList<SourceModule>? TestingProjectModules(string manifestPath)
    {
        ProjectManifest manifest;
        try
        {
            manifest = ProjectManifest.Load(manifestPath);
        }
        catch
        {
            // Битый манифест — не забота загрузчика: ошибку покажет LoadProjectPass.
            return null;
        }

        var hasSuites = manifest.Tests is { Count: > 0 }
            || manifest.Modules.Any(m => TestDiscovery.IsSuiteModule(m.Name));
        if (!hasSuites) return null;

        return TestingFramework.SourceModules()
            .Where(fw => !manifest.Modules.Any(m =>
                string.Equals(m.Name, fw.Name, StringComparison.OrdinalIgnoreCase)))
            .ToList();
    }
}
