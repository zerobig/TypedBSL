using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Подготовка переименования (F2): возвращает диапазон и текущее имя символа
/// под курсором, чтобы VS Code показал поле ввода. <c>null</c> — здесь
/// переименование невозможно (имя модуля, литерал, платформенный член).
/// </summary>
public sealed class PrepareRenameHandler : PrepareRenameHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public PrepareRenameHandler(
        DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    public override Task<RangeOrPlaceholderRange?> Handle(
        PrepareRenameParams request, CancellationToken token)
    {
        try
        {
            return Task.FromResult(HandleCore(request));
        }
        catch
        {
            return Task.FromResult<RangeOrPlaceholderRange?>(null);
        }
    }

    private RangeOrPlaceholderRange? HandleCore(PrepareRenameParams request)
    {
        var uri = request.TextDocument.Uri.ToUri();
        var doc = _store.Get(uri);
        if (doc?.Ast is null) return null;
        if (DocumentStore.IsInCommentOrString(doc.Source,
            request.Position.Line, request.Position.Character))
        {
            return null;
        }

        var provider = _cache.GetOrCreate(uri, doc, _loader.GetProject(uri));
        if (provider is null) return null;

        var line = request.Position.Line + 1;
        var col = request.Position.Character;
        var index = provider.GetNavigationIndex(doc.Ast);
        var occurrence = index.FindAt(line, col) ?? (col > 0 ? index.FindAt(line, col - 1) : null);
        if (occurrence is null) return null;
        if (occurrence.Target.Kind == NavigationKind.Module) return null;

        return new RangeOrPlaceholderRange(new PlaceholderRange
        {
            Range = LspNavigation.ToRange(occurrence.Span),
            Placeholder = occurrence.Target.Name,
        });
    }

    protected override RenameRegistrationOptions CreateRegistrationOptions(
        RenameCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector, PrepareProvider = true };
}
