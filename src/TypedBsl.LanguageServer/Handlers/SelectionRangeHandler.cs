using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Query;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer;

/// <summary>
/// «Расширить/сузить выделение» (Shift+Alt+→/←): цепочка диапазонов по AST —
/// выражение → аргумент → вызов → оператор → блок → функция → модуль.
/// </summary>
public sealed class SelectionRangeHandler : SelectionRangeHandlerBase
{
    private readonly DocumentStore _store;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public SelectionRangeHandler(DocumentStore store) => _store = store;

    public override Task<Container<SelectionRange>?> Handle(
        SelectionRangeParams request, CancellationToken token)
    {
        try
        {
            var uri = request.TextDocument.Uri.ToUri();
            var doc = _store.Get(uri);
            if (doc?.Ast is null) return Task.FromResult<Container<SelectionRange>?>(null);

            var result = new List<SelectionRange>();
            foreach (var position in request.Positions)
            {
                var info = SelectionRanges.Compute(doc.Ast, position.Line + 1, position.Character);
                result.Add(info is null
                    ? new SelectionRange { Range = new Range(position, position) }
                    : ToLsp(info));
            }
            return Task.FromResult<Container<SelectionRange>?>(new Container<SelectionRange>(result));
        }
        catch
        {
            return Task.FromResult<Container<SelectionRange>?>(null);
        }
    }

    private static SelectionRange ToLsp(SelectionRangeInfo info) => new()
    {
        Range = LspNavigation.ToRange(info.Span),
        // Parent в модели OmniSharp объявлен non-nullable, но в LSP он
        // опционален: у самого внешнего диапазона родителя нет.
        Parent = info.Parent is null ? null! : ToLsp(info.Parent),
    };

    protected override SelectionRangeRegistrationOptions CreateRegistrationOptions(
        SelectionRangeCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector };
}
