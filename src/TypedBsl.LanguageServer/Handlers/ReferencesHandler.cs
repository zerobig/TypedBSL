using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>
/// «Найти все использования» (Shift+F12): сначала вхождения в текущем модуле,
/// затем — через границу модуля по <see cref="ProjectNavigationIndex"/> для
/// функций, Records и их членов (локальные переменные/параметры видны только
/// в своём модуле). <c>includeDeclaration</c> — включать ли само объявление.
/// </summary>
public sealed class ReferencesHandler : ReferencesHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;
    private readonly ProjectNavigation _navigation;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public ReferencesHandler(
        DocumentStore store, AnalysisCache cache, ProjectLoader loader, ProjectNavigation navigation)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
        _navigation = navigation;
    }

    public override Task<LocationContainer?> Handle(
        ReferenceParams request, CancellationToken token)
    {
        try
        {
            return Task.FromResult(HandleCore(request));
        }
        catch
        {
            return Task.FromResult<LocationContainer?>(null);
        }
    }

    private LocationContainer? HandleCore(ReferenceParams request)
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

        var line = request.Position.Line + 1;
        var col = request.Position.Character;
        var includeDeclaration = request.Context?.IncludeDeclaration ?? true;

        var locations = new List<Location>();
        foreach (var occurrence in provider.GetReferencesAtPosition(
            doc.Ast, line, col, includeDeclaration))
        {
            locations.Add(new Location
            {
                Uri = request.TextDocument.Uri,
                Range = LspNavigation.ToRange(occurrence.Span),
            });
        }

        var target = provider.GetDefinitionAtPosition(doc.Ast, line, col);
        if (target is not null && project is not null && IsCrossModule(target.Kind))
        {
            var index = _navigation.Get(project);
            foreach (var (module, occurrence) in index.OccurrencesOf(target, includeDeclaration))
            {
                if (string.Equals(module.Uri.LocalPath, uri.LocalPath, StringComparison.OrdinalIgnoreCase))
                    continue;   // свой модуль уже добавлен
                locations.Add(new Location
                {
                    Uri = module.DocumentUri,
                    Range = LspNavigation.ToRange(occurrence.Span),
                });
            }
        }

        return locations.Count == 0 ? null : new LocationContainer(locations);
    }

    /// <summary>Символы, видимые из других модулей проекта (импортов в языке нет,
    /// но функции/Records/их члены доступны через <c>Модуль.Имя</c>).</summary>
    private static bool IsCrossModule(NavigationKind kind)
        => kind is NavigationKind.Function or NavigationKind.Record or NavigationKind.Alias
            or NavigationKind.RecordField or NavigationKind.RecordMethod;

    protected override ReferenceRegistrationOptions CreateRegistrationOptions(
        ReferenceCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector };
}
