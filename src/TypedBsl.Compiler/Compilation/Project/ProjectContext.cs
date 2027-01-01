using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Общий контекст проекта. Заполняется последовательно проходами проекта:
///   LoadProjectPass          → ModuleInfo для каждого файла
///   BuildProjectSymbolsPass  → Symbols (ProjectSymbolTable)
///   InferProjectReturnTypesPass → уточнение типов возврата в Symbols (P4-24a)
///
/// Мутабельный по дизайну — проходы над проектом пишут в него, а не
/// возвращают новый (иначе <c>with</c> на каждом проходе ломает references).
/// </summary>
public sealed class ProjectContext
{
    private readonly List<ModuleInfo> _modules = new();
    private readonly List<Packages.ResolvedPackage> _packages = new();
    private readonly Dictionary<string, ModuleInfo> _byName
        = new(StringComparer.OrdinalIgnoreCase);
    // P2-13: имена модулей, известные из манифеста (или control comment),
    // даже если модуль не загрузился (ошибка разбора). Потребители не должны
    // получать ложное «Переменная 'X' не определена» из-за чужой ошибки.
    private readonly HashSet<string> _knownModuleNames
        = new(StringComparer.OrdinalIgnoreCase);

    public bool IsStrict { get; }

    /// <summary>Директория, где лежит <c>typedbsl.json</c>. Относительные пути в манифесте — от неё.</summary>
    public string ManifestDirectory { get; }

    /// <summary>
    /// Суффикс проекта для имён runtime-модулей
    /// (см. <see cref="GeneratedNames.ProjectSuffix"/>). Задаётся
    /// <see cref="LoadProjectPass"/>: поле <c>name</c> манифеста, а без него —
    /// имя каталога манифеста. Пустая строка — без суффикса.
    /// </summary>
    public string RuntimeModuleSuffix { get; private set; } = "";

    /// <summary>Серверный runtime-модуль этого проекта (с суффиксом проекта).</summary>
    public string ServerRuntimeModule => GeneratedNames.ServerRuntimeModule(RuntimeModuleSuffix);

    /// <summary>Клиентский runtime-модуль этого проекта (с суффиксом проекта).</summary>
    public string ClientRuntimeModule => GeneratedNames.ClientRuntimeModule(RuntimeModuleSuffix);

    public void SetRuntimeModuleSuffix(string suffix) => RuntimeModuleSuffix = suffix;

    /// <summary>
    /// Человеческое имя проекта: поле <c>name</c> манифеста, а без него — имя
    /// каталога манифеста. В отличие от <see cref="RuntimeModuleSuffix"/> не
    /// нормализуется — показывается пользователю (дерево тестов, <c>Ctrl+T</c>),
    /// чтобы модули двух проектов рабочей области не сливались в один список.
    /// </summary>
    public string ProjectName { get; private set; } = "";

    public void SetProjectName(string name) => ProjectName = name;

    /// <summary>
    /// Runtime-модуль-диспетчер для модуля этого вида:
    /// <see cref="ModuleKind.ServerCommon"/> → <see cref="ServerRuntimeModule"/>,
    /// <see cref="ModuleKind.ClientCommon"/> → <see cref="ClientRuntimeModule"/>.
    /// <c>null</c> — у модуля локальный диспетчер (single-file-режим и модули
    /// форм). Правило общее для компиляции (<c>ProjectPipeline</c>) и анализа в
    /// редакторе (<c>AnalysisCache</c>): иначе LSP ругался бы на межмодульные
    /// функции высшего порядка, которые проект компилирует.
    /// </summary>
    public string? DispatcherModuleName(ModuleKind kind) => kind switch
    {
        ModuleKind.ServerCommon => ServerRuntimeModule,
        ModuleKind.ClientCommon => ClientRuntimeModule,
        _ => null,
    };

    public IReadOnlyList<ModuleInfo> Modules => _modules;
    public IReadOnlyDictionary<string, ModuleInfo> ByName => _byName;

    /// <summary>
    /// Пакеты-зависимости, подключённые к проекту (<see cref="Packages.DependencyResolver"/>):
    /// имя, версия, режим (<c>path</c> или каталог), каталог с исходниками. Нужны
    /// там, где показывают состав проекта: панель «Проект» LSP, <c>--tree</c>,
    /// сообщения компилятора.
    /// </summary>
    public IReadOnlyList<Packages.ResolvedPackage> Packages => _packages;

    public void AddPackage(Packages.ResolvedPackage package) => _packages.Add(package);

