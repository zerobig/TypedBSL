using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>
/// «Переименовать символ» (F2). Валидация имени и поиск вхождений — в
/// компиляторе (<see cref="TypeInfoProvider.GetRenameAtPosition"/>), здесь —
/// сборка <see cref="WorkspaceEdit"/>: свой модуль из локального индекса,
/// остальные модули — из <see cref="ProjectNavigationIndex"/> (для функций,
/// Records и их членов). Недопустимое имя → <c>null</c> (правка не применяется).
/// </summary>
public sealed class RenameHandler : RenameHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;
    private readonly ProjectNavigation _navigation;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public RenameHandler(
        DocumentStore store, AnalysisCache cache, ProjectLoader loader, ProjectNavigation navigation)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
        _navigation = navigation;
    }

    public override Task<WorkspaceEdit?> Handle(RenameParams request, CancellationToken token)
    {
        try
        {
            return Task.FromResult(HandleCore(request));
        }
        catch
        {
            return Task.FromResult<WorkspaceEdit?>(null);
        }
    }

    private WorkspaceEdit? HandleCore(RenameParams request)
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

        var plan = provider.GetRenameAtPosition(
            doc.Ast, request.Position.Line + 1, request.Position.Character, request.NewName);
        if (!plan.IsValid || plan.Symbol is not { } target) return null;

        var newName = request.NewName;
        var edits = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
        {
            [request.TextDocument.Uri] = plan.Occurrences
                .Select(o => new TextEdit { Range = LspNavigation.ToRange(o.Span), NewText = newName })
                .ToList(),
        };

        if (project is not null && IsCrossModule(target.Kind))
        {
            var index = _navigation.Get(project);
            var foreign = index.OccurrencesOf(target, includeDeclaration: true)
                .Where(x => !string.Equals(
                    x.Module.Uri.LocalPath, uri.LocalPath, StringComparison.OrdinalIgnoreCase))
                .GroupBy(x => x.Module.DocumentUri);

            foreach (var group in foreign)
            {
                edits[group.Key] = group
                    .Select(x => new TextEdit
                    {
                        Range = LspNavigation.ToRange(x.Occurrence.Span),
                        NewText = newName,
                    })
                    .ToList();
            }
        }

        return new WorkspaceEdit { Changes = edits };
    }

    private static bool IsCrossModule(NavigationKind kind)
        => kind is NavigationKind.Function or NavigationKind.Record or NavigationKind.Alias
            or NavigationKind.RecordField or NavigationKind.RecordMethod;

    protected override RenameRegistrationOptions CreateRegistrationOptions(
        RenameCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector, PrepareProvider = true };
}
