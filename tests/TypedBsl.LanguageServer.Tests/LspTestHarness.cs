using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.LanguageServer;
using TypedBsl.Compiler.Semantics.Types;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;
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
    public ProjectNavigation Navigation { get; }
    public WorkspaceState Workspace { get; }
    public TypedBslSettings Settings { get; }
    public MetadataRenames Renames { get; }
    public MetadataReferenceDiagnostics ReferenceDiagnostics { get; }
    public Uri Uri { get; } = new("file:///test.tbsl");

    /// <param name="strict">
    /// Строгий режим проверок типов. По умолчанию <c>true</c> — как в
    /// расширении VS Code (<c>typedbsl.strict</c>): несовместимость типов это
    /// Error, а не Warning. <c>false</c> — только для тестов, которым нужно
    /// поведение CLI без <c>--strict</c>.
    /// </param>
    /// <param name="knownPlatformNames">
    /// Мок известных платформенных имён: <c>(metadataRoot, root) → имена</c>
    /// (<c>metadataRoot</c> — каталог выгрузки конфигурации проекта файла).
    /// </param>
    public LspTestHarness(
        Func<string?, string, IReadOnlyCollection<string>?>? knownPlatformNames = null,
        KnownPlatformNames? knownNames = null,
        Uri? uri = null,
        bool strict = true)
    {
        Store = new DocumentStore();
        Cache = new AnalysisCache(knownPlatformNames, strict: () => strict);
        Renames = new MetadataRenames();
        Loader = new ProjectLoader(Renames);
        Loader.SetStrict(strict);
        KnownNames = knownNames ?? new KnownPlatformNames();
        Navigation = new ProjectNavigation(Store);
        Workspace = new WorkspaceState();
        Settings = new TypedBslSettings();
        // Сервер диагностик не публикует (его нет в тестах без LSP): кэш сканов
        // ссылок работает, им пользуется быстрая правка.
        ReferenceDiagnostics = new MetadataReferenceDiagnostics(Renames);
        if (uri is not null) Uri = uri;
    }

    public DocumentUri DocumentUri => DocumentUri.From(Uri);

    /// <param name="moduleName">
    /// Имя модуля для AST (как в <c>TextDocumentSyncHandler</c>: оно приходит из
    /// <c>ProjectLoader.GetModuleName</c>). Для проектных файлов его нужно
    /// задавать — иначе символы текущего модуля в навигационном индексе
    /// остаются без имени модуля и не совпадают с cross-module вхождениями.
    /// </param>
    public DocumentStore.Entry Open(string source, int version = 1, string? moduleName = null)
    {
        var entry = Store.Set(Uri, version, source, moduleName);
        Cache.Invalidate(Uri);
        return entry;
    }

    /// <summary>Открыть документ с другим URI (проектные тесты с несколькими модулями).</summary>
    public DocumentStore.Entry OpenAt(Uri uri, string source, int version = 1, string? moduleName = null)
    {
        var entry = Store.Set(uri, version, source, moduleName);
        Cache.Invalidate(uri);
        return entry;
    }

    // ───────────── handlers (fresh, без кэша handler'а) ─────────────

    public HoverHandler Hover => new(Store, Cache, Loader);
    public CompletionHandler Completion => new(Store, Cache, Loader, KnownNames);
    public SignatureHelpHandler SignatureHelp => new(Store, Cache, Loader);
    public FoldingRangeHandler Folding => new(Store);
    public SemanticTokensHandler SemanticTokens => new(Store, Cache, Loader);

    // Навигация.
    public DefinitionHandler Definition => new(Store, Cache, Loader);
    public DeclarationHandler Declaration => new(Store, Cache, Loader);
    public TypeDefinitionHandler TypeDefinition => new(Store, Cache, Loader);
    public ReferencesHandler References => new(Store, Cache, Loader, Navigation);
    public DocumentHighlightHandler DocumentHighlight => new(Store, Cache, Loader);
    public DocumentSymbolHandler DocumentSymbols => new(Store);
    public RenameHandler Rename => new(Store, Cache, Loader, Navigation);
    public PrepareRenameHandler PrepareRename => new(Store, Cache, Loader);
    public CallHierarchyHandler CallHierarchy => new(Store, Cache, Loader, Navigation);
    public SelectionRangeHandler SelectionRanges => new(Store);
    public InlayHintsHandler InlayHints => new(Store, Cache, Loader, Settings);
    public CodeLensHandler CodeLens => new(Store, Cache, Loader);
    public CodeActionsHandler CodeActions => new(Store, Cache, Loader, ReferenceDiagnostics, Renames);
    public WorkspaceSymbolsHandler WorkspaceSymbols => new(Loader, Workspace);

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

    // ───────────── навигация ─────────────

    public async Task<LocationOrLocationLinks?> DefinitionAtAsync(int lspLine, int lspCol)
        => await Definition.Handle(new DefinitionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
        }, CancellationToken.None);

    public async Task<LocationOrLocationLinks?> DeclarationAtAsync(int lspLine, int lspCol)
        => await Declaration.Handle(new DeclarationParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
        }, CancellationToken.None);

    public async Task<LocationOrLocationLinks?> TypeDefinitionAtAsync(int lspLine, int lspCol)
        => await TypeDefinition.Handle(new TypeDefinitionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
        }, CancellationToken.None);

    public async Task<LocationContainer?> ReferencesAtAsync(
        int lspLine, int lspCol, bool includeDeclaration = true)
        => await References.Handle(new ReferenceParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
            Context = new ReferenceContext { IncludeDeclaration = includeDeclaration },
        }, CancellationToken.None);

    public async Task<DocumentHighlightContainer?> HighlightsAtAsync(int lspLine, int lspCol)
        => await DocumentHighlight.Handle(new DocumentHighlightParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
        }, CancellationToken.None);

    public async Task<SymbolInformationOrDocumentSymbolContainer?> DocumentSymbolsAsync()
        => await DocumentSymbols.Handle(new DocumentSymbolParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
        }, CancellationToken.None);

    public async Task<WorkspaceEdit?> RenameAtAsync(int lspLine, int lspCol, string newName)
        => await Rename.Handle(new RenameParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
            NewName = newName,
        }, CancellationToken.None);

    public async Task<RangeOrPlaceholderRange?> PrepareRenameAtAsync(int lspLine, int lspCol)
        => await PrepareRename.Handle(new PrepareRenameParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
        }, CancellationToken.None);

    public async Task<Container<CallHierarchyItem>?> CallHierarchyAtAsync(int lspLine, int lspCol)
        => await CallHierarchy.Handle(new CallHierarchyPrepareParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Position = new Position(lspLine, lspCol),
        }, CancellationToken.None);

    public async Task<Container<CallHierarchyIncomingCall>?> IncomingCallsAsync(CallHierarchyItem item)
        => await CallHierarchy.Handle(new CallHierarchyIncomingCallsParams { Item = item },
            CancellationToken.None);

    public async Task<Container<CallHierarchyOutgoingCall>?> OutgoingCallsAsync(CallHierarchyItem item)
        => await CallHierarchy.Handle(new CallHierarchyOutgoingCallsParams { Item = item },
            CancellationToken.None);

    public async Task<Container<SelectionRange>?> SelectionRangesAtAsync(int lspLine, int lspCol)
        => await SelectionRanges.Handle(new SelectionRangeParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Positions = new Container<Position>(new Position(lspLine, lspCol)),
        }, CancellationToken.None);

    public async Task<InlayHintContainer?> InlayHintsAsync()
        => await InlayHints.Handle(new InlayHintParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
        }, CancellationToken.None);

    /// <summary>Quick fix'ы в точке (курсор без выделения).</summary>
    public Task<IReadOnlyList<CodeAction>> CodeActionsAtAsync(int lspLine, int lspCol)
        => CodeActionsInRangeAsync(
            new LspRange(new Position(lspLine, lspCol), new Position(lspLine, lspCol)));

    /// <summary>Quick fix'ы для выделенного диапазона (0-based, LSP).</summary>
    public async Task<IReadOnlyList<CodeAction>> CodeActionsInRangeAsync(LspRange range)
    {
        var result = await CodeActions.Handle(new CodeActionParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri },
            Range = range,
            Context = new CodeActionContext(),
        }, CancellationToken.None);
        if (result is null) return Array.Empty<CodeAction>();
        return result
            .Select(c => c.CodeAction)
            .Where(a => a is not null)
            .Select(a => a!)
            .ToList();
    }

    /// <param name="uri">
    /// Документ, для которого запрашиваются CodeLens; по умолчанию — <see cref="Uri"/>
    /// (проектные тесты передают URI файла в каталоге манифеста).
    /// </param>
    public async Task<CodeLensContainer?> CodeLensAsync(Uri? uri = null)
        => await CodeLens.Handle(new CodeLensParams
        {
            TextDocument = new TextDocumentIdentifier { Uri = DocumentUri.From(uri ?? Uri) },
        }, CancellationToken.None);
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
