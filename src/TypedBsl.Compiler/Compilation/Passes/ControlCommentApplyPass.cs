using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// Применяет control comment из источника к AST и PassContext:
///   - --module-type=...  → <see cref="PassContext.OverrideModuleKind"/>
///   - --module-name=...  → <see cref="ModuleAst.ModuleName"/>
///
/// Приоритет: control comment > CLI (--module-type). Это позволяет
/// в одном проекте иметь модули разного типа без переопределения CLI.
///
/// Идёт ПЕРВЫМ в pipeline — до ResolveModuleContext, чтобы ModuleDefaultContext
/// был корректным.
/// </summary>
public sealed class ControlCommentApplyPass : IAstPass
{
    public string Name => "Control Comment Apply";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        if (context.SourceText is null)
            return new PassResult(module, Array.Empty<Diagnostic>());

        var result = ControlCommentParser.Parse(context.SourceText);
        var diagnostics = result.Warnings
            .Select(w => new Diagnostic(SourceSpan.None, w, DiagnosticSeverity.Warning,
                DiagnosticCodes.ControlComment))
            .ToList();

        if (result.ModuleKind is { } kind)
            context.OverrideModuleKind(kind);

        var newModule = result.ModuleName is null
            ? module
            : module with { ModuleName = result.ModuleName };

        return new PassResult(newModule, diagnostics);
    }
}
