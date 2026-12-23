using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// BSL-совместимость экспортного API: предупреждает об экспортных функциях,
/// которые нельзя вызвать из обычного BSL (функциональное значение в
/// сигнатуре). Проверка — <see cref="BslApiLint"/>; идёт всегда (не только с
/// <c>--lint</c>): это не «запах кода», а граница применимости модуля из BSL.
/// Подавляется управляющими комментариями
/// (<c>// typedbsl-lint-disable-next-line bsl-api-function-value</c>).
/// </summary>
public sealed class BslApiLintPass : IAstPass
{
    public string Name => "BSL API Lint";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var diagnostics = BslApiLint.Check(module);
        if (diagnostics.Count == 0)
            return new PassResult(module, diagnostics);
        return new PassResult(module, LintSuppressions.Filter(diagnostics, context.SourceText));
    }
}
