using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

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
        var analyzer = new SemanticAnalyzer(
            strict: context.IsStrict,
            projectContext: _project ?? context.Project,
            currentDispatcherModuleName: context.DispatcherModuleName,
            lint: _lint);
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
}
