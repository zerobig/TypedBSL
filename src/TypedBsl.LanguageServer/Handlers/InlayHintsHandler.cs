using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using CompilerInlayHintKind = TypedBsl.Compiler.Semantics.Query.InlayHintKind;
using LspInlayHintKind = OmniSharp.Extensions.LanguageServer.Protocol.Models.InlayHintKind;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Inlay hints: имена полей в позиционных вызовах конструктора Record'а
/// (<c>Новый Точка(1, 2)</c> → <c>X: 1, Y: 2</c>) и — по настройке
/// <see cref="TypedBslSettings.InlayHintsVariableTypes"/> — выведенный тип
/// неявных переменных (<c>X = 5</c> → <c>X: Число</c>; по умолчанию выключено:
/// длинные generic-типы загромождают код). Включаются настройкой VS Code
/// <c>editor.inlayHints.enabled</c> (<c>typedbsl.inlayHints.variableTypes</c> —
/// только типы переменных).
/// </summary>
public sealed class InlayHintsHandler : InlayHintsHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;
    private readonly TypedBslSettings _settings;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public InlayHintsHandler(
        DocumentStore store, AnalysisCache cache, ProjectLoader loader, TypedBslSettings settings)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
        _settings = settings;
    }

    public override Task<InlayHintContainer?> Handle(InlayHintParams request, CancellationToken token)
    {
        try
        {
            var uri = request.TextDocument.Uri.ToUri();
            var doc = _store.Get(uri);
            if (doc?.Ast is null) return Task.FromResult<InlayHintContainer?>(null);

            var provider = _cache.GetOrCreate(uri, doc, _loader.GetProject(uri));
            if (provider is null) return Task.FromResult<InlayHintContainer?>(null);

            var hints = provider.GetInlayHints(doc.Ast, _settings.InlayHintsVariableTypes)
                .Select(h => new InlayHint
            {
                Position = new Position(h.Line - 1, h.Column),
                Label = new StringOrInlayHintLabelParts(h.Label),
                Kind = h.Kind == CompilerInlayHintKind.Type
                    ? LspInlayHintKind.Type
                    : LspInlayHintKind.Parameter,
                PaddingLeft = h.Kind == CompilerInlayHintKind.Parameter,
            });

            return Task.FromResult<InlayHintContainer?>(new InlayHintContainer(hints));
        }
        catch
        {
            return Task.FromResult<InlayHintContainer?>(null);
        }
    }

    /// <summary>Resolve: подсказки отдаются целиком в initial-ответе.</summary>
    public override Task<InlayHint> Handle(InlayHint request, CancellationToken cancellationToken)
        => Task.FromResult(request);

    protected override InlayHintRegistrationOptions CreateRegistrationOptions(
        InlayHintClientCapabilities capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector, ResolveProvider = false };
}
