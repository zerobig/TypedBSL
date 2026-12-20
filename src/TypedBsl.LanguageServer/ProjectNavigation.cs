using OmniSharp.Extensions.LanguageServer.Protocol;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>Навигационный индекс одного модуля проекта (открытого из
/// <see cref="DocumentStore"/> или прочитанного с диска манифестом).</summary>
public sealed class ModuleNavigation
{
    public ModuleNavigation(
        string moduleName, string filePath, Uri uri, DocumentStore.Entry doc,
        TypeInfoProvider provider)
    {
        ModuleName = moduleName;
        FilePath = filePath;
        Uri = uri;
        Doc = doc;
        Provider = provider;
        Index = provider.GetNavigationIndex(doc.Ast!);
    }

    public string ModuleName { get; }
    public string FilePath { get; }
    public Uri Uri { get; }
    public DocumentStore.Entry Doc { get; }
    public TypeInfoProvider Provider { get; }
    public NavigationIndex Index { get; }

    public DocumentUri DocumentUri => DocumentUri.FromFileSystemPath(FilePath);
}

/// <summary>
/// Проектный навигационный индекс: поиск вхождений символа во всех модулях
/// проекта (references / rename / call hierarchy через границу модуля).
/// </summary>
public sealed class ProjectNavigationIndex
{
    private readonly Dictionary<string, ModuleNavigation> _byName;

    public IReadOnlyList<ModuleNavigation> Modules { get; }

    public ProjectNavigationIndex(IReadOnlyList<ModuleNavigation> modules)
    {
        Modules = modules;
        _byName = new Dictionary<string, ModuleNavigation>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in modules) _byName[m.ModuleName] = m;
    }

    public ModuleNavigation? Find(string? moduleName)
        => moduleName is not null && _byName.TryGetValue(moduleName, out var m) ? m : null;

    /// <summary>Вхождения символа во всех модулях (декларация — по флагу).</summary>
    public IEnumerable<(ModuleNavigation Module, NavigationOccurrence Occurrence)> OccurrencesOf(
        NavigationSymbol symbol, bool includeDeclaration)
    {
        foreach (var module in Modules)
        {
            foreach (var occurrence in module.Index.Occurrences)
            {
                if (!occurrence.Target.SameSymbolAs(symbol)) continue;
                if (!includeDeclaration && occurrence.Role == OccurrenceRole.Declaration) continue;
                yield return (module, occurrence);
            }
        }
    }
}

/// <summary>
/// Кэш <see cref="ProjectNavigationIndex"/> по проекту. Живёт, пока не
/// изменились: контекст проекта (<c>typedbsl.json</c> перечитан — новый
/// экземпляр <see cref="ProjectContext"/>), версии открытых документов
/// (<see cref="DocumentStore"/>) или явная инвалидация (didChange/didSave).
/// </summary>
public sealed class ProjectNavigation
{
    private sealed record Entry(
        ProjectContext Context, long Generation, Dictionary<Uri, int> OpenVersions,
        ProjectNavigationIndex Index);

    private readonly DocumentStore _store;
    private readonly Dictionary<string, Entry> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();
    private long _generation;

    public ProjectNavigation(DocumentStore store) => _store = store;

    /// <summary>Сброс проектных индексов (didChange/didSave/didClose).</summary>
    public void Invalidate()
    {
        lock (_lock) _generation++;
    }

    public ProjectNavigationIndex Get(ProjectContext project)
    {
        var key = project.ManifestDirectory;
        var versions = OpenVersions(project);

        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var entry)
                && ReferenceEquals(entry.Context, project)
                && entry.Generation == _generation
                && SameVersions(entry.OpenVersions, versions))
            {
                return entry.Index;
            }
        }

        var index = Build(project);

        lock (_lock)
        {
            _cache[key] = new Entry(project, _generation, versions, index);
        }
        return index;
    }

    private Dictionary<Uri, int> OpenVersions(ProjectContext project)
    {
        var result = new Dictionary<Uri, int>();
        foreach (var m in project.Modules)
        {
            if (string.IsNullOrEmpty(m.FilePath)) continue;
            var uri = SafeUri(m.FilePath);
            if (uri is null) continue;
            if (_store.Get(uri) is { } doc) result[uri] = doc.Version;
        }
        return result;
    }

    private static bool SameVersions(Dictionary<Uri, int> a, Dictionary<Uri, int> b)
    {
        if (a.Count != b.Count) return false;
        foreach (var (uri, version) in a)
            if (!b.TryGetValue(uri, out var other) || other != version) return false;
        return true;
    }

    private ProjectNavigationIndex Build(ProjectContext project)
    {
        var modules = new List<ModuleNavigation>();
        foreach (var m in project.Modules)
        {
            if (string.IsNullOrEmpty(m.FilePath)) continue;
            var uri = SafeUri(m.FilePath);
            if (uri is null) continue;

            var open = _store.Get(uri);
            var ast = open?.Ast ?? m.Ast;
            if (ast is null) continue;

            var doc = open ?? new DocumentStore.Entry(
                0, m.SourceText ?? string.Empty, m.Ast, Array.Empty<ParseError>());

            try
            {
                var provider = new TypeInfoProvider(ast, project: project);
                modules.Add(new ModuleNavigation(m.Name, m.FilePath, uri, doc, provider));
            }
            catch
            {
                // Модуль с неразбираемым кодом просто не участвует в проектном
                // индексе — навигация в остальных модулях продолжает работать.
            }
        }
        return new ProjectNavigationIndex(modules);
    }

    private static Uri? SafeUri(string path)
    {
        try
        {
            return new Uri(Path.GetFullPath(path));
        }
        catch
        {
            return null;
        }
    }
}
