using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Query;
using LspSignatureHelp = OmniSharp.Extensions.LanguageServer.Protocol.Models.SignatureHelp;
using LspSignatureInformation = OmniSharp.Extensions.LanguageServer.Protocol.Models.SignatureInformation;
using LspParameterInformation = OmniSharp.Extensions.LanguageServer.Protocol.Models.ParameterInformation;

namespace TypedBsl.LanguageServer;

public sealed class SignatureHelpHandler : SignatureHelpHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public SignatureHelpHandler(
        DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    public override Task<LspSignatureHelp?> Handle(
        SignatureHelpParams request, CancellationToken token)
    {
        try
        {
            return Task.FromResult(HandleCore(request, token));
        }
        catch
        {
            return Task.FromResult<LspSignatureHelp?>(null);
        }
    }

    private LspSignatureHelp? HandleCore(
        SignatureHelpParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToUri();
        var doc = _store.Get(uri);
        if (doc?.Ast is null) return null;
        if (DocumentStore.IsInCommentOrString(doc.Source,
            request.Position.Line, request.Position.Character))
            return null;

        var line = request.Position.Line + 1;
        var col = request.Position.Character;

        var project = _loader.GetProject(uri);
        var provider = _cache.GetOrCreate(uri, doc, project);
        if (provider is null) return null;

        // Незакрытая скобка вызова (`Схема.Метод(|`) здесь не требует особого
        // пути: DocumentStore разбирает документ с восстановлением скобок
        // (ParenRecovery), поэтому вызов есть в AST — как и в любом другом
        // обработчике.
        var data = provider.GetSignatureHelpAtPosition(line, col);
        return data is null ? null : ToLsp(data);
    }

    private static LspSignatureHelp ToLsp(SignatureHelpData d)
    {
        // P2-7h: у перегруженной платформенной сигнатуры (`Дата`, `ОткрытьФорму`,
        // ...) отдаём все варианты — клиент показывает список, активный выбирается
        // по номеру аргумента (`ActiveSignature`).
        var all = d.Overloads is { Count: > 0 } ? d.Overloads : new[] { d };
        var signatures = all.Select(ToSignatureInformation).ToList();

        return new LspSignatureHelp
        {
            Signatures = new Container<LspSignatureInformation>(signatures),
            ActiveParameter = d.ActiveParameter,
            ActiveSignature = d.Overloads is { Count: > 0 } ? d.ActiveSignature : 0,
        };
    }

    private static LspSignatureInformation ToSignatureInformation(SignatureHelpData d)
    {
        var ps = d.Parameters
            .Select(p =>
            {
                var doc = p.Documentation is null
                    ? null
                    : new StringOrMarkupContent(p.Documentation);

                // Range [Start, End) в Signature — подсветка активного параметра.
                if (p.Start >= 0)
                    return new LspParameterInformation { Label = (p.Start, p.End), Documentation = doc };

                var s = $"{p.Name}: {p.TypeName}";
                if (p.IsOptional)
                    s += " = " + (p.Default ?? "Неопределено");
                return new LspParameterInformation { Label = s, Documentation = doc };
            })
            .ToList();

        return new LspSignatureInformation
        {
            Label = d.Signature,
            Documentation = d.Documentation is null
                ? null
                : new StringOrMarkupContent(new MarkupContent
                {
                    Kind = MarkupKind.Markdown,
                    Value = d.Documentation,
                }),
            Parameters = new Container<LspParameterInformation>(ps),
        };
    }

    protected override SignatureHelpRegistrationOptions CreateRegistrationOptions(
        SignatureHelpCapability capability, ClientCapabilities clientCapabilities)
        => new()
        {
            DocumentSelector = TbslSelector,
            TriggerCharacters = new Container<string>("(", ","),
            RetriggerCharacters = new Container<string>(","),
        };
}