    /// <summary>Единый symbol table; устанавливается <see cref="Compilation.Passes.BuildProjectSymbolsPass"/>.</summary>
    public ProjectSymbolTable? Symbols { get; private set; }
    public Semantics.Metadata.MetadataIndex? Metadata { get; private set; }
    public void SetMetadata(Semantics.Metadata.MetadataIndex metadata) => Metadata = metadata;

    /// <summary>
    /// Вклады метаданных (PKG-7b) в порядке приоритета: свой вклад
    /// (<c>provides.metadata</c> проекта), затем вклады пакетов в порядке
    /// зависимостей. Наполняет <see cref="LoadProjectPass"/>; сливает с выгрузкой
    /// потребителя <see cref="LoadMetadataPass"/> (<c>MetadataLoader.LoadMerged</c>).
    /// </summary>
    public IReadOnlyList<Semantics.Metadata.MetadataContribution> MetadataContributions
        => _metadataContributions;

    private readonly List<Semantics.Metadata.MetadataContribution> _metadataContributions = new();

    public void AddMetadataContribution(Semantics.Metadata.MetadataContribution contribution)
        => _metadataContributions.Add(contribution);

    /// <summary>
    /// Каталог выгрузки конфигурации 1С (с <c>Configuration.xml</c> — Designer, либо
    /// с <c>src/Configuration/Configuration.mdo</c> — EDT) из поля
    /// <c>metadata</c> манифеста. <c>null</c> — поиск walk-up от
    /// <see cref="ManifestDirectory"/> (см. <see cref="LoadMetadataPass"/>).
    /// </summary>
    public string? MetadataDirectory { get; private set; }
    public void SetMetadataDirectory(string directory) => MetadataDirectory = directory;

    /// <summary>
    /// Модули, переданные компилятору текстом (см. <see cref="SourceModule"/>):
    /// их подключает <see cref="LoadProjectPass"/> после модулей манифеста.
    /// </summary>
    public IReadOnlyList<SourceModule> SourceModules { get; }

    /// <summary>
    /// Диагностики прохода загрузки (<see cref="LoadProjectPass"/>): битый
    /// <c>typedbsl.json</c>, неподдерживаемая версия формата, отсутствующий
    /// файл модуля, ошибка разбора модуля, дублирующееся имя. У компилятора они
    /// и так в <see cref="Compilation.ProjectPassResult"/>, а вот в редакторе
    /// результат загрузки иначе терялся бы: проект выходит пустым, и ни одной
    /// diagnostics в модулях нет — причина не видна (LSP публикует их на сам
    /// <c>typedbsl.json</c>). Диагностики без спана (<see cref="SourceSpan.None"/>).
    /// </summary>
    public IReadOnlyList<Diagnostic> LoadDiagnostics { get; private set; }
        = Array.Empty<Diagnostic>();

    public void SetLoadDiagnostics(IReadOnlyList<Diagnostic> diagnostics)
        => LoadDiagnostics = diagnostics;

    public ProjectContext(bool isStrict, string manifestDirectory,
        IReadOnlyList<SourceModule>? sourceModules = null)
    {
        IsStrict = isStrict;
        ManifestDirectory = manifestDirectory;
        SourceModules = sourceModules ?? Array.Empty<SourceModule>();
    }

    public void AddModule(ModuleInfo info)
    {
        _modules.Add(info);
        _byName[info.Name] = info;
        _knownModuleNames.Add(info.Name);
    }

    /// <summary>
    /// Запомнить имя модуля, объявленное в манифесте (или control comment), до
    /// его загрузки. Нужно для модулей, которые не разобрались: иначе в
    /// модулях-потребителях обращение <c>Модуль.Ф(...)</c> даёт ложное
    /// «Переменная 'Модуль' не определена» (P2-13).
    /// </summary>
    public void RegisterModuleName(string name)
    {
        if (!string.IsNullOrEmpty(name)) _knownModuleNames.Add(name);
    }

    /// <summary>
    /// Имя — модуль проекта (из манифеста), независимо от того, загрузился ли он.
    /// Не переменная: <c>Модуль.Член</c> резолвится по манифесту.
    /// </summary>
    public bool IsKnownModuleName(string name) => _knownModuleNames.Contains(name);

    /// <summary>
    /// Все имена модулей из манифеста (включая не загрузившиеся). Нужны
    /// lowering'у и кодогенерации: имя модуля в выражении (<c>А.Удвоить</c>) —
    /// не переменная и не захват лямбды.
    /// </summary>
    public IReadOnlySet<string> KnownModuleNames => _knownModuleNames;

    public void SetSymbols(ProjectSymbolTable symbols) => Symbols = symbols;
}
