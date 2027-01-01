using System.Collections.Concurrent;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.Compiler.Semantics.Query;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.LanguageServer;

/// <summary>Кэш <see cref="TypeInfoProvider"/> по (uri, version). При didChange
/// version меняется — старый entry инвалидируется (lazy пересоздание).
///
/// Lint-диагностики кэшируются отдельно (<see cref="GetLintDiagnostics"/>):
/// линтер считается вторым заходом в фоне, поверх уже опубликованных
/// диагностик синтаксиса и типов (см. <see cref="DiagnosticsHandler"/>).</summary>
public sealed class AnalysisCache
{
    public sealed record Entry(int Version, TypeInfoProvider Provider);

    private readonly ConcurrentDictionary<Uri, Entry> _cache = new();
    private readonly ConcurrentDictionary<Uri, LintEntry> _lintCache = new();

    private sealed record LintEntry(int Version, IReadOnlyList<Diagnostic> Diagnostics);

    private readonly Func<string?, string, IReadOnlyCollection<string>?>? _knownNames;
    private readonly Func<bool>? _strict;

    /// <param name="knownNames">P2-11a: имена платформенных корней для completion.
    /// Первый аргумент — каталог метаданных проекта (каталог из поля <c>metadata</c>
    /// манифеста либо каталог манифеста; <c>null</c> — файл вне проекта), второй —
    /// имя корня (<c>Справочники</c>, <c>Документы</c>, ...). Имена берутся только из
    /// индекса этого проекта: в рабочей области может быть несколько
    /// <c>typedbsl.json</c>, соседний проект не подмешивается.</param>
    /// <param name="strict">
    /// Строгий режим проверок типов (<c>typedbsl.strict</c>, см.
    /// <see cref="TypedBslSettings.Strict"/>) — читается на каждый новый
    /// <see cref="TypeInfoProvider"/>. Смена настройки сбрасывает кэш через
    /// <c>ProjectLoader.SetStrict</c> → <c>ProjectReloaded</c> → <see cref="InvalidateAll"/>.
    /// </param>
    public AnalysisCache(
        Func<string?, string, IReadOnlyCollection<string>?>? knownNames = null,
        Func<bool>? strict = null)
    {
        _knownNames = knownNames;
        _strict = strict;
    }

    public TypeInfoProvider? GetOrCreate(
        Uri uri, DocumentStore.Entry doc, ProjectContext? project)
    {
        if (_cache.TryGetValue(uri, out var existing) && existing.Version == doc.Version)
            return existing.Provider;

        if (doc.Ast is not { } ast) return null;

        // P3-19: создание провайдера — это семантический анализ всего модуля
        // (плюс pre-lowering проходы). На файле в тысячи строк именно он
        // «холодный старт»: без замера не отличить его от разбора.
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var provider = CreateForAst(uri, doc, project, ast);
        sw.Stop();
        _cache[uri] = new Entry(doc.Version, provider);

        LspLog.Stage("AnalysisCache", "семантический анализ", sw.ElapsedMilliseconds,
            $"версия: {doc.Version}, диагностик: {provider.Diagnostics.Count}");
        return provider;
    }

    /// <summary>
    /// Провайдер по готовому AST. Тип модуля (kind, имя объекта, диспетчер)
    /// берётся из проекта, а не из AST — поэтому AST можно подменить (например,
    /// разобранным по «отремонтированному» тексту в <c>DocumentStore</c>).
    /// </summary>
    private TypeInfoProvider CreateForAst(
        Uri uri, DocumentStore.Entry doc, ProjectContext? project, ModuleAst ast)
    {
        var module = ModuleFor(uri, project);
        return new TypeInfoProvider(
            ast,
            strict: _strict?.Invoke() ?? false,
            project: project,
            dispatcherModuleName: DispatcherFor(module, project),
            knownPlatformNames: KnownNamesFor(project),
            // Исходник редактора — для bsldoc (документация в completion и
            // signature help): комментарий есть только в тексте, в AST его нет.
            // Линтер в этом прогоне выключен, на диагностики не влияет.
            sourceText: doc.Source,
            moduleKind: module?.Kind ?? ModuleKind.Server,
            objectModuleName: ObjectModuleName(module),
            objectKind: ObjectKind(module));
    }

    /// <summary>
    /// Известные имена (P2-11a) для проекта файла: ключ индекса
    /// <see cref="KnownPlatformNames"/> — каталог метаданных проекта (поле
    /// <c>metadata</c> манифеста либо каталог манифеста) **плюс состав вкладов
    /// метаданных** (PKG-7b, <see cref="KnownPlatformNames.BuildKey"/>). Файл вне
    /// проекта (<paramref name="project"/> = <c>null</c>) — имён нет: конфигурация
    /// соседнего проекта рабочей области в подсказку попадать не должна.
    /// </summary>
    private Func<string, IReadOnlyCollection<string>?>? KnownNamesFor(ProjectContext? project)
    {
        if (_knownNames is null) return null;
        var indexKey = KnownPlatformNames.BuildKey(
            project?.MetadataDirectory ?? project?.ManifestDirectory,
            project?.MetadataContributions);
        return rootName => _knownNames(indexKey, rootName);
    }

