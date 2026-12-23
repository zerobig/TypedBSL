using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// R3: кортеж — фиксированная позиционная последовательность типов
/// (<c>Кортеж&lt;Число, Строка&gt;</c>).
///
/// В рантайме 1С кортежей нет: значением остаётся обычный <c>Массив</c>
/// (создаётся литералом <c>[1, "а"]</c> с ожидаемым типом-кортежем). Тип живёт
/// только на этапе компиляции и даёт:
/// <list type="bullet">
/// <item>проверку числа и типов элементов литерала в позиции <c>Кортеж&lt;…&gt;</c>;</item>
/// <item>тип элемента по ЛИТЕРАЛЬНОМУ индексу: <c>Т[0]: Число</c>, <c>Т[1]: Строка</c>
/// (индекс вне диапазона — ошибка; не-литеральный индекс — <c>Type.Unknown</c>);</item>
/// <item>совместимость кортеж ↔ кортеж (одинаковая длина, поэлементно) и
/// кортеж → <c>Массив&lt;E&gt;</c> (все элементы совместимы с <c>E</c>).</item>
/// </list>
/// </summary>
public sealed record TupleType(IReadOnlyList<Type> Elements) : Type
{
    public int Arity => Elements.Count;

    public override string ToString()
        => $"Кортеж<{string.Join(", ", Elements)}>";
}
