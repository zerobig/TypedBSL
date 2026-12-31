using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// ОПЦИОНАЛЬНЫЙ debug-проход. НЕ ВКЛЮЧЁН в <c>CompilationPipeline.CreateDefault</c>.
///
/// Попытка перепроверить lowered AST исходной семантикой даёт ложные
/// срабатывания, потому что lowering по дизайну теряет типовую информацию:
///   - <c>InlineArrayDesugar</c> заменяет литерал на вызов helper'а с
///     <c>Return: Unknown</c> — recheck видит потерю типа;
///   - <c>InlineStructDesugar</c> — аналогично;
///   - <c>Defunctionalizer</c> создаёт специализации generic-HoF без
///     <c>TypeVar</c> (в специализации <c>T</c> уже должен быть разрешён
///     в конкретный тип, но <c>Defunctionalizer</c> не знает типов);
///   - <c>LambdaMaterializer</c> материализует escape-лямбды в Структуру
///     с <c>Return: Unknown</c>.
///
/// Включать через <c>CompilationPipeline.CreateWithRecheck()</c> только для
/// отладки самих lowering-проходов, где <c>[internal]</c> диагностики
/// ожидаемы и разбираются вручную.
///
/// Историческая справка: изначально проход входил в default pipeline как
/// страховка «вдруг lowering сломал AST». На практике он ловил только false
/// positives — реальные баги lowering вылавливаются golden-тестами выходного
/// BSL.
/// </summary>
public sealed class SemanticRecheckPass : IAstPass
{
    public string Name => "Semantic Recheck";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        if (!PreconditionMet())
            return new PassResult(module, Array.Empty<Diagnostic>());

        var recheckDiagnostics = new SemanticAnalyzer(strict: context.IsStrict)
            .Analyze(module)
            .Where(d => d.Severity == DiagnosticSeverity.Error)
            .Select(d => new Diagnostic(d.Span, "[internal] " + d.Message, d.Severity, d.Code))
            .ToList();

        return new PassResult(module, recheckDiagnostics);
    }

    private static bool PreconditionMet()
    {
        try
        {
            return TypeConversion.FromRef(null) is UnknownType;
        }
        catch
        {
            return false;
        }
    }
}
