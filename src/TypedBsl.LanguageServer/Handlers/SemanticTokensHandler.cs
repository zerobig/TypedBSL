using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Semantic tokens (P5-5): контекстно-зависимая подсветка — имена типов
/// (<c>Запрос</c>, <c>СправочникСсылка.X</c>) отличаются от имён переменных,
/// чего статический tmLanguage дать не может.
/// </summary>
public sealed class SemanticTokensHandler : SemanticTokensHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    private static readonly Container<SemanticTokenType> TokenTypes = new(
        SemanticTokenType.Variable,
        SemanticTokenType.Parameter,
        SemanticTokenType.Function,
        SemanticTokenType.Struct,
        SemanticTokenType.Type,
        SemanticTokenType.Property);

    private static readonly Container<SemanticTokenModifier> TokenModifiers = new();

    public SemanticTokensHandler(DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    protected override SemanticTokensRegistrationOptions CreateRegistrationOptions(
        SemanticTokensCapability capability, ClientCapabilities clientCapabilities)
        => new()
        {
            DocumentSelector = TbslSelector,
            Legend = new SemanticTokensLegend
            {
                TokenTypes = TokenTypes,
                TokenModifiers = TokenModifiers,
            },
            Full = new SemanticTokensCapabilityRequestFull { Delta = false },
        };

    protected override Task<SemanticTokensDocument> GetSemanticTokensDocument(
        ITextDocumentIdentifierParams @params, CancellationToken cancellationToken)
        => Task.FromResult(new SemanticTokensDocument(new SemanticTokensLegend
        {
            TokenTypes = TokenTypes,
            TokenModifiers = TokenModifiers,
        }));

    protected override Task Tokenize(
        SemanticTokensBuilder builder, ITextDocumentIdentifierParams identifier, CancellationToken cancellationToken)
    {
        var uri = identifier.TextDocument.Uri.ToUri();
        var doc = _store.Get(uri);
        if (doc?.Ast is null) return Task.CompletedTask;

        var provider = _cache.GetOrCreate(uri, doc, _loader.GetProject(uri));
        if (provider is null) return Task.CompletedTask;

        foreach (var t in provider.GetSemanticTokens())
            builder.Push(t.Line, t.StartChar, t.Length, (SemanticTokenType?)ToType(t.TokenType));

        return Task.CompletedTask;
    }

    private static SemanticTokenType ToType(string type) => type switch
    {
        TypedBsl.Compiler.Semantics.Query.SemanticTokens.Variable => SemanticTokenType.Variable,
        TypedBsl.Compiler.Semantics.Query.SemanticTokens.Parameter => SemanticTokenType.Parameter,
        TypedBsl.Compiler.Semantics.Query.SemanticTokens.Function => SemanticTokenType.Function,
        TypedBsl.Compiler.Semantics.Query.SemanticTokens.Struct => SemanticTokenType.Struct,
        TypedBsl.Compiler.Semantics.Query.SemanticTokens.Type => SemanticTokenType.Type,
        TypedBsl.Compiler.Semantics.Query.SemanticTokens.Property => SemanticTokenType.Property,
        _ => SemanticTokenType.Variable,
    };
}
