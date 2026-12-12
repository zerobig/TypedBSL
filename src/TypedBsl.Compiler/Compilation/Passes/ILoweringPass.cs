namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// Маркер: pass выполняет lowering для codegen (деструктуризация литералов,
/// дефункционализация, материализация лямбд). Не нужен, если семантический
/// анализ нашёл Error — AST в промежуточном состоянии, downstream упадёт
/// или даст false positives.
///
/// <see cref="CompilationPipeline"/> пропускает все <see cref="ILoweringPass"/>,
/// если ранее были Error, но продолжает non-lowering pass'ы, чтобы собрать
/// все семантические ошибки за один прогон.
/// </summary>
public interface ILoweringPass : IAstPass
{
}