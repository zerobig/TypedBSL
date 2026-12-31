using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// P4-3: единый резолвер <c>TypeRef</c> → <see cref="Type"/>.
///
/// До него логика резолва аннотаций была в четырёх копиях
/// (<c>SemanticAnalyzer.ResolveTypeRef</c>, <c>ResolveTypeRefWithRecords</c>,
/// <c>ProjectSymbolTable.Build.Resolve</c>, <c>TypeConversion.FromRef</c>), и
/// правка одной требовала grep'ать остальные. Теперь общий конвейер здесь, а
/// места вызова различаются только колбэками:
///   - <c>lookupLocalRecord</c> — локальный Record по простому имени
///     (<c>Point</c>); <c>null</c> — Records не поддерживаются;
///   - <c>lookupQualifiedRecord</c> — Record по квалифицированному имени
///     (<c>A.Point</c> — как <see cref="QualifiedName.ToString"/>);
///   - <c>resolveDefinedType</c> — <c>ОпределяемыйТип.X</c> из метаданных;
///   - <c>report</c> — диагностика (span, сообщение, код — <see cref="DiagnosticCodes"/>;
///     в <c>ProjectSymbolTable</c> её не собирают: ошибки аннотаций уже выдал
///     семантический анализ самого модуля);
///   - <c>finalize</c> — постобработка результата, полученного от
///     <see cref="TypeConversion"/> (в анализаторе — <c>EnrichWithMetadata</c> +
///     <c>CheckResolvedType</c>).
///
/// Общее (не зависит от места вызова): unions, generic-параметры, производные
/// Records (<c>Расширить</c>/<c>ТолькоПоля</c>/<c>БезПолей</c>),
/// <c>Массив&lt;T&gt;</c>, <c>Соответствие&lt;K, V&gt;</c>,
/// <c>ТаблицаЗначений&lt;Record&gt;</c>, инстанцирование generic-Records.
/// </summary>
public sealed class TypeRefResolver
{
    private static readonly Action<SourceSpan, string, string> NoReport = static (_, _, _) => { };

    private readonly Func<string, RecordType?>? _lookupLocalRecord;
    private readonly Func<string, RecordType?>? _lookupQualifiedRecord;
    private readonly Func<string, TypeAlias?>? _lookupLocalAlias;
    private readonly Func<string, TypeAlias?>? _lookupQualifiedAlias;
    private readonly Func<string, Type?>? _resolveDefinedType;
    private readonly Action<SourceSpan, string, string> _report;
    private readonly Func<TypeRef?, Type, Type>? _finalize;

    public TypeRefResolver(
        Func<string, RecordType?>? lookupLocalRecord = null,
        Func<string, RecordType?>? lookupQualifiedRecord = null,
        Func<string, Type?>? resolveDefinedType = null,
        Action<SourceSpan, string, string>? report = null,
        Func<TypeRef?, Type, Type>? finalize = null,
        Func<string, TypeAlias?>? lookupLocalAlias = null,
        Func<string, TypeAlias?>? lookupQualifiedAlias = null)
    {
        _lookupLocalRecord = lookupLocalRecord;
        _lookupQualifiedRecord = lookupQualifiedRecord;
        _resolveDefinedType = resolveDefinedType;
        _report = report ?? NoReport;
        _finalize = finalize;
        _lookupLocalAlias = lookupLocalAlias;
        _lookupQualifiedAlias = lookupQualifiedAlias;
    }

