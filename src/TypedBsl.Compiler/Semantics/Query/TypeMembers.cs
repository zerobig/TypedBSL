using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Query;

public enum MemberKind { Field, Property, Method }

/// <summary>Член типа для completion: имя, тип (для Method — <see cref="FunctionType"/>), вид.</summary>
/// <param name="Detail">
/// Готовый текст для <c>CompletionItem.detail</c>. <c>null</c> — клиент берёт
/// <see cref="Signature"/>, а если и его нет — <see cref="Type"/>.ToString().
/// Нужен там, где тип надо показать в «человеческом» виде (колонки
/// <c>ТаблицаЗначений</c>: <c>Число</c>, <c>Любой</c> — см. P2-8b).
/// </param>
/// <param name="Documentation">
/// Документация члена (bsldoc над объявлением, markdown) для
/// <c>CompletionItem.documentation</c>. <c>null</c> — комментария нет
/// (платформенные члены, поля Record'ов, переменные).
/// </param>
public sealed record MemberInfo(
    string Name,
    Type Type,
    MemberKind Kind,
    string? Signature = null,
    string? Detail = null,
    string? Documentation = null);

/// <summary>
/// Члены типа для completion после <c>.</c>.
/// Records → поля + методы; Struct → поля; Array/Map/Named → платформенные методы;
/// TypeVar с bound → члены bound.
///
/// <see cref="UnionType"/> → пусто (by design): пользователь должен сначала
/// сузить тип (narrowing через <c>ЭтоТипЗнч</c> / <c>Выбор</c>). Показывать
/// пересечение членов опасно — пользователь может вызвать метод, отсутствующий
/// у одной из альтернатив.
///
/// <see cref="PrimitiveType"/> → пусто: методы примитивов (Строка.Длина, Дата.Год)
/// в реестре не описаны. Отдельная задача.
/// </summary>
public static class TypeMembers
{
    /// <param name="localModule">
    /// Имя текущего модуля — чтобы в сигнатурах методов Record'ы этого модуля
    /// печатались без префикса (<see cref="TypeText.Format(Type, string?)"/>).
    /// </param>
    public static IEnumerable<MemberInfo> MembersOf(Type type, string? localModule = null) => type switch
    {
        RecordType rt => RecordMembers(rt, localModule),
        PlatformType pt => PlatformTypeMembers(pt),
        TableType tt => TableMembers(tt, localModule),
        StructType st => st.Fields.Select(kv =>
            new MemberInfo(kv.Key, kv.Value, MemberKind.Field)),
        KeyAndValueType kv => new[]
        {
            new MemberInfo("Ключ", kv.Key, MemberKind.Field),
            new MemberInfo("Значение", kv.Value, MemberKind.Field),
        },
        ArrayType at => PlatformMembersOf("Массив", at),
        // R3: кортеж в рантайме — Массив: методы/свойства те же.
        TupleType => PlatformMembersOf("Массив"),
        // R4: именованный тип прозрачен — члены базового типа.
        NamedTagType bp => MembersOf(bp.Base, localModule),
        // R7: литеральный тип прозрачен — члены базы (Строка).
        LiteralType lit => MembersOf(lit.Base, localModule),
        MapType mt => PlatformMembersOf("Соответствие", mt),
        // P2-15a: ТаблицаЗначений<Record> — те же методы/свойства, что у
        // платформенной ТаблицаЗначений (строка-схема известна из типа и в
        // списке членов не нужна — её поля видны на переменной строки).
        ValueTableType => PlatformMembersOf("ТаблицаЗначений"),
        // P2-15b: ВыборкаИзРезультатаЗапроса<Record> — поля Record-схемы (колонки
        // запроса) + методы/свойства платформенной выборки.
        QuerySelectionType qs => QuerySelectionMembers(qs),
        // P2-15i: РезультатЗапроса<Record> — методы/свойства платформенного
        // результата запроса; схема видна в типах возврата (`Выбрать()` →
        // выборка со схемой, `Выгрузить()` — таблица/дерево со схемой).
        QueryResultType qr => PlatformMembersOf(QueryResultType.RegistryName,
            map: t => QuerySchemaMap.MapResult(t, qr)),
        // Дерево значений по группировкам: те же методы/свойства, что у
        // платформенного ДеревоЗначений, но `Строки` — коллекция строк схемы.
        TreeValueType tv => PlatformMembersOf(TreeValueType.RegistryName,
            map: t => QuerySchemaMap.MapTree(t, tv.Row)),
        // Строка дерева — поля Record-схемы (колонки) + реквизиты строки
        // (`Родитель`, `Строки`, `Уровень()`, `Владелец()`).
        TreeRowType tr => TreeRowMembers(tr),
        TreeRowCollectionType tc => PlatformMembersOf(TreeRowCollectionType.RegistryName,
            map: t => QuerySchemaMap.MapTree(t, tc.Row)),
        // P2-16c: коллекция объектов метаданных одного вида — методы/свойства
        // платформенной КоллекцияОбъектовМетаданных. Имена объектов конфигурации
        // этого вида добавляет LSP-слой (TypeInfoProvider: нужна выгрузка проекта).
        MetadataCollectionType => PlatformMembersOf(MetadataCollectionType.RegistryName),
        NamedType nt when PlatformTypeFactory.IsPlatformRefType(nt.QualifiedName) =>
            PlatformTypeFactory.ResolvePlatformType(nt.QualifiedName) is { } prt
                ? PlatformTypeMembers(prt)
                : PlatformMembersOf(nt.QualifiedName),
        NamedType nt => PlatformMembersOf(nt.QualifiedName),
        TypeVarType tv when tv.Bound is not null => MembersOf(tv.Bound, localModule),
        UnionType ut => UnionSingleMember(ut, localModule),
        _ => Enumerable.Empty<MemberInfo>(),
    };