    /// <summary>
    /// Lint-диагностики модуля (правила 1–35) — отдельный прогон
    /// <see cref="TypeInfoProvider"/> с <c>lint: true</c>: из его диагностик
    /// берутся только lint-правила (<see cref="LintRuleCodes.IsKnown"/>).
    /// Управляющие комментарии (<c>// typedbsl-lint-disable…</c>) применяются
    /// здесь же: <see cref="TypeInfoProvider"/> считает правила «сырыми», без
    /// <see cref="LintSuppressions"/> (как и проходы bsldoc/bsl-api в LSP, где
    /// <see cref="PassContext.SourceText"/> не передаётся), поэтому без этого
    /// шага подавление в редакторе не работало бы. Кэш по (uri, version):
    /// перепубликация diagnostics не пересчитывает линтер заново.
    /// </summary>
    public IReadOnlyList<Diagnostic> GetLintDiagnostics(
        Uri uri, DocumentStore.Entry doc, ProjectContext? project)
    {
        if (_lintCache.TryGetValue(uri, out var cached) && cached.Version == doc.Version)
            return cached.Diagnostics;

        if (doc.Ast is null) return Array.Empty<Diagnostic>();

        var sw = System.Diagnostics.Stopwatch.StartNew();
        var module = ModuleFor(uri, project);
        var provider = new TypeInfoProvider(
            doc.Ast,
            strict: _strict?.Invoke() ?? false,
            project: project,
            dispatcherModuleName: DispatcherFor(module, project),
            knownPlatformNames: KnownNamesFor(project),
            lint: true,
            sourceText: doc.Source,
            moduleKind: module?.Kind ?? ModuleKind.Server,
            objectModuleName: ObjectModuleName(module),
            // Внешняя декларация (.d.tbsl): тел нет, поэтому правила про тела
            // не считаются и в редакторе — как в CLI (PassContext.DeclarationsOnly).
            declarationsOnly: module?.External ?? false,
            objectKind: ObjectKind(module));
        var diagnostics = LintSuppressions.Filter(
            provider.Diagnostics.Where(d => LintRuleCodes.IsKnown(d.Code)).ToList(),
            doc.Source);
        sw.Stop();
        LspLog.Stage("AnalysisCache", "линтер (фон)", sw.ElapsedMilliseconds,
            $"версия: {doc.Version}, диагностик: {diagnostics.Count}");

        var entry = new LintEntry(doc.Version, diagnostics);
        // Гонка двух версий: более свежий результат не перетираем устаревшим.
        _lintCache.AddOrUpdate(uri, entry,
            (_, existing) => existing.Version > doc.Version ? existing : entry);
        return diagnostics;
    }

    /// <summary>
    /// Runtime-модуль-диспетчер модуля, открытого в редакторе: тот же, что у
    /// компиляции проекта (<see cref="ProjectContext.DispatcherModuleName"/>).
    /// Без него анализ считал бы модуль single-file'ом и ругался на межмодульные
    /// функции высшего порядка (лямбда-аргумент в функцию другого модуля),
    /// которые проект компилирует штатно.
    /// </summary>
    private static string? DispatcherFor(Uri uri, ProjectContext? project)
        => DispatcherFor(ModuleFor(uri, project), project);

    private static string? DispatcherFor(ModuleInfo? module, ProjectContext? project)
        => module is null || project is null
            ? null
            : project.DispatcherModuleName(module.Kind);

    /// <summary>Модуль проекта, которому принадлежит открытый в редакторе файл.</summary>
    private static ModuleInfo? ModuleFor(Uri uri, ProjectContext? project)
    {
        if (project is null) return null;
        var fullPath = Path.GetFullPath(uri.LocalPath);
        foreach (var module in project.Modules)
        {
            if (string.Equals(Path.GetFullPath(module.FilePath), fullPath,
                StringComparison.OrdinalIgnoreCase))
                return module;
        }
        return null;
    }

    /// <summary>
    /// P-1: имя объекта 1С для модуля объекта — чтобы редактор (hover,
    /// диагностики) типизировал неявный <c>ЭтотОбъект</c> так же, как компиляция.
    /// </summary>
    private static string? ObjectModuleName(ModuleInfo? module)
        => module is { Kind: ModuleKind.ObjectModule } ? module.ObjectName : null;

    /// <summary>
    /// P-15/P-16: вид объекта метаданных 1С (справочник, документ, ...) — чтобы
    /// редактор типизировал <c>ЭтотОбъект</c> и подсказывал события так же, как
    /// компиляция (<c>ДокументОбъект.X</c>, события <c>СправочникМенеджер</c>).
    /// </summary>
    private static MetadataKind? ObjectKind(ModuleInfo? module)
        => module?.MetadataObjectKind;

    public void Invalidate(Uri uri)
    {
        _cache.TryRemove(uri, out _);
        _lintCache.TryRemove(uri, out _);
    }

    /// <summary>Сбросить весь кэш (didSave — ProjectContext мог измениться).</summary>
    public void InvalidateAll()
    {
        _cache.Clear();
        _lintCache.Clear();
    }

    /// <summary>Сбросить только lint-кэш (переключение <c>typedbsl.lint</c>):
    /// основной кэш <see cref="TypeInfoProvider"/> остаётся — анализ без линтера
    /// не пересчитывается.</summary>
    public void InvalidateLintAll() => _lintCache.Clear();
}
