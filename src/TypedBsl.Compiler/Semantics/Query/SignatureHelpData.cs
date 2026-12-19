using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Query;

public sealed record SignatureParameterInfo(
    string Name,
    string TypeName,
    bool IsOptional,
    string? Default,
    int Start = -1,
    int End = -1);

/// <summary>
/// Данные для LSP <c>textDocument/signatureHelp</c>.
/// <see cref="Signature"/> — строка вида <c>"СтрДлина(Строка: Строка): Число"</c>.
/// <see cref="Parameters"/> — для подсказки, какой параметр активен.
/// <see cref="ActiveParameter"/> — 0-based индекс текущего аргумента.
/// </summary>
public sealed record SignatureHelpData(
    string Signature,
    IReadOnlyList<SignatureParameterInfo> Parameters,
    int ActiveParameter);