    public Type Resolve(
        TypeRef? tref,
        IReadOnlySet<string>? typeVars = null,
        IReadOnlyDictionary<string, Type>? typeVarBounds = null)
    {
        if (tref is UnionTypeRef union)
            return UnionType.Normalize(
                union.Alternatives
                    .Select(a => Resolve(a, typeVars, typeVarBounds))
                    .ToArray());

        // P2-17: функциональный тип и структурный литерал — параметры/поля/возврат
        // резолвятся тем же конвейером, что и обычные аннотации. Раньше весь
        // FunctionTypeRef уходил в ResolveFallback (`TypeConversion.FromRef`), где
        // Record'ы не ищутся: `(Заказ) => Число` давало `NamedType("Заказ")`, и
        // вызов хендлера ругался «ожидается 'Заказ', получено 'Заказ{…}'».
        if (tref is FunctionTypeRef fn)
            return new FunctionType(
                fn.Parameters.Select(p => Resolve(p, typeVars, typeVarBounds)).ToArray(),
                Resolve(fn.Return, typeVars, typeVarBounds));

        if (tref is StructTypeRef st)
            return new StructType(st.Fields.ToDictionary(
                kv => kv.Key,
                kv => Resolve(kv.Value, typeVars, typeVarBounds),
                StringComparer.Ordinal));

        // R7: строковый литерал в позиции типа — литеральный тип: `"pickup"`,
        // `"pickup" | "delivery"`. Имя поля в аргументах БезПолей/ТолькоПоля и
        // тег ИменованныйТип разбираются до рекурсии (DerivedRecords /
        // TypeRefResolver.ResolveNamed), сюда литерал доходит только как тип.
        if (tref is StringLiteralTypeRef literal)
            return new LiteralType(literal.Value);

        if (tref is NamedTypeRef badq
            && badq.Name.Parts.Count > 1
            && (badq.Name.Parts[0] == "Неопределено" || badq.Name.Parts[0] == "Null"))
        {
            _report(badq.Span,
                $"'{badq.Name.Parts[0]}' не может быть квалифицированным именем типа",
                DiagnosticCodes.InvalidDeclaration);
            return Type.Unknown;
        }

        return ResolveNamed(tref, typeVars, typeVarBounds)
            ?? ResolveFallback(tref, typeVars, typeVarBounds);
    }

