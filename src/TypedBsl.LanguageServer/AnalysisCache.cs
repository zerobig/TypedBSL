using System.Collections.Concurrent;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>Кэш <see cref="TypeInfoProvider"/> по (uri, version). При didChange
/// version меняется — старый entry инвалидируется (lazy пересоздание).</summary>
public sealed class AnalysisCache
{
    public sealed record Entry(int Version, TypeInfoProvider Provider);

    private readonly ConcurrentDictionary<Uri, Entry> _cache = new();

    private readonly Func<string, IReadOnlyCollection<string>?>? _knownNames;

    public AnalysisCache(
        Func<string, IReadOnlyCollection<string>?>? knownNames = null)
    {
        _knownNames = knownNames;
    }

    public TypeInfoProvider? GetOrCreate(
        Uri uri, DocumentStore.Entry doc, ProjectContext? project)
    {
        if (_cache.TryGetValue(uri, out var existing) && existing.Version == doc.Version)
            return existing.Provider;

        if (doc.Ast is null) return null;

        try
        {
            var provider = new TypeInfoProvider(
                doc.Ast, project: project, knownPlatformNames: _knownNames);
            _cache[uri] = new Entry(doc.Version, provider);
            return provider;
        }
        catch
        {
            // QueryPipeline (Let/Ufcs/Match desugar) или Analyze упали на
            // битом AST — fallback на dummy-path в completion, без кэша.
            return null;
        }
    }

    public void Invalidate(Uri uri) => _cache.TryRemove(uri, out _);

    /// <summary>Сбросить весь кэш (didSave — ProjectContext мог измениться).</summary>
    public void InvalidateAll() => _cache.Clear();
}