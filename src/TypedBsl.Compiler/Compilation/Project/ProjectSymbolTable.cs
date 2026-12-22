using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using BslType = TypedBsl.Compiler.Semantics.Types.Type;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Единый symbol table проекта. Хранит только <c>Экспорт</c>-функции каждого
/// модуля. Модульные переменные через границу не видны (ADR-011).
///
/// Псевдоним <c>BslType</c> — потому что в этом namespace `Type` неоднозначен
/// (System.Type и Semantics.Type). Внутри `TypedBsl.Compiler.Semantics`
/// такой проблемы нет — там `Type` резолвится в наш.
/// </summary>
public sealed class ProjectSymbolTable
{
    // Объединение функций и Records модуля — для completion (`Модуль.`) и
    // «любого» поиска (ResolveQualified).
    private readonly Dictionary<string, Dictionary<string, BslType>> _byModule;

    // P1-6: функции и Records — разные пространства имён. Одноимённые
    // `Функция X()` и `Рекорд X` в модуле сосуществуют, и `Модуль.X(...)`
    // обязан находить функцию, а `Модуль.X` в позиции типа — Record.
    private readonly Dictionary<string, Dictionary<string, BslType>> _functions;
    private readonly Dictionary<string, Dictionary<string, BslType>> _records;
    private readonly Dictionary<string, HashSet<string>> _exports;

    public ProjectSymbolTable(
        Dictionary<string, Dictionary<string, BslType>> byModule,
        Dictionary<string, HashSet<string>> exports,
        Dictionary<string, Dictionary<string, BslType>>? functions = null,
        Dictionary<string, Dictionary<string, BslType>>? records = null)
    {
        _byModule = byModule;
        _exports = exports;
        _functions = functions ?? byModule;
        _records = records ?? byModule;
    }

    /// <summary>Тип символа в модуле (обычно FunctionType). <c>null</c> — нет такого символа.</summary>
    public BslType? ResolveQualified(string module, string name)
        => _byModule.TryGetValue(module, out var syms)
           && syms.TryGetValue(name, out var t) ? t : null;

    /// <summary>
    /// P1-6: экспортированная функция модуля. Отдельно от Records — одноимённые
    /// метод и Record не конфликтуют (value-namespace).
    /// </summary>
    public FunctionType? ResolveFunction(string module, string name)
        => _functions.TryGetValue(module, out var syms)
           && syms.TryGetValue(name, out var t) ? t as FunctionType : null;

    /// <summary>
    /// P1-6: экспортированный Record модуля (type-namespace). Отдельно от
    /// функций — одноимённые метод и Record не конфликтуют.
    /// </summary>
    public RecordType? ResolveRecord(string module, string name)
        => _records.TryGetValue(module, out var syms)
           && syms.TryGetValue(name, out var t) ? t as RecordType : null;

    public bool IsExported(string module, string name)
        => _exports.TryGetValue(module, out var e) && e.Contains(name);

    /// <summary>
    /// Экспортированные символы модуля (имя → тип): функции и Records. Нужны
    /// LSP для completion после <c>Модуль.</c> — включая external-декларации
    /// (E1/E2). <c>null</c> — такого модуля в проекте нет.
    /// </summary>
    public IReadOnlyDictionary<string, BslType>? ExportedSymbols(string module)
        => _byModule.TryGetValue(module, out var syms) ? syms : null;

    /// <summary>Тип значения по умолчанию параметра (для констант-литералов).</summary>
    private static BslType ResolveDefaultValueType(ExprAst? defaultValue)
        => defaultValue switch
        {
            LiteralExprAst { Kind: LiteralKind.Number } => BslType.Number,
            LiteralExprAst { Kind: LiteralKind.String } => BslType.String,
            LiteralExprAst { Kind: LiteralKind.Boolean } => BslType.Boolean,
            LiteralExprAst { Kind: LiteralKind.Date } => BslType.Date,
            LiteralExprAst { Kind: LiteralKind.Undefined } => BslType.Undefined,
            LiteralExprAst { Kind: LiteralKind.Null } => BslType.Null,
            _ => BslType.Unknown,
        };