    /// <summary>
    /// Именованные ссылки: generic-параметры, производные Record'ы,
    /// <c>ОпределяемыйТип</c>, контейнеры (<c>Массив</c>, <c>Соответствие</c>,
    /// <c>ТаблицаЗначений</c>) и Records (квалифицированные и локальные).
    /// <c>null</c> — не обработано, нужен <see cref="ResolveFallback"/>.
    /// </summary>
    private Type? ResolveNamed(
        TypeRef? tref,
        IReadOnlySet<string>? typeVars,
        IReadOnlyDictionary<string, Type>? typeVarBounds)
    {
        if (tref is not NamedTypeRef named) return null;

        var name = named.Name.ToString();

        // P-6: Self-тип Record'а (`ЭтотТип`) вне объявления Record'а уже
        // диагностирован проходом SelfTypeSubstitutePass — здесь только гасим
        // каскад «Неизвестный тип 'ЭтотТип'». Внутри Record'а имя подставлено
        // до семантики, сюда оно не доходит.
        if (SelfType.IsName(name)) return Type.Unknown;

        if (typeVars is not null && typeVars.Contains(name))
        {
            var bound = typeVarBounds is not null && typeVarBounds.TryGetValue(name, out var b)
                ? b
                : null;
            return new TypeVarType(name, bound);
        }

        // P2-15g: производные Record'ы — БезПолей/ТолькоПоля/Расширить.
        if (DerivedRecords.IsConstructor(name))
            return DerivedRecords.Resolve(named,
                arg => Resolve(arg, typeVars, typeVarBounds),
                _report);

        // R2: проекции типов — Внутри<Обёртка<T>> и ПоляВ<Обёртка, Record>.
        if (TypeProjections.IsProjection(name))
            return TypeProjections.Resolve(named,
                arg => Resolve(arg, typeVars, typeVarBounds),
                _report);

        // P2-14: ОпределяемыйТип.X → union подтипов из метаданных.
        if (name.StartsWith("ОпределяемыйТип.", StringComparison.OrdinalIgnoreCase)
            && _resolveDefinedType?.Invoke(name) is { } defined)
            return defined;

        // R4: именованный тип — ИменованныйТип<T, "Тег">.
        if (name.Equals("ИменованныйТип", StringComparison.OrdinalIgnoreCase)
            || name.Equals("NamedType", StringComparison.OrdinalIgnoreCase))
        {
            var namedArgs = named.TypeArgsOrEmpty;
            if (namedArgs.Count != 2)
            {
                _report(named.Span,
                    "'ИменованныйТип' требует базу и тег: ИменованныйТип<Число, \"Идентификатор\"> " +
                    $"(передано аргументов: {namedArgs.Count}).",
                    DiagnosticCodes.WrongArgCount);
                return Type.Unknown;
            }
            if (namedArgs[1] is not StringLiteralTypeRef tagRef)
            {
                _report(namedArgs[1].Span,
                    "Второй аргумент 'ИменованныйТип' — тег строковым литералом " +
                    "(например, \"Идентификатор\"), а не тип.",
                    DiagnosticCodes.InvalidDeclaration);
                return Type.Unknown;
            }
            if (string.IsNullOrEmpty(tagRef.Value))
            {
                _report(namedArgs[1].Span, "Тег 'ИменованныйТип' не может быть пустым.",
                    DiagnosticCodes.InvalidDeclaration);
                return Type.Unknown;
            }
            var namedBase = Resolve(namedArgs[0], typeVars, typeVarBounds);
            if (namedBase is UnknownType or TypeVarType) return Type.Unknown;   // динамика
            return new NamedTagType(namedBase, tagRef.Value);
        }

        // R3: Кортеж<A, B, ...> — позиционный тип поверх рантайм-Массива.
        if (name.Equals("Кортеж", StringComparison.OrdinalIgnoreCase)
            || name.Equals("Tuple", StringComparison.OrdinalIgnoreCase))
        {
            if (named.TypeArgsOrEmpty.Count == 0)
            {
                _report(named.Span,
                    "'Кортеж' требует аргументов типа: Кортеж<Число, Строка>.",
                    DiagnosticCodes.WrongArgCount);
                return Type.Unknown;
            }
            return new TupleType(named.TypeArgsOrEmpty
                .Select(a => Resolve(a, typeVars, typeVarBounds))
                .ToList());
        }

        // Параметризованный Массив<Inner>
        if (name.Equals("Массив", StringComparison.OrdinalIgnoreCase)
            && named.TypeArgsOrEmpty.Count == 1)
            return new ArrayType(Resolve(named.TypeArgsOrEmpty[0], typeVars, typeVarBounds));

        // Параметризованный Соответствие<K, V>
        if (name.Equals("Соответствие", StringComparison.OrdinalIgnoreCase)
            && named.TypeArgsOrEmpty.Count == 2)
        {
            var k = Resolve(named.TypeArgsOrEmpty[0], typeVars, typeVarBounds);
            var v = Resolve(named.TypeArgsOrEmpty[1], typeVars, typeVarBounds);
            return new MapType(k, v);
        }

        // P2-15a: ТаблицаЗначений<Record> — схема строки (колонки = поля Record'а).
        if (name.Equals("ТаблицаЗначений", StringComparison.OrdinalIgnoreCase)
            && named.TypeArgsOrEmpty.Count == 1)
        {
            return ResolveSchemaContainer(
                "ТаблицаЗначений", named.TypeArgsOrEmpty[0],
                arg => Resolve(arg, typeVars, typeVarBounds),
                record => new ValueTableType(record));
        }

        // P2-15b: ВыборкаИзРезультатаЗапроса<Record> — схема строки выборки
        // (поля Record'а = колонки запроса). Текст запроса при этом не нужен:
        // схема объявляется аннотацией, а не выводится из текста (P2-15c).
        if (name.Equals("ВыборкаИзРезультатаЗапроса", StringComparison.OrdinalIgnoreCase)
            && named.TypeArgsOrEmpty.Count == 1)
        {
            return ResolveSchemaContainer(
                "ВыборкаИзРезультатаЗапроса", named.TypeArgsOrEmpty[0],
                arg => Resolve(arg, typeVars, typeVarBounds),
                record => new QuerySelectionType(record));
        }

        // P2-15i: схема самого результата запроса и дерева по группировкам.
        // Схема — тот же Record, что у таблицы и выборки: `Выбрать()` отдаёт
        // выборку со схемой, `Выгрузить()` — таблицу или дерево со схемой.
        if (name.Equals(QueryResultType.RegistryName, StringComparison.OrdinalIgnoreCase)
            && named.TypeArgsOrEmpty.Count == 1)
        {
            return ResolveSchemaContainer(
                QueryResultType.RegistryName, named.TypeArgsOrEmpty[0],
                arg => Resolve(arg, typeVars, typeVarBounds),
                record => new QueryResultType(record));
        }

        if (name.Equals(TreeValueType.RegistryName, StringComparison.OrdinalIgnoreCase)
            && named.TypeArgsOrEmpty.Count == 1)
        {
            return ResolveSchemaContainer(
                TreeValueType.RegistryName, named.TypeArgsOrEmpty[0],
                arg => Resolve(arg, typeVars, typeVarBounds),
                record => new TreeValueType(record));
        }

        // Строка дерева и коллекция строк — не самостоятельные объявления, а
        // типы, которые видно в подсказках (`Дерево.Строки[0]`), поэтому
        // разрешаются тем же способом: схема в угловых скобках.
        if (name.Equals(TreeRowType.RegistryName, StringComparison.OrdinalIgnoreCase)
            && named.TypeArgsOrEmpty.Count == 1)
        {
            return ResolveSchemaContainer(
                TreeRowType.RegistryName, named.TypeArgsOrEmpty[0],
                arg => Resolve(arg, typeVars, typeVarBounds),
                record => new TreeRowType(record));
        }

        if (name.Equals(TreeRowCollectionType.RegistryName, StringComparison.OrdinalIgnoreCase)
            && named.TypeArgsOrEmpty.Count == 1)
        {
            return ResolveSchemaContainer(
                TreeRowCollectionType.RegistryName, named.TypeArgsOrEmpty[0],
                arg => Resolve(arg, typeVars, typeVarBounds),
                record => new TreeRowCollectionType(record));
        }

        // P-2, P3-12: алиас типа (`Псевдоним Схема = Zod_Объект | Zod_Массив;`,
        // `Псевдоним X<T> = T | Неопределено;`) — прозрачное имя: возвращается уже
        // развёрнутое выражение типа (для generic-алиаса — с подстановкой
        // аргументов ссылки). Проверяется после встроенных контейнеров
        // (Массив/Соответствие/ТаблицаЗначений) и до Records: имя алиаса не может
        // совпадать с именем Record'а (семантика модуля это проверяет), а алиас с
        // именем встроенного контейнера не должен перекрывать `Массив<T>`.
        if (named.Name.Parts.Count >= 2
            && _lookupQualifiedAlias?.Invoke(named.Name.ToString()) is { } qualifiedAlias)
        {
            return ResolveAliasRef(qualifiedAlias, named, name,
                arg => Resolve(arg, typeVars, typeVarBounds));
        }
        if (_lookupLocalAlias?.Invoke(name) is { } localAlias)
        {
            return ResolveAliasRef(localAlias, named, name,
                arg => Resolve(arg, typeVars, typeVarBounds));
        }

        // P1-5: квалифицированное имя A.Point → cross-module RecordType.
        // Без этого "A.Point" уходит в локальный поиск (unqualified) → null,
        // затем в TypeConversion → NamedType("A.Point").
        if (named.Name.Parts.Count >= 2
            && _lookupQualifiedRecord?.Invoke(named.Name.ToString()) is { } qualified)
            return ResolveRecordRef(qualified, named, arg => Resolve(arg, typeVars, typeVarBounds));

        // P1-6: Record'ы живут в type-namespace (не конфликтуют с
        // одноимёнными переменными/параметрами/методами).
        if (_lookupLocalRecord?.Invoke(name) is { } local)
            return ResolveRecordRef(local, named, arg => Resolve(arg, typeVars, typeVarBounds));

        return null;
    }

