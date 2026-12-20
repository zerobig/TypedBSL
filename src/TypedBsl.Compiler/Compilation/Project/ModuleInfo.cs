using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Описание одного модуля проекта: имя (config), путь, тип, AST. Строится
/// <see cref="LoadProjectPass"/>. Все модули манифеста видны друг другу без
/// импортов — директива <c>#Использовать</c> в языке не используется.
/// </summary>
public sealed record ModuleInfo(
    string Name,
    string FilePath,
    ModuleKind Kind,
    ModuleAst Ast,
    string? ConfigPath = null,
    string? SourceText = null,
    bool External = false,
    string? Target = null);
