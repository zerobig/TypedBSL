using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>
/// «Перейти к определению» (F12) и Peek Definition (Alt+F12 — тот же ответ,
/// клиент показывает его во врезке). Переменная → объявление (в т.ч. первое
/// присваивание в BSL-стиле), функция → <c>Функция</c>, Record → <c>Рекорд</c>,
/// поле/метод → поле/метод Record'а, <c>Модуль.Ф</c> → файл другого модуля
/// проекта, имя типа в аннотации → объявление Record'а.
/// </summary>
public sealed class DefinitionHandler : DefinitionHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public DefinitionHandler(DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    public override Task<LocationOrLocationLinks?> Handle(
        DefinitionParams request, CancellationToken token)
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

    private LocationOrLocationLinks? HandleCore(DefinitionParams request)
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

    protected override DefinitionRegistrationOptions CreateRegistrationOptions(
        DefinitionCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector };
}