    /// <summary>
    /// P-2, P3-12: ссылка на алиас типа.
    ///
    /// Не-generic алиас (`Псевдоним Схема = A | B`) — прозрачное имя: возвращается
    /// развёрнутый тип как есть, аргументы типа диагностируются (тип остаётся
    /// развёрнутым — без каскада ошибок). Generic-алиас
    /// (`Псевдоним X&lt;T&gt; = T | Неопределено`) — шаблон: аргументы ссылки
    /// подставляются в тело (<see cref="TypeAlias.Instantiate"/>), ровно как
    /// инстанс generic-Record'а. «Сырая» ссылка на generic-алиас без аргументов —
    /// диагностика и <see cref="Type.Unknown"/>: в рантайме имени алиаса нет,
    /// подставлять в шаблон нечего.
    /// </summary>
    private Type ResolveAliasRef(
        TypeAlias alias, NamedTypeRef named, string name, Func<TypeRef, Type> resolveArg)
    {
        var argsRef = named.TypeArgsOrEmpty;

        if (!alias.IsGeneric)
        {
            if (argsRef.Count > 0)
                _report(named.Span,
                    $"Алиас типа '{name}' не имеет параметров типа: передано {argsRef.Count}.",
                    DiagnosticCodes.WrongArgCount);
            // Имя алиаса — только для показа (`Статус` вместо «A | B»):
            // идентичность union'а та же (сравниваются альтернативы).
            return alias.Named(alias.Body);
        }

        var parameters = alias.TypeParams!;
        if (argsRef.Count != parameters.Count)
        {
            _report(named.Span,
                $"Алиас типа '{name}' ожидает параметров типа: {parameters.Count}, передано: {argsRef.Count}.",
                DiagnosticCodes.WrongArgCount);
            return Type.Unknown;
        }

        var args = new Type[argsRef.Count];
        for (var i = 0; i < argsRef.Count; i++)
        {
            args[i] = resolveArg(argsRef[i]);
            // Bound: `Псевдоним X<T: Число>` — аргумент должен быть совместим с Число.
            if (alias.TypeParamBounds is not null
                && alias.TypeParamBounds.TryGetValue(parameters[i], out var bound)
                && !TypeCompat.IsCompatible(bound, args[i]))
            {
                _report(argsRef[i].Span,
                    $"Аргумент типа '{args[i]}' не удовлетворяет ограничению '{bound}' " +
                    $"параметра '{parameters[i]}' алиаса '{alias.Name}'.",
                    DiagnosticCodes.GenericWithoutBound);
            }
        }

        return alias.Named(alias.Instantiate(args) ?? Type.Unknown, args);
    }

