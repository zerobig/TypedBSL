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

    // P-2, P3-12: алиасы типов (`Псевдоним Схема = A | B`,
    // `Псевдоним X<T> = T | Неопределено`) — в том же type-namespace, что и
    // Records. Значение — шаблон <see cref="TypeAlias"/>: у generic-алиаса при
    // ссылке `A.X<Число>` подставляются аргументы.
    private readonly Dictionary<string, Dictionary<string, TypeAlias>> _aliases;

    public ProjectSymbolTable(
        Dictionary<string, Dictionary<string, BslType>> byModule,
        Dictionary<string, HashSet<string>> exports,
        Dictionary<string, Dictionary<string, BslType>>? functions = null,
        Dictionary<string, Dictionary<string, BslType>>? records = null,
        Dictionary<string, Dictionary<string, TypeAlias>>? aliases = null)
    {
        _byModule = byModule;
        _exports = exports;
        _functions = functions ?? byModule;
        _records = records ?? byModule;
        _aliases = aliases ?? new Dictionary<string, Dictionary<string, TypeAlias>>(
            StringComparer.OrdinalIgnoreCase);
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

    /// <summary>
    /// P-2, P3-12: экспортированный алиас типа модуля (`Псевдоним Схема = A | B`,
    /// `Псевдоним X&lt;T&gt; = T | Неопределено`) — шаблон, у которого при ссылке
    /// подставляются аргументы (<see cref="TypeAlias.Instantiate"/>).
    /// <c>null</c> — алиаса нет (или он не Экспорт).
    /// </summary>
    public TypeAlias? ResolveAlias(string module, string name)
        => _aliases.TryGetValue(module, out var syms)
           && syms.TryGetValue(name, out var t) ? t : null;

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

    // ───────────── build ─────────────

    public static ProjectSymbolTable Build(ProjectContext context)
    {
        var byModule = new Dictionary<string, Dictionary<string, BslType>>(StringComparer.OrdinalIgnoreCase);
        var functions = new Dictionary<string, Dictionary<string, BslType>>(StringComparer.OrdinalIgnoreCase);
        var records = new Dictionary<string, Dictionary<string, BslType>>(StringComparer.OrdinalIgnoreCase);
        var aliases = new Dictionary<string, Dictionary<string, TypeAlias>>(StringComparer.OrdinalIgnoreCase);
        var exports = new Dictionary<string, HashSet<string>>(StringComparer.OrdinalIgnoreCase);

        // ─── Проход 1: собрать заглушки всех RecordType (qualified) ───
        // Не только Экспорт: не-экспортный Record может быть типом поля
        // Экспорт-рекорда (тип должен резолвиться внутри сборки сигнатур).

        // P-3: заглушки — «скелеты» с изменяемыми полями/методами: проходы 2a–2c
        // дозаполняют их на месте, поэтому identity RecordType сохраняется, а
        // взаимная рекурсия через границу модулей не упирается в глубину снимков.
        var recordsByQualified = new Dictionary<string, RecordType>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in context.Modules)
        {
            foreach (var r in m.Ast.RecordsOrEmpty)
            {
                var qualified = $"{m.Name}.{r.Name}";
                var optionalCount = 0;
                for (var i = r.Fields.Count - 1; i >= 0; i--)
                {
                    if (r.Fields[i].DefaultValue is null) break;
                    optionalCount++;
                }
                // R2: generic-схема через границу модуля сохраняет параметры типа —
                // иначе `A.Схема<Число>` и `ПоляВ<A.Необязательно, A.Адрес>` в
                // другом модуле получают «Record не имеет параметров типа».
                recordsByQualified[qualified] = RecordType.CreateSkeleton(
                    qualified, r.GenericParams, optionalFieldCount: r.IsAlias ? 0 : optionalCount);
            }
        }

        // ─── Проход 1b (P-2): заглушки union-алиасов типов ───
        // Как и Records — все, не только Экспорт: на RHS алиаса может сослаться
        // не-экспортный Record (тип поля) и наоборот. До первой итерации fixpoint'а
        // это Unknown: рекурсивный алиас (`Псевдоним Схема = ... | Zod_Массив`,
        // `Рекорд Zod_Массив(Элемент: Схема)`) не должен получать «неизвестный тип».

        // P3-12: параметры типа у заглушки уже есть — иначе `A.X<Число>` на первой
        // итерации получил бы «алиас не имеет параметров типа».
        var aliasesByQualified = new Dictionary<string, TypeAlias>(StringComparer.OrdinalIgnoreCase);
        foreach (var m in context.Modules)
            foreach (var a in m.Ast.AliasesOrEmpty)
                aliasesByQualified[$"{m.Name}.{a.Name}"] =
                    new TypeAlias(a.Name, BslType.Unknown, a.GenericParams);

        // ─── Хелпер: резолвинг TypeRef с учётом records ───
        // currentModule: для поиска локальных records (квалифицированные
        // `A.Point` ищутся по полному имени и от модуля не зависят).
        // typeVars: generic-параметры текущей функции (если есть).
        //
        // P4-3: сам резолв — в общем TypeRefResolver (как в SemanticAnalyzer);
        // здесь только окружение: Records из `recordsByQualified` и метаданные
        // проекта. Диагностик нет — ошибки аннотаций уже выдал семантический
        // анализ самого модуля.

        BslType Resolve(
            TypeRef? tref, string currentModule,
            IReadOnlySet<string>? typeVars,
            IReadOnlyDictionary<string, BslType>? typeVarBounds = null)
            => new TypeRefResolver(
                    lookupLocalRecord: name => recordsByQualified.TryGetValue(
                        $"{currentModule}.{name}", out var local) ? local : null,
                    lookupQualifiedRecord: qualifiedName => recordsByQualified.TryGetValue(
                        qualifiedName, out var qualified) ? qualified : null,
                    lookupLocalAlias: name => aliasesByQualified.TryGetValue(
                        $"{currentModule}.{name}", out var localAlias) ? localAlias : null,
                    lookupQualifiedAlias: qualifiedName => aliasesByQualified.TryGetValue(
                        qualifiedName, out var qualifiedAlias) ? qualifiedAlias : null,
                    resolveDefinedType: name => context.Metadata?.ResolveDefinedType(name))
                .Resolve(tref, typeVars, typeVarBounds);

        // P2-10: окружение generic-Record'а/метода для резолва его полей и
        // сигнатур: параметры типа → TypeVarType, bounds → типы (как в
        // SemanticAnalyzer). Bounds резолвятся заново на каждом вызове: bound
        // может ссылаться на Record, поля которого ещё разворачиваются
        // fixpoint'ом. Пустой набор параметров → (null, null).
        (IReadOnlySet<string>? Vars, IReadOnlyDictionary<string, BslType>? Bounds)
            TypeScope(IReadOnlyList<string>? typeParams,
                      IReadOnlyDictionary<string, TypeRef>? bounds, string moduleName)
        {
            if (typeParams is null || typeParams.Count == 0)
                return (null, null);
            var vars = new HashSet<string>(typeParams, StringComparer.Ordinal);
            if (bounds is null || bounds.Count == 0)
                return (vars, null);
            var resolved = new Dictionary<string, BslType>(StringComparer.Ordinal);
            foreach (var (boundName, boundRef) in bounds)
                resolved[boundName] = Resolve(boundRef, moduleName, typeVars: null);
            return (vars, resolved);
        }

        // Сигнатура метода Record'а: параметры типа Record'а + параметры типа
        // метода (см. RecordMethodGenerics — тот же состав, что у helper'а).
        (IReadOnlySet<string>? Vars, IReadOnlyDictionary<string, BslType>? Bounds)
            MethodScope(RecordDeclAst rec, FuncDeclAst method, string moduleName)
            => TypeScope(
                RecordMethodGenerics.Parameters(rec, method),
                RecordMethodGenerics.Bounds(rec, method),
                moduleName);

        // Self-тип Record'а: в generic-Record'е — инстанс с его параметрами (Схема<T>).
        static SelfType.SelfTarget SelfOf(RecordDeclAst rec)
            => new(rec.Name, rec.GenericParams);

        // ─── Проходы 2a / 2a′ / 2a″ (P2-15h, P-2) — общий fixpoint ───
        //
        // 2a  — поля (методы пока пустые);
        // 2a′ — поля именованных производных Record'ов (`Рекорд X = Расширить<...>`):
        //       схема берётся из выражения типа;
        // 2a″ — тела union-алиасов (`Псевдоним Схема = A | B`).
        //
        // Все три связаны: поле Record'а может иметь тип алиаса
        // (`Рекорд Zod_Массив(Элемент: Схема)`), а RHS алиаса — ссылаться на
        // Record'ы и на другие алиасы (в т.ч. из другого модуля: порядок модулей в
        // манифесте произволен). Одна итерация разворачивает такую ссылку на один
        // уровень глубже, поэтому итераций — «объявлений + 2» (как в
        // SemanticAnalyzer). Диагностик здесь нет: ошибки аннотаций уже выдал
        // семантический анализ самого модуля.

        var totalDeclarations = context.Modules.Sum(
            m => m.Ast.RecordsOrEmpty.Count + m.Ast.AliasesOrEmpty.Count);
        for (var iter = 0; iter < totalDeclarations + 2; iter++)
        {
            // ─── Проход 2a: поля (методы пока пустые) ───
            foreach (var m in context.Modules)
            {
                foreach (var r in m.Ast.RecordsOrEmpty)
                {
                    if (r.IsAlias) continue;   // схема производного — проход 2a′
                    var qualified = $"{m.Name}.{r.Name}";

                    // P2-10: поля generic-Record'а типизируются параметром типа
                    // схемы (`T` → TypeVarType), как в самом модуле — иначе
                    // `A.Схема<Число>` в другом модуле терял бы тип поля.
                    var self = SelfOf(r);
                    var recScope = TypeScope(r.GenericParams, r.GenericParamBounds, m.Name);

                    var newFields = new List<RecordField>();
                    foreach (var f in r.Fields)
                    {
                        if (f.Type is null) continue;
                        newFields.Add(new RecordField(
                            f.Name, Resolve(SelfType.Substitute(f.Type, self),
                                m.Name, recScope.Vars, recScope.Bounds)));
                    }

                    // P3-7: хвостовые поля со значением по умолчанию можно не
                    // передавать в `Новый A.Point(...)` — счётчик нужен и в чужом модуле.
                    // Он посчитан в проходе 1 (по AST) и лежит в скелете; здесь только
                    // дозаполняем поля (P-3: на месте, identity сохраняется).
                    recordsByQualified[qualified].FillFieldsInPlace(newFields);
                }
            }

            // ─── Проход 2a′: поля именованных производных Record'ов ───
            foreach (var m in context.Modules)
            {
                foreach (var r in m.Ast.RecordsOrEmpty)
                {
                    if (!r.IsAlias) continue;
                    if (Resolve(SelfType.Substitute(r.AliasType, SelfOf(r)), m.Name, null) is not RecordType source)
                        continue;   // правая часть не Record — семантика модуля отчитается сама

                    var qualified = $"{m.Name}.{r.Name}";
                    // Копия полей базового Record'а (он уже сформирован в 2a или
                    // на прошлой итерации). На месте — identity заготовки та же.
                    recordsByQualified[qualified].FillFieldsInPlace(source.Fields);
                }
            }

            // ─── Проход 2a″ (P-2, P3-12): тела union-алиасов ───
            foreach (var m in context.Modules)
            {
                foreach (var a in m.Ast.AliasesOrEmpty)
                {
                    // P3-12: generic-алиас — шаблон: его параметры резолвятся в
                    // TypeVarType (как поля generic-Record'а), bounds — в типы.
                    // Bounds резолвятся в каждой итерации: bound может ссылаться
                    // на Record, поля которого ещё разворачиваются fixpoint'ом.
                    IReadOnlySet<string>? typeVars = null;
                    Dictionary<string, BslType>? typeVarBounds = null;
                    if (a.GenericParamsOrEmpty.Count > 0)
                    {
                        typeVars = new HashSet<string>(a.GenericParamsOrEmpty, StringComparer.Ordinal);
                        if (a.GenericParamBoundsOrEmpty.Count > 0)
                        {
                            typeVarBounds = new Dictionary<string, BslType>(StringComparer.Ordinal);
                            foreach (var (bname, boundRef) in a.GenericParamBoundsOrEmpty)
                                typeVarBounds[bname] = Resolve(boundRef, m.Name, typeVars: null);
                        }
                    }

                    aliasesByQualified[$"{m.Name}.{a.Name}"] = new TypeAlias(
                        a.Name,
                        Resolve(a.Type, m.Name, typeVars, typeVarBounds),
                        a.GenericParams,
                        typeVarBounds);
                }
            }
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
                    var self = SelfOf(r);
                    foreach (var md in r.Methods)
                    {
                        // P-6: `ЭтотТип` в сигнатуре метода — Self-тип Record'а
                        // (схема едет через границу модуля из «сырого» AST).
                        // P2-10: у generic-Record'а и его методов — свои
                        // параметры типа (TypeVarType), как в самом модуле.
                        var scope = MethodScope(r, md, m.Name);
                        var paramTypes = md.Params
                            .Select(p => Resolve(SelfType.Substitute(p.Type, self),
                                m.Name, scope.Vars, scope.Bounds))
                            .ToArray();
                        var returnType = md.ReturnType is null
                            ? BslType.Undefined
                            : Resolve(SelfType.Substitute(md.ReturnType, self),
                                m.Name, scope.Vars, scope.Bounds);
                        methods[md.Name] = new FunctionType(paramTypes, returnType);
                        methodParamNames[md.Name] = md.Params.Select(p => p.Name).ToArray();
                    }
                }

                // P-3: методы — в тот же скелет (identity Record'а не меняется).
                recordsByQualified[qualified].FillMethodsInPlace(methods, methodParamNames);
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
                        var self = SelfOf(r);
                        foreach (var md in r.Methods)
                        {
                            if (existing.Methods?.ContainsKey(md.Name) != true) continue;
                            // P3-6: generic-методы Record'ов — typeVars + bounds
                            // в сигнатуре, как у модульных функций.
                            // P2-10: к ним добавляются параметры типа Record'а
                            // (у generic-Record'а сигнатура зависит и от них).
                            var scope = MethodScope(r, md, m.Name);
                            var paramTypes = md.Params
                                .Select(p => Resolve(SelfType.Substitute(p.Type, self),
                                    m.Name, scope.Vars, scope.Bounds))
                                .ToArray();
                            var returnType = md.ReturnType is null
                                ? BslType.Undefined
                                : Resolve(SelfType.Substitute(md.ReturnType, self),
                                    m.Name, scope.Vars, scope.Bounds);
                            methods[md.Name] = new FunctionType(paramTypes, returnType);
                            methodParamNames[md.Name] = md.Params.Select(p => p.Name).ToArray();
                        }
                    }
                    recordsByQualified[qualified].FillMethodsInPlace(methods, methodParamNames);
                }
            }
        }

        // ─── Проход 3: byModule и exports ───

        foreach (var m in context.Modules)
        {
            var moduleSyms = new Dictionary<string, BslType>(StringComparer.OrdinalIgnoreCase);
            var moduleRecords = new Dictionary<string, BslType>(StringComparer.OrdinalIgnoreCase);
            var moduleAliases = new Dictionary<string, TypeAlias>(StringComparer.OrdinalIgnoreCase);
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

            // P-2: union-алиасы типов (как Records — только Экспорт).
            // В value-namespace (moduleSyms) попадает развёрнутый тип: алиас —
            // прозрачное имя, в системе типов его нет.
            foreach (var a in m.Ast.AliasesOrEmpty)
            {
                if (!a.IsExport) continue;
                var qualified = $"{m.Name}.{a.Name}";
                moduleSyms[a.Name] = aliasesByQualified[qualified].Body;
                moduleAliases[a.Name] = aliasesByQualified[qualified];
                exp.Add(a.Name);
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
                        ? Resolve(p.Type, m.Name, typeVars, typeVarBounds)
                        : ResolveDefaultValueType(p.DefaultValue))
                    .ToArray();
                var returnType = f.IsFunction
                    ? Resolve(f.ReturnType, m.Name, typeVars, typeVarBounds)
                    : BslType.Undefined;

                moduleSyms[f.Name] = new FunctionType(paramTypes, returnType, CountOptionalParams(f));
                moduleFunctions[f.Name] = moduleSyms[f.Name];
                exp.Add(f.Name);
            }

            byModule[m.Name] = moduleSyms;
            functions[m.Name] = moduleFunctions;
            records[m.Name] = moduleRecords;
            aliases[m.Name] = moduleAliases;
            exports[m.Name] = exp;
        }

        return new ProjectSymbolTable(byModule, exports, functions, records, aliases);
    }

    // ───────────── P4-24a: вывод типов возврата через границу модуля ─────────────

    /// <summary>
    /// P4-24a: fixpoint вывода типов возврата <c>Экспорт</c>-функций без явной
    /// аннотации. Внутри модуля это делает <c>SemanticAnalyzer.InferReturnTypes</c>
    /// (P4-24b), но результат того вывода живёт только в локальном scope модуля:
    /// вызов <c>Модуль.Ф()</c> из другого модуля идёт через эту таблицу, где у
    /// неаннотированной функции стоит <see cref="BslType.Unknown"/>. Здесь модули
    /// «обмениваются» выведенными типами, пока таблица не перестанет меняться.
    ///
    /// Каждая итерация только уточняет тип (Unknown не затирает известный,
    /// объединение альтернатив растёт), поэтому процесс сходится. Предел — «число
    /// неаннотированных Экспорт-функций + 2» итерации. Модуль пере-анализируется
    /// только тогда, когда изменился тип в ДРУГОМ модуле (рабочий список):
    /// собственный вывод модуля от его же записи в таблице не зависит.
    ///
    /// Диагностик нет: проход тихий, ошибки тел модулей выдаст их обычный
    /// семантический анализ (см. <c>SemanticAnalyzer.InferExportedReturnTypes</c>).
    /// </summary>
    public void InferReturnTypes(ProjectContext context)
    {
        // Кандидаты — модули, где есть Экспорт-функция без аннотации возврата.
        // Внешние декларации (.d.tbsl) тел не имеют: выводить нечего.
        var candidates = new List<ModuleInfo>();
        var totalFunctions = 0;
        foreach (var m in context.Modules)
        {
            if (m.External) continue;
            var count = 0;
            foreach (var f in m.Ast.Declarations)
                if (f.IsFunction && f.IsExport && f.ReturnType is null) count++;
            if (count == 0) continue;
            candidates.Add(m);
            totalFunctions += count;
        }
        // Модуль в проекте один — межмодульных связей нет, вывод уже сделан
        // основным анализом модуля (P4-24b).
        if (candidates.Count == 0 || context.Modules.Count < 2) return;

        var dirty = new HashSet<string>(
            candidates.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
        var reverse = true;
        for (var iter = 0; iter <= totalFunctions + 1 && dirty.Count > 0; iter++)
        {
            // Направление обхода чередуется (как в P4-24b): в 1С служебные
            // функции лежат ниже вызывающих, поэтому цепочка «А.Ф() → Б.Г()»
            // обычно разрешается за один проход в обратном порядке.
            var order = reverse ? Enumerable.Reverse(candidates) : candidates;
            var visited = new List<string>();
            var anyChanged = false;
            foreach (var m in order)
            {
                if (!dirty.Remove(m.Name)) continue;
                visited.Add(m.Name);

                var moduleChanged = false;
                foreach (var (name, inferred) in InferReturnTypesOfModule(context, m))
                    moduleChanged |= ApplyInferredReturnType(m.Name, name, inferred);
                if (!moduleChanged) continue;

                anyChanged = true;
                // Уже проверенные на этой итерации модули видели старые типы —
                // вернём их в работу (сам изменившийся модуль от собственной
                // записи в таблице не зависит).
                foreach (var prev in visited)
                    if (!string.Equals(prev, m.Name, StringComparison.OrdinalIgnoreCase))
                        dirty.Add(prev);
            }
            if (!anyChanged) break;
            reverse = !reverse;
        }
    }

    /// <summary>
    /// Тихий анализ одного модуля: «имя Экспорт-функции → выведенный тип возврата»
    /// (только функции без аннотации). Внутренняя ошибка анализа не должна ломать
    /// таблицу символов: межмодульный вывод — уточнение, а не проверка, свои
    /// ошибки модуль покажет обычным проходом.
    /// </summary>
    private static IReadOnlyDictionary<string, BslType> InferReturnTypesOfModule(
        ProjectContext context, ModuleInfo module)
    {
        var analyzer = new SemanticAnalyzer(
            strict: context.IsStrict,
            projectContext: context,
            currentDispatcherModuleName: context.DispatcherModuleName(module.Kind),
            lint: false,
            moduleKind: module.Kind,
            objectModuleName: module.Kind == ModuleKind.ObjectModule ? module.ObjectName : null,
            declarationsOnly: module.External,
            objectKind: module.MetadataObjectKind);
        try
        {
            return analyzer.InferExportedReturnTypes(module.Ast);
        }
        catch (Exception)
        {
            // См. комментарий выше: молча оставляем тип Unknown (как до P4-24a).
            return new Dictionary<string, BslType>(StringComparer.OrdinalIgnoreCase);
        }
    }

    /// <summary>
    /// Подставляет выведенный тип возврата в сигнатуру Экспорт-функции таблицы.
    /// Возвращает <c>true</c>, если тип в самом деле изменился (нужно fixpoint'у
    /// <see cref="InferReturnTypes"/>).
    ///
    /// Число optional-параметров сохраняется: вызов из другого модуля по-прежнему
    /// может их пропускать. Запись обновляется и в <c>_functions</c>, и в
    /// <c>_byModule</c> — обе таблицы читаются снаружи
    /// (<see cref="ResolveFunction"/> и <see cref="ExportedSymbols"/>).
    /// </summary>
    private bool ApplyInferredReturnType(string module, string name, BslType inferred)
    {
        if (inferred is UnknownType) return false;
        if (!_functions.TryGetValue(module, out var funcs)
            || !funcs.TryGetValue(name, out var current)
            || current is not FunctionType existing) return false;
        if (existing.Return.Equals(inferred)) return false;

        var updated = new FunctionType(existing.Parameters, inferred, existing.OptionalCount);
        funcs[name] = updated;
        if (_byModule.TryGetValue(module, out var syms)) syms[name] = updated;
        return true;
    }
}

