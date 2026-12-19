using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.LanguageServer;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Харнесс для LSP-тестов без реального сервера: DocumentStore + AnalysisCache
/// + ProjectLoader. Handlers вызываются как обычные методы (OmniSharp не
/// требует запущенного сервера для <c>Handle</c>).
///
/// <paramref name="knownPlatformNames"/> — мок для P2-11a
/// (Справочники → [...], Документы → [...]). null — без root completion.
/// </summary>
public sealed class LspTestHarness
{
    public DocumentStore Store { get; }
    public AnalysisCache Cache { get; }
    public ProjectLoader Loader { get; }
    public KnownPlatformNames KnownNames { get; }
    public Uri Uri { get; } = new("file:///test.tbsl");

    public LspTestHarness(
        Func<string, IReadOnlyCollection<string>?>? knownPlatformNames = null,
        KnownPlatformNames? knownNames = null)
    {
        Store = new DocumentStore();
        Cache = new AnalysisCache(knownPlatformNames);
        Loader = new ProjectLoader();
        KnownNames = knownNames ?? new KnownPlatformNames();
    }

    public DocumentUri DocumentUri => DocumentUri.From(Uri);

    public DocumentStore.Entry Open(string source, int version = 1)
    {
        var entry = Store.Set(Uri, version, source, moduleName: null);
        Cache.Invalidate(Uri);
        return entry;
    }

    // ───────────── handlers (fresh, без кэша handler'а) ─────────────

    public HoverHandler Hover => new(Store, Cache, Loader);
    public CompletionHandler Completion => new(Store, Cache, Loader, KnownNames);
    public SignatureHelpHandler SignatureHelp => new(Store, Cache, Loader);
    public FoldingRangeHandler Folding => new(Store);
    public SemanticTokensHandler SemanticTokens => new(Store, Cache, Loader);

    // ───────────── convenience ─────────────

    public async Task<Hover?> HoverAtAsync(int lspLine, int lspCol)
    {
        var p = new HoverParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
        };
        return await Hover.Handle(p, CancellationToken.None);
    }

    public async Task<CompletionList> CompletionAtAsync(int lspLine, int lspCol)
    {
        var p = new CompletionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
        };
        return await Completion.Handle(p, CancellationToken.None);
    }

    public async Task<SignatureHelp?> SignatureHelpAtAsync(int lspLine, int lspCol)
    {
        var p = new SignatureHelpParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
        };
        return await SignatureHelp.Handle(p, CancellationToken.None);
    }

    public async Task<Container<FoldingRange>?> FoldingAsync()
    {
        var p = new FoldingRangeRequestParam
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
        };
        return await Folding.Handle(p, CancellationToken.None);
    }

    public async Task<SemanticTokens?> SemanticTokensAsync()
    {
        var p = new SemanticTokensParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
        };
        return await SemanticTokens.Handle(p, CancellationToken.None);
    }
}

/// <summary>Извлечение markdown-текста из <see cref="Hover"/>.</summary>
public static class HoverExtensions
{
    public static string? Markdown(this Hover? hover)
    {
        if (hover?.Contents is null) return null;
        return hover.Contents.MarkupContent?.Value
            ?? hover.Contents.MarkedStrings?.FirstOrDefault()?.Value;
    }
}
