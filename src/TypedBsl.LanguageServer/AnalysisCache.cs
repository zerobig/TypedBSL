using System.Collections.Concurrent;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Query;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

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

        // P3-19: создание провайдера — это семантический анализ всего модуля
        // (плюс pre-lowering проходы). На файле в тысячи строк именно он
        // «холодный старт»: без замера не отличить его от разбора.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var provider = new TypeInfoProvider(
            doc.Ast, project: project, knownPlatformNames: _knownNames);
        sw.Stop();
        _cache[uri] = new Entry(doc.Version, provider);

        LspLog.Stage("AnalysisCache", "семантический анализ", sw.ElapsedMilliseconds,
            $"версия: {doc.Version}, диагностик: {provider.Diagnostics.Count}");
        return provider;
    }

    public void Invalidate(Uri uri) => _cache.TryRemove(uri, out _);

    /// <summary>Сбросить весь кэш (didSave — ProjectContext мог измениться).</summary>
    public void InvalidateAll() => _cache.Clear();
}
