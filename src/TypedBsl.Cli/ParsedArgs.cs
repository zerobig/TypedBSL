using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Cli;

/// <summary>
/// Результат разбора CLI-аргументов. Чистый record — без I/O, легко тестируется.
/// </summary>
public sealed record ParsedArgs(
    string? SourcePath,
    string? OutputPath,
    string? ProjectPath,
    string? OutputDir,
    string? GenExternInput,
    bool ShowTree,
    bool ShowTokens,
    bool DiagnosticsOnly,
    bool Force,
    bool Strict,
    bool Lint,
    bool NoDirectives,
    ModuleKind ModuleKind,
    bool ShowVersion,
    bool ShowHelp,
    IReadOnlyList<string> Warnings,
    string? Error,
    bool Init = false,
    bool ShowTimings = false,
    bool Test = false,
    bool Keep = false,
    string? TestFilter = null,
    int? TimeoutSeconds = null,
    string? JUnitPath = null,
    bool Watch = false,
    bool NoSourceMap = false);