    private Type ResolveFallback(
        TypeRef? tref,
        IReadOnlySet<string>? typeVars,
        IReadOnlyDictionary<string, Type>? typeVarBounds)
    {
        var result = typeVars is not null
            ? TypeConversion.FromRefWithTypeVars(tref, typeVars, typeVarBounds)
            : TypeConversion.FromRef(tref);
        return _finalize is null ? result : _finalize(tref, result);
    }

    /// <summary>
    /// P2-10: инстанс generic-схемы по ссылке с аргументами — для
    /// <c>Новый Pair&lt;Число&gt;(…)</c> (<c>TypeOfNew</c>, там схема уже
    /// найдена, нужен только сам инстанс + диагностика аргументов).
    /// </summary>
    public static Type InstantiateRecord(
        RecordType rec, NamedTypeRef named, Func<TypeRef, Type> resolveArg,
        Action<SourceSpan, string, string>? report = null)
        => new TypeRefResolver(report: report).ResolveRecordRef(rec, named, resolveArg);

    /// <summary>
    /// P2-10: ссылка на Record в позиции типа — <see cref="RecordType"/> как есть
    /// либо инстанс generic-схемы (<c>Pair&lt;Число&gt;</c>). Диагностика:
    /// аргументы у не-generic Record'а, отсутствующие/лишние аргументы у
    /// generic-схемы, аргумент вне bound'а (<c>Рекорд Pair&lt;T: Число&gt;</c>).
    /// </summary>
    private Type ResolveRecordRef(
        RecordType rec, NamedTypeRef named, Func<TypeRef, Type> resolveArg)
    {
        var argsRef = named.TypeArgsOrEmpty;

        if (!rec.IsGeneric)
        {
            if (argsRef.Count == 0) return rec;
            _report(named.Span,
                $"Record '{rec.Name}' не имеет параметров типа: передано {argsRef.Count}.",
                DiagnosticCodes.WrongArgCount);
            return rec;
        }

        var parameters = rec.TypeParams!;
        // Ссылка без аргументов у generic-схемы — «сырой» тип: остаётся схемой
        // (поля-T ведут себя как TypeVar). Это нужно helper'ам методов Record'а
        // (`__this: Pair`) и диагностируется отдельно в `Новый` (TypeOfNew).
        if (argsRef.Count == 0) return rec;
        if (argsRef.Count != parameters.Count)
        {
            _report(named.Span,
                $"Record '{rec.Name}' ожидает параметров типа: {parameters.Count}, передано: {argsRef.Count}.",
                DiagnosticCodes.WrongArgCount);
            return rec;
        }

        var args = new Type[argsRef.Count];
        for (var i = 0; i < argsRef.Count; i++)
        {
            args[i] = resolveArg(argsRef[i]);
            // Bound: `Рекорд Pair<T: Число>` — аргумент должен быть совместим с Число.
            if (rec.TypeParamBounds is not null
                && rec.TypeParamBounds.TryGetValue(parameters[i], out var bound)
                && !TypeCompat.IsCompatible(bound, args[i]))
            {
                _report(argsRef[i].Span,
                    $"Аргумент типа '{args[i]}' не удовлетворяет ограничению '{bound}' " +
                    $"параметра '{parameters[i]}' Record'а '{rec.Name}'.",
                    DiagnosticCodes.GenericWithoutBound);
            }
        }

        return rec.Instantiate(args) ?? rec;
    }

