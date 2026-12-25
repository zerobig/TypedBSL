using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Workspace;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>
/// «Переход к символу в рабочей области» (Ctrl+T): функции, Records и методы
/// Records всех модулей всех проектов окна (<see cref="WorkspaceState"/>:
/// манифесты, присланные клиентом, открытые документы и watcher манифестов).
/// Показываются сохранённые на диске версии модулей (несохранённые — только в
/// открытом файле).
/// </summary>
public sealed class WorkspaceSymbolsHandler : WorkspaceSymbolsHandlerBase
{
    /// <summary>Сколько символов отдавать максимум (защита от гигантских ответов).</summary>
    private const int MaxSymbols = 500;

    /// <summary>Глубина поиска <c>typedbsl.json</c> от корня рабочей области.</summary>
    private const int MaxManifestDepth = 4;

    private readonly ProjectLoader _loader;
    private readonly WorkspaceState _state;

    public WorkspaceSymbolsHandler(ProjectLoader loader, WorkspaceState state)
    {
        _loader = loader;
        _state = state;
    }

    public override Task<Container<WorkspaceSymbol>?> Handle(
        WorkspaceSymbolParams request, CancellationToken token)
    {
        try
        {
            return Task.FromResult<Container<WorkspaceSymbol>?>(HandleCore(request));
        }
        catch
        {
            return Task.FromResult<Container<WorkspaceSymbol>?>(new Container<WorkspaceSymbol>());
        }
    }

    private Container<WorkspaceSymbol> HandleCore(WorkspaceSymbolParams request)
    {
        var query = request.Query ?? string.Empty;
        var symbols = new List<WorkspaceSymbol>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var manifest in FindManifests())
        {
            var project = _loader.GetProjectByManifest(manifest);
            if (project is null) continue;

            foreach (var module in project.Modules)
            {
                if (string.IsNullOrEmpty(module.FilePath)) continue;
                var uri = DocumentUri.FromFileSystemPath(module.FilePath);

                foreach (var root in DocumentSymbols.Compute(module.Ast))
                {
                    AddModuleSymbol(symbols, seen, query, uri, project.ProjectName, module.Name,
                        root, parent: null);
                    if (symbols.Count >= MaxSymbols) return new Container<WorkspaceSymbol>(symbols);
                }
            }
        }

        return new Container<WorkspaceSymbol>(symbols);
    }

    private static void AddModuleSymbol(
        List<WorkspaceSymbol> symbols, HashSet<string> seen, string query,
        DocumentUri uri, string projectName, string moduleName, DocumentSymbolInfo info,
        string? parent)
    {
        var isMethod = parent is not null && info.Kind == DocumentSymbolKind.Method;
        if (info.Kind is DocumentSymbolKind.Function or DocumentSymbolKind.Procedure
            or DocumentSymbolKind.Record or DocumentSymbolKind.Alias or DocumentSymbolKind.Method
            && info.Name.Contains(query, StringComparison.OrdinalIgnoreCase))
        {
            var key = $"{uri}:{info.NameSpan.Line}:{info.NameSpan.Column}:{info.Name}";
            if (seen.Add(key))
            {
                // В окне может быть несколько проектов с одноимёнными модулями
                // (Core, Main): имя проекта в ContainerName разводит их в списке.
                var container = string.IsNullOrEmpty(projectName)
                    ? moduleName
                    : $"{projectName} · {moduleName}";
                symbols.Add(new WorkspaceSymbol
                {
                    Name = info.Name,
                    Kind = info.Kind switch
                    {
                        DocumentSymbolKind.Record => SymbolKind.Struct,
                        DocumentSymbolKind.Alias => SymbolKind.Struct,
                        DocumentSymbolKind.Method => SymbolKind.Method,
                        DocumentSymbolKind.Procedure => SymbolKind.Method,
                        _ => SymbolKind.Function,
                    },
                    ContainerName = isMethod ? $"{container}.{parent}" : container,
                    Location = new Location
                    {
                        Uri = uri,
                        Range = LspNavigation.ToRange(info.NameSpan),
                    },
                });
            }
        }

        foreach (var child in info.Children)
            AddModuleSymbol(symbols, seen, query, uri, projectName, moduleName, child, info.Name);
    }

    /// <summary>Манифесты <c>typedbsl.json</c> в проектах окна
    /// (<see cref="WorkspaceState"/>) и вложенных в них проектах
    /// (рекурсивно, с ограничением глубины; <c>node_modules</c>/<c>bin</c>/<c>obj</c>
    /// и скрытые папки пропускаем).</summary>
    private IEnumerable<string> FindManifests()
    {
        var result = new List<string>();
        var visited = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var root in _state.Roots)
            CollectManifests(root, 0, result, visited);
        return result;
    }

    private static void CollectManifests(string dir, int depth, List<string> result, HashSet<string> visited)
    {
        if (depth > MaxManifestDepth || !visited.Add(dir)) return;
        try
        {
            var manifest = Path.Combine(dir, "typedbsl.json");
            if (File.Exists(manifest))
            {
                // Вложенный проект (свой typedbsl.json в подкаталоге) — тоже
                // проект окна: продолжаем обход, а не останавливаемся на первом.
                result.Add(manifest);
            }

            foreach (var sub in Directory.EnumerateDirectories(dir))
            {
                var name = Path.GetFileName(sub);
                if (name.StartsWith('.')
                    || name.Equals("node_modules", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("bin", StringComparison.OrdinalIgnoreCase)
                    || name.Equals("obj", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                CollectManifests(sub, depth + 1, result, visited);
            }
        }
        catch
        {
            // Нет доступа к каталогу — пропускаем.
        }
    }

    protected override WorkspaceSymbolRegistrationOptions CreateRegistrationOptions(
        WorkspaceSymbolCapability capability, ClientCapabilities clientCapabilities)
        => new();
}
