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
/// На ошибку парсинга (Ast = null) — публикует одну диагностику «parse error».
///
/// Линтер (правила 1–33, <c>typedbsl.lint</c>) — вторым заходом: сначала
/// публикуются ошибки синтаксиса и типов (основной прогон), а lint-прогон
/// уходит в отдельный поток и публикуется поверх (объединённый список) —
/// редактор не ждёт линтер. Результат устаревшей версии документа не
/// публикуется.</summary>
public sealed class DiagnosticsHandler : IDisposable
{
    private const int DebounceMs = 300;

    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ILanguageServerFacade _server;
    private readonly ProjectLoader _loader;
    private readonly TypedBslSettings _settings;
    private readonly ConcurrentDictionary<Uri, CancellationTokenSource> _pending = new();
    private readonly ConcurrentDictionary<Uri, CancellationTokenSource> _lintPending = new();

    public DiagnosticsHandler(
        DocumentStore store, AnalysisCache cache, ILanguageServerFacade server,
        ProjectLoader loader, TypedBslSettings settings)
    {
        _store = store;
        _cache = cache;
        _server = server;
        _loader = loader;
        _settings = settings;
        // Манифест может измениться и без didSave по .tbsl (правка typedbsl.json,
        // `typedbsl --init` в терминале, git checkout): ProjectLoader перечитал
        // проект — значит TypeInfoProvider'ы (в них зашит старый ProjectContext)
        // и diagnostics открытых модулей устарели.
        _loader.ProjectReloaded += OnProjectReloaded;
        _settings.LintChanged += OnLintChanged;
    }

    private void OnProjectReloaded()
    {
        _cache.InvalidateAll();
        ScheduleAll();
    }

    /// <summary>Переключили <c>typedbsl.lint</c>: lint-кэш устарел, diagnostics
    /// всех открытых модулей переопубликовываются (с линтером или без).</summary>
    private void OnLintChanged()
    {
        _cache.InvalidateLintAll();
        ScheduleAll();
    }

    public void Schedule(Uri uri)
    {
        // Фоновый lint прошлой версии больше не нужен: не считаем и не публикуем.
        if (_lintPending.TryRemove(uri, out var oldLint))
            oldLint.Cancel();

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

        var provider = doc.Ast is not null
            ? _cache.GetOrCreate(uri, doc, _loader.GetProject(uri))
            : null;

        // 1. Синтаксис и типы — публикуем сразу, не дожидаясь линтера.
        Publish(uri, MergeDiagnostics(doc, provider));

        // 2. Линтер — вторым заходом, в отдельном потоке.
        if (_settings.Lint && doc.Ast is not null)
            _ = PublishLintAsync(uri, doc);
    }

    /// <summary>
    /// Второй заход: lint-прогон в отдельном потоке (<see cref="Task.Run(Action)"/>).
    /// Публикуется только актуальный результат (документ не изменился) и
    /// только если линтер всё ещё включён. Список объединяется с основными
    /// diagnostics — <c>publishDiagnostics</c> заменяет набор для URI целиком.
    /// </summary>
    private async Task PublishLintAsync(Uri uri, DocumentStore.Entry doc)
    {
        var version = doc.Version;
        var cts = new CancellationTokenSource();
        if (_lintPending.TryRemove(uri, out var previous)) await previous.CancelAsync();
        _lintPending[uri] = cts;
        var ct = cts.Token;

        IReadOnlyList<BslDiagnostic> lint;
        try
        {
            lint = await Task.Run<IReadOnlyList<BslDiagnostic>>(() =>
            {
                // Устаревшую задачу не считаем вовсе.
                if (ct.IsCancellationRequested) return Array.Empty<BslDiagnostic>();
                return _cache.GetLintDiagnostics(uri, doc, _loader.GetProject(uri));
            }, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }
        catch (Exception ex)
        {
            // Фоновый линтер не должен ронять сервер.
            LspLog.Write("DiagnosticsHandler", $"линтер: {ex.GetType().Name}: {ex.Message}");
            return;
        }

        if (ct.IsCancellationRequested || !_settings.Lint) return;

        // Пока линтер считал, документ мог измениться или закрыться.
        var current = _store.Get(uri);
        if (current is null || current.Version != version || current.Ast is null) return;

        var provider = _cache.GetOrCreate(uri, current, _loader.GetProject(uri));
        var diagnostics = new List<BslDiagnostic>(MergeDiagnostics(current, provider));
        var parseErrorLines = current.ParseErrors.Select(e => e.Line).ToHashSet();
        foreach (var d in lint)
            if (!parseErrorLines.Contains(d.Span.Line)) diagnostics.Add(d);

        Publish(uri, diagnostics);
    }

    private void Publish(Uri uri, IReadOnlyList<BslDiagnostic> diagnostics)
    {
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
                Code = d.Code is null ? (DiagnosticCode?)null : new DiagnosticCode(d.Code),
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
        _settings.LintChanged -= OnLintChanged;
        _loader.ProjectReloaded -= OnProjectReloaded;
        foreach (var cts in _pending.Values) { cts.Cancel(); cts.Dispose(); }
        _pending.Clear();
        foreach (var cts in _lintPending.Values) cts.Cancel();
        _lintPending.Clear();
    }
}
