using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using System.Collections.Concurrent;
using TypedBsl.Compiler.Semantics.Query;
using BslDiagnostic = TypedBsl.Compiler.Semantics.Diagnostic;
using BslSeverity = TypedBsl.Compiler.Semantics.DiagnosticSeverity;
using BslSpan = TypedBsl.Compiler.Ast.SourceSpan;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.LanguageServer;

/// <summary>Публикация diagnostics с debounce 300ms.
/// На каждый Schedule(uri) — отменяет предыдущий таймер для того же uri,
/// запускает новый. Через 300ms — публикует diagnostics из AnalysisCache.
/// На ошибку парсинга (Ast = null) — публикует одну диагностику «parse error».</summary>
public sealed class DiagnosticsHandler : IDisposable
{
    private const int DebounceMs = 300;

    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ILanguageServerFacade _server;
    private readonly ProjectLoader _loader;
    private readonly ConcurrentDictionary<Uri, CancellationTokenSource> _pending = new();

    public DiagnosticsHandler(
        DocumentStore store, AnalysisCache cache, ILanguageServerFacade server,
        ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _server = server;
        _loader = loader;
        // Манифест может измениться и без didSave по .tbsl (правка typedbsl.json,
        // `typedbsl --init` в терминале, git checkout): ProjectLoader перечитал
        // проект — значит TypeInfoProvider'ы (в них зашит старый ProjectContext)
        // и diagnostics открытых модулей устарели.
        _loader.ProjectReloaded += OnProjectReloaded;
    }

    private void OnProjectReloaded()
    {
        _cache.InvalidateAll();
        ScheduleAll();
    }

    public void Schedule(Uri uri)
    {
        var newCts = new CancellationTokenSource();
        if (_pending.TryGetValue(uri, out var old))
        {
            old.Cancel();
            old.Dispose();
        }
        _pending[uri] = newCts;
        _ = RunAfterDebounceAsync(uri, newCts.Token);
    }

    /// <summary>Переопубликовать diagnostics для всех открытых документов.
    /// Вызывается на didSave — ProjectContext мог измениться, cross-module
    /// диагностики у всех модулей могли поменяться.</summary>
    public void ScheduleAll()
    {
        foreach (var uri in _store.AllUris())
            Schedule(uri);
    }

    private async Task RunAfterDebounceAsync(Uri uri, CancellationToken ct)
    {
        try
        {
            await Task.Delay(DebounceMs, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!_pending.TryGetValue(uri, out var current) || current.Token != ct)
            return;

        PublishDiagnostics(uri);
    }

    private void PublishDiagnostics(Uri uri)
    {
        var doc = _store.Get(uri);
        if (doc is null) return;

        var diagnostics = new List<BslDiagnostic>();

        var provider = doc.Ast is not null
            ? _cache.GetOrCreate(uri, doc, _loader.GetProject(uri))
            : null;
        diagnostics.AddRange(MergeDiagnostics(doc, provider));

        var protocolDiags = diagnostics
            .Where(d => d.Span != BslSpan.None)
            .Select(d => new OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic
            {
                Range = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                    new Position(d.Span.Line - 1, d.Span.Column),
                    new Position(d.Span.EndLine - 1, d.Span.EndColumn)),
                Severity = d.Severity == BslSeverity.Error
                    ? OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error
                    : OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Warning,
                Message = d.Message,
                Source = "typedbsl",
            })
            .ToList();

        _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = DocumentUri.From(uri),
            Diagnostics = protocolDiags,
        });
    }

    /// <summary>
    /// P5-22: объединить parse errors и semantic errors. Semantic errors
    /// на строках с parse error фильтруются (артефакт recovery).
    /// </summary>
    public static IReadOnlyList<BslDiagnostic> MergeDiagnostics(
        DocumentStore.Entry doc, TypeInfoProvider? provider)
    {
        var result = new List<BslDiagnostic>();
        foreach (var err in doc.ParseErrors)
        {
            result.Add(new BslDiagnostic(
                new BslSpan(err.Line, err.Column, err.Line, err.Column + 1),
                err.Message,
                BslSeverity.Error));
        }
        if (provider is not null)
        {
            var parseErrorLines = doc.ParseErrors.Select(e => e.Line).ToHashSet();
            foreach (var d in provider.Diagnostics)
            {
                if (parseErrorLines.Contains(d.Span.Line)) continue;
                result.Add(d);
            }
        }
        return result;
    }

    public void Dispose()
    {
        foreach (var cts in _pending.Values) { cts.Cancel(); cts.Dispose(); }
        _pending.Clear();
    }
}
