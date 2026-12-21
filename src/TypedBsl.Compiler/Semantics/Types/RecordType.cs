using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// Тип Record'а с полями и методами. Nominal — два Record'а с одинаковыми
/// полями несовместимы, если у них разные имена.
///
/// <see cref="Fields"/> — упорядочены (детерминированный порядок аргументов
/// конструктора). <see cref="Methods"/> — словарь по имени (метод lookup
/// по имени, порядок не важен).
///
/// В `IsCompatible` методы НЕ участвуют: два `Point` с одинаковыми полями
/// но разными наборами методов считаются совместимыми, если у target все
/// методы, которые он ожидает, есть в value. См. `TypeCompat`.
/// </summary>
public sealed record RecordType(
    string Name,
    IReadOnlyList<RecordField> Fields,
    IReadOnlyDictionary<string, FunctionType>? Methods,
    IReadOnlyDictionary<string, IReadOnlyList<string>>? MethodParamNames = null,
    int OptionalFieldCount = 0) : Type
{
    /// <summary>
    /// P3-7: сколько <b>хвостовых</b> полей имеют значение по умолчанию
    /// (<c>Record Point(X: Число, Y: Число = 0)</c> → 1). Конструктор `Новый`
    /// позиционный, поэтому пропускать можно только хвост. У производных
    /// Record'ов (`Расширить&lt;…&gt;`) всегда 0: их ctor-helper генерируется
    /// без значений по умолчанию.
    /// </summary>
    public int OptionalFieldCount { get; init; } = OptionalFieldCount;

    public IReadOnlyDictionary<string, FunctionType> MethodsOrEmpty =>
        Methods ?? EmptyMethods;

    private static readonly IReadOnlyDictionary<string, FunctionType> EmptyMethods
        = new Dictionary<string, FunctionType>();

    /// <summary>
    /// Текст типа: <c>Point{А: Число}</c>. У производного Record'а
    /// (<c>Расширить&lt;Point, {Цвет: Строка}&gt;</c>) схема уже целиком в имени,
    /// поэтому поля не дублируются — иначе подсказка/диагностика печатала бы
    /// одни и те же поля дважды (см. <see cref="DerivedRecords.IsDerivedName"/>).
    /// </summary>
    public override string ToString()
        => DerivedRecords.IsDerivedName(Name)
            ? Name
            : $"{Name}{{{string.Join(", ", Fields.Select(f => $"{f.Name}: {TypeText.Format(f.Type)}"))}}}";

    public RecordField? GetField(string name)
    {
        foreach (var f in Fields)
            if (f.Name.Equals(name, StringComparison.OrdinalIgnoreCase))
                return f;
        return null;
    }

    public FunctionType? GetMethod(string name)
        => MethodsOrEmpty.TryGetValue(name, out var m) ? m : null;

    /// <summary>Имена параметров метода (для подписей в LSP). Пусто, если неизвестны.</summary>
    public IReadOnlyList<string> GetMethodParamNames(string name)
        => MethodParamNames is not null && MethodParamNames.TryGetValue(name, out var names)
            ? names
            : System.Array.Empty<string>();
}

public sealed record RecordField(string Name, Type Type);
