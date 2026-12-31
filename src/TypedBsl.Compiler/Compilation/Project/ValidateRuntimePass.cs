using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Проверка, связанная с runtime-модулями: пользователь не должен объявлять
/// модуль с именем из зарезервированного префикса <c>__typedbsl_runtime_</c>
/// (<c>__typedbsl_runtime_server</c>, <c>__typedbsl_runtime_server_&lt;проект&gt;</c>,
/// <c>__typedbsl_runtime_client…</c>). Компилятор использует эти имена для
/// собственных нужд (runtime-модули генерируются автоматически).
/// </summary>
public sealed class ValidateRuntimePass : IProjectPass
{
    public string Name => "Validate Runtime";

    public ProjectPassResult Run(ProjectContext context)
    {
        var diagnostics = new List<Diagnostic>();

        foreach (var m in context.Modules)
        {
            if (m.Name.StartsWith(GeneratedNames.RuntimeModulePrefix, StringComparison.OrdinalIgnoreCase))
            {
                diagnostics.Add(new Diagnostic(
                    SourceSpan.None,
                    $"Имя модуля '{m.Name}' зарезервировано за runtime " +
                    $"(префикс {GeneratedNames.RuntimeModulePrefix}). " +
                    "Переименуйте модуль в typedbsl.json.",
                    DiagnosticSeverity.Error, DiagnosticCodes.ModuleNameReserved));
            }
        }

        return new ProjectPassResult(diagnostics);
    }
}
