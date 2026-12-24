using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>
/// CodeLens «N использований» над функциями и Records (как в TS/C#). Клик
/// вызывает команду расширения <c>typedbsl.showReferences</c>, которая
/// запрашивает использования у сервера и открывает врезку References.
/// Считаются использования в текущем модуле (cross-module — в «Найти все
/// использования»).
/// </summary>
public sealed class CodeLensHandler : CodeLensHandlerBase
{
    /// <summary>Команда расширения VS Code (см. vscode-extension/src/extension.ts).</summary>
    public const string ShowReferencesCommand = "typedbsl.showReferences";

    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public CodeLensHandler(DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    public override Task<CodeLensContainer?> Handle(CodeLensParams request, CancellationToken token)
    {
        try
        {
            var uri = request.TextDocument.Uri.ToUri();
            var doc = _store.Get(uri);
            if (doc?.Ast is null) return Task.FromResult<CodeLensContainer?>(null);

            var provider = _cache.GetOrCreate(uri, doc, _loader.GetProject(uri));
            if (provider is null) return Task.FromResult<CodeLensContainer?>(null);

            var index = provider.GetNavigationIndex(doc.Ast);
            var lenses = new List<CodeLens>();

            foreach (var decl in index.Declarations)
            {
                if (decl.Kind is not (NavigationKind.Function or NavigationKind.Record
                    or NavigationKind.Alias)) continue;

                var count = 0;
                foreach (var occurrence in index.Occurrences)
                {
                    if (occurrence.Role == OccurrenceRole.Declaration) continue;
                    if (occurrence.Target.SameSymbolAs(decl)) count++;
                }
                if (count == 0) continue;

                lenses.Add(new CodeLens
                {
                    Range = LspNavigation.ToRange(decl.NameSpan),
                    Command = new Command
                    {
                        Title = count == 1 ? "1 использование" : $"{count} использований",
                        Name = ShowReferencesCommand,
                        Arguments = new JArray(
                            request.TextDocument.Uri.ToString(),
                            decl.NameSpan.Line - 1,
                            decl.NameSpan.Column),
                    },
                });
            }

            return Task.FromResult<CodeLensContainer?>(new CodeLensContainer(lenses));
        }
        catch
        {
            return Task.FromResult<CodeLensContainer?>(null);
        }
    }

    /// <summary>Resolve: команда уже в initial-ответе.</summary>
    public override Task<CodeLens> Handle(CodeLens request, CancellationToken cancellationToken)
        => Task.FromResult(request);

    protected override CodeLensRegistrationOptions CreateRegistrationOptions(
        CodeLensCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector, ResolveProvider = false };
}
