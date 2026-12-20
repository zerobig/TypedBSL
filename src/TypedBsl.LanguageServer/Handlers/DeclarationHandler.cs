using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace TypedBsl.LanguageServer;

/// <summary>
/// «Перейти к объявлению». В TypedBSL объявление и определение — одно и то же
/// (прототипов/заголовков нет), поэтому ответ совпадает с
/// <see cref="DefinitionHandler"/>.
/// </summary>
public sealed class DeclarationHandler : DeclarationHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public DeclarationHandler(DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    public override Task<LocationOrLocationLinks?> Handle(
        DeclarationParams request, CancellationToken token)
    {
        try
        {
            return Task.FromResult(HandleCore(request));
        }
        catch
        {
            return Task.FromResult<LocationOrLocationLinks?>(null);
        }
    }

    private LocationOrLocationLinks? HandleCore(DeclarationParams request)
    {
        var uri = request.TextDocument.Uri.ToUri();
        var doc = _store.Get(uri);
        if (doc?.Ast is null) return null;
        if (DocumentStore.IsInCommentOrString(doc.Source,
            request.Position.Line, request.Position.Character))
        {
            return null;
        }

        var project = _loader.GetProject(uri);
        var provider = _cache.GetOrCreate(uri, doc, project);
        if (provider is null) return null;

        var symbol = provider.GetDefinitionAtPosition(
            doc.Ast, request.Position.Line + 1, request.Position.Character);
        var location = LspNavigation.ToLocation(
            symbol, request.TextDocument.Uri, project, doc.Ast.ModuleName);
        return location is null
            ? null
            : new LocationOrLocationLinks(new LocationOrLocationLink[] { location });
    }

    protected override DeclarationRegistrationOptions CreateRegistrationOptions(
        DeclarationCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector };
}
