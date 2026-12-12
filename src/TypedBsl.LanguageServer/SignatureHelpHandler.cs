using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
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

        // ast valid: обычный путь.
        if (doc.Ast is not null)
        {
            var provider = _cache.GetOrCreate(uri, doc, _loader.GetProject(uri));
            if (provider is null) return null;
            var data = provider.GetSignatureHelpAtPosition(line, col);
            if (data is not null) return ToLsp(data);
        }

        // ast null (incomplete): дописать `)` в cursor, parse.
        return TrySignatureHelpWithDummy(doc, request.Position, uri);
    }

    private LspSignatureHelp? TrySignatureHelpWithDummy(
        DocumentStore.Entry doc, Position pos, Uri uri)
    {
        try
        {
            var offset = OffsetOf(doc.Source, pos.Line, pos.Character);
            if (offset > doc.Source.Length) offset = doc.Source.Length;

            var patched = doc.Source[..offset] + ")" + doc.Source[offset..];
            var parse = new BslParserService().Parse(patched);
            if (!parse.Success) return null;

            var module = new AstBuilder().Build(parse.Tree);
            var name = _loader.GetModuleName(uri);
            if (!string.IsNullOrEmpty(name))
                module = module with { ModuleName = name };

            var provider = new TypeInfoProvider(module, project: _loader.GetProject(uri));
            var data = provider.GetSignatureHelpAtPosition(pos.Line + 1, pos.Character);
            return data is null ? null : ToLsp(data);
        }
        catch
        {
            return null;
        }
    }

    private static int OffsetOf(string source, int lspLine, int lspCol)
    {
        var offset = 0;
        var curLine = 0;
        foreach (var ch in source)
        {
            if (curLine == lspLine) break;
            if (ch == '\n') curLine++;
            offset++;
        }
        return offset + lspCol;
    }

    private static LspSignatureHelp ToLsp(SignatureHelpData d)
    {
        var ps = d.Parameters
            .Select(p =>
            {
                var s = $"{p.Name}: {p.TypeName}";
                if (p.IsOptional)
                    s += " = " + (p.Default ?? "Неопределено");
                return new LspParameterInformation { Label = s };
            })
            .ToList();

        return new LspSignatureHelp
        {
            Signatures = new Container<LspSignatureInformation>(new[]
            {
                new LspSignatureInformation
                {
                    Label = d.Signature,
                    Parameters = new Container<LspParameterInformation>(ps),
                },
            }),
            ActiveParameter = d.ActiveParameter,
            ActiveSignature = 0,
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