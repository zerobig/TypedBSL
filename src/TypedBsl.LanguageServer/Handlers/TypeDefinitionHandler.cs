using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace TypedBsl.LanguageServer;

/// <summary>
/// «Перейти к определению типа»: переменная/выражение → <c>Рекорд X</c> её типа
/// (у union — все Record-альтернативы, у контейнеров — тип элемента), имя
/// Record'а в аннотации — сам Record. Платформенные типы определения не имеют.
/// </summary>
public sealed class TypeDefinitionHandler : TypeDefinitionHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public TypeDefinitionHandler(DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    public override Task<LocationOrLocationLinks?> Handle(
        TypeDefinitionParams request, CancellationToken token)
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

    private LocationOrLocationLinks? HandleCore(TypeDefinitionParams request)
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

        var symbols = provider.GetTypeDefinitionAtPosition(
            doc.Ast, request.Position.Line + 1, request.Position.Character);

        var locations = new List<LocationOrLocationLink>();
        foreach (var symbol in symbols)
        {
            if (LspNavigation.ToLocation(symbol, request.TextDocument.Uri, project, doc.Ast.ModuleName)
                is { } location)
            {
                locations.Add(location);
            }
        }

        return locations.Count == 0 ? null : new LocationOrLocationLinks(locations);
    }

    protected override TypeDefinitionRegistrationOptions CreateRegistrationOptions(
        TypeDefinitionCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector };
}