    private static IEnumerable<MemberInfo> TableMembers(TableType tt, string? localModule)
    {
        foreach (var c in tt.Columns)
            yield return new MemberInfo(c.Name, c.Type, MemberKind.Field);
        foreach (var (name, type) in tt.Methods)
            yield return new MemberInfo(name, type, MemberKind.Method,
                Signature: BuildRecordMethodSignature(name, type, null, localModule));
    }

    private static IEnumerable<MemberInfo> UnionSingleMember(UnionType ut, string? localModule)
    {
        var nonPrimitive = ut.Alternatives
            .Where(a => a is not PrimitiveType { Kind: PrimitiveKind.Undefined or PrimitiveKind.Null })
            .ToList();
        if (nonPrimitive.Count != 1) return Enumerable.Empty<MemberInfo>();
        return MembersOf(nonPrimitive[0], localModule);
    }

    /// <summary>
    /// P2-15b: члены выборки запроса со схемой — сначала колонки-поля Record'а
    /// (как у <see cref="RecordType"/>), затем методы платформенной
    /// <c>ВыборкаИзРезультатаЗапроса</c>. Wildcard-свойство <c>&lt;Имя поля&gt;</c>
    /// из реестра не показывается: его заменяют поля схемы.
    /// </summary>
    private static IEnumerable<MemberInfo> QuerySelectionMembers(QuerySelectionType qs)
    {
        foreach (var f in qs.Row.Fields)
            yield return new MemberInfo(f.Name, f.Type, MemberKind.Field);
        foreach (var m in PlatformMembersOf("ВыборкаИзРезультатаЗапроса"))
            yield return m;
    }

