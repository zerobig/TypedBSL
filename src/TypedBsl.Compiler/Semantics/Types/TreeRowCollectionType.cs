namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// P2-15i: <c>КоллекцияСтрокДереваЗначений&lt;Record&gt;</c> — коллекция строк
/// дерева со схемой (<c>Дерево.Строки</c>, <c>Стр.Строки</c>).
///
/// Нужна, чтобы <c>Дерево.Строки.Добавить()</c> / <c>Вставить(i)</c> /
/// <c>Получить(i)</c> / <c>[i]</c> / <c>Для Каждого</c> давали строку дерева со
/// схемой (<see cref="ElementType"/>), а не динамическое
/// <c>СтрокаДереваЗначений</c>: в рантайме коллекция — платформенная
/// <c>КоллекцияСтрокДереваЗначений</c>, а вид элемента известен только
/// компилятору (схема), поэтому совместимость с непараметризованной коллекцией —
/// gradual, в обе стороны.
/// </summary>
public sealed record TreeRowCollectionType(RecordType Row) : Type
{
    /// <summary>Имя типа в реестре платформы.</summary>
    public const string RegistryName = "КоллекцияСтрокДереваЗначений";

    /// <summary>Тип элемента коллекции — строка дерева со той же схемой.</summary>
    public TreeRowType ElementType => new(Row);

    public override string ToString() => $"{RegistryName}<{Row.Name}>";
}