    /// <summary>
    /// P2-15a/P2-15b/P2-15i: аргумент параметризованного контейнера с Record-схемой
    /// строки (<c>ТаблицаЗначений&lt;X&gt;</c>,
    /// <c>ВыборкаИзРезультатаЗапроса&lt;X&gt;</c>, <c>РезультатЗапроса&lt;X&gt;</c>,
    /// <c>ДеревоЗначений&lt;X&gt;</c> и его строка/коллекция строк).
    /// Record → тип контейнера с этой схемой (создаёт <paramref name="create"/>);
    /// <c>Любое</c> (<see cref="UnknownType"/>) и generic-параметр
    /// (<see cref="TypeVarType"/>) → обычная <c>NamedType(containerName)</c>
    /// (динамика, без диагностик: схема generic-параметра не выводится). Любой
    /// другой тип схемой быть не может: в 1С колонки таблицы значений и поля
    /// выборки — имена полей, а не произвольный тип. После диагностики
    /// возвращаем динамику, чтобы не плодить ошибки каскадом (несовместимость с
    /// динамикой не проверяется).
    /// </summary>
    private Type ResolveSchemaContainer(
        string containerName,
        TypeRef schemaRef,
        Func<TypeRef, Type> resolve,
        Func<RecordType, Type> create)
    {
        var resolved = resolve(schemaRef);
        if (resolved is RecordType record)
            return create(record);
        if (resolved is UnknownType or TypeVarType)
            return new NamedType(containerName);

        _report(schemaRef.Span,
            $"Схема строки '{containerName}<...>' должна быть Record'ом, а не '{resolved}'.",
            DiagnosticCodes.NotARecord);
        return new NamedType(containerName);
    }
}
