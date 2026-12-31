namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// P2-15i: подстановка Record-схемы в платформенные типы, которые встречаются в
/// сигнатурах членов контейнеров со схемой (<see cref="QueryResultType"/>,
/// <see cref="TreeValueType"/>, <see cref="TreeRowType"/>,
/// <see cref="TreeRowCollectionType"/>).
///
/// В <c>platform-types.json</c> методы описаны без схемы:
/// <c>Выбрать() → ВыборкаИзРезультатаЗапроса</c>,
/// <c>Добавить() → СтрокаДереваЗначений</c>, <c>Владелец() → РезультатЗапроса</c>.
/// У контейнера со схемой возврат и параметры таких методов специализируются:
/// схема едет из аннотации (<c>Результат: РезультатЗапроса&lt;Данные&gt;</c>) в
/// результат каждого вызова. Общая для анализатора (проверки), completion
/// (<c>TypeMembers</c>) и форматирования сигнатур (<c>TypeText</c>).
///
/// Подстановка — только по точному имени платформенного типа: остальные типы
/// (примитивы, <c>Структура</c>, прочие контейнеры) остаются как есть.
/// </summary>
public static class QuerySchemaMap
{
    private const string SelectionName = "ВыборкаИзРезультатаЗапроса";

    /// <summary>
    /// Схема результата запроса: <c>ВыборкаИзРезультатаЗапроса</c> → выборка с
    /// этой схемой, <c>РезультатЗапроса</c> (например, возврат
    /// <c>Владелец()</c>) → сам результат со схемой. Union-альтернативы
    /// подставляются поэлементно.
    /// </summary>
    public static Type MapResult(Type t, QueryResultType result) => t switch
    {
        NamedType nt when Is(nt, SelectionName) => new QuerySelectionType(result.Row),
        NamedType nt when Is(nt, QueryResultType.RegistryName) => result,
        UnionType u => UnionType.Normalize(
            u.Alternatives.Select(a => MapResult(a, result)).ToList()),
        _ => t,
    };

    /// <summary>То же для сигнатуры метода (параметры и возврат).</summary>
    public static FunctionType MapResult(FunctionType fn, QueryResultType result) => fn with
    {
        Parameters = fn.Parameters.Select(p => MapResult(p, result)).ToArray(),
        Return = MapResult(fn.Return, result),
    };

    /// <summary>
    /// Схема дерева значений: <c>СтрокаДереваЗначений</c> → строка дерева со
    /// схемой, <c>ДеревоЗначений</c> → дерево со схемой,
    /// <c>КоллекцияСтрокДереваЗначений</c> → коллекция строк этой схемы.
    /// Union-альтернативы подставляются поэлементно
    /// (<c>ВыбратьСтроку() → СтрокаДереваЗначений | Неопределено</c>).
    /// </summary>
    public static Type MapTree(Type t, RecordType row) => t switch
    {
        NamedType nt when Is(nt, TreeRowType.RegistryName) => new TreeRowType(row),
        NamedType nt when Is(nt, TreeValueType.RegistryName) => new TreeValueType(row),
        NamedType nt when Is(nt, TreeRowCollectionType.RegistryName) =>
            new TreeRowCollectionType(row),
        UnionType u => UnionType.Normalize(
            u.Alternatives.Select(a => MapTree(a, row)).ToList()),
        _ => t,
    };

    /// <summary>То же для сигнатуры метода (параметры и возврат).</summary>
    public static FunctionType MapTree(FunctionType fn, RecordType row) => fn with
    {
        Parameters = fn.Parameters.Select(p => MapTree(p, row)).ToArray(),
        Return = MapTree(fn.Return, row),
    };

    private static bool Is(NamedType nt, string name)
        => nt.QualifiedName.Equals(name, StringComparison.OrdinalIgnoreCase);
}
