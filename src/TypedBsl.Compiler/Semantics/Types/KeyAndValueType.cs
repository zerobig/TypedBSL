using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// Тип элемента итерации по <c>Соответствие&lt;K, V&gt;</c>: 1С-тип
/// <c>КлючИЗначение</c> с полями <c>Ключ</c> и <c>Значение</c>. Не является
/// <c>Структурой</c> — в 1С это отдельный тип (справка: обход <c>Соответствие</c>
/// даёт <c>КлючИЗначение</c>).
/// </summary>
public sealed record KeyAndValueType(Type Key, Type Value) : Type
{
    public override string ToString()
        => $"КлючИЗначение{{Ключ: {Key}, Значение: {Value}}}";
}
