using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Analysis;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Hover: тип выражения под cursor. Позиция от клиента — 0-based line/col,
/// наш Span — 1-based line, 0-based col. Конвертация на входе.
/// </summary>
public sealed class HoverHandler : HoverHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public HoverHandler(DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    public override Task<Hover?> Handle(HoverParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToUri();
        var doc = _store.Get(uri);
        if (doc?.Ast is null) return Task.FromResult<Hover?>(null);
        if (DocumentStore.IsInCommentOrString(doc.Source,
            request.Position.Line, request.Position.Character))
            return Task.FromResult<Hover?>(null);

        var provider = _cache.GetOrCreate(uri, doc, _loader.GetProject(uri));
        if (provider is null) return Task.FromResult<Hover?>(null);

        var line = request.Position.Line + 1;
        var col = request.Position.Character;

        // Диапазон имени под курсором — чтобы VS Code подчеркнул слово,
        // к которому относится подсказка (как в C#/TS).
        var index = provider.GetNavigationIndex(doc.Ast);
        var occurrence = index.FindAt(line, col) ?? (col > 0 ? index.FindAt(line, col - 1) : null);
        Range? range = occurrence is null ? null : LspNavigation.ToRange(occurrence.Span);

        // Приоритет: сигнатура (для CallExpr) > тип.
        var signature = provider.GetSignatureAtPosition(line, col);
        if (signature is not null)
        {
            return Task.FromResult<Hover?>(new Hover
            {
                Contents = new MarkedStringsOrMarkupContent(new MarkupContent
                {
                    Kind = MarkupKind.Markdown,
                    Value = $"```typedbsl\n{signature}\n```",
                }),
                Range = range,
            });
        }

        var type = provider.GetTypeAtPosition(line, col);
        if (type is null) return Task.FromResult<Hover?>(null);

        // Русский текст типа (Число/Строка, Массив<...>, Расширить<...>), как в
        // исходнике и как в подсказке сигнатуры, а не `Type.ToString`: тот для
        // примитивов даёт английское `Number`/`String` и дублирует поля
        // производного Record'а, которые уже есть в его имени. Record'ы
        // текущего модуля — без префикса модуля (`FormatType`).
        return Task.FromResult<Hover?>(new Hover
        {
            Contents = new MarkedStringsOrMarkupContent(new MarkupContent
            {
                Kind = MarkupKind.Markdown,
                Value = $"```typedbsl\n{provider.FormatType(type)}\n```",
            }),
            Range = range,
        });
    }

    protected override HoverRegistrationOptions CreateRegistrationOptions(
        HoverCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector };
}
