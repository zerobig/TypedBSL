using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Metadata;

namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// Семантический анализ одного модуля.
///
/// <see cref="ProjectContext"/> и <c>dispatcherModuleName</c> берутся из
/// <see cref="PassContext"/> — это позволяет использовать один и тот же
/// <see cref="CompilationPipeline.CreateDefault"/> в single-file и в project
/// режимах без пересоздания проходов.
///
/// Параметр конструктора <c>project</c> оставлен для обратной совместимости
/// (используется в <c>ProjectPipeline</c>) и как fallback.
/// </summary>
public sealed class SemanticAnalyzePass : IAstPass
{
    private readonly ProjectContext? _project;
    private readonly bool _lint;

    public SemanticAnalyzePass(ProjectContext? project = null, bool lint = false)
    {
        _project = project;
        _lint = lint;
    }

    public string Name => "Semantic Analyze";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var project = _project ?? context.Project;
        // P-1/P-15/P-16: вид модуля нужен семантике для неявных объявлений
        // (`ЭтотОбъект` в модуле объекта); вид объекта метаданных и имя объекта
        // 1С — из манифеста (ModuleInfo.MetadataObjectKind / ObjectName),
        // а в single-file-режиме — из имени модуля и вида по умолчанию.
        var objectName = ObjectModuleObjectName(project, context, module);
        var objectKind = ObjectModuleObjectKind(project, context, module);
        var analyzer = new SemanticAnalyzer(
            strict: context.IsStrict,
            projectContext: project,
            currentDispatcherModuleName: context.DispatcherModuleName,
            lint: _lint,
            moduleKind: context.ModuleKind,
            objectModuleName: objectName,
            declarationsOnly: context.DeclarationsOnly,
            objectKind: objectKind);
        // P4-14d: подавление lint-правил управляющими комментариями
        // (`// typedbsl-lint-disable-next-line self-assign` и т.п.). Нужен
        // исходник — есть только в PassContext; без него фильтр — no-op.
        var diagnostics = LintSuppressions.Apply(analyzer.Analyze(module), context.SourceText);

        // R1: lowering-проходам нужен доступ к семантике — `RewriteHoFBodies`
        // по span'ам целей вызова отличает вызов функционального значения от
        // вызова функции (`IsFunctionalCallTarget`).
        context.Set(analyzer);

        if (analyzer.RecordMethodCalls.Count > 0)
            context.Set(new List<RecordMethodCallInfo>(analyzer.RecordMethodCalls));

        if (!analyzer.CrossModuleRecords.IsEmpty)
            context.Set(analyzer.CrossModuleRecords);

        // P2-15h: схема именованных производных Record'ов нужна lowering'у
        // (`RecordAliasMaterializePass`) — в AST её нет, она из выражения типа.
        if (analyzer.ModuleRecords.Count > 0)
            context.Set(new ModuleRecordTypes(analyzer.ModuleRecords));

        return new PassResult(module, diagnostics);
    }

    /// <summary>
    /// P-1/P-15/P-16: имя объекта 1С для модуля объекта — <c>config-path</c>/
    /// <c>target</c> из манифеста (<c>DataProcessor.Зод</c> → <c>Зод</c>,
    /// <c>Document.Заказ</c> → <c>Заказ</c>), а без манифеста (single-file-режим) —
    /// имя модуля. <c>null</c> — модуль не объектный: неявных объявлений нет.
    /// </summary>
    private static string? ObjectModuleObjectName(
        ProjectContext? project, PassContext context, ModuleAst module)
    {
        if (context.ModuleKind != ModuleKind.ObjectModule) return null;

        if (project is not null
            && module.ModuleName is { Length: > 0 } name
            && project.ByName.TryGetValue(name, out var info))
            return info.ObjectName;

        return module.ModuleName;
    }

    /// <summary>
    /// P-15/P-16: вид объекта метаданных 1С для модуля объекта или менеджера —
    /// из <c>config-path</c> манифеста (<c>Document.Заказ</c> → вид
    /// <c>Document</c>). <c>null</c> — модуль не объектный либо вид не известен
    /// (у модуля объекта тогда считается обработка — как в v0.8.0-beta).
    /// </summary>
    private static MetadataKind? ObjectModuleObjectKind(
        ProjectContext? project, PassContext context, ModuleAst module)
    {
        if (context.ModuleKind is not (ModuleKind.ObjectModule or ModuleKind.ManagerModule))
            return null;

        if (project is not null
            && module.ModuleName is { Length: > 0 } name
            && project.ByName.TryGetValue(name, out var info))
            return info.MetadataObjectKind;

        return null;
    }
}
