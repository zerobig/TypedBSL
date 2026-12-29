using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Platform;

/// <summary>
/// Метод платформенного типа (<c>Массив.Добавить</c>). <see cref="Type"/> — для
/// <c>CheckFunctionCallArgs</c>. <see cref="Params"/>/<see cref="ReturnType"/>/<see cref="Signature"/>
/// — для LSP (completion detail, hover, signature help).
/// </summary>
public sealed record PlatformMethod(
    string Name,
    string? NameEn,
    FunctionType Type,
    IReadOnlyList<PlatformParameter> Params,
    string ReturnTypeName,
    Type ReturnType,
    string Signature)
{
    /// <summary>
    /// Все варианты сигнатуры перегруженного метода из справки 1С (P2-7h).
    /// Пусто — сигнатура одна: <see cref="Params"/>/<see cref="Signature"/>;
    /// <see cref="Type"/> — всегда по основному (первому) варианту.
    /// </summary>
    public IReadOnlyList<PlatformSignature> Signatures { get; init; }
        = Array.Empty<PlatformSignature>();
}

/// <summary>
/// Конструктор платформенного типа (<c>Новый ОписаниеТипов(...)</c>,
/// <c>Новый КвалификаторыЧисла(...)</c>). <see cref="Type"/> — для проверки
/// аргументов в <c>SemanticAnalyzer.TypeOfNew</c>; <see cref="Params"/> и
/// <see cref="Signature"/> — для LSP (signature help, hover).
///
/// Данные — из <c>platform-types.json</c> (схема v3: <c>constructors</c>),
/// ручные правки — <c>platform-overrides.json</c> → <c>types.&lt;Имя&gt;.constructors</c>.
/// </summary>
public sealed record PlatformConstructor(
    FunctionType Type,
    IReadOnlyList<PlatformParameter> Params,
    string Signature);
