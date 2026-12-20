using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Общий контекст проекта. Заполняется последовательно проходами проекта:
///   LoadProjectPass          → ModuleInfo для каждого файла
///   BuildProjectSymbolsPass  → Symbols (ProjectSymbolTable)
///
/// Мутабельный по дизайну — проходы над проектом пишут в него, а не
/// возвращают новый (иначе <c>with</c> на каждом проходе ломает references).
/// </summary>
public sealed class ProjectContext
{
    private readonly List<ModuleInfo> _modules = new();
    private readonly Dictionary<string, ModuleInfo> _byName
        = new(StringComparer.OrdinalIgnoreCase);

    public bool IsStrict { get; }

    /// <summary>Директория, где лежит <c>typedbsl.json</c>. Относительные пути в манифесте — от неё.</summary>
    public string ManifestDirectory { get; }

    public IReadOnlyList<ModuleInfo> Modules => _modules;
    public IReadOnlyDictionary<string, ModuleInfo> ByName => _byName;

    /// <summary>Единый symbol table; устанавливается <see cref="Compilation.Passes.BuildProjectSymbolsPass"/>.</summary>
    public ProjectSymbolTable? Symbols { get; private set; }
    public Semantics.Metadata.MetadataIndex? Metadata { get; private set; }
    public void SetMetadata(Semantics.Metadata.MetadataIndex metadata) => Metadata = metadata;

    /// <summary>
    /// Каталог выгрузки конфигурации 1С (с <c>Configuration.xml</c>) из поля
    /// <c>metadata</c> манифеста. <c>null</c> — поиск walk-up от
    /// <see cref="ManifestDirectory"/> (см. <see cref="LoadMetadataPass"/>).
    /// </summary>
    public string? MetadataDirectory { get; private set; }
    public void SetMetadataDirectory(string directory) => MetadataDirectory = directory;

    public ProjectContext(bool isStrict, string manifestDirectory)
    {
        IsStrict = isStrict;
        ManifestDirectory = manifestDirectory;
    }

    public void AddModule(ModuleInfo info)
    {
        _modules.Add(info);
        _byName[info.Name] = info;
    }

    public void SetSymbols(ProjectSymbolTable symbols) => Symbols = symbols;
}