    /// <summary>
    /// P2-15i: члены строки дерева значений со схемой — сначала колонки-поля
    /// Record'а (как у <see cref="QuerySelectionType"/>), затем реквизиты
    /// платформенной <c>СтрокаДереваЗначений</c> с подстановкой схемы
    /// (<c>Строки</c> → коллекция строк схемы, <c>Владелец()</c> → дерево со
    /// схемой). <c>Родитель</c> печатается как
    /// <c>СтрокаДереваЗначений&lt;Данные&gt; | Неопределено</c> — у корневой
    /// строки родителя нет. Wildcard-свойство <c>&lt;Имя колонки&gt;</c> из
    /// реестра не показывается: его заменяют поля схемы.
    /// </summary>
    private static IEnumerable<MemberInfo> TreeRowMembers(TreeRowType row)
    {
        foreach (var f in row.Row.Fields)
            yield return new MemberInfo(f.Name, f.Type, MemberKind.Field);

        foreach (var m in PlatformMembersOf(TreeRowType.RegistryName,
                     map: t => QuerySchemaMap.MapTree(t, row.Row)))
        {
            // Поле схемы перекрывает одноимённый реквизит строки дерева.
            if (row.Row.Fields.Any(f => f.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase)))
                continue;
            yield return m.Name.Equals("Родитель", StringComparison.OrdinalIgnoreCase)
                ? m with { Type = row.ParentType }
                : m;
        }
    }

    private static IEnumerable<MemberInfo> RecordMembers(RecordType rt, string? localModule)
    {
        foreach (var f in rt.Fields)
            yield return new MemberInfo(f.Name, f.Type, MemberKind.Field);
        if (rt.Methods is not null)
            foreach (var (name, type) in rt.Methods)
                yield return new MemberInfo(name, type, MemberKind.Method,
                    Signature: BuildRecordMethodSignature(
                        name, type, rt.GetMethodParamNames(name), localModule));
    }

    private static IEnumerable<MemberInfo> PlatformTypeMembers(PlatformType pt)
    {
        foreach (var f in pt.Fields)
            yield return new MemberInfo(f.Name, f.Type, MemberKind.Field);
        foreach (var (name, type) in pt.Methods)
        {
            var sig = pt.GetMethodInfo(name)?.Signature
                ?? BuildRecordMethodSignature(name, type);
            yield return new MemberInfo(name, type, MemberKind.Method, Signature: sig);
        }
    }

    private static string BuildRecordMethodSignature(
        string name, FunctionType ft, IReadOnlyList<string>? paramNames = null,
        string? localModule = null)
    {
        // Типы параметров/возврата — в краткой форме (Record по имени, а не
        // списком полей): сигнатура в подсказке должна читаться одной строкой.
        var parts = ft.Parameters
            .Select((p, i) => $"{ParamName(paramNames, i)}: {TypeText.FormatShort(p, localModule)}")
            .ToList();
        return $"{name}({string.Join(", ", parts)}): {TypeText.FormatShort(ft.Return, localModule)}";
    }

    /// <summary>
    /// Сигнатура экспортированной функции модуля для completion после
    /// <c>Модуль.|</c>: <c>Ф(П: Тип): Возврат</c> (имена параметров — из
    /// объявления, если известны).
    /// </summary>
    public static string BuildFunctionSignature(
        string name, FunctionType ft, IReadOnlyList<string>? paramNames = null,
        string? localModule = null)
        => BuildRecordMethodSignature(name, ft, paramNames, localModule);

    private static string ParamName(IReadOnlyList<string>? names, int i)
        => names is not null && i < names.Count ? names[i] : $"a{i}";

    /// <param name="map">
    /// P2-15i: подстановка схемы в тип члена (<see cref="QuerySchemaMap"/>) — для
    /// контейнеров со схемой: <c>Дерево.Строки</c> → коллекция строк схемы,
    /// <c>Выбрать()</c> → выборка со схемой. <c>null</c> — типы как в реестре.
    /// </param>
    private static IEnumerable<MemberInfo> PlatformMembersOf(
        string typeName, Type? containerType = null, Func<Type, Type>? map = null)
    {
        if (!PlatformTypeRegistry.TryGet(typeName, out var pt)) yield break;
        foreach (var (name, method) in pt.Methods)
            yield return new MemberInfo(name, map?.Invoke(method.Type) ?? method.Type, MemberKind.Method,
                Signature: containerType is null
                    ? method.Signature
                    : PlatformTypeRegistry.SubstitutePlaceholders(method.Signature, containerType));

        // Свойства платформенного типа (Запрос.Текст, Запрос.Параметры, ...) — из
        // platform-types.json (`properties`). Раньше показывались только методы.
        // Wildcard-ключи (`<Имя поля>`, `<Имя ключа>`, `<Имя колонки>`) — шаблоны
        // «произвольное имя», а не члены: в completion их не показываем
        // (так же фильтрует PlatformTypeFactory.SpecializeProperties).
        foreach (var (name, rawType) in pt.Properties)
        {
            if (name.Length == 0 || name.Contains('<')) continue;
            var propertyType = TypeConversion.FromName(rawType);
            yield return new MemberInfo(name,
                map?.Invoke(propertyType) ?? propertyType, MemberKind.Property);
        }
    }
}
