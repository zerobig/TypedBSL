using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Подсветка вхождений символа под курсором в текущем файле (как в VS Code
/// для C#/TS): объявление и присваивания — <c>Write</c>, чтения/вызовы/типы —
/// <c>Read</c>.
/// </summary>
public sealed class DocumentHighlightHandler : DocumentHighlightHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public DocumentHighlightHandler(
        DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    public override Task<DocumentHighlightContainer?> Handle(
        DocumentHighlightParams request, CancellationToken token)
    {
        try
        {
            return Task.FromResult(HandleCore(request));
        }
        catch
        {
            return Task.FromResult<DocumentHighlightContainer?>(null);
        }
    }

    private DocumentHighlightContainer? HandleCore(DocumentHighlightParams request)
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

        var occurrences = provider.GetDocumentHighlightsAtPosition(
            doc.Ast, request.Position.Line + 1, request.Position.Character);
        if (occurrences.Count == 0) return null;

        var highlights = occurrences.Select(o => new DocumentHighlight
        {
            Range = LspNavigation.ToRange(o.Span),
            Kind = o.Role is OccurrenceRole.Declaration or OccurrenceRole.Write
                ? DocumentHighlightKind.Write
                : DocumentHighlightKind.Read,
        });
        return new DocumentHighlightContainer(highlights);
    }

    protected override DocumentHighlightRegistrationOptions CreateRegistrationOptions(
        DocumentHighlightCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector };
}
