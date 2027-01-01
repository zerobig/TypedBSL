using MediatR;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server.Capabilities;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.LanguageServer;

/// <summary>Синхронизация документов (full sync). На didOpen/didChange —
/// обновить <see cref="DocumentStore"/>, инвалидировать <see cref="AnalysisCache"/>,
/// запланировать <see cref="DiagnosticsHandler"/>.
///
/// Наследуемся от <see cref="TextDocumentSyncHandlerBase"/>: он реализует
/// IDidOpen/DidChange/DidSave/DidCloseTextDocumentHandler и регистрационные
/// опции. Переопределяем только Handle-методы + CreateRegistrationOptions.
/// <c>Change</c> — свойство без override (не virtual в базовом классе,
/// см. DevSkim 0.19.x).</summary>
public sealed class TextDocumentSyncHandler : TextDocumentSyncHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly DiagnosticsHandler _diagnostics;
    private readonly ProjectLoader _loader;
    private readonly KnownPlatformNames _knownNames;
    private readonly ProjectNavigation _navigation;
    private readonly WorkspaceState _workspace;

    public TextDocumentSyncHandler(
        DocumentStore store, AnalysisCache cache, DiagnosticsHandler diagnostics,
        ProjectLoader loader, KnownPlatformNames knownNames,
        ProjectNavigation navigation, WorkspaceState workspace)
    {
        _store = store;
        _cache = cache;
        _diagnostics = diagnostics;
        _loader = loader;
        _knownNames = knownNames;
        _navigation = navigation;
        _workspace = workspace;
    }

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    /// <summary>Full sync: на каждый didChange клиент присылает весь текст.
    /// Не virtual в базовом классе — поэтому без override.</summary>
    public TextDocumentSyncKind Change { get; } = TextDocumentSyncKind.Full;

    public override Task<Unit> Handle(DidOpenTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToUri();
        var name = _loader.GetModuleName(uri);
        _store.Set(uri, request.TextDocument.Version ?? 0, request.TextDocument.Text, name);
        // Lazy scan (только при первом didOpen, если ещё не сканировали).
        EnsureKnownNames(uri, token);
        _cache.Invalidate(uri);
        // Корень проекта — для workspace/symbol (Ctrl+T) и проектного индекса.
        _workspace.NoteDocument(uri, _loader);
        _navigation.Invalidate();
        _diagnostics.Schedule(uri);
        return Unit.Task;
    }

    public override Task<Unit> Handle(DidChangeTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToUri();
        var last = request.ContentChanges.LastOrDefault();
        if (last is null) return Unit.Task;
        var name = _loader.GetModuleName(uri);
        _store.Set(uri, request.TextDocument.Version ?? 0, last.Text, name);
        // Lazy scan (только при первом didOpen, если ещё не сканировали).
        EnsureKnownNames(uri, token);
        _cache.Invalidate(uri);
        _navigation.Invalidate();
        _diagnostics.Schedule(uri);
        return Unit.Task;
    }

    public override Task<Unit> Handle(DidSaveTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToUri();
        _knownNames.UpdateFile(uri.LocalPath, token);
        _loader.Rebuild(uri);
        _cache.InvalidateAll();
        _navigation.Invalidate();
        _diagnostics.ScheduleAll();
        return Unit.Task;
    }

    public override Task<Unit> Handle(DidCloseTextDocumentParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToUri();
        _store.Remove(uri);
        _cache.Invalidate(uri);
        _navigation.Invalidate();
        return Unit.Task;
    }

    public override TextDocumentAttributes GetTextDocumentAttributes(DocumentUri uri)
        => new(uri, "typedbsl");

    protected override TextDocumentSyncRegistrationOptions CreateRegistrationOptions(
        TextSynchronizationCapability capability, ClientCapabilities clientCapabilities)
        => new()
        {
            DocumentSelector = TbslSelector,
            Change = Change,
            Save = new SaveOptions { IncludeText = false },
        };

    private string ProjectRootOf(Uri uri)
    {
        // Manifest walk-up; fallback — директория файла.
        var dir = Path.GetDirectoryName(uri.LocalPath);
        return dir ?? Path.GetTempPath();
    }

    /// <summary>
    /// Индекс известных имён для проекта файла: выгрузка конфигурации плюс
    /// вклады метаданных (<c>provides.metadata</c> проекта и пакетов, PKG-7b).
    /// Ключ индекса включает состав вкладов — проекты окна с одной выгрузкой,
    /// но разными пакетами не делят один индекс.
    /// </summary>
    private void EnsureKnownNames(Uri uri, CancellationToken token)
    {
        var sources = _loader.GetMetadataSources(uri);
        _knownNames.EnsureInitialized(sources.Key, sources.MetadataRoot, sources.Contributions, token);
    }
}
