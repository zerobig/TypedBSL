using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Query;
using TypedBsl.Testing;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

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

    /// <summary>
    /// Команда расширения VS Code: запуск кейса/набора тестов из CodeLens
    /// (см. <c>vscode-extension/src/extension.ts</c>). Аргументы —
    /// <c>(uri, manifest, suite, case)</c>; <c>case = null</c> — весь набор.
    /// </summary>
    public const string RunTestCommand = "typedbsl.runTest";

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

            lenses.AddRange(TestLenses(request.TextDocument.Uri, doc.Ast, uri));

            return Task.FromResult<CodeLensContainer?>(new CodeLensContainer(lenses));
        }
        catch
        {
            return Task.FromResult<CodeLensContainer?>(null);
        }
    }

    /// <summary>
    /// CodeLens тестового модуля (<c>Тесты&lt;...&gt;</c>): «▷ Запустить набор» над
    /// <c>Тесты.Набор(…)</c> и «▷ Запустить кейс» над <c>Тесты.Кейс(…)</c>. Клик
    /// вызывает команду расширения <c>typedbsl.runTest</c> — тот же прогон, что из
    /// Test Explorer (<c>typedbsl/tests/run</c>). Модуль без манифеста проекта
    /// линз не получает: прогон идёт по проекту.
    /// </summary>
    private IEnumerable<CodeLens> TestLenses(DocumentUri documentUri, ModuleAst ast, Uri uri)
    {
        var project = _loader.GetProject(uri);
        if (project is null) yield break;
        var moduleName = _loader.GetModuleName(uri);
        if (!TestDiscovery.IsSuiteModule(moduleName)) yield break;

        var manifest = Path.GetFullPath(Path.Combine(project.ManifestDirectory, "typedbsl.json"));
        // AST — из открытого документа: в проекте он мог устареть до didSave.
        var module = new ModuleInfo(moduleName!, uri.LocalPath, ModuleKind.ServerCommon, ast);
        foreach (var suite in TestDiscovery.FindSuites(module))
        {
            yield return TestLens(documentUri, manifest, suite.Span, "▷ Запустить набор", suite.Suite, null);
            foreach (var testCase in suite.Cases)
            {
                yield return TestLens(
                    documentUri, manifest, testCase.Span, "▷ Запустить кейс", suite.Suite, testCase.Case);
            }
        }
    }

    private static CodeLens TestLens(
        DocumentUri documentUri, string manifest, SourceSpan span,
        string title, string suite, string? testCase)
    {
        // Range — точка в начале вызова: CodeLens рассчитан на одну строку,
        // а вызов Тесты.Кейс(…, () => …) занимает несколько.
        var position = LspNavigation.ToPosition(span);
        return new CodeLens
        {
            Range = new Range(position, position),
            Command = new Command
            {
                Title = title,
                Name = RunTestCommand,
                Arguments = new JArray(
                    documentUri.ToString(),
                    manifest,
                    suite,
                    testCase is null ? JValue.CreateNull() : new JValue(testCase)),
            },
        };
    }

    /// <summary>Resolve: команда уже в initial-ответе.</summary>
    public override Task<CodeLens> Handle(CodeLens request, CancellationToken cancellationToken)
        => Task.FromResult(request);

    protected override CodeLensRegistrationOptions CreateRegistrationOptions(
        CodeLensCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector, ResolveProvider = false };
}