    /// <summary>Число хвостовых параметров со значением по умолчанию (optional).</summary>
    private static int CountOptionalParams(FuncDeclAst f)
    {
        var count = 0;
        for (var i = f.Params.Count - 1; i >= 0; i--)
        {
            if (f.Params[i].DefaultValue is null) break;
            count++;
        }
        return count;
    }

    /// <summary>
    /// P2-15h: все имена типов, упомянутые в type-выражении (включая аргументы
    /// generic'ов и поля inline-структур). Нужны проходу 2a′: по ним видно,
    /// что правая часть объявления-алиаса ещё ссылается на неразрешённый алиас.
    /// </summary>
    private static IEnumerable<string> ReferencedTypeNames(TypeRef? tref)
    {
        switch (tref)
        {
            case NamedTypeRef n:
                yield return n.Name.ToString();
                foreach (var arg in n.TypeArgsOrEmpty)
                    foreach (var inner in ReferencedTypeNames(arg))
                        yield return inner;
                break;

            case UnionTypeRef u:
                foreach (var alt in u.Alternatives)
                    foreach (var inner in ReferencedTypeNames(alt))
                        yield return inner;
                break;

            case StructTypeRef s:
                foreach (var field in s.Fields.Values)
                    foreach (var inner in ReferencedTypeNames(field))
                        yield return inner;
                break;

            case FunctionTypeRef f:
                foreach (var p in f.Parameters)
                    foreach (var inner in ReferencedTypeNames(p))
                        yield return inner;
                foreach (var inner in ReferencedTypeNames(f.Return))
                    yield return inner;
                break;
        }
    }

    // ───────────── build ─────────────

    public static ProjectSymbolTable Build(ProjectContext context)
    {
        var byModule = new Dictionary<string, Dictionary<string, BslType>>(StringComparer.OrdinalIgnoreCase);
        var functions = new Dictionary<string, Dictionary<string, BslType>>(StringComparer.OrdinalIgnoreCase);
        var records = new Dictionary<string, Dictionary<string, BslType>>(StringComparer.OrdinalIgnoreCase);
        var exports = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        // ─── Проход 1: собрать заглушки всех RecordType (qualified) ───
        // Не только Экспорт: не-экспортный Record может быть типом поля
        // Экспорт-рекорда (тип должен резолвиться внутри сборки сигнатур).

        var recordsByQualified = new Dictionary<string, RecordType>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in context.Modules)
        {
            foreach (var r in m.Ast.RecordsOrEmpty)
            {
                var qualified = $"{m.Name}.{r.Name}";
                recordsByQualified[qualified] = new RecordType(
                    qualified, Array.Empty<RecordField>(), null);
            }
        }

        // ─── Хелпер: резолвинг TypeRef с учётом records ───
        // currentModule: для поиска локальных records (квалифицированные
        // `A.Point` ищутся по полному имени и от модуля не зависят).
        // typeVars: generic-параметры текущей функции (если есть).

