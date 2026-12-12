using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Lowering;
using TypedBsl.Compiler.Semantics;

namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// Требует, чтобы <c>EscapeAnalysisPass</c> уже отработал и положил
/// <see cref="LambdaClassification"/> в <see cref="PassContext"/>.
/// </summary>
public sealed class DefunctionalizePass : ILoweringPass
{
    public string Name => "Defunctionalize";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var classification = context.Get<LambdaClassification>()
            ?? throw new InvalidOperationException(
                "DefunctionalizePass requires LambdaClassification in PassContext. " +
                "Ensure EscapeAnalysisPass is registered before DefunctionalizePass.");

        var (lowered, diagnostics) = new Defunctionalizer(classification).Lower(module);
        return new PassResult(lowered, diagnostics);
    }
}