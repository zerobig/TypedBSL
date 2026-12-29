using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Query;

public sealed record SignatureParameterInfo(
    string Name,
    string TypeName,
    bool IsOptional,
    string? Default,
    int Start = -1,
    int End = -1,
    string? Documentation = null);

/// <summary>
/// Данные для LSP <c>textDocument/signatureHelp</c>.
/// <see cref="Signature"/> — строка вида <c>"СтрДлина(Строка: Строка): Число"</c>.
/// <see cref="Parameters"/> — для подсказки, какой параметр активен.
/// <see cref="ActiveParameter"/> — 0-based индекс текущего аргумента.
/// <see cref="Documentation"/> — bsldoc над объявлением (markdown) для
/// <c>SignatureInformation.documentation</c>; <c>null</c> — комментария нет
/// (платформенные методы, функции без bsldoc).
/// <see cref="Overloads"/> — все варианты перегруженной платформенной
/// сигнатуры (P2-7h: <c>Дата</c>, <c>ОткрытьФорму</c>, …); <c>null</c> — подпись
/// одна. Сам <see cref="Signature"/> — выбранный вариант,
/// <see cref="ActiveSignature"/> — его индекс в <see cref="Overloads"/>.
/// </summary>
public sealed record SignatureHelpData(
    string Signature,
    IReadOnlyList<SignatureParameterInfo> Parameters,
    int ActiveParameter,
    string? Documentation = null,
    IReadOnlyList<SignatureHelpData>? Overloads = null,
    int ActiveSignature = 0);
