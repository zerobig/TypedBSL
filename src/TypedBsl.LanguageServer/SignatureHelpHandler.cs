using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Query;
using LspSignatureHelp = OmniSharp.Extensions.LanguageServer.Protocol.Models.SignatureHelp;
using LspSignatureInformation = OmniSharp.Extensions.LanguageServer.Protocol.Models.SignatureInformation;
using LspParameterInformation = OmniSharp.Extensions.LanguageServer.Protocol.Models.ParameterInformation;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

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

        var data = provider.GetSignatureHelpAtPosition(line, col);
        data ??= RepairedSignature(uri, doc, project, request.Position);
        return data is null ? null : ToLsp(data);
    }

    /// <summary>
    /// Подсказка по «подремонтированному» исходнику: ANTLR на незакрытой скобке
    /// вызова (<c>Схема.Метод(|</c>, <c>Схема.Метод(Тип|</c> — обычный набор
    /// аргументов) теряет вызов целиком: в AST остаётся <c>incompleteAccess</c>,
    /// и штатный путь возвращает null. Дописываем <c>)</c> в позицию курсора и
    /// разбираем заново — курсор остаётся внутри скобок, позиции не сдвигаются.
    /// </summary>
    private SignatureHelpData? RepairedSignature(
        Uri uri, DocumentStore.Entry doc, ProjectContext? project, Position position)
    {
        if (TryCloseParen(doc.Source, position.Line, position.Character) is not { } patched)
            return null;

        ModuleAst ast;
        try
        {
            var parse = new BslParserService().Parse(patched);
            ast = new AstBuilder().Build(parse.Tree);
            if (doc.Ast?.ModuleName is { Length: > 0 } moduleName)
                ast = ast with { ModuleName = moduleName };
        }
        catch
        {
            return null;
        }

        return _cache.CreateForAst(uri, doc, project, ast)
            .GetSignatureHelpAtPosition(position.Line + 1, position.Character);
    }

    /// <summary>
    /// Исходник с дописанной <c>)</c> в позицию курсора, если курсор внутри
    /// незакрытой скобки (<c>(</c> без пары). Строки и комментарии пропускаются —
    /// скобки в них не считаются. <c>null</c>, если скобки сбалансированы.
    /// </summary>
    private static string? TryCloseParen(string source, int lspLine, int lspCol)
    {
        int line = 0, col = 0, depth = 0, cursorOffset = -1;
        bool inString = false, inLineComment = false, inBlockComment = false;

        for (int i = 0; i < source.Length; i++)
        {
            if (line == lspLine && col >= lspCol) { cursorOffset = i; break; }
            char c = source[i];
            if (c == '\n')
            {
                line++; col = 0; inLineComment = false;
                continue;
            }
            col++;

            if (inBlockComment)
            {
                if (c == '/' && i > 0 && source[i - 1] == '*') inBlockComment = false;
                continue;
            }
            if (inLineComment) continue;
            if (inString)
            {
                if (c == '"')
                {
                    if (i + 1 < source.Length && source[i + 1] == '"') { i++; col++; continue; }
                    inString = false;
                }
                continue;
            }
            if (c == '"') { inString = true; continue; }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '*')
            {
                inBlockComment = true; i++; col++; continue;
            }
            if (c == '/' && i + 1 < source.Length && source[i + 1] == '/')
            {
                inLineComment = true; i++; col++; continue;
            }

            if (c == '(') depth++;
            else if (c == ')' && depth > 0) depth--;
        }

        if (depth == 0) return null;
        // Курсор в тексте: `)` дописываем в него — после уже набранных аргументов.
        if (cursorOffset < 0) cursorOffset = source.Length;
        return source.Insert(cursorOffset, ")");
    }

    private static LspSignatureHelp ToLsp(SignatureHelpData d)
    {
        var ps = d.Parameters
            .Select(p =>
            {
                // Range [Start, End) в Signature — подсветка активного параметра.
                if (p.Start >= 0)
                    return new LspParameterInformation { Label = (p.Start, p.End) };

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
