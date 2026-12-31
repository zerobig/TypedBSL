using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// Проверка совместимости типов. Правило: <see cref="TypeVarType"/> совместим
/// только с самим собой (по имени) или с <see cref="UnknownType"/>.
/// Смысл: нельзя вернуть конкретное значение из generic-функции с типом-параметром
/// (<c>Функция Bad&lt;T&gt;(): T Возврат 5;</c> — ошибка), но можно вернуть
/// ту же переменную (<c>Возврат X</c> где <c>X: T</c>).
///
/// Record-типы: nominal — два Record'а с одинаковыми полями несовместимы,
/// если у них разные имена. Record совместим со StructType и с NamedType("Структура")
/// (record — расширение структуры), но не наоборот.
/// </summary>
public static class TypeCompat
{
    public static bool IsCompatible(Type target, Type value)
    {
        if (target is UnknownType || value is UnknownType) return true;
        if (target == value) return true;

        // P2-11/P4-21: NamedType("СправочникСсылка.X") → RecordType.
        // Внутри BuildXxx используются NamedType-ссылки (без circular в кэше);
        // в аннотации — RecordType (через MapNamed). IsCompatible должен
        // нормализовать перед сравнением, иначе `RecordType == NamedType` = false.
        if (target is NamedType tn && PlatformTypeFactory.IsPlatformRefType(tn.QualifiedName)
            && PlatformTypeFactory.ResolvePlatformType(tn.QualifiedName) is { } tnResolved)
            target = tnResolved;
        if (value is NamedType vn && PlatformTypeFactory.IsPlatformRefType(vn.QualifiedName)
            && PlatformTypeFactory.ResolvePlatformType(vn.QualifiedName) is { } vnResolved)
            value = vnResolved;
        if (target == value) return true;

        // R4: именованный тип — номинальный подтип базы. Значение именованного типа
        // сходится с базой (и с именованным типом того же тега — record-equality выше),
        // но не с другим тегом. База → именованный тип несовместима: значение
        // именованного типа можно получить только вернув его из функции с объявленным
        // именованным типом (точка утверждения).
        if (value is NamedTagType branched)
            return IsCompatible(target, branched.Base);
        if (target is NamedTagType)
            return false;

        // ОбъектМетаданных: любой вид совместим с общим типом
        // (`ОбъектМетаданных.Справочник` ⊑ `ОбъектМетаданных`). Обратное неверно:
        // сужение — только через `ТипЗнч(X) = Тип("ОбъектМетаданных.Справочник")`
        // (неявное сужение базового типа к виду запрещено — как в C#/TS).
        if (target is NamedType metadataBase
            && value is NamedType metadataKind
            && MetadataObjectTypes.IsBase(metadataBase.QualifiedName)
            && MetadataObjectTypes.TryGetKind(metadataKind.QualifiedName, out _))
            return true;

        // TypeVar с bound ковариантен своему bound'у:
        //   T: Bound ⊑ Bound
        // Обратное неверно: Bound ⊄ T: Bound (нельзя положить произвольный
        // Point в слот T: Point — T может быть более узким подтипом).
        if (value is TypeVarType { Bound: not null } vtv)
            return IsCompatible(target, vtv.Bound);

        // Union-правила — ДО TypeVar-guard, ПОСЛЕ TypeVar-unwrap.
        //
        // Причина: `IsCompatible(T|U, T)` (value = TypeVar, target = union)
        // — это `Возврат X` из generic-функции `F<T>(): T | U`, где `X: T`.
        // TypeVar-guard ниже вернул бы `false` (TypeVar в value-позиции),
        // но семантически `T` покрыт альтернативой `T` — должно быть `true`.
        //
        // TypeVar-guard остаётся после union-правил и корректно ловит случаи
        // target-позиции: `IsCompatible(T, X)`, `IsCompatible(T, Union([...]))`
        // — там `IsCompatible` рекурсивно дойдёт до guard'а на `IsCompatible(T, alt)`.

        // Union в value-позиции: каждый альтернатив должен быть совместим с target.
        if (value is UnionType uv)
            return uv.Alternatives.All(v => IsCompatible(target, v));

        // Union в target-позиции: permissive — достаточно одного альтернатива.
        // Порядок после value-union: для IsCompatible(A|B, A|B) сначала
        // All(A|B → Any(alt → compat)), что даёт true, а не Any(A|B → All(...)).
        if (target is UnionType ut)
            return ut.Alternatives.Any(t => IsCompatible(t, value));

        // TypeVar без bound или в позиции target — несовместим со всем,
        // кроме самого себя (record-равенство сработало выше) и Unknown.
        if (target is TypeVarType || value is TypeVarType) return false;

        // R7: литеральный тип совместим со своей базой (значение "pickup"
        // передаётся туда, где ждут Строку), но не наоборот: Строка в
        // литеральный тип не идёт. Равные литералы отсеяны record-equality выше,
        // разные — сюда и получают false.
        if (target is LiteralType || value is LiteralType)
        {
            if (value is LiteralType litValue && target is not LiteralType)
                return IsCompatible(target, litValue.Base);
            return false;
        }

        // P2-12b: TableType — номинальное равенство по Name (TS конкретного
        // объекта). Не совместим с NamedType("ТаблицаЗначений") — это другой
        // концепт (см. limitations.md).
        if (target is TableType && value is TableType)
            return false;   // record-equality уже отсеял равные; разные — false
        if (target is TableType || value is TableType)
            return false;

        if (target is FunctionType ft && value is FunctionType fv)
            return IsFunctionCompatible(ft, fv);

        if (target is NamedType tnt && tnt.QualifiedName == "Массив" && value is ArrayType)
            return true;
        if (target is NamedType tntt && tntt.QualifiedName == "Массив" && value is TupleType)
            return true;
        if (target is ArrayType && value is NamedType vnt && vnt.QualifiedName == "Массив")
            return true;
        if (target is ArrayType tat && value is ArrayType tav)
            return IsCompatible(tat.Element, tav.Element);

        // R3: кортежи. Кортеж ↔ кортеж — одинаковая длина и поэлементная
        // совместимость. В рантайме кортеж — Массив, поэтому он совместим с
        // Массив<E> (все элементы совместимы с E) и с NamedType("Массив").
        if (target is TupleType ttuple && value is TupleType vtuple)
        {
            if (ttuple.Arity != vtuple.Arity) return false;
            for (var i = 0; i < ttuple.Arity; i++)
                if (!IsCompatible(ttuple.Elements[i], vtuple.Elements[i]))
                    return false;
            return true;
        }
        if (target is ArrayType tartuple && value is TupleType vartuple)
            return vartuple.Elements.All(e => IsCompatible(tartuple.Element, e));
        // MapType ↔ MapType — ковариантность по K и V
        if (target is MapType tmt && value is MapType tmv)
            return IsCompatible(tmt.Key, tmv.Key) && IsCompatible(tmt.Value, tmv.Value);

        // Named("Соответствие") ↔ MapType — как Named("Массив") ↔ ArrayType
        if (target is NamedType tmtn && tmtn.QualifiedName == "Соответствие" && value is MapType)
            return true;
        if (target is MapType && value is NamedType vmtn && vmtn.QualifiedName == "Соответствие")
            return true;

        // P2-15a: ТаблицаЗначений<T> ↔ NamedType("ТаблицаЗначений") — как
        // Массив<T> ↔ NamedType("Массив"): схема совместима с динамикой в обе
        // стороны (gradual: схема → «таблица вообще», «таблица вообще» → схема).
        if (target is ValueTableType tvt
            && value is NamedType vvt
            && vvt.QualifiedName.Equals("ТаблицаЗначений", StringComparison.OrdinalIgnoreCase))
            return true;
        if (target is NamedType tvt2
            && tvt2.QualifiedName.Equals("ТаблицаЗначений", StringComparison.OrdinalIgnoreCase)
            && value is ValueTableType)
            return true;
        // Схема ↔ схема — по совместимости строк (Record'ы: имя + поля).
        if (target is ValueTableType tvt3 && value is ValueTableType vvt3)
            return IsCompatible(tvt3.Row, vvt3.Row);

        // P2-15b: ВыборкаИзРезультатаЗапроса<T> ↔ NamedType("ВыборкаИзРезультатаЗапроса")
        // — как ТаблицаЗначений<T>: gradual в обе стороны (схема → «выборка
        // вообще», «выборка вообще» → схема). Это и есть объявление контракта:
        // `Выборка: ВыборкаИзРезультатаЗапроса<Строка> = Запрос.Выполнить().Выбрать();`
        // — справа платформенная выборка без схемы.
        if (target is QuerySelectionType tqs
            && value is NamedType vqs
            && vqs.QualifiedName.Equals("ВыборкаИзРезультатаЗапроса", StringComparison.OrdinalIgnoreCase))
            return true;
        if (target is NamedType tqs2
            && tqs2.QualifiedName.Equals("ВыборкаИзРезультатаЗапроса", StringComparison.OrdinalIgnoreCase)
            && value is QuerySelectionType)
            return true;
        // Схема ↔ схема — по совместимости строк.
        if (target is QuerySelectionType tqs3 && value is QuerySelectionType vqs3)
            return IsCompatible(tqs3.Row, vqs3.Row);

        // P2-15i: РезультатЗапроса<T> ↔ NamedType("РезультатЗапроса") — gradual в
        // обе стороны, как ТаблицаЗначений<T>: схема результата объявляется
        // аннотацией, а справа стоит платформенный `Запрос.Выполнить()` без схемы.
        if (target is QueryResultType && IsNamed(value, QueryResultType.RegistryName))
            return true;
        if (IsNamed(target, QueryResultType.RegistryName) && value is QueryResultType)
            return true;
        // Схема ↔ схема — по совместимости строк.
        if (target is QueryResultType tqr3 && value is QueryResultType vqr3)
            return IsCompatible(tqr3.Row, vqr3.Row);

        // P2-15i: дерево значений по группировкам, его строка и коллекция строк —
        // те же правила: gradual к непараметризованному платформенному типу в обе
        // стороны плюс совместимость схем. Между собой строка дерева и Record
        // несовместимы (в рантайме это разные типы), между деревом и таблицей
        // значений — тоже (разные платформенные объекты).
        if (target is TreeValueType && IsNamed(value, TreeValueType.RegistryName))
            return true;
        if (IsNamed(target, TreeValueType.RegistryName) && value is TreeValueType)
            return true;
        if (target is TreeValueType tvtTree && value is TreeValueType vvtTree)
            return IsCompatible(tvtTree.Row, vvtTree.Row);

        if (target is TreeRowType && IsNamed(value, TreeRowType.RegistryName))
            return true;
        if (IsNamed(target, TreeRowType.RegistryName) && value is TreeRowType)
            return true;
        if (target is TreeRowType trt3 && value is TreeRowType vrt3)
            return IsCompatible(trt3.Row, vrt3.Row);

        if (target is TreeRowCollectionType && IsNamed(value, TreeRowCollectionType.RegistryName))
            return true;
        if (IsNamed(target, TreeRowCollectionType.RegistryName) && value is TreeRowCollectionType)
            return true;
        if (target is TreeRowCollectionType trc3 && value is TreeRowCollectionType vrc3)
            return IsCompatible(trc3.Row, vrc3.Row);

        // P2-16c: КоллекцияОбъектовМетаданных<Вид> ↔ NamedType("КоллекцияОбъектовМетаданных")
        // — как ТаблицаЗначений<T>: в рантайме это одна и та же платформенная
        // коллекция, вид известен только компилятору, поэтому gradual в обе стороны.
        if (target is MetadataCollectionType tmc
            && value is NamedType vmc
            && vmc.QualifiedName.Equals(MetadataCollectionType.RegistryName, StringComparison.OrdinalIgnoreCase))
            return true;
        if (target is NamedType tmc2
            && tmc2.QualifiedName.Equals(MetadataCollectionType.RegistryName, StringComparison.OrdinalIgnoreCase)
            && value is MetadataCollectionType)
            return true;
        // Коллекция ↔ коллекция — по виду объектов метаданных.
        if (target is MetadataCollectionType tmc3 && value is MetadataCollectionType vmc3)
            return tmc3.Kind.Kind.Equals(vmc3.Kind.Kind, StringComparison.OrdinalIgnoreCase);

        // КлючИЗначение — ковариантность по Ключ и Значение.
        if (target is KeyAndValueType tkv && value is KeyAndValueType vkv)
            return IsCompatible(tkv.Key, vkv.Key) && IsCompatible(tkv.Value, vkv.Value);

        // ───────────── Record ─────────────

        if (target is RecordType rt && value is RecordType rv)
        {
            // Nominal: имя Record'а (включая модуль) — его идентичность.
            //
            // Поля структурно НЕ сравниваются: рекурсивные Record'ы
            // (`Record Node(Next: Node | Неопределено)`) в fixpoint-снапшотах
            // (P1-3b) различаются только глубиной вложенности, и структурное
            // сравнение ложно отвергало бы один и тот же тип.
            if (!rt.Name.Equals(rv.Name, StringComparison.OrdinalIgnoreCase))
                return false;

            // P2-10: инстансы generic-Record'а (`Pair<Число>` / `Pair<Строка>`)
            // различаются аргументами типа. Схема (`TypeArgs == null`) совместима
            // с любым инстансом: `__this` в helper'ах методов Record'а объявлен
            // типом схемы, а фактически приходит инстанс.
            if (rt.TypeArgs is null || rv.TypeArgs is null)
                return true;
            if (rt.TypeArgs.Count != rv.TypeArgs.Count)
                return false;
            for (var i = 0; i < rt.TypeArgs.Count; i++)
                if (!IsCompatible(rt.TypeArgs[i], rv.TypeArgs[i]))
                    return false;
            return true;
        }

        // PlatformType — номинальный по имени; поля (стандартные + реквизиты)
        // проверяются, если известны у обеих сторон.
        if (target is PlatformType tpt && value is PlatformType vpt)
        {
            if (!tpt.Name.Equals(vpt.Name, StringComparison.OrdinalIgnoreCase))
                return false;
            foreach (var f in tpt.Fields)
            {
                var vf = vpt.GetField(f.Name);
                if (vf is null) return false;
                if (!IsCompatible(f.Type, vf.Type)) return false;
            }
            return true;
        }

        if (target is StructType stRec && value is RecordType rvRec)
        {
            foreach (var (k, tt) in stRec.Fields)
            {
                var vf = rvRec.GetField(k);
                if (vf is null) return false;
                if (!IsCompatible(tt, vf.Type)) return false;
            }
            return true;
        }

        if (target is RecordType && value is StructType) return false;

        if (target is NamedType nts_rec
            && nts_rec.QualifiedName == "Структура"
            && value is RecordType)
            return true;

        if (target is RecordType
            && value is NamedType nvs_rec
            && nvs_rec.QualifiedName == "Структура")
            return false;

        // ───────────── StructType (без Record) ─────────────

        if (target is NamedType nts && nts.QualifiedName == "Структура" && value is StructType)
            return true;
        if (target is StructType && value is NamedType nvs && nvs.QualifiedName == "Структура")
            return true;

        if (target is StructType ts && value is StructType vs)
        {
            foreach (var (k, tt) in ts.Fields)
            {
                if (!vs.Fields.TryGetValue(k, out var vt)) return false;
                if (!IsCompatible(tt, vt)) return false;
            }
            return true;
        }

        return false;
    }

    private static bool IsFunctionCompatible(FunctionType expected, FunctionType actual)
    {
        if (expected.Parameters.Count != actual.Parameters.Count) return false;
        for (int i = 0; i < expected.Parameters.Count; i++)
            if (!IsCompatible(actual.Parameters[i], expected.Parameters[i])) return false;
        return IsCompatible(expected.Return, actual.Return);
    }

    /// <summary>
    /// P2-15i: непараметризованный платформенный тип по имени
    /// (<c>NamedType("ДеревоЗначений")</c> и т.п.) — для gradual-совместимости
    /// со схемой в обе стороны.
    /// </summary>
    private static bool IsNamed(Type t, string name)
        => t is NamedType nt
            && nt.QualifiedName.Equals(name, StringComparison.OrdinalIgnoreCase);
}
