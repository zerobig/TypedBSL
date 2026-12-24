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
    int OptionalFieldCount = 0,
    IReadOnlyList<string>? TypeParams = null) : Type
{
    /// <summary>
    /// P2-10: аргументы инстанцирования generic-Record'а
    /// (<c>Pair&lt;Число&gt;</c> → <c>[Число]</c>). <c>null</c> — обычный Record
    /// или сама generic-схема (<see cref="TypeParams"/>).
    ///
    /// Nominal-имя (<see cref="Type.Name"/>) у инстанса остаётся базовым
    /// (<c>Модуль.Pair</c>): helper-функции методов получают <c>__this</c> типа
    /// схемы, и без этого вызов <c>__typedbsl_record_Pair_M(this)</c> не сходился
    /// бы по имени.
    /// </summary>
    public IReadOnlyList<Type>? TypeArgs { get; init; }

    /// <summary>У Record'а есть параметры типа (<c>Рекорд Pair&lt;T&gt;</c>)?</summary>
    public bool IsGeneric => TypeParams is { Count: > 0 };

    /// <summary>
    /// P2-10: bounds generic-параметров схемы: <c>{ "T" → Число }</c> для
    /// <c>Рекорд Pair&lt;T: Число&gt;</c>. Параметры без bound'а отсутствуют.
    /// </summary>
    public IReadOnlyDictionary<string, Type>? TypeParamBounds { get; init; }

    /// <summary>
    /// P2-10: инстанцирование generic-схемы (<c>Pair&lt;Число&gt;</c>): поля и
    /// сигнатуры методов получают подстановку <c>T → Число</c>.
    /// <c>null</c>, если Record не generic или передано неверное число аргументов.
    /// </summary>
    public RecordType? Instantiate(IReadOnlyList<Type> typeArgs)
    {
        if (TypeParams is not { Count: > 0 } parameters || typeArgs.Count != parameters.Count)
            return null;

        var subst = new Dictionary<string, Type>(StringComparer.Ordinal);
        for (var i = 0; i < parameters.Count; i++)
            subst[parameters[i]] = typeArgs[i];

        var fields = new RecordField[Fields.Count];
        for (var i = 0; i < Fields.Count; i++)
            fields[i] = new RecordField(Fields[i].Name,
                TypeUnifier.Substitute(Fields[i].Type, subst));

        Dictionary<string, FunctionType>? methods = null;
        if (Methods is not null)
        {
            methods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);
            foreach (var (name, ft) in Methods)
                methods[name] = (FunctionType)TypeUnifier.Substitute(ft, subst);
        }

        return this with { Fields = fields, Methods = methods, TypeArgs = typeArgs };
    }
    /// <summary>
    /// P-3: «заготовка» схемы для fixpoint'а полей. Список полей и словари методов
    /// <b>изменяемые</b>: итерации fixpoint'а дозаполняют их на месте
    /// (<see cref="FillFieldsInPlace"/>, <see cref="FillMethodsInPlace"/>), поэтому
    /// identity <see cref="RecordType"/> между итерациями не меняется.
    ///
    /// Зачем: раньше каждая итерация создавала новый экземпляр, и тип поля
    /// указывал на Record предыдущей итерации (а тот — на позапрошлую). Из-за этого
    /// цепочка обращений `X.Б.А.Б.А…` упиралась в число итераций fixpoint'а, а не
    /// в реальную схему. Теперь поле ссылается на тот же самый экземпляр, и
    /// взаимная рекурсия (`A(Б: B)`, `B(А: A)`) разворачивается без ограничения.
    /// </summary>
    internal static RecordType CreateSkeleton(
        string name,
        IReadOnlyList<string>? typeParams = null,
        IReadOnlyDictionary<string, Type>? typeParamBounds = null,
        int optionalFieldCount = 0)
        => new(name,
            new List<RecordField>(),
            new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase),
            new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase),
            optionalFieldCount,
            typeParams)
        { TypeParamBounds = typeParamBounds };

    /// <summary>P-3: дозаполнение полей заготовки (см. <see cref="CreateSkeleton"/>).</summary>
    internal void FillFieldsInPlace(IReadOnlyList<RecordField> fields)
    {
        if (Fields is not List<RecordField> target)
            throw new InvalidOperationException(
                $"RecordType '{Name}' не поддерживает дозаполнение полей на месте.");
        target.Clear();
        target.AddRange(fields);
    }

    /// <summary>P-3: дозаполнение методов заготовки (см. <see cref="CreateSkeleton"/>).</summary>
    internal void FillMethodsInPlace(
        IReadOnlyDictionary<string, FunctionType>? methods,
        IReadOnlyDictionary<string, IReadOnlyList<string>>? paramNames)
    {
        if (Methods is not Dictionary<string, FunctionType> targetMethods)
            throw new InvalidOperationException(
                $"RecordType '{Name}' не поддерживает дозаполнение методов на месте.");

        targetMethods.Clear();
        if (methods is not null)
            foreach (var (name, method) in methods)
                targetMethods[name] = method;

        if (MethodParamNames is Dictionary<string, IReadOnlyList<string>> targetNames)
        {
            targetNames.Clear();
            if (paramNames is not null)
                foreach (var (name, names) in paramNames)
                    targetNames[name] = names;
        }
    }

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
    /// Печать — через <see cref="TypeText.FormatRecord"/>: там же обрыв рекурсии
    /// для самоссылающегося Record'а (P1-3b).
    /// </summary>
    public override string ToString() => TypeText.FormatRecord(this, null);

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
