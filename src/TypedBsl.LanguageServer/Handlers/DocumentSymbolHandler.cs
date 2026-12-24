using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Структура файла (Outline, breadcrumbs, Sticky Scroll, Ctrl+Shift+O):
/// Records (с полями и методами), функции, переменные модуля. Поля вложены в
/// Record, поэтому Structure показывает дерево.
/// </summary>
public sealed class DocumentSymbolHandler : DocumentSymbolHandlerBase
{
    private readonly DocumentStore _store;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public DocumentSymbolHandler(DocumentStore store) => _store = store;

    public override Task<SymbolInformationOrDocumentSymbolContainer?> Handle(
        DocumentSymbolParams request, CancellationToken token)
    {
        try
        {
            var uri = request.TextDocument.Uri.ToUri();
            var doc = _store.Get(uri);
            if (doc?.Ast is null)
                return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(null);

            var symbols = DocumentSymbols.Compute(doc.Ast).Select(ToLsp).ToList();
            return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(
                new SymbolInformationOrDocumentSymbolContainer(
                    symbols.Select(s => new SymbolInformationOrDocumentSymbol(s))));
        }
        catch
        {
            return Task.FromResult<SymbolInformationOrDocumentSymbolContainer?>(null);
        }
    }

    private static DocumentSymbol ToLsp(DocumentSymbolInfo info) => new()
    {
        Name = info.Name,
        Detail = info.Detail,
        Kind = info.Kind switch
        {
            DocumentSymbolKind.Function => SymbolKind.Function,
            DocumentSymbolKind.Procedure => SymbolKind.Method,
            DocumentSymbolKind.Record => SymbolKind.Struct,
            DocumentSymbolKind.Alias => SymbolKind.Struct,
            DocumentSymbolKind.Field => SymbolKind.Field,
            DocumentSymbolKind.Method => SymbolKind.Method,
            DocumentSymbolKind.Variable => SymbolKind.Variable,
            _ => SymbolKind.Object,
        },
        Range = LspNavigation.ToRange(info.Span),
        SelectionRange = LspNavigation.ToRange(info.NameSpan),
        Children = info.Children.Count == 0
            ? null
            : new Container<DocumentSymbol>(info.Children.Select(ToLsp)),
    };

    protected override DocumentSymbolRegistrationOptions CreateRegistrationOptions(
        DocumentSymbolCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector };
}
