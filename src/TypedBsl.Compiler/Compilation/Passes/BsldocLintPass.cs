using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// Правило 33 линтера — bsldoc у экспортных методов и методов Рекордов
/// (<see cref="BsldocLint"/>).
///
/// Отдельный проход, а не часть <c>SemanticAnalyzer</c>, по двум причинам:
/// правилу нужен исходник (<see cref="PassContext.SourceText"/> — комментарии
/// над объявлением), а <c>RecordDesugarPass</c> разворачивает методы Рекордов
/// в helper-функции, поэтому проверять их надо ДО него (проход стоит перед
/// <c>LetDesugarPass</c>). Включается только при <c>lint</c>; без исходника —
/// no-op.
///
/// Диагностики проходят через <see cref="LintSuppressions"/> (как и у
/// <see cref="SemanticAnalyzePass"/>), поэтому подавление
/// <c>// typedbsl-lint-disable-next-line missing-bsldoc</c> работает. Именно
/// <see cref="LintSuppressions.Filter"/>, а не <c>Apply</c>: предупреждения о
/// некорректных управляющих комментариях уже выдал <c>SemanticAnalyzePass</c>,
/// второй раз их добавлять нельзя.
/// </summary>
public sealed class BsldocLintPass : IAstPass
{
    public string Name => "Bsldoc Lint";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        if (string.IsNullOrEmpty(context.SourceText))
            return new PassResult(module, Array.Empty<Diagnostic>());

        var diagnostics = BsldocLint.Check(module, context.SourceText!);
        return new PassResult(module, LintSuppressions.Filter(diagnostics, context.SourceText));
    }
}