        BslType Resolve(
            TypeRef? tref, string currentModule,
            IReadOnlySet<string>? typeVars,
            IReadOnlyDictionary<string, BslType>? typeVarBounds = null)
        {
            if (tref is null) return BslType.Unknown;

            if (tref is UnionTypeRef union)
                return UnionType.Normalize(
                    union.Alternatives
                        .Select(a => Resolve(a, currentModule, typeVars, typeVarBounds))
                        .ToArray());

            if (tref is NamedTypeRef named)
            {
                var name = named.Name.ToString();

                if (typeVars is not null && typeVars.Contains(name))
                {
                    // P3-6: bounds generic-параметров (`<T: Число>`).
                    var bound = typeVarBounds is not null
                        && typeVarBounds.TryGetValue(name, out var b) ? b : null;
                    return new TypeVarType(name, bound);
                }

                // P2-15g: производные Record'ы — БезПолей/ТолькоПоля/Расширить
                // (как в SemanticAnalyzer; диагностики здесь не собираем — их
                // выдаёт семантический анализ самого модуля).
                if (DerivedRecords.IsConstructor(name))
                    return DerivedRecords.Resolve(named,
                        arg => Resolve(arg, currentModule, typeVars, typeVarBounds),
                        static (_, _) => { });

                // P2-14: ОпределяемыйТип.X → union подтипов из метаданных.
                if (name.StartsWith("ОпределяемыйТип.", StringComparison.OrdinalIgnoreCase)
                    && context.Metadata is { } metadata
                    && metadata.ResolveDefinedType(name) is { } defined)
                    return defined;

                // Массив<Inner> — рекурсивно
                if (name.Equals("Массив", StringComparison.OrdinalIgnoreCase)
                    && named.TypeArgsOrEmpty.Count == 1)
                {
                    return new ArrayType(Resolve(
                        named.TypeArgsOrEmpty[0], currentModule, typeVars, typeVarBounds));
                }

                // Соответствие<K, V> — рекурсивно
                if (name.Equals("Соответствие", StringComparison.OrdinalIgnoreCase)
                    && named.TypeArgsOrEmpty.Count == 2)
                {
                    var k = Resolve(named.TypeArgsOrEmpty[0], currentModule, typeVars, typeVarBounds);
                    var v = Resolve(named.TypeArgsOrEmpty[1], currentModule, typeVars, typeVarBounds);
                    return new MapType(k, v);
                }

                // P2-15a: ТаблицаЗначений<Record> — схема строки (как в
                // SemanticAnalyzer.ResolveValueTableSchema): Record → ValueTableType,
                // «Любое»/generic-параметр → динамика.
                if (name.Equals("ТаблицаЗначений", StringComparison.OrdinalIgnoreCase)
                    && named.TypeArgsOrEmpty.Count == 1)
                {
                    var schema = Resolve(named.TypeArgsOrEmpty[0], currentModule, typeVars, typeVarBounds);
                    return schema is RecordType schemaRecord
                        ? new ValueTableType(schemaRecord)
                        : new NamedType("ТаблицаЗначений");
                }

                // P1-5: квалифицированное имя A.Point — прямой lookup в
                // recordsByQualified (ключи вида "A.Point"). Без этого
                // "A.Point" уходит в unqualified-поиск и не находится.
                if (named.Name.Parts.Count >= 2)
                {
                    var qualifiedName = named.Name.ToString();
                    if (recordsByQualified.TryGetValue(qualifiedName, out var qualified))
                        return qualified;
                }

                // Локальный record
                if (recordsByQualified.TryGetValue($"{currentModule}.{name}", out var local))
                    return local;
            }

            return typeVars is not null
                ? TypeConversion.FromRefWithTypeVars(tref, typeVars, typeVarBounds)
                : TypeConversion.FromRef(tref);
        }

        // ─── Проход 2a: поля (методы пока пустые) ───

        foreach (var m in context.Modules)
        {
            foreach (var r in m.Ast.RecordsOrEmpty)
            {
                if (r.IsAlias) continue;   // схема производного — проход 2a′
                var qualified = $"{m.Name}.{r.Name}";

                var newFields = new List<RecordField>();
                foreach (var f in r.Fields)
                {
                    if (f.Type is null) continue;
                    newFields.Add(new RecordField(
                        f.Name, Resolve(f.Type, m.Name, null)));
                }

                // P3-7: хвостовые поля со значением по умолчанию можно не
                // передавать в `Новый A.Point(...)` — счётчик нужен и в чужом модуле.
                var optionalCount = 0;
                for (var i = r.Fields.Count - 1; i >= 0; i--)
                {
                    if (r.Fields[i].DefaultValue is null) break;
                    optionalCount++;
                }

                var existing = recordsByQualified[qualified];
                recordsByQualified[qualified] = existing with
                {
                    Fields = newFields,
                    OptionalFieldCount = optionalCount,
                };
            }
        }

        // ─── Проход 2a′ (P2-15h): поля именованных производных Record'ов ───
        // `Рекорд Полный = Расширить<Данные, {Цвет: Строка}>` — схема берётся из
        // выражения типа (поля базовых Record'ов уже полные после 2a). Алиас
        // может ссылаться на алиас из другого модуля, а порядок модулей в
        // манифесте произволен, поэтому — до сходимости: в итерации участвуют
        // только те алиасы, чьи упомянутые алиасы уже разрешены (иначе
        // `Расширить<ЧужойАлиас, {...}>` принял бы пустую схему за готовую).

