using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Query;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer;

/// <summary>
/// «Иерархия вызовов» (Show Call Hierarchy): кто вызывает функцию/метод Record'а
/// (incoming) и кого вызывает она (outgoing). Входящие вызовы ищутся по всем
/// модулям проекта (<see cref="ProjectNavigationIndex"/>), исходящие — в теле
/// самой функции. Символ между запросами передаётся через <c>Item.Data</c>.
/// </summary>
public sealed class CallHierarchyHandler : CallHierarchyHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;
    private readonly ProjectNavigation _navigation;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public CallHierarchyHandler(
        DocumentStore store, AnalysisCache cache, ProjectLoader loader, ProjectNavigation navigation)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
        _navigation = navigation;
    }

    // ───────────── prepare ─────────────

    public override Task<Container<CallHierarchyItem>?> Handle(
        CallHierarchyPrepareParams request, CancellationToken token)
    {
        try
        {
            return Task.FromResult(Prepare(request));
        }
        catch
        {
            return Task.FromResult<Container<CallHierarchyItem>?>(null);
        }
    }

    private Container<CallHierarchyItem>? Prepare(CallHierarchyPrepareParams request)
    {
        var uri = request.TextDocument.Uri.ToUri();
        var doc = _store.Get(uri);
        if (doc?.Ast is null) return null;
        if (DocumentStore.IsInCommentOrString(doc.Source,
            request.Position.Line, request.Position.Character))
        {
            return null;
        }

        var project = _loader.GetProject(uri);
        var provider = _cache.GetOrCreate(uri, doc, project);
        if (provider is null) return null;

        var index = provider.GetNavigationIndex(doc.Ast);
        var line = request.Position.Line + 1;
        var col = request.Position.Character;
        var occurrence = index.FindAt(line, col) ?? (col > 0 ? index.FindAt(line, col - 1) : null);
        if (occurrence is null) return null;
        if (occurrence.Target.Kind is not (NavigationKind.Function or NavigationKind.RecordMethod))
            return null;

        // `Модуль.Функция` — item ведёт в файл модуля-владельца.
        var targetUri = LspNavigation.ResolveUri(
            occurrence.Target.ModuleName, request.TextDocument.Uri, project, doc.Ast.ModuleName)
            ?? request.TextDocument.Uri;

        return new Container<CallHierarchyItem>(
            new[] { ToItem(occurrence.Target, targetUri) });
    }

    // ───────────── incoming ─────────────

    public override Task<Container<CallHierarchyIncomingCall>?> Handle(
        CallHierarchyIncomingCallsParams request, CancellationToken token)
    {
        try
        {
            return Task.FromResult(Incoming(request));
        }
        catch
        {
            return Task.FromResult<Container<CallHierarchyIncomingCall>?>(null);
        }
    }

    private Container<CallHierarchyIncomingCall>? Incoming(CallHierarchyIncomingCallsParams request)
    {
        var symbol = Decode(request.Item?.Data);
        if (symbol is null) return null;

        var project = ParseProject(request.Item!.Uri);
        var modules = project is not null
            ? _navigation.Get(project).Modules
            : SingleModule(request.Item.Uri);

        var calls = new List<CallHierarchyIncomingCall>();
        foreach (var module in modules)
        {
            // Вызовы символа в этом модуле + функция-владелец каждого вызова.
            foreach (var group in module.Provider.GetIncomingCalls(module.Doc.Ast!, symbol)
                         .GroupBy(o => EnclosingFunction(module, o)))
            {
                if (group.Key is null) continue;
                calls.Add(new CallHierarchyIncomingCall
                {
                    From = ToItem(group.Key, module.DocumentUri),
                    FromRanges = new Container<Range>(
                        group.Select(o => LspNavigation.ToRange(o.CallSpan ?? o.Span))),
                });
            }
        }

        return calls.Count == 0 ? null : new Container<CallHierarchyIncomingCall>(calls);
    }

    /// <summary>Объявление функции/метода, внутри которого стоит вызов.</summary>
    private static NavigationSymbol? EnclosingFunction(ModuleNavigation module, NavigationOccurrence call)
    {
        foreach (var decl in module.Index.Declarations)
        {
            if (decl.Kind is not (NavigationKind.Function or NavigationKind.RecordMethod)) continue;
            if (AstQuery.SpanContains(decl.FullSpan, call.Span.Line, call.Span.Column))
                return decl;
        }
        return null;
    }

    // ───────────── outgoing ─────────────

    public override Task<Container<CallHierarchyOutgoingCall>?> Handle(
        CallHierarchyOutgoingCallsParams request, CancellationToken token)
    {
        try
        {
            return Task.FromResult(Outgoing(request));
        }
        catch
        {
            return Task.FromResult<Container<CallHierarchyOutgoingCall>?>(null);
        }
    }

    private Container<CallHierarchyOutgoingCall>? Outgoing(CallHierarchyOutgoingCallsParams request)
    {
        var symbol = Decode(request.Item?.Data);
        if (symbol is null) return null;

        var module = ResolveModule(request.Item!.Uri, symbol);
        if (module is null || module.Doc.Ast is null) return null;

        var project = ParseProject(request.Item.Uri);

        var calls = new List<CallHierarchyOutgoingCall>();
        foreach (var group in module.Provider.GetOutgoingCalls(module.Doc.Ast, symbol)
                     .GroupBy(o => o.Target))
        {
            var target = group.Key;
            var targetModule = ResolveModule(request.Item.Uri, target, project) ?? module;
            calls.Add(new CallHierarchyOutgoingCall
            {
                To = ToItem(target, targetModule.DocumentUri),
                FromRanges = new Container<Range>(
                    group.Select(o => LspNavigation.ToRange(o.CallSpan ?? o.Span))),
            });
        }

        return calls.Count == 0 ? null : new Container<CallHierarchyOutgoingCall>(calls);
    }

    // ───────────── символ ↔ CallHierarchyItem ─────────────

    private static CallHierarchyItem ToItem(NavigationSymbol symbol, DocumentUri uri) => new()
    {
        Name = symbol.Name,
        Kind = symbol.Kind == NavigationKind.RecordMethod ? SymbolKind.Method : SymbolKind.Function,
        Detail = symbol.ModuleName,
        Uri = uri,
        Range = LspNavigation.ToRange(symbol.FullSpan),
        SelectionRange = LspNavigation.ToRange(symbol.NameSpan),
        Data = Encode(symbol),
    };

    private static JToken Encode(NavigationSymbol symbol) => new JObject
    {
        ["module"] = symbol.ModuleName,
        ["kind"] = (int)symbol.Kind,
        ["name"] = symbol.Name,
        ["container"] = SpanToJson(symbol.ContainerSpan),
        ["nameSpan"] = SpanToJson(symbol.NameSpan),
        ["full"] = SpanToJson(symbol.FullSpan),
    };

    private static NavigationSymbol? Decode(JToken? data)
    {
        if (data is not JObject o) return null;
        if (o["name"]?.Value<string>() is not { } name) return null;

        var kind = (NavigationKind)(o["kind"]?.Value<int>() ?? -1);
        return new NavigationSymbol(
            kind, name, o["module"]?.Value<string>(),
            SpanFromJson(o["nameSpan"]), SpanFromJson(o["container"]), SpanFromJson(o["full"]));
    }

    private static JArray SpanToJson(SourceSpan span)
        => new(span.Line, span.Column, span.EndLine, span.EndColumn);

    private static SourceSpan SpanFromJson(JToken? token)
    {
        if (token is not JArray arr || arr.Count < 4) return SourceSpan.None;
        return new SourceSpan(
            arr[0].Value<int>(), arr[1].Value<int>(), arr[2].Value<int>(), arr[3].Value<int>());
    }

    // ───────────── проект и модуль ─────────────

    private ProjectContext? ParseProject(DocumentUri uri)
    {
        try
        {
            return _loader.GetProject(uri.ToUri());
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Модуль объявления: ищем по имени в проектном индексе, иначе —
    /// по пути файла самого item'а (single-file режим).</summary>
    private ModuleNavigation? ResolveModule(
        DocumentUri itemUri, NavigationSymbol symbol, ProjectContext? project = null)
    {
        project ??= ParseProject(itemUri);
        if (project is not null)
        {
            var index = _navigation.Get(project);
            if (symbol.ModuleName is not null && index.Find(symbol.ModuleName) is { } byName)
                return byName;
            var byPath = ByPath(index.Modules, itemUri);
            if (byPath is not null) return byPath;
        }
        return LocalModule(itemUri);
    }

    private IReadOnlyList<ModuleNavigation> SingleModule(DocumentUri itemUri)
    {
        var module = LocalModule(itemUri);
        return module is null ? Array.Empty<ModuleNavigation>() : new[] { module };
    }

    private ModuleNavigation? LocalModule(DocumentUri itemUri)
    {
        var uri = itemUri.ToUri();
        var doc = _store.Get(uri);
        if (doc?.Ast is null) return null;
        var provider = _cache.GetOrCreate(uri, doc, _loader.GetProject(uri));
        if (provider is null) return null;
        return new ModuleNavigation(
            doc.Ast.ModuleName ?? Path.GetFileNameWithoutExtension(uri.LocalPath),
            uri.LocalPath, uri, doc, provider);
    }

    private static ModuleNavigation? ByPath(
        IReadOnlyList<ModuleNavigation> modules, DocumentUri uri)
    {
        var path = uri.ToUri().LocalPath;
        foreach (var m in modules)
            if (string.Equals(m.Uri.LocalPath, path, StringComparison.OrdinalIgnoreCase))
                return m;
        return null;
    }

    protected override CallHierarchyRegistrationOptions CreateRegistrationOptions(
        CallHierarchyCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector };
}
