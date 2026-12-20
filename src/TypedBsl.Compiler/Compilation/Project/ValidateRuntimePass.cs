using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Проверка, связанная с runtime-модулями: пользователь не должен объявлять
/// модуль с именем <c>__typedbsl_runtime_server</c> / <c>__typedbsl_runtime_client</c>.
/// Компилятор использует эти имена для собственных нужд (runtime-модули
/// генерируются автоматически).
/// </summary>
public sealed class ValidateRuntimePass : IProjectPass
{
    public string Name => "Validate Runtime";

    private static readonly HashSet<string> ReservedNames = new(StringComparer.OrdinalIgnoreCase)
    {
        GeneratedNames.ServerRuntimeModuleName,
        GeneratedNames.ClientRuntimeModuleName,
    };

    public ProjectPassResult Run(ProjectContext context)
    {
        var diagnostics = new List<Diagnostic>();

        foreach (var m in context.Modules)
        {
            if (ReservedNames.Contains(m.Name))
            {
                diagnostics.Add(new Diagnostic(
                    SourceSpan.None,
                    $"Module name '{m.Name}' is reserved for the runtime. " +
                    "Rename your module in typedbsl.json.",
                    DiagnosticSeverity.Error));
            }
        }

        return new ProjectPassResult(diagnostics);
    }
}
