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
    private readonly Dictionary<string, Dictionary<string, BslType>> _byModule;
    private readonly Dictionary<string, HashSet<string>> _exports;

    public ProjectSymbolTable(
        Dictionary<string, Dictionary<string, BslType>> byModule,
        Dictionary<string, HashSet<string>> exports)
    {
        _byModule = byModule;
        _exports = exports;
    }

    /// <summary>Тип символа в модуле (обычно FunctionType). <c>null</c> — нет такого символа.</summary>
    public BslType? ResolveQualified(string module, string name)
        => _byModule.TryGetValue(module, out var syms)
           && syms.TryGetValue(name, out var t) ? t : null;

    /// <summary>
    /// Разрешение неквалифицированного имени из модуля <paramref name="callerModule"/>
    /// с учётом его usings. Локальное имя выигрывает у импортированного
    /// (совпадает с поведением `using static` в C#).
    /// При коллизии в импортах (два модуля дают имя, локального нет) —
    /// возвращает <see cref="NameResolution.Ambiguous"/>, чтобы caller выдал диагностику.
    /// </summary>
    public NameResolution ResolveUnqualified(
        string callerModule, IReadOnlyList<string> usings, string name)
    {
        if (_byModule.TryGetValue(callerModule, out var local)
            && local.TryGetValue(name, out var localType))
            return new NameResolution.Resolved(localType, callerModule);

        string? foundModule = null;
        BslType? foundType = null;

        foreach (var usedModule in usings)
        {
            if (!_byModule.TryGetValue(usedModule, out var syms)) continue;
            if (!syms.TryGetValue(name, out var t)) continue;

            if (foundType is not null)
                return new NameResolution.Ambiguous(new[] { foundModule!, usedModule });
            foundModule = usedModule;
            foundType = t;
        }

        return foundType is not null
            ? new NameResolution.Resolved(foundType, foundModule!)
            : new NameResolution.NotFound();
    }

    public bool IsExported(string module, string name)
        => _exports.TryGetValue(module, out var e) && e.Contains(name);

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
        // currentModule: для поиска локальных records.
        // usings: для поиска импортированных records.
        // typeVars: generic-параметры текущей функции (если есть).

        BslType Resolve(
            TypeRef? tref, string currentModule, IReadOnlyList<string> usings,
            IReadOnlySet<string>? typeVars)
        {
            if (tref is null) return BslType.Unknown;

            if (tref is UnionTypeRef union)
                return UnionType.Normalize(
                    union.Alternatives
                        .Select(a => Resolve(a, currentModule, usings, typeVars))
                        .ToArray());

            if (tref is NamedTypeRef named)
            {
                var name = named.Name.ToString();

                if (typeVars is not null && typeVars.Contains(name))
                    return new TypeVarType(name);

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
                        named.TypeArgsOrEmpty[0], currentModule, usings, typeVars));
                }

                // Соответствие<K, V> — рекурсивно
                if (name.Equals("Соответствие", StringComparison.OrdinalIgnoreCase)
                    && named.TypeArgsOrEmpty.Count == 2)
                {
                    var k = Resolve(named.TypeArgsOrEmpty[0], currentModule, usings, typeVars);
                    var v = Resolve(named.TypeArgsOrEmpty[1], currentModule, usings, typeVars);
                    return new MapType(k, v);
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

                // Импортированный record
                foreach (var used in usings)
                {
                    if (recordsByQualified.TryGetValue($"{used}.{name}", out var imported))
                        return imported;
                }
            }

            return typeVars is not null
                ? TypeConversion.FromRefWithTypeVars(tref, typeVars)
                : TypeConversion.FromRef(tref);
        }

        // ─── Проход 2a: поля (методы пока пустые) ───

        foreach (var m in context.Modules)
        {
            foreach (var r in m.Ast.RecordsOrEmpty)
            {
                var qualified = $"{m.Name}.{r.Name}";

                var newFields = new List<RecordField>();
                foreach (var f in r.Fields)
                {
                    if (f.Type is null) continue;
                    newFields.Add(new RecordField(
                        f.Name, Resolve(f.Type, m.Name, m.Usings, null)));
                }

                var existing = recordsByQualified[qualified];
                recordsByQualified[qualified] = existing with { Fields = newFields };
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
                    foreach (var md in r.Methods)
                    {
                        var paramTypes = md.Params
                            .Select(p => Resolve(p.Type, m.Name, m.Usings, null))
                            .ToArray();
                        var returnType = md.ReturnType is null
                            ? BslType.Undefined
                            : Resolve(md.ReturnType, m.Name, m.Usings, null);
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
                            var paramTypes = md.Params
                                .Select(p => Resolve(p.Type, m.Name, m.Usings, null))
                                .ToArray();
                            var returnType = md.ReturnType is null
                                ? BslType.Undefined
                                : Resolve(md.ReturnType, m.Name, m.Usings, null);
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
            var exp = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            // Records
            foreach (var r in m.Ast.RecordsOrEmpty)
            {
                if (!r.IsExport) continue;
                var qualified = $"{m.Name}.{r.Name}";
                moduleSyms[r.Name] = recordsByQualified[qualified];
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
                        typeVarBounds[bname] = Resolve(boundRef, m.Name, m.Usings, typeVars: null);
                }

                var paramTypes = f.Params
                    .Select(p => p.Type is not null
                        ? Resolve(p.Type, m.Name, m.Usings, typeVars)
                        : ResolveDefaultValueType(p.DefaultValue))
                    .ToArray();
                var returnType = f.IsFunction
                    ? Resolve(f.ReturnType, m.Name, m.Usings, typeVars)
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
                exp.Add(f.Name);
            }

            byModule[m.Name] = moduleSyms;
            exports[m.Name] = exp;
        }

        return new ProjectSymbolTable(byModule, exports);
    }
}

/// <summary>Результат разрешения имени: успех, отсутствие, коллизия.</summary>
public abstract record NameResolution
{
    public sealed record Resolved(BslType Type, string Module) : NameResolution;
    public sealed record NotFound : NameResolution;
    public sealed record Ambiguous(IReadOnlyList<string> Modules) : NameResolution;
}