        var pendingAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in context.Modules)
            foreach (var r in m.Ast.RecordsOrEmpty)
                if (r.IsAlias) pendingAliases.Add($"{m.Name}.{r.Name}");

        while (pendingAliases.Count > 0)
        {
            var progress = false;
            foreach (var m in context.Modules)
            {
                foreach (var r in m.Ast.RecordsOrEmpty)
                {
                    if (!r.IsAlias) continue;
                    var qualified = $"{m.Name}.{r.Name}";
                    if (!pendingAliases.Contains(qualified)) continue;

                    // Ждём, пока упомянутые алиасы получат схему.
                    var waitsForAlias = false;
                    foreach (var name in ReferencedTypeNames(r.AliasType))
                    {
                        var candidate = name.Contains('.')
                            ? name
                            : $"{m.Name}.{name}";
                        if (pendingAliases.Contains(candidate)) { waitsForAlias = true; break; }
                    }
                    if (waitsForAlias) continue;

                    if (Resolve(r.AliasType, m.Name, null) is not RecordType source)
                        continue;   // правая часть не Record — семантика модуля отчитается сама

                    recordsByQualified[qualified] =
                        recordsByQualified[qualified] with { Fields = source.Fields };
                    pendingAliases.Remove(qualified);
                    progress = true;
                }
            }
            if (!progress) break;   // незакрытые (ошибка в правой части) — пустая схема
        }

        // ─── Проход 2b: методы (поля уже полные) ───
        //
        // В этом проходе `Resolve(Employee, ...)` возвращает RecordType с ПОЛНЫМИ
        // полями (pass 2a), но БЕЗ методов этого же record'а — методы ещё не
        // построены. Return type `WithRaise(): Employee` указывает на «Employee
        // без методов», что ломает self-recursive цепочки. Проход 2c исправляет.

        foreach (var m in context.Modules)
        {
            foreach (var r in m.Ast.RecordsOrEmpty)
            {
                var qualified = $"{m.Name}.{r.Name}";

                var methods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);
                var methodParamNames = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
                if (r.Methods is not null)
                {
                    foreach (var md in r.Methods)
                    {
                        var paramTypes = md.Params
                            .Select(p => Resolve(p.Type, m.Name, null))
                            .ToArray();
                        var returnType = md.ReturnType is null
                            ? BslType.Undefined
                            : Resolve(md.ReturnType, m.Name, null);
                        methods[md.Name] = new FunctionType(paramTypes, returnType);
                        methodParamNames[md.Name] = md.Params.Select(p => p.Name).ToArray();
                    }
                }

                var existing = recordsByQualified[qualified];
                recordsByQualified[qualified] = existing with { Methods = methods, MethodParamNames = methodParamNames };
            }
        }

        // ─── Проход 2c: fixpoint для self-recursive return types ───
        //
        // `A.WithRaise(): A` в проходе 2b резолвится в RecordType(A, fields, methods),
        // но return type указывает на A, построенный в 2a (без методов). После 2b
        // `recordsByQualified[A].WithRaise.Return = A_2a` (no methods on it).
        // Каждая итерация 2c пересобирает методы с текущим `recordsByQualified`:
        // M1.WithRaise.Return = M0, M2.WithRaise.Return = M1, ...
        // Для цепочки глубины D нужно M_D. `totalRecords + 1` итераций покрывают
        // любую конечную цепочку взаимной рекурсии.
        var totalRecords = context.Modules.Sum(m => m.Ast.RecordsOrEmpty.Count);
        for (var iter = 0; iter < totalRecords + 1; iter++)
        {
            foreach (var m in context.Modules)
            {
                foreach (var r in m.Ast.RecordsOrEmpty)
                {
                    var qualified = $"{m.Name}.{r.Name}";
                    var existing = recordsByQualified[qualified];
                    var methods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);
                    var methodParamNames = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
                    if (r.Methods is not null)
                    {
                        foreach (var md in r.Methods)
                        {
                            if (existing.Methods?.ContainsKey(md.Name) != true) continue;
                            // P3-6: generic-методы Record'ов — typeVars + bounds
                            // в сигнатуре, как у модульных функций.
                            var mTypeVars = md.GenericParamsOrEmpty.Count > 0
                                ? new HashSet<string>(md.GenericParamsOrEmpty, StringComparer.Ordinal)
                                : null;
                            Dictionary<string, BslType>? mTypeVarBounds = null;
                            if (md.GenericParamBoundsOrEmpty.Count > 0)
                            {
                                mTypeVarBounds = new Dictionary<string, BslType>(StringComparer.Ordinal);
                                foreach (var (bname, boundRef) in md.GenericParamBoundsOrEmpty)
                                    mTypeVarBounds[bname] = Resolve(boundRef, m.Name, typeVars: null);
                            }
                            var paramTypes = md.Params
                                .Select(p => Resolve(p.Type, m.Name, mTypeVars, mTypeVarBounds))
                                .ToArray();
                            var returnType = md.ReturnType is null
                                ? BslType.Undefined
                                : Resolve(md.ReturnType, m.Name, mTypeVars, mTypeVarBounds);
                            methods[md.Name] = new FunctionType(paramTypes, returnType);
                            methodParamNames[md.Name] = md.Params.Select(p => p.Name).ToArray();
                        }
                    }
                    recordsByQualified[qualified] = existing with { Methods = methods, MethodParamNames = methodParamNames };
                }
            }
        }

        // ─── Проход 3: byModule и exports ───

        foreach (var m in context.Modules)
        {
            var moduleSyms = new Dictionary<string, BslType>(StringComparer.OrdinalIgnoreCase);
            var moduleRecords = new Dictionary<string, BslType>(StringComparer.OrdinalIgnoreCase);
            var moduleFunctions = new Dictionary<string, BslType>(StringComparer.OrdinalIgnoreCase);
            var exp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Records
            foreach (var r in m.Ast.RecordsOrEmpty)
            {
                if (!r.IsExport) continue;
                var qualified = $"{m.Name}.{r.Name}";
                moduleSyms[r.Name] = recordsByQualified[qualified];
                moduleRecords[r.Name] = recordsByQualified[qualified];
                exp.Add(r.Name);
            }

            // Functions
            foreach (var f in m.Ast.Declarations)
            {
                if (!f.IsExport) continue;

                var typeVars = new HashSet<string>(f.GenericParamsOrEmpty, StringComparer.Ordinal);

                // Bounds generic-параметров: <T: Число> → { "T": Number }
                Dictionary<string, BslType>? typeVarBounds = null;
                if (f.GenericParamBoundsOrEmpty.Count > 0)
                {
                    typeVarBounds = new Dictionary<string, BslType>(StringComparer.Ordinal);
                    foreach (var (bname, boundRef) in f.GenericParamBoundsOrEmpty)
                        typeVarBounds[bname] = Resolve(boundRef, m.Name, typeVars: null);
                }

                var paramTypes = f.Params
                    .Select(p => p.Type is not null
                        ? Resolve(p.Type, m.Name, typeVars)
                        : ResolveDefaultValueType(p.DefaultValue))
                    .ToArray();
                var returnType = f.IsFunction
                    ? Resolve(f.ReturnType, m.Name, typeVars)
                    : BslType.Undefined;

                // Если функция generic — типы содержат TypeVarType("T", bound).
                // Пересобираем через FromRefWithTypeVars, чтобы захватить bounds.
                if (typeVars.Count > 0)
                {
                    paramTypes = f.Params
                        .Select(p => TypeConversion.FromRefWithTypeVars(p.Type, typeVars, typeVarBounds))
                        .ToArray();
                    returnType = f.IsFunction
                        ? TypeConversion.FromRefWithTypeVars(f.ReturnType, typeVars, typeVarBounds)
                        : BslType.Undefined;
                }

                moduleSyms[f.Name] = new FunctionType(paramTypes, returnType, CountOptionalParams(f));
                moduleFunctions[f.Name] = moduleSyms[f.Name];
                exp.Add(f.Name);
            }

            byModule[m.Name] = moduleSyms;
            functions[m.Name] = moduleFunctions;
            records[m.Name] = moduleRecords;
            exports[m.Name] = exp;
        }

        return new ProjectSymbolTable(byModule, exports, functions, records);
    }
}

