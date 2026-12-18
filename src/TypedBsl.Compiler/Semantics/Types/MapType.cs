using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// Тип <c>Соответствие&lt;K, V&gt;</c>: словарь с ключами типа <c>K</c>
/// и значениями типа <c>V</c>. K и V независимы — в 1С ключ может быть
/// любого типа (Строка, Число, Дата, ссылка), не только строкой.
///
/// <see cref="ElementType"/> — тип элемента при итерации
/// <c>Для Каждого Пара Из M</c>: <see cref="KeyAndValueType"/> (1С-тип
/// <c>КлючИЗначение</c> с полями <c>Ключ</c> и <c>Значение</c>).
/// Это совпадает с runtime-формой 1С: элемент `Соответствие` при обходе
/// — `КлючИЗначение` с полями `Ключ` и `Значение`.
///
/// Аннотация <c>Соответствие</c> (без параметров) — <c>NamedType("Соответствие")</c>,
/// совместима с любым <see cref="MapType"/> (как <c>Массив</c> с <c>ArrayType</c>).
/// </summary>
public sealed record MapType(Type Key, Type Value) : Type
{
    public override string ToString() => $"Соответствие<{Key}, {Value}>";

    /// <summary>
    /// Тип элемента итерации: <c>КлючИЗначение{Ключ: K, Значение: V}</c>.
    /// Используется в <c>Для Каждого</c> для декларации переменной цикла.
    /// </summary>
    public KeyAndValueType ElementType => new(Key, Value);
}
