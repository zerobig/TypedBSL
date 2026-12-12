using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Query;
using static TypedBsl.Compiler.Semantics.TypeCompat;

namespace TypedBsl.Compiler.Semantics;

public sealed class SemanticAnalyzer
{
    private readonly List<Diagnostic> _diagnostics = new();
    // Тип каждого AST-узла, вычисленный во время Analyze. Используется
    // для hover/completion в LSP (P5-10: заменяет re-run TypeOf с null
    // expected, который давал (?) => ? для лямбд и Unknown для param'ов).
    private readonly Dictionary<SourceSpan, Type> _typeTable = new();

    // P5-23: (Span, Scope) для каждого stmt/block, заполняется в CheckBlock/CheckStmt.
    // Заменяет WalkToPosition + AccumulateImplicitDecls. Сортируется в конце Analyze;
    // GetScopeAtPosition = binary search + backward scan (O(log N + D), D — глубина).
    private readonly List<(SourceSpan Span, Scope Scope)> _scopeList = new();
    private (SourceSpan Span, Scope Scope)[]? _scopeListSorted;
        
    private readonly bool _strict;
    private readonly ProjectContext? _projectContext;
    private readonly string? _currentDispatcherModuleName;
    private string? _currentModuleName;

    private readonly List<RecordMethodCallInfo> _recordMethodCalls = new();

    /// <summary>Вызовы методов record'ов, зарегистрированные при анализе.</summary>
    public IReadOnlyList<RecordMethodCallInfo> RecordMethodCalls => _recordMethodCalls;
    private readonly CrossModuleRecordUsage _crossModuleRecords = new();

    public CrossModuleRecordUsage CrossModuleRecords => _crossModuleRecords;

    private Scope _moduleScope = new();

    private static readonly HashSet<string> StructPlatformMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "Вставить", "Удалить", "Свойство", "Получить", "Количество",
        "Ключи", "Значения", "Очистить",
    };

    public SemanticAnalyzer(
        bool strict = false,
        ProjectContext? projectContext = null,
        string? currentDispatcherModuleName = null)
    {
        _strict = strict;
        _projectContext = projectContext;
        _currentDispatcherModuleName = currentDispatcherModuleName;
    }

    public IReadOnlyList<Diagnostic> Analyze(ModuleAst module)
    {
        _diagnostics.Clear();
        _typeTable.Clear();
        _scopeList.Clear();
        _scopeListSorted = null;
        _recordMethodCalls.Clear();
        _crossModuleRecords.NewExprQualifiedNames.Clear();
        _crossModuleRecords.EtoTipZnchIdentifiers.Clear();
        _currentModuleName = module.ModuleName;
        _moduleScope = new Scope();
        CollectModuleDeclarations(module);
        foreach (var f in module.Declarations) CheckFunction(f);
        CheckBlock(module.TopLevelStatements, _moduleScope, Type.Undefined);
        SortScopeList();
        return _diagnostics.ToArray();
    }

    private void SortScopeList()
    {
        if (_scopeList.Count == 0)
        {
            _scopeListSorted = Array.Empty<(SourceSpan, Scope)>();
            return;
        }
        var arr = _scopeList.ToArray();
        Array.Sort(arr, (a, b) =>
        {
            var c = a.Span.Line.CompareTo(b.Span.Line);
            if (c != 0) return c;
            c = a.Span.Column.CompareTo(b.Span.Column);
            if (c != 0) return c;
            // При равных start — по возрастанию depth (moduleScope depth 0
            // раньше, funcScope/narrow depth 1+ позже). Backward scan в
            // FindScopeByPosition от `last` встретит более глубокий первым.
            // Пример: TopLevelBlock.Span == FuncDecl.Span == [1:0..4:12].
            return ScopeDepth(a.Scope).CompareTo(ScopeDepth(b.Scope));
        });
        _scopeListSorted = arr;
    }

    private static int ScopeDepth(Scope s)
    {
        int d = 0;
        var p = s.Parent;
        while (p is not null) { d++; p = p.Parent; }
        return d;
    }

    // ───────────── Collection pass ─────────────

    private static readonly HashSet<string> ReservedFunctionNames
        = new(StringComparer.OrdinalIgnoreCase) { "__typedbsl_invoke" };

    private static readonly Dictionary<string, Type> EmptyNarrowings
        = new(StringComparer.OrdinalIgnoreCase);

    private void CollectModuleDeclarations(ModuleAst module)
    {
        // ─── Records ───

        var recordMap = new Dictionary<string, RecordType>(StringComparer.OrdinalIgnoreCase);

        // Фаза A: только поля
        foreach (var r in module.RecordsOrEmpty)
        {
            var fields = new List<RecordField>();
            var seenFieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var f in r.Fields)
            {
                if (f.Type is null)
                {
                    Error(f.Span,
                        $"Field '{f.Name}' in Record '{r.Name}' must have an explicit type.");
                    continue;
                }
                if (f.DefaultValue is not null)
                    Error(f.Span,
                        "Default values in Record fields are not supported yet.");
                if (!seenFieldNames.Add(f.Name))
                {
                    Error(f.Span, $"Duplicate field '{f.Name}' in Record '{r.Name}'.");
                    continue;
                }
                var t = ResolveTypeRefWithRecords(f.Type, _moduleScope, null, recordMap);
                fields.Add(new RecordField(f.Name, t));
            }
            var rtName = string.IsNullOrEmpty(_currentModuleName)
                ? r.Name
                : $"{_currentModuleName}.{r.Name}";
            recordMap[r.Name] = new RecordType(rtName, fields, null);
        }

        // Фаза B: методы
        foreach (var r in module.RecordsOrEmpty)
        {
            if (r.Methods is null) continue;
            var existing = recordMap[r.Name];
            var methods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);

            foreach (var m in r.Methods)
            {
                if (m.GenericParamsOrEmpty.Count > 0)
                {
                    Error(m.Span,
                        $"Generic methods in Records are not supported yet ('{m.Name}').");
                    continue;
                }
                if (existing.Fields.Any(f =>
                        f.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    Error(m.Span,
                        $"Record '{r.Name}': name '{m.Name}' is used both as field and method.");
                    continue;
                }
                if (methods.ContainsKey(m.Name))
                {
                    Error(m.Span,
                        $"Duplicate method '{m.Name}' in Record '{r.Name}'.");
                    continue;
                }
                methods[m.Name] = BuildMethodType(m, recordMap);
            }
            recordMap[r.Name] = existing with { Methods = methods };
        }

        // Фаза B.2: fixpoint для self-recursive return types.
        //
        // В фазе B `A.WithRaise(): A` резолвится в RecordType(A, fields, methods),
        // где `methods` — ПОСТРОЕННЫЕ в этой же фазе для A. Но на момент построения
        // `BuildMethodType` видит `recordMap` только с текущими (частично построенными)
        // методами. Например, для A.WithRaise возврат указывает на M0 = A с
        // методами из фазы B, но сам M0 ссылается на PhaseA-A (без методов).
        //
        // Каждая итерация пересобирает методы с текущим recordMap:
        //   M0.WithRaise.Return = PhaseA-A (no methods)
        //   M1.WithRaise.Return = M0          (M0 has methods)
        //   M2.WithRaise.Return = M1          (M1 has methods)
        //   ...
        // Для цепочки `A.M().M().Value()` на глубине D нужно M_D. `records.Count + 1`
        // итераций покрывают любую конечную цепочку взаимной рекурсии между
        // Records (каждая итерация добавляет 1 уровень).
        var maxIterations = module.RecordsOrEmpty.Count + 1;
        for (var iter = 0; iter < maxIterations; iter++)
        {
            foreach (var r in module.RecordsOrEmpty)
            {
                if (r.Methods is null) continue;
                var existing = recordMap[r.Name];
                var methods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in r.Methods)
                {
                    // Только методы, прошедшие валидацию в фазе B
                    if (existing.Methods?.ContainsKey(m.Name) != true) continue;
                    methods[m.Name] = BuildMethodType(m, recordMap);
                }
                recordMap[r.Name] = existing with { Methods = methods };
            }
        }

        // Фаза C: регистрация record'ов в scope
        foreach (var r in module.RecordsOrEmpty)
        {
            if (!_moduleScope.TryDeclare(r.Name, recordMap[r.Name], SymbolKind.Record))
                Error(r.Span, $"Duplicate Record '{r.Name}'");
        }

        // ─── Module variables ───
        foreach (var v in module.Variables)
        {
            var t = ResolveTypeRef(v.Type, _moduleScope);
            if (!_moduleScope.TryDeclare(v.Name, t, SymbolKind.Variable))
                Error(v.Span, $"Duplicate module variable '{v.Name}'");
        }

        // ─── Functions ───
        foreach (var f in module.Declarations)
        {
            if (ReservedFunctionNames.Contains(f.Name))
            {
                Error(f.Span, $"Function name '{f.Name}' is reserved by the compiler.");
                continue;
            }

            var typeVars = new HashSet<string>(f.GenericParamsOrEmpty, StringComparer.Ordinal);
            var typeVarBounds = ResolveGenericBounds(f);

            var paramTypes = f.Params
                .Select(p => ResolveTypeRef(p.Type, _moduleScope, typeVars, typeVarBounds))
                .ToArray();
            var returnType = f.IsFunction
                ? ResolveTypeRef(f.ReturnType, _moduleScope, typeVars, typeVarBounds)
                : Type.Undefined;
            var ft = new FunctionType(paramTypes, returnType);
            if (!_moduleScope.TryDeclare(f.Name, ft, SymbolKind.Function))
                Error(f.Span, $"Duplicate function '{f.Name}'");
        }
    }

    // ───────────── Check pass ─────────────

    private void CheckFunction(FuncDeclAst f)
    {
        var scope = BuildFunctionScope(f, emitDiagnostics: true);
        _scopeList.Add((f.Span, scope));
        var typeVars = new HashSet<string>(f.GenericParamsOrEmpty, StringComparer.Ordinal);
        var typeVarBounds = ResolveGenericBounds(f);

        var returnType = f.IsFunction
            ? ResolveTypeRef(f.ReturnType, _moduleScope, typeVars, typeVarBounds)
            : Type.Undefined;

        CheckBlock(f.Body, scope, returnType);
    }

    /// <summary>
    /// Строит локальный scope функции: parent — <see cref="_moduleScope"/>,
    /// внутри — params и locals. Используется в <see cref="CheckFunction"/>
    /// (с диагностиками на дубликаты) и в <see cref="GetScopeAtPosition"/>
    /// (без диагностик — LSP не должен генерировать ошибки из collect-фазы).
    /// </summary>
    private Scope BuildFunctionScope(FuncDeclAst f, bool emitDiagnostics = false)
    {
        var scope = new Scope(_moduleScope);
        var typeVars = new HashSet<string>(f.GenericParamsOrEmpty, StringComparer.Ordinal);
        var typeVarBounds = ResolveGenericBounds(f);

        foreach (var p in f.Params)
        {
            var t = ResolveTypeRef(p.Type, _moduleScope, typeVars, typeVarBounds);
            scope.TryDeclare(p.Name, t, SymbolKind.Parameter);
            _typeTable[p.Span] = t;
        }
        foreach (var v in f.LocalVars)
        {
            var t = ResolveTypeRef(v.Type, _moduleScope, typeVars, typeVarBounds);
            if (!scope.TryDeclare(v.Name, t, SymbolKind.Variable) && emitDiagnostics)
                Error(v.Span, $"Duplicate local variable '{v.Name}'");
        }
        return scope;
    }

    /// <summary>
    /// Scope в точке (line, col). P5-23: O(log N + D) через _scopeListSorted
    /// (N = statements, D = глубина вложенности). Заполняется в CheckBlock/CheckStmt
    /// во время Analyze — narrowing уже применён к scope'у веток.
    ///
    /// Требует <see cref="Analyze"/>. Позиция вне statement (module-vars,
    /// declarations) → <see cref="_moduleScope"/>. Позиция вне module → null.
    /// </summary>
    public Scope? GetScopeAtPosition(ModuleAst module, int line, int col)
    {
        var found = FindScopeByPosition(line, col);
        if (found is not null) return found;

        if (AstQuery.SpanContains(module.Span, line, col))
            return _moduleScope;

        return null;
    }

    private Scope? FindScopeByPosition(int line, int col)
    {
        var arr = _scopeListSorted;
        if (arr is null || arr.Length == 0) return null;

        // Binary search: последний индекс с StartLine <= line.
        int lo = 0, hi = arr.Length - 1, last = -1;
        while (lo <= hi)
        {
            var mid = (lo + hi) / 2;
            if (arr[mid].Span.Line <= line) { last = mid; lo = mid + 1; }
            else hi = mid - 1;
        }
        if (last < 0) return null;

        // Pass 1: точное попадание (SpanContains, end-exclusive).
        for (int i = last; i >= 0; i--)
        {
            var (span, scope) = arr[i];
            if (AstQuery.SpanContains(span, line, col))
                return scope;
        }

        // Pass 2: cursor в trailing whitespace / на границе span (EndColumn
        // exclusive) — ищем innermost по line-range. Например, `Возврат `
        // + пробел: Return span `[3:4..3:11]`, cursor `(3, 12)` не входит,
        // но line-range 3..3 содержит. Возвращаем scope enclosing блока.
        for (int i = last; i >= 0; i--)
        {
            var (span, scope) = arr[i];
            if (span.Line <= line && line <= span.EndLine)
                return scope;
        }

        return null;
    }

    private void CheckBlock(BlockStmtAst block, Scope scope, Type returnType)
    {
        _scopeList.Add((block.Span, scope));
        foreach (var stmt in block.Statements) CheckStmt(stmt, scope, returnType);
    }

    private void CheckStmt(StmtAst stmt, Scope scope, Type returnType)
    {
        _scopeList.Add((stmt.Span, scope));
        switch (stmt)
        {
            case VarDeclStmtAst:
                break;
            case AssignmentStmtAst a:
                CheckAssignment(a, scope);
                break;
            case CallStmtAst c:
                TypeOf(c.Call, scope);
                break;
            case IfStmtAst i:
                {
                    TypeOf(i.Condition, scope);

                    // Narrowing для цепочки Если/ИначеЕсли/Иначе:
                    //   then-ветка      → X = guardType
                    //   else/elseIf     → X ∈ complement (накапливается)
                    //   elseIf-then     → X = guardType (на фоне предыдущих негативов)
                    var narrowings = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);

                    var thenGuard = MatchTypeGuard(i.Condition, scope);
                    var thenScope = new NarrowScope(scope);
                    ApplyNarrowings(scope, thenScope, narrowings);
                    ApplyGuard(thenScope, thenGuard, narrowings, scope);
                    CheckBlock(i.ThenBody, thenScope, returnType);
                    AccumulateNegative(narrowings, thenGuard, scope);

                    foreach (var (cond, body) in i.ElseIfs)
                    {
                        var elseIfScope = new NarrowScope(scope);
                        ApplyNarrowings(scope, elseIfScope, narrowings);
                        TypeOf(cond, elseIfScope);

                        var elseIfGuard = MatchTypeGuard(cond, elseIfScope);
                        ApplyGuard(elseIfScope, elseIfGuard, narrowings, scope);
                        CheckBlock(body, elseIfScope, returnType);
                        AccumulateNegative(narrowings, elseIfGuard, scope);
                    }

                    if (i.ElseBody is not null)
                    {
                        var elseScope = new NarrowScope(scope);
                        ApplyNarrowings(scope, elseScope, narrowings);
                        CheckBlock(i.ElseBody, elseScope, returnType);
                    }
                    break;
                }
            case WhileStmtAst w:
                {
                    TypeOf(w.Condition, scope);
                    var whileGuard = MatchTypeGuard(w.Condition, scope);
                    var whileScope = new NarrowScope(scope);
                    // Narrowing в теле цикла. После цикла — не сужаем
                    // (тело могло не выполниться ни разу, или условие стало false).
                    ApplyGuard(whileScope, whileGuard,
                        narrowings: EmptyNarrowings, scope);
                    CheckBlock(w.Body, whileScope, returnType);
                    break;
                }
            case ForStmtAst fs:
                TypeOf(fs.From, scope);
                TypeOf(fs.To, scope);
                CheckBlock(fs.Body, scope, returnType);
                break;
            case ForEachStmtAst fe:
                {
                    // Переменная цикла — shadowing через NarrowScope:
                    //   • внутри тела X = элемент коллекции (ElementTypeOf)
                    //   • снаружи цикла — как было (function-scoped семантика 1С
                    //     для *новых* переменных через NarrowScope.TryDeclare → parent;
                    //     для X — shadowing, отличается от 1С, см. limitations.md)
                    var inType = TypeOf(fe.In, scope);
                    var elemType = ElementTypeOf(inType);
                    var iterScope = new NarrowScope(scope);
                    iterScope.Shadow(fe.Variable, elemType, SymbolKind.Variable);
                    CheckBlock(fe.Body, iterScope, returnType);
                    break;
                }
            case TryStmtAst t:
                CheckBlock(t.TryBody, scope, returnType);
                CheckBlock(t.ExceptBody, scope, returnType);
                break;
            case ReturnStmtAst r:
                CheckReturn(r, scope, returnType);
                break;
            case RaiseStmtAst ra:
                if (ra.Value is not null) TypeOf(ra.Value, scope);
                break;
            case ExecuteStmtAst ex:
                TypeOf(ex.Arg, scope);
                break;
            case AddHandlerStmtAst ah:
                TypeOf(ah.Event, scope);
                TypeOf(ah.Handler, scope);
                break;
            case RemoveHandlerStmtAst rh:
                TypeOf(rh.Event, scope);
                TypeOf(rh.Handler, scope);
                break;
            case WaitStmtAst ws:
                TypeOf(ws.Operand, scope);
                break;
            case LabelStmtAst lbl:
                if (lbl.Inner is not null) CheckStmt(lbl.Inner, scope, returnType);
                break;
            case ContinueStmtAst:
            case BreakStmtAst:
            case GotoStmtAst:
            case RegionStmtAst:
            case EndRegionStmtAst:
                break;
        }
    }

    // ───────────── Assignment ─────────────

    private void CheckAssignment(AssignmentStmtAst a, Scope scope)
    {
        // X.f = v — поле структуры
        if (a.Target is MemberAccessExprAst memberTarget)
        {
            CheckFieldAssignment(memberTarget, a.Value, scope);
            return;
        }

        var valueType = TypeOf(a.Value, scope);
        var targetSymbol = a.Target is IdentifierExprAst idTarget
            ? scope.Lookup(idTarget.Name) : null;

        if (a.Target is IdentifierExprAst id && targetSymbol is null)
        {
            scope.TryDeclare(id.Name, valueType, SymbolKind.Variable);
            _typeTable[id.Span] = valueType;  // hover на `Запрос` в `Запрос = Новый Запрос`
            return;
        }

        var targetType = targetSymbol?.Type ?? TypeOf(a.Target, scope);
        if (IsCompatible(targetType, valueType)) return;

        var message = $"Cannot assign '{valueType}' to '{targetType}'";
        if (_strict) Error(a.Value.Span, message);
        else Warn(a.Value.Span, message + " (non-strict: use --strict to fail on this)");
    }

    private void CheckFieldAssignment(MemberAccessExprAst target, ExprAst value, Scope scope)
    {
        var objType = TypeOf(target.Target, scope);
        var valueType = TypeOf(value, scope);

        // Record: nominal-поля
        if (objType is RecordType rt)
        {
            var field = rt.GetField(target.Member);
            if (field is not null)
            {
                if (!TypeCompat.IsCompatible(field.Type, valueType))
                    TypeErrorOrWarn(value.Span,
                        $"Нельзя присвоить '{valueType}' в поле '{target.Member}' " +
                        $"типа '{field.Type}'");
                return;
            }

            var msg = $"Record '{rt.Name}' не имеет поля '{target.Member}'.";
            if (_strict) Error(target.Span, msg);
            else Warn(target.Span, msg + " (non-strict: use --strict to fail on this)");
            return;
        }

        // StructType: как было
        if (objType is not StructType st)
            return;

        if (st.Fields.TryGetValue(target.Member, out var fieldType))
        {
            if (!TypeCompat.IsCompatible(fieldType, valueType))
                TypeErrorOrWarn(value.Span,
                    $"Нельзя присвоить '{valueType}' в поле '{target.Member}' " +
                    $"типа '{fieldType}'");
            return;
        }

        if (st.HasUnknownFields) return;

        var structMsg = $"Структура не имеет поля '{target.Member}'. " +
                        "Для добавления полей объявите переменную как 'Перем X: Структура'.";
        if (_strict) Error(target.Span, structMsg);
        else Warn(target.Span, structMsg + " (non-strict: use --strict to fail on this)");
    }

    private void CheckReturn(ReturnStmtAst r, Scope scope, Type returnType)
    {
        if (returnType == Type.Undefined)
        {
            if (r.Value is not null) TypeOf(r.Value, scope);
            return;
        }
        if (r.Value is null)
        {
            if (!IsCompatible(returnType, Type.Undefined))
                Error(r.Span, $"Return without value, expected '{returnType}'");
            return;
        }
        var actual = TypeOf(r.Value, scope, returnType);
        if (!IsCompatible(returnType, actual))
            TypeErrorOrWarn(r.Value.Span,
                $"Return type mismatch: expected '{returnType}', got '{actual}'");
    }

    /// <summary>
    /// Резолвинг TypeRef с учётом текущего scope (records) и generic-параметров.
    /// Отличие от <see cref="TypeConversion.FromRef"/>: record-типы в аннотациях
    /// (<c>Перем P: Point</c>, <c>Функция F(A: Point)</c>) разрешаются в
    /// <see cref="RecordType"/> через scope, а не в <see cref="NamedType"/>.
    ///
    /// Вложенные record в generic-параметрах (например, <c>Массив&lt;Point&gt;</c>)
    /// пока не разрешаются — это ограничение этапа 1, задокументировано в бэклоге.
    /// </summary>
    private Type ResolveTypeRef(
        TypeRef? tref,
        Scope scope,
        IReadOnlySet<string>? typeVars = null,
        IReadOnlyDictionary<string, Type>? typeVarBounds = null)
    {
        if (tref is UnionTypeRef union)
            return UnionType.Normalize(
                union.Alternatives
                    .Select(a => ResolveTypeRef(a, scope, typeVars, typeVarBounds))
                    .ToArray());

        if (tref is NamedTypeRef badq
            && badq.Name.Parts.Count > 1
            && (badq.Name.Parts[0] == "Неопределено" || badq.Name.Parts[0] == "Null"))
        {
            var msg = $"'{badq.Name.Parts[0]}' не может быть квалифицированным именем типа";
            // Дедуп: params резолвятся дважды (CollectModuleDeclarations +
            // CheckFunction), плюс рекурсия из UnionTypeRef — без проверки
            // одна ошибка в аннотации даёт 2+ диагностики подряд.
            if (!_diagnostics.Any(d => d.Span == badq.Span && d.Message == msg))
                TypeErrorOrWarn(badq.Span, msg);
            return Type.Unknown;
        }

        if (tref is NamedTypeRef named)
        {
            var name = named.Name.ToString();
            if (typeVars is not null && typeVars.Contains(name))
            {
                var bound = typeVarBounds is not null && typeVarBounds.TryGetValue(name, out var b)
                    ? b
                    : null;
                return new TypeVarType(name, bound);
            }

            // Параметризованный Массив<Inner>
            if (name.Equals("Массив", StringComparison.OrdinalIgnoreCase)
                && named.TypeArgsOrEmpty.Count == 1)
            {
                var inner = ResolveTypeRef(named.TypeArgsOrEmpty[0], scope, typeVars, typeVarBounds);
                return new ArrayType(inner);
            }

            // Параметризованный Соответствие<K, V>
            if (name.Equals("Соответствие", StringComparison.OrdinalIgnoreCase)
                && named.TypeArgsOrEmpty.Count == 2)
            {
                var k = ResolveTypeRef(named.TypeArgsOrEmpty[0], scope, typeVars, typeVarBounds);
                var v = ResolveTypeRef(named.TypeArgsOrEmpty[1], scope, typeVars, typeVarBounds);
                return new MapType(k, v);
            }

            // P1-5: квалифицированное имя A.Point → cross-module RecordType.
            // Без этого "A.Point" уходит в scope.Lookup (unqualified) → null,
            // затем ResolveUnqualified → null, затем NamedType("A.Point").
            if (named.Name.Parts.Count >= 2 && _projectContext?.Symbols is not null)
            {
                var mod = named.Name.Parts[0];
                var recName = string.Join(".", named.Name.Parts.Skip(1));
                if (_projectContext.Symbols.ResolveQualified(mod, recName) is RecordType qrt)
                    return qrt;
            }

            var sym = scope.Lookup(name);
            if (sym is not null && sym.Kind == SymbolKind.Record)
                return sym.Type;

            // Cross-module Record через импорты
            if (_projectContext?.Symbols is not null && _currentModuleName is not null)
            {
                var resolution = _projectContext.Symbols.ResolveUnqualified(
                    _currentModuleName, GetCurrentUsings(), name);
                if (resolution is NameResolution.Resolved resolved
                    && resolved.Type is RecordType rt)
                    return rt;
            }
        }
        var result = typeVars is not null
            ? TypeConversion.FromRefWithTypeVars(tref, typeVars, typeVarBounds)
            : TypeConversion.FromRef(tref);
        return CheckResolvedType(tref, result);
    }

    /// <summary>
    /// Резолвит bounds generic-параметров функции в словарь имя → Type.
    /// Bound резолвится БЕЗ typeVars: в MVP bound не может ссылаться на другой
    /// typeVar (<c>&lt;T: U&gt;</c> — не поддерживается).
    ///
    /// Возвращает <c>null</c>, если bounds нет — чтобы не выделять пустой словарь.
    /// </summary>
    private Dictionary<string, Type>? ResolveGenericBounds(FuncDeclAst f)
    {
        if (f.GenericParamBoundsOrEmpty.Count == 0) return null;
        var result = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var (name, boundRef) in f.GenericParamBoundsOrEmpty)
        {
            // Bound резолвится в _moduleScope без typeVars.
            // Например, <T: Число> → Type.Number; <T: Point> → RecordType(Point).
            result[name] = ResolveTypeRef(boundRef, _moduleScope, typeVars: null);
        }
        return result;
    }

    private Type ResolveTypeRefWithRecords(
        TypeRef? tref,
        Scope scope,
        IReadOnlySet<string>? typeVars,
        IReadOnlyDictionary<string, RecordType> records)
    {
        if (tref is UnionTypeRef union)
            return UnionType.Normalize(
                union.Alternatives
                    .Select(a => ResolveTypeRefWithRecords(a, scope, typeVars, records))
                    .ToArray());

        if (tref is NamedTypeRef named)
        {
            var name = named.Name.ToString();
            if (typeVars is not null && typeVars.Contains(name))
                return new TypeVarType(name);

            if (name.Equals("Массив", StringComparison.OrdinalIgnoreCase)
                && named.TypeArgsOrEmpty.Count == 1)
            {
                var inner = ResolveTypeRefWithRecords(
                    named.TypeArgsOrEmpty[0], scope, typeVars, records);
                return new ArrayType(inner);
            }

            if (name.Equals("Соответствие", StringComparison.OrdinalIgnoreCase)
                && named.TypeArgsOrEmpty.Count == 2)
            {
                var k = ResolveTypeRefWithRecords(
                    named.TypeArgsOrEmpty[0], scope, typeVars, records);
                var v = ResolveTypeRefWithRecords(
                    named.TypeArgsOrEmpty[1], scope, typeVars, records);
                return new MapType(k, v);
            }

            if (records.TryGetValue(name, out var rt))
                return rt;
        }
        return ResolveTypeRef(tref, scope, typeVars);
    }

    private FunctionType BuildMethodType(
        FuncDeclAst method,
        IReadOnlyDictionary<string, RecordType> recordMap)
    {
        var paramTypes = method.Params
            .Select(p => ResolveTypeRefWithRecords(p.Type, _moduleScope, null, recordMap))
            .ToArray();
        var returnType = ResolveTypeRefWithRecords(method.ReturnType, _moduleScope, null, recordMap);
        return new FunctionType(paramTypes, returnType);
    }

    // ───────────── Type inference ─────────────

    public Type TypeOf(ExprAst expr, Scope scope, Type? expected = null)
    {
        var result = TypeOfCore(expr, scope, expected);
        _typeTable[expr.Span] = result;
        return result;
    }

    /// <summary>
    /// Тип по Span из таблицы, заполненной во время <see cref="Analyze"/>.
    /// <c>null</c> — Span не из AST или позиция не в expression.
    /// </summary>
    public Type? TryGetType(SourceSpan span)
        => _typeTable.TryGetValue(span, out var t) ? t : null;

    private Type TypeOfCore(ExprAst expr, Scope scope, Type? expected = null)
        => expr switch
        {
            LiteralExprAst lit => LiteralType(lit),
            IdentifierExprAst id => scope.Lookup(id.Name)?.Type ?? Type.Unknown,
            MemberAccessExprAst m => TypeOfMemberAccess(m, scope),
            IndexAccessExprAst ix => TypeOfIndex(ix, scope),
            CallExprAst c => TypeOfCall(c, scope),
            BinaryExprAst b => TypeOfBinary(b, scope),
            UnaryExprAst u => TypeOfUnary(u, scope),
            TernaryExprAst t => TypeOfTernary(t, scope, expected),
            CaseExprAst c => TypeOfCase(c, scope, expected),
            NewExprAst n => TypeOfNew(n, scope),
            LambdaExprAst lam => TypeOfLambda(lam, scope, expected as FunctionType),
            WaitExprAst w => TypeOf(w.Operand, scope),
            ArrayLiteralExprAst arr => TypeOfArrayLiteral(arr, scope),
            StructLiteralExprAst s => TypeOfStructLiteral(s, scope),
            _ => Type.Unknown,
        };

    private static Type LiteralType(LiteralExprAst lit)
        => lit.Kind switch
        {
            LiteralKind.Number => Type.Number,
            LiteralKind.String => Type.String,
            LiteralKind.Boolean => Type.Boolean,
            LiteralKind.Date => Type.Date,
            LiteralKind.Undefined => Type.Undefined,
            LiteralKind.Null => Type.Null,
            _ => Type.Unknown,
        };

    // ───────────── Member access ─────────────

    private Type TypeOfMemberAccess(MemberAccessExprAst m, Scope scope)
    {
        // P2-11: Справочники.X / Документы.X / Перечисления.X.
        // Справочники — не переменная в scope, это platform-root; без этого
        // TypeOf(Справочники) вернул бы Unknown и member access провалился.
        if (m.Target is IdentifierExprAst { Name: var rootName }
            && scope.Lookup(rootName) is null
            && PlatformTypeFactory.IsManagerRoot(rootName))
        {
            var manager = PlatformTypeFactory.ResolveManager(rootName, m.Member);
            if (manager is not null) return manager;
        }

        var target = TypeOf(m.Target, scope);

        // P2-11: NamedType("СправочникСсылка.X") — self-ref из кэша
        // (внутри BuildXxx) или поле `Ссылка` manager'а. Разворачиваем
        // в RecordType для member lookup.
        if (target is NamedType pnt && PlatformTypeFactory.IsPlatformRefType(pnt.QualifiedName))
        {
            if (PlatformTypeFactory.ResolvePlatformType(pnt.QualifiedName) is { } resolved)
                target = resolved;
        }

        if (target is TypeVarType tv)
        {
            if (tv.Bound is null)
            {
                TypeErrorOrWarn(MemberSpan(m),
                    $"Доступ к члену '{m.Member}' на обобщённом параметре без bound. " +
                    $"Добавьте bound (например, '<{tv.Name}: RecordName>').");
                return Type.Unknown;
            }
            target = tv.Bound;
        }

        if (target is UnionType)
        {
            TypeErrorOrWarn(MemberSpan(m),
                $"Доступ к члену '{m.Member}' на union-типе '{target}'. " +
                "Сначала сузьте тип (narrowing через 'ЭтоТипЗнч' " +
                "либо объявите конкретный тип).");
            return Type.Unknown;
        }

        if (target is RecordType rt)
        {
            var field = rt.GetField(m.Member);
            if (field is not null) return field.Type;

            // P2-11: platform-type (HasUnknownFields: true) — поле может быть
            // пользовательским реквизитом, известным только из metadata (P2-12).
            // Unknown без диагностики.
            if (rt.HasUnknownFields) return Type.Unknown;

            var msg = $"Record '{rt.Name}' has no field '{m.Member}'.";
            if (_strict) Error(MemberSpan(m), msg);
            else Warn(MemberSpan(m), msg + " (non-strict: use --strict to fail on this)");
            return Type.Unknown;
        }

        if (target is not StructType st)
            return Type.Unknown;

        if (st.Fields.TryGetValue(m.Member, out var ft))
            return ft;

        if (st.HasUnknownFields)
            return Type.Unknown;

        var msg2 = $"Структура не имеет поля '{m.Member}'. " +
                   "Объявите переменную как 'Перем X: Структура' для динамического доступа.";
        if (_strict) Error(MemberSpan(m), msg2);
        else Warn(MemberSpan(m), msg2 + " (non-strict: use --strict to fail on this)");
        return Type.Unknown;
    }

    /// <summary>
    /// Span только члена MemberAccessExprAst (без Target). Покрывает
    /// последние m.Member.Length символов до конца выражения.
    ///
    /// Для <c>U.Email</c> со span 1:4..1:11 и Member = "Email" (5 символов)
    /// возвращает 1:6..1:11 — подсвечивается только "Email".
    /// </summary>
    private static SourceSpan MemberSpan(MemberAccessExprAst m)
    {
        var start = m.Span.EndColumn - m.Member.Length;
        return new SourceSpan(m.Span.EndLine, start, m.Span.EndLine, m.Span.EndColumn);
    }

    // ───────────── Index access ─────────────

    private Type TypeOfIndex(IndexAccessExprAst ix, Scope scope)
    {
        var target = TypeOf(ix.Target, scope);
        if (target is ArrayType at) return at.Element;
        if (target is UnionType)
        {
            TypeErrorOrWarn(ix.Span,
                $"Индексация union-типа '{target}'. " +
                "Сначала сузьте тип (narrowing через 'ЭтоТипЗнч' " +
                "либо объявите конкретный тип).");
        }
        return Type.Unknown;
    }

    // ───────────── Calls ─────────────

    private Type TypeOfCall(CallExprAst c, Scope scope)
    {
        // Record нельзя вызывать как функцию — только через `Новый`.
        if (c.Target is IdentifierExprAst recId
            && ResolveRecordType(recId.Name, scope) is not null)
        {
            Error(c.Span,
                $"Record '{recId.Name}' must be created via 'Новый {recId.Name}(...)', " +
                "not called as a function.");
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        // 1. Интринсики
        if (c.Target is IdentifierExprAst intrId
            && IntrinsicRegistry.TryGet(intrId.Name, out var kind))
            return TypeOfIntrinsicCall(kind, c, scope);

        // 2. Cross-module: Модуль.Функция(args) — только если Модуль в usings
        //    и не затенён локальной переменной.
        if (c.Target is MemberAccessExprAst crossModule
            && crossModule.Target is IdentifierExprAst moduleId
            && IsImportedModuleName(moduleId.Name, scope))
            return HandleCrossModuleCall(moduleId.Name, crossModule.Member, c, scope);

        // 3. Cross-module unqualified: Функция(args) где локально не объявлена
        if (c.Target is IdentifierExprAst unqId
            && scope.Lookup(unqId.Name) is null
            && _projectContext?.Symbols is not null
            && _currentModuleName is not null)
        {
            var resolution = _projectContext.Symbols.ResolveUnqualified(
                _currentModuleName, GetCurrentUsings(), unqId.Name);

            if (resolution is NameResolution.Resolved resolved
                && resolved.Type is FunctionType rft)
            {
                if (HasLambdaArg(c) && _currentDispatcherModuleName is null)
                {
                    Error(c.Span,
                        $"Cross-module HoF with lambda is not supported yet. " +
                        $"Function '{unqId.Name}' is imported from '{resolved.Module}'.");
                    foreach (var a in c.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return Type.Unknown;
                }
                return CheckFunctionCallArgs(rft, c.Arguments, scope, c.Span);
            }
            if (resolution is NameResolution.Ambiguous ambiguous)
            {
                Error(c.Span,
                    $"Ambiguous reference to '{unqId.Name}': " +
                    $"found in modules {string.Join(", ", ambiguous.Modules)}.");
                return Type.Unknown;
            }
            // NotFound — падаем в общий путь ниже (Unknown, без ошибки)
        }

        // 3.5. Платформенные функции 1С (СтрДлина, СтрШаблон, Год, ...)
        // Локальные функции и cross-module импорты выигрывают (проверены выше).
        if (c.Target is IdentifierExprAst platId
            && scope.Lookup(platId.Name) is null
            && PlatformFunctionRegistry.TryGet(platId.Name, out var pf))
        {
            return CheckFunctionCallArgs(pf.Type, c.Arguments, scope, c.Span, variadic: pf.Variadic);
        }

        // 4. Метод на объекте: X.M(args)
        if (c.Target is MemberAccessExprAst m)
        {
            var objType = TypeOf(m.Target, scope);

            // P2-11: NamedType("СправочникСсылка.X") → RecordType.
            if (objType is NamedType pnt && PlatformTypeFactory.IsPlatformRefType(pnt.QualifiedName))
            {
                if (PlatformTypeFactory.ResolvePlatformType(pnt.QualifiedName) is { } resolved)
                    objType = resolved;
            }

            // TypeVar: раскрываем bound для вызова метода/поля-функции на T
            if (objType is TypeVarType tv)
            {
                if (tv.Bound is null)
                {
                    TypeErrorOrWarn(c.Span,
                        $"Вызов '{m.Member}' на обобщённом параметре без bound. " +
                        $"Добавьте bound (например, '<{tv.Name}: RecordName>').");
                    return Type.Unknown;
                }
                objType = tv.Bound;
            }

            if (objType is UnionType)
            {
                TypeErrorOrWarn(c.Span,
                    $"Вызов '{m.Member}' на union-типе '{objType}'. " +
                    "Сначала сузьте тип (narrowing через 'ЭтоТипЗнч' — P2-1.5, " +
                    "либо объявите конкретный тип).");
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            // Record: метод или поле
            if (objType is RecordType rt)
            {
                var methodType = rt.GetMethod(m.Member);
                if (methodType is not null)
                {
                    var result = CheckFunctionCallArgs(methodType, c.Arguments, scope, c.Span);
                    _recordMethodCalls.Add(new RecordMethodCallInfo(
                        c.Span, rt.Name, m.Member, IsFieldFunction: false));
                    return result;
                }

                var field = rt.GetField(m.Member);
                if (field is not null)
                {
                    if (field.Type is FunctionType fieldFn)
                    {
                        var result = CheckFunctionCallArgs(fieldFn, c.Arguments, scope, c.Span);
                        _recordMethodCalls.Add(new RecordMethodCallInfo(
                            c.Span, rt.Name, m.Member, IsFieldFunction: true));
                        return result;
                    }
                    Error(c.Span, $"Record field '{m.Member}' is not a function.");
                    return Type.Unknown;
                }

                // P2-11: platform-type с HasUnknownFields — метод может быть
                // пользовательским или из metadata (P2-12). Unknown без ошибки.
                if (rt.HasUnknownFields)
                {
                    foreach (var a in c.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return Type.Unknown;
                }

                var msg = $"Record '{rt.Name}' has no member '{m.Member}'.";
                if (_strict) Error(c.Span, msg);
                else Warn(c.Span, msg + " (non-strict: use --strict to fail on this)");
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            // Платформенные типы (Запрос, Массив, Структура, ...) — после Record,
            // до StructType-логики. Приоритет: реестр → StructType-fallback.
            var platformName = NormalizeForPlatformLookup(objType);
            if (platformName is not null
                && PlatformTypeRegistry.TryGet(platformName, out var pt)
                && pt.Methods.TryGetValue(m.Member, out var platformMethod))
            {
                return CheckFunctionCallArgs(platformMethod.Type, c.Arguments, scope, c.Span);
            }

            var hasLambdaArg = HasLambdaArg(c);

            if (objType is StructType st)
            {
                if (st.Fields.TryGetValue(m.Member, out var fieldType))
                {
                    if (fieldType is FunctionType ft)
                        return CheckFunctionCallArgs(ft, c.Arguments, scope, c.Span);
                    Error(c.Span,
                        $"Поле '{m.Member}' не является функцией и не может быть вызвано.");
                    return Type.Unknown;
                }

                if (StructPlatformMethods.Contains(m.Member))
                {
                    foreach (var a in c.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return Type.Unknown;
                }

                if (st.HasUnknownFields)
                {
                    foreach (var a in c.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return Type.Unknown;
                }

                if (hasLambdaArg)
                {
                    TypeErrorOrWarn(c.Span,
                        $"Лямбда передана в '{m.Member}' на объекте типа '{objType}'. " +
                        "Cross-module HoF не поддерживается в single-file компиляции. " +
                        "Если '{m.Member}' — интринсик или локальная HoF, используйте " +
                        "прямой вызов 'Метод(Объект, ...)'.");
                }
                else
                {
                    TypeErrorOrWarn(c.Span,
                        $"Структура не имеет метода '{m.Member}'. " +
                        "Объявите переменную как 'Перем X: Структура' для динамического доступа.");
                }
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            if (hasLambdaArg)
            {
                TypeErrorOrWarn(c.Span,
                    $"Лямбда передана в '{m.Member}' на объекте типа '{objType}'. " +
                    "Cross-module HoF не поддерживается в single-file компиляции. " +
                    "Если '{m.Member}' — интринсик или локальная HoF, используйте " +
                    "прямой вызов 'Метод(Объект, ...)'.");
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        // 5. Прочие targets (лямбда, и т.п.)
        var targetType = TypeOf(c.Target, scope);
        if (targetType is not FunctionType targetFn)
        {
            foreach (var arg in c.Arguments)
                if (arg is not null) TypeOf(arg, scope);
            return Type.Unknown;
        }
        return CheckFunctionCallArgs(targetFn, c.Arguments, scope, c.Span);
    }

    private Type CheckFunctionCallArgs(
        FunctionType ft,
        IReadOnlyList<ExprAst?> args,
        Scope scope,
        SourceSpan callSpan,
        bool variadic = false)
    {
        // Быстрый путь: нет TypeVar в сигнатуре — обычная проверка
        if (!TypeUnifier.HasTypeVars(ft))
        {
            for (int i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                if (arg is null) continue;

                Type argExpected;
                if (i < ft.Parameters.Count)
                    argExpected = ft.Parameters[i];
                else if (variadic && ft.Parameters.Count > 0)
                    argExpected = ft.Parameters[ft.Parameters.Count - 1];
                else
                    continue;   // extras ignored for non-variadic

                var argActual = TypeOf(arg, scope, argExpected);
                if (!TypeCompat.IsCompatible(argExpected, argActual))
                    TypeErrorOrWarn(arg.Span,
                        $"Argument {i + 1}: expected '{argExpected}', got '{argActual}'");
            }
            return ft.Return;
        }

        // Generic: инкрементальный unify + substitution накапливается.
        //
        // Двухпроходный: union-параметры с несколькими TypeVar (T | U) могут
        // провалиться в основном проходе, если эти TypeVar ещё не связаны.
        // Пример: H<T, U>(X: T | U, Y: T) при H(5, "hi") — X идёт первым,
        // T и U не в subst → ambiguity. Но Y="hi" даёт T=String, после чего
        // X=5 однозначно даёт U=Number. Поэтому такие параметры откладываются
        // и ретраятся после остальных.
        var subst = new Dictionary<string, Type>(StringComparer.Ordinal);
        var deferred = new List<(int Index, ExprAst Arg, Type Pattern)>(0);

        for (int i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg is null) continue;

            Type argPattern;
            if (i < ft.Parameters.Count)
                argPattern = ft.Parameters[i];
            else if (variadic && ft.Parameters.Count > 0)
                argPattern = ft.Parameters[ft.Parameters.Count - 1];
            else
                continue;

            var argExpected = TypeUnifier.Substitute(argPattern, subst);
            var argActual = TypeOf(arg, scope,
                argExpected is FunctionType aft ? aft : null);

            if (TypeUnifier.TryUnifyInto(subst, argPattern, argActual))
                continue;

            // Откладываем union-параметры — попробуем после остальных.
            if (argPattern is UnionType)
            {
                deferred.Add((i, arg, argPattern));
                continue;
            }

            TypeErrorOrWarn(arg.Span,
                $"Argument {i + 1}: type '{argActual}' does not match " +
                $"generic parameter '{argPattern}'");
        }

        // Второй проход для отложенных union-параметров.
        foreach (var (i, arg, argPattern) in deferred)
        {
            var argExpected = TypeUnifier.Substitute(argPattern, subst);
            var argActual = TypeOf(arg, scope,
                argExpected is FunctionType aft ? aft : null);

            if (TypeUnifier.TryUnifyInto(subst, argPattern, argActual))
                continue;

            var typeVarsInUnion = ((UnionType)argPattern)
                .Alternatives.OfType<TypeVarType>().Count();
            var message = typeVarsInUnion > 1
                ? $"Argument {i + 1}: cannot infer from '{argActual}' — " +
                  $"union '{argPattern}' contains multiple type parameters. " +
                  "Specify them explicitly or restructure the signature."
                : $"Argument {i + 1}: type '{argActual}' does not match " +
                  $"generic parameter '{argPattern}'";
            TypeErrorOrWarn(arg.Span, message);
        }

        return TypeUnifier.Substitute(ft.Return, subst);
    }

    private Type TypeOfIntrinsicCall(IntrinsicKind kind, CallExprAst c, Scope scope)
    {
        var arrayType = c.Arguments.Count > 0 && c.Arguments[0] is { } arrArg
            ? TypeOf(arrArg, scope) : Type.Unknown;
        var elementType = arrayType is ArrayType at ? at.Element : Type.Unknown;

        switch (kind)
        {
            case IntrinsicKind.Map:
                {
                    if (c.Arguments.Count < 2 || c.Arguments[1] is not { } fArg)
                        return Type.Array(Type.Unknown);
                    var expectedFn = new FunctionType(new[] { elementType }, Type.Unknown);
                    var fnType = TypeOf(fArg, scope, expectedFn);
                    return fnType is FunctionType ft
                        ? Type.Array(ft.Return) : Type.Array(Type.Unknown);
                }
            case IntrinsicKind.Filter:
                {
                    if (c.Arguments.Count < 2 || c.Arguments[1] is not { } fArg)
                        return Type.Array(elementType);
                    var expectedFn = new FunctionType(new[] { elementType }, Type.Boolean);
                    var fnType = TypeOf(fArg, scope, expectedFn);
                    if (fnType is FunctionType ft && !IsCompatible(Type.Boolean, ft.Return))
                        TypeErrorOrWarn(fArg.Span,
                            $"Предикат Фильтр должен возвращать Булево, получено '{ft.Return}'");
                    return Type.Array(elementType);
                }
            case IntrinsicKind.Reduce:
                {
                    if (c.Arguments.Count < 3 || c.Arguments[2] is null)
                        return Type.Unknown;
                    var initType = TypeOf(c.Arguments[2]!, scope);
                    if (c.Arguments[1] is not { } fArg) return initType;
                    var expectedFn = new FunctionType(new[] { initType, elementType }, initType);
                    var fnType = TypeOf(fArg, scope, expectedFn);
                    if (fnType is FunctionType ft && !IsCompatible(initType, ft.Return))
                        TypeErrorOrWarn(fArg.Span,
                            $"Функция Свернуть должна возвращать '{initType}', получено '{ft.Return}'");
                    return initType;
                }
            case IntrinsicKind.ForEach:
                {
                    if (c.Arguments.Count < 2 || c.Arguments[1] is not { } fArg)
                        return Type.Undefined;

                    // Ожидаем (T) => Undefined (void-лямбда).
                    var expectedFn = new FunctionType(new[] { elementType }, Type.Undefined);
                    var fnType = TypeOf(fArg, scope, expectedFn);

                    if (fnType is FunctionType ft && !TypeCompat.IsCompatible(Type.Undefined, ft.Return))
                        TypeErrorOrWarn(fArg.Span,
                            $"ДляКаждого ожидает лямбду без возврата значения, " +
                            $"получено '{ft.Return}'");

                    return Type.Undefined;
                }
            case IntrinsicKind.EtoTipZnch:
                {
                    // Argument 1: любое выражение
                    if (c.Arguments.Count >= 1 && c.Arguments[0] is { } objArg)
                        TypeOf(objArg, scope);

                    // Argument 2: identifier Record'а ИЛИ строковое выражение
                    if (c.Arguments.Count >= 2 && c.Arguments[1] is { } nameArg)
                    {
                        if (nameArg is IdentifierExprAst id)
                        {
                            var rt = ResolveRecordType(id.Name, scope, emitAmbiguityError: false);
                            if (rt is null)
                            {
                                Error(id.Span,
                                    $"Argument 2: unknown name '{id.Name}'. " +
                                    "Expected a Record name or a string literal.");
                            }
                            else
                            {
                                // Cross-module: имя "A.Point", текущий модуль ≠ "A" —
                                // RecordResolvePass перепишет identifier в литерал "A.Point"
                                var recordModule = ExtractModulePart(rt.Name);
                                if (recordModule is not null
                                    && !recordModule.Equals(_currentModuleName, StringComparison.OrdinalIgnoreCase))
                                {
                                    _crossModuleRecords.EtoTipZnchIdentifiers[id.Span] = rt.Name;
                                }
                                // Local — codegen EmitEtoTipZnch сам развернёт в литерал через _recordNames
                            }
                        }
                        else
                        {
                            // Не identifier — проверяем как выражение строкового типа
                            var argType = TypeOf(nameArg, scope, Type.String);
                            if (!TypeCompat.IsCompatible(Type.String, argType))
                                TypeErrorOrWarn(nameArg.Span,
                                    $"Argument 2: expected 'Строка' or Record name, got '{argType}'");
                        }
                    }

                    return Type.Boolean;
                }

            case IntrinsicKind.ImyaTipa:
                {
                    // (Любое) → Строка
                    if (c.Arguments.Count >= 1 && c.Arguments[0] is { } objArg)
                        TypeOf(objArg, scope);
                    return Type.String;
                }
        }
        return Type.Unknown;
    }

    // ───────────── Binary / unary / ternary ─────────────

    private Type TypeOfBinary(BinaryExprAst b, Scope scope)
    {
        var l = TypeOf(b.Left, scope);
        var r = TypeOf(b.Right, scope);

        // Equality (=, <>) работает для любого типа — records, примитивы,
        // typevar. Bound не нужен: `X = Y` семантически корректно для
        // любых X, Y. Проверяется ДО TypeVar-guard.
        if (b.Op is BinaryOp.Eq or BinaryOp.Neq)
            return Type.Boolean;

        // Раскрываем bound'ы TypeVar'ов
        var lEff = ExpandBound(l);
        var rEff = ExpandBound(r);

        // TypeVar без bound — операция недопустима. Для And/Or (логика
        // требует Boolean) и Lt/Gt/Lte/Gte (требует Number/String) —
        // T без bound не подходит.
        if ((l is TypeVarType && lEff is null)
            || (r is TypeVarType && rEff is null))
        {
            TypeErrorOrWarn(b.Span,
                $"Операция '{b.Op}' с обобщённым параметром без bound. " +
                "Добавьте bound (например, '<T: Число>') " +
                "или не используйте операцию в generic-функции.");
            return Type.Unknown;
        }

        // And/Or/Lt/Gt/Lte/Gte — Boolean, если операнды прошли TypeVar-guard.
        if (b.Op is BinaryOp.And or BinaryOp.Or
            or BinaryOp.Lt or BinaryOp.Gt or BinaryOp.Lte or BinaryOp.Gte)
            return Type.Boolean;

        // Safety: если раскрытие вернуло null (не должно случаться после
        // проверки выше), дальше не идём
        if (lEff is null || rEff is null)
            return Type.Unknown;

        if (b.Op == BinaryOp.Add)
        {
            if (lEff is UnknownType || rEff is UnknownType) return Type.Unknown;
            if (lEff is PrimitiveType { Kind: PrimitiveKind.Number }
                && rEff is PrimitiveType { Kind: PrimitiveKind.Number })
                return Type.Number;
            if (lEff is PrimitiveType { Kind: PrimitiveKind.String }
                || rEff is PrimitiveType { Kind: PrimitiveKind.String })
                return Type.String;

            // TypeVar с bound, несовместимым с арифметикой (например, T: Point + 1).
            // Для non-TypeVar оставляем permissive-поведение (Unknown) — как было.
            if (l is TypeVarType || r is TypeVarType)
            {
                Error(b.Span,
                    $"Operator '+' requires Number or String operands, " +
                    $"got '{lEff}' and '{rEff}'");
            }
            return Type.Unknown;
        }

        if (lEff is UnknownType || rEff is UnknownType) return Type.Unknown;
        if (lEff is PrimitiveType { Kind: PrimitiveKind.Number }
            && rEff is PrimitiveType { Kind: PrimitiveKind.Number })
            return Type.Number;
        Error(b.Span, $"Operator '{b.Op}' requires Number operands, " +
                      $"got '{lEff}' and '{rEff}'");
        return Type.Unknown;
    }

    /// <summary>
    /// Раскрывает TypeVar до его bound'а. Если bound отсутствует — возвращает
    /// <c>null</c> (операция на таком T запрещена). Non-TypeVar проходит как есть.
    ///
    /// Bound в MVP не может быть TypeVar'ом, но цикл на всякий случай: если
    /// когда-нибудь появится <c>&lt;T: U&gt;</c>, раскрытие пойдёт рекурсивно.
    /// </summary>
    private static Type? ExpandBound(Type t)
    {
        while (t is TypeVarType tv)
        {
            if (tv.Bound is null) return null;
            t = tv.Bound;
        }
        return t;
    }

    /// <summary>
    /// Платформенные типы без методов/свойств (opaque), которые не попадают
    /// в platform-types.json (нечего описывать), но валидны в аннотациях.
    /// Расширять по мере обнаружения.
    /// </summary>
    private static readonly HashSet<string> KnownOpaqueTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Тип", "Type",
        "УникальныйИдентификатор", "UUID"
    };

    /// <summary>
    /// Ф1: NamedType из fallback'а <see cref="TypeConversion"/> — значит, имя
    /// не разрешилось ни в Record, ни в platform-тип, ни в primitive.
    /// Это ошибка аннотации. Единственное исключение — базовые платформенные
    /// типы без параметров (<c>Массив</c>, <c>Структура</c>, <c>Запрос</c>),
    /// которые <see cref="PlatformTypeRegistry"/> знает.
    /// </summary>
    private Type CheckResolvedType(TypeRef? tref, Type resolved)
    {
        if (resolved is NamedType nt
            && !PlatformTypeRegistry.TryGet(nt.QualifiedName, out _)
            && !KnownOpaqueTypes.Contains(nt.QualifiedName))
        {
            var span = tref?.Span ?? SourceSpan.None;
            var msg = $"Unknown type '{nt.QualifiedName}'";
            // Дедуп: params резолвятся дважды (CollectModuleDeclarations + CheckFunction).
            if (!_diagnostics.Any(d => d.Span == span && d.Message == msg))
                Error(span, msg);
            return Type.Unknown;
        }
        return resolved;
    }

    // ───────────── Narrowing (flow analysis) ─────────────

    /// <summary>
    /// Распознаёт guard <c>ЭтоТипЗнч(X, T)</c> или <c>НЕ ЭтоТипЗнч(X, T)</c>.
    /// Возвращает имя <c>X</c>, тип <c>T</c> (RecordType), флаг инверсии и
    /// Kind исходной переменной. <c>null</c> — не guard либо X/T не резолвятся.
    /// </summary>
    private (string VarName, Type GuardType, bool Negated, SymbolKind Kind)? MatchTypeGuard(
        ExprAst cond, Scope scope)
    {
        var negated = false;
        var core = cond;
        if (cond is UnaryExprAst { Op: UnaryOp.Not } u)
        {
            negated = true;
            core = u.Operand;
        }

        // ЭтоТипЗнч(X, T)
        if (core is CallExprAst { Target: IdentifierExprAst { Name: "ЭтоТипЗнч" } } call)
        {
            if (call.Arguments.Count < 2) return null;
            if (call.Arguments[0] is not IdentifierExprAst varArg) return null;

            var original = scope.Lookup(varArg.Name);
            if (original is null) return null;

            var typeArgExpr = call.Arguments[1];
            if (typeArgExpr is null) return null;
            var rt = ResolveTypeArg(typeArgExpr, scope);
            if (rt is null) return null;

            return (varArg.Name, rt, negated, original.Kind);
        }

        // X <> Неопределено  /  X = Неопределено  (или Null)
        if (core is BinaryExprAst { Op: BinaryOp.Neq or BinaryOp.Eq } bin)
        {
            var varSide = bin.Left;
            var constSide = bin.Right;
            if (IsUndefinedOrNullLiteral(varSide) && !IsUndefinedOrNullLiteral(constSide))
                (varSide, constSide) = (constSide, varSide);  // инверсия сторон
            if (varSide is not IdentifierExprAst varId) return null;
            if (!IsUndefinedOrNullLiteral(constSide)) return null;

            var original = scope.Lookup(varId.Name);
            if (original is null) return null;

            var nullType = constSide is LiteralExprAst { Kind: LiteralKind.Null }
                ? Type.Null
                : Type.Undefined;

            // Neq: "X не null" → Negated=true (complement), GuardType=nullType.
            // Eq:  "X = null"  → Negated=false (Shadow nullType).
            // НЕ снаружи инвертирует.
            var finalNegated = negated ^ (bin.Op == BinaryOp.Neq);
            return (varId.Name, nullType, finalNegated, original.Kind);
        }

        return null;
    }

    private static bool IsUndefinedOrNullLiteral(ExprAst expr)
        => expr is LiteralExprAst { Kind: LiteralKind.Undefined or LiteralKind.Null };

    /// <summary>
    /// Резолвит второй аргумент <c>ЭтоТипЗнч</c>:
    /// unqualified (Point) → ResolveRecordType;
    /// qualified (A.Point через MemberAccessExprAst) → ProjectContext.Symbols.
    /// </summary>
    private RecordType? ResolveTypeArg(ExprAst arg, Scope scope)
    {
        if (arg is IdentifierExprAst id)
            return ResolveRecordType(id.Name, scope, emitAmbiguityError: false);

        if (arg is MemberAccessExprAst m)
        {
            var parts = new List<string>();
            ExprAst current = m;
            while (current is MemberAccessExprAst mm)
            {
                parts.Insert(0, mm.Member);
                current = mm.Target;
            }
            if (current is not IdentifierExprAst root) return null;
            parts.Insert(0, root.Name);

            if (parts.Count < 2 || _projectContext?.Symbols is null) return null;
            var mod = parts[0];
            var recName = string.Join(".", parts.Skip(1));
            return _projectContext.Symbols.ResolveQualified(mod, recName) as RecordType;
        }

        return null;
    }

    /// <summary>
    /// Двусторонняя совместимость — «тот же тип». Не использует <c>==</c>,
    /// потому что <see cref="RecordType"/>/<see cref="StructType"/> содержат
    /// ref-equality на словарях полей (см. `limitations.md`).
    /// </summary>
    private static bool SameType(Type a, Type b)
        => TypeCompat.IsCompatible(a, b) && TypeCompat.IsCompatible(b, a);

    /// <summary>
    /// Комплемент: из <paramref name="original"/> удаляются альтернативы,
    /// совместимые с <paramref name="guardType"/>. Возвращает <c>null</c>,
    /// если <paramref name="original"/> не Union, либо если после удаления
    /// ничего не осталось (противоречивый guard — не сужаем).
    /// </summary>
    private static Type? NarrowNegative(Type original, Type guardType)
    {
        if (original is not UnionType ut) return null;
        var remaining = ut.Alternatives
            .Where(a => !SameType(a, guardType))
            .ToList();
        if (remaining.Count == 0 || remaining.Count == ut.Alternatives.Count)
            return null;
        if (remaining.Count == 1) return remaining[0];
        return new UnionType(remaining);
    }

    /// <summary>Текущий тип переменной: narrowed (из <paramref name="narrowings"/>)
    /// либо оригинальный (из <paramref name="originalScope"/>).</summary>
    private static Type? ResolveCurrentType(
        Scope originalScope, IReadOnlyDictionary<string, Type> narrowings, string name)
        => narrowings.TryGetValue(name, out var t) ? t : originalScope.Lookup(name)?.Type;

    /// <summary>
    /// Применяет накопленные narrowings (shadow'ы) к дочернему scope.
    /// Для пустого <paramref name="narrowings"/> — no-op.
    /// </summary>
    private void ApplyNarrowings(
        Scope originalScope, Scope child, IReadOnlyDictionary<string, Type> narrowings)
    {
        foreach (var (name, type) in narrowings)
        {
            var orig = originalScope.Lookup(name);
            child.Shadow(name, type, orig?.Kind ?? SymbolKind.Variable);
        }
    }

    /// <summary>
    /// Применяет guard к scope тела ветки:
    /// прямой guard → shadow(<c>guardType</c>), negated → shadow(complement).
    /// </summary>
    private void ApplyGuard(
        Scope target,
        (string VarName, Type GuardType, bool Negated, SymbolKind Kind)? guard,
        IReadOnlyDictionary<string, Type> narrowings,
        Scope originalScope)
    {
        if (guard is not { } g) return;
        if (!g.Negated)
        {
            target.Shadow(g.VarName, g.GuardType, g.Kind);
            return;
        }
        var current = ResolveCurrentType(originalScope, narrowings, g.VarName);
        if (current is null) return;
        var neg = NarrowNegative(current, g.GuardType);
        if (neg is not null) target.Shadow(g.VarName, neg, g.Kind);
    }

    /// <summary>
    /// Накапливает негатив от guard'а для последующих веток:
    /// прямой guard → <c>X ∈ complement</c>, negated → <c>X = guardType</c>.
    /// </summary>
    private static void AccumulateNegative(
        Dictionary<string, Type> narrowings,
        (string VarName, Type GuardType, bool Negated, SymbolKind Kind)? guard,
        Scope originalScope)
    {
        if (guard is not { } g) return;
        if (g.Negated)
        {
            narrowings[g.VarName] = g.GuardType;
            return;
        }
        var current = ResolveCurrentType(originalScope, narrowings, g.VarName);
        if (current is null) return;
        var neg = NarrowNegative(current, g.GuardType);
        if (neg is not null) narrowings[g.VarName] = neg;
    }

    /// <summary>
    /// Нормализация типа для lookup'а в <see cref="PlatformTypeRegistry"/>:
    ///   ArrayType → "Массив"
    ///   StructType → "Структура"
    ///   NamedType(name) → name
    ///   остальное (RecordType, TypeVarType, FunctionType, ...) → null
    ///
    /// RecordType намеренно не нормализуется: он обрабатывается раньше как
    /// user-defined тип. TypeVarType уже раскрыт через ExpandBound в вызывающем коде.
    /// </summary>
    private static string? NormalizeForPlatformLookup(Type t) => t switch
    {
        ArrayType => "Массив",
        MapType => "Соответствие",
        StructType => "Структура",
        NamedType nt => nt.QualifiedName,
        _ => null,
    };

    /// <summary>
    /// Тип элемента итерации: для <c>Массив&lt;T&gt;</c> — <c>T</c>,
    /// для <c>Соответствие&lt;K, V&gt;</c> — <c>StructType{Ключ: K, Значение: V}</c>.
    /// Для типов без параметров (<c>NamedType("Массив")</c>, <c>NamedType("Соответствие")</c>)
    /// и неподдерживаемых контейнеров — <c>Unknown</c> (без диагностики:
    /// валидация «итерируемости» — отдельная задача).
    /// </summary>
    private static Type ElementTypeOf(Type collectionType) => collectionType switch
    {
        ArrayType at => at.Element,
        MapType mt => mt.ElementType,
        // P2-11: Справочники.X iterable → СправочникСсылка.X.
        RecordType rt when PlatformTypeFactory.ElementTypeOfManager(rt.Name) is { } elem => elem,
        _ => Type.Unknown,
    };

    private Type TypeOfUnary(UnaryExprAst u, Scope scope)
    {
        var operand = TypeOf(u.Operand, scope);

        if (operand is TypeVarType && ExpandBound(operand) is null)
        {
            TypeErrorOrWarn(u.Span,
                $"Унарная операция '{u.Op}' с обобщённым параметром без bound. " +
                "Добавьте bound (например, '<T: Число>').");
            return Type.Unknown;
        }

        return u.Op switch
        {
            UnaryOp.Not => Type.Boolean,
            _ => operand is UnknownType ? Type.Unknown : Type.Number,
        };
    }

    private Type TypeOfTernary(TernaryExprAst t, Scope scope, Type? expected)
    {
        TypeOf(t.Condition, scope);

        // Narrowing: ?(ЭтоТипЗнч(X, A), X.Field, ...) — then видит X = A,
        // else — комплемент. Тот же механизм, что в IfStmtAst, но без цепочки
        // ИначеЕсли (ternary двухветочный).
        var guard = MatchTypeGuard(t.Condition, scope);
        var narrowings = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);

        var thenScope = new NarrowScope(scope);
        ApplyGuard(thenScope, guard, narrowings, scope);
        var thenType = TypeOf(t.Then, thenScope, expected);

        var elseNarrowings = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        AccumulateNegative(elseNarrowings, guard, scope);
        var elseScope = new NarrowScope(scope);
        ApplyNarrowings(scope, elseScope, elseNarrowings);
        var elseType = TypeOf(t.Else, elseScope, expected);

        if (thenType is UnknownType) return elseType;
        if (elseType is UnknownType) return thenType;
        return IsCompatible(thenType, elseType) ? thenType : Type.Unknown;
    }

    // ───────────── Case (pattern matching) ─────────────

    private Type TypeOfCase(CaseExprAst c, Scope scope, Type? expected)
    {
        var selectorType = TypeOf(c.Selector, scope);
        var selectorVar = c.Selector is IdentifierExprAst id ? id.Name : null;

        var coveredAlts = new HashSet<Type>();
        var coveredLiterals = new HashSet<object>();
        var coveredNonUnion = false;
        var bodyTypes = new List<Type>(c.Branches.Count + (c.Else is null ? 0 : 1));

        foreach (var branch in c.Branches)
        {
            var branchType = AnalyzeCaseBranch(
                branch, selectorType, selectorVar, scope, expected,
                coveredAlts, coveredLiterals, ref coveredNonUnion);
            if (branchType is not null) bodyTypes.Add(branchType);
        }

        if (c.Else is not null)
            bodyTypes.Add(AnalyzeCaseElse(c.Else, c.Selector, selectorType, selectorVar, scope, expected, coveredAlts));
        else
            CheckCaseExhaustive(c.Span, selectorType, coveredAlts, coveredNonUnion);

        return InferCaseReturn(bodyTypes);
    }

    /// <summary>
    /// Анализ одной ветки <c>Когда pattern => body</c>.
    /// Возвращает тип body или <c>null</c>, если ветка отброшена (ошибка).
    /// </summary>
    private Type? AnalyzeCaseBranch(
        CaseBranchAst branch, Type selectorType, string? selectorVar,
        Scope scope, Type? expected,
        HashSet<Type> coveredAlts, HashSet<object> coveredLiterals, ref bool coveredNonUnion)
    {
        var branchScope = new NarrowScope(scope);

        if (branch.Pattern is TypeCasePatternAst tp)
        {
            var guardType = ResolveCasePattern(tp, scope);
            if (guardType is null)
            {
                Error(tp.Span,
                    $"Pattern '{tp.TypeName}' должен быть Record или primitive-типом " +
                    "(Число, Строка, Булево, Дата, Неопределено, Null)");
                return null;
            }

            if (!IsCasePatternCompatible(selectorType, guardType))
            {
                Error(tp.Span,
                    $"Паттерн '{tp.TypeName}' несовместим с типом селектора '{selectorType}'");
                return null;
            }

            if (!IsCaseBranchReachable(guardType, selectorType, coveredAlts, coveredNonUnion))
            {
                Error(tp.Span, $"Недостижимый паттерн '{tp.TypeName}': уже покрыт предыдущей веткой");
                return null;
            }

            if (selectorVar is not null)
            {
                var kind = scope.Lookup(selectorVar)?.Kind ?? SymbolKind.Variable;
                branchScope.Shadow(selectorVar, guardType, kind);
            }

            if (selectorType is UnionType ut)
            {
                foreach (var alt in ut.Alternatives)
                    if (SameType(alt, guardType))
                        coveredAlts.Add(alt);
            }
            else if (SameType(selectorType, guardType))
            {
                coveredNonUnion = true;
            }
        }
        else if (branch.Pattern is LiteralCasePatternAst lp)
        {
            var litType = LiteralType(lp.Value);
            if (!IsCasePatternCompatible(selectorType, litType))
            {
                Error(lp.Span, $"Литерал несовместим с типом селектора '{selectorType}'");
                return null;
            }
            // Reachability: тот же literal уже покрыт выше.
            var litKey = lp.Value.Kind switch
            {
                LiteralKind.Undefined => (object)"__undefined__",
                LiteralKind.Null => (object)"__null__",
                _ => lp.Value.Value ?? (object)"__unknown__",
            };
            if (!coveredLiterals.Add(litKey))
            {
                Error(lp.Span, "Недостижимый литерал: уже покрыт предыдущей веткой");
                return null;
            }
        }
        else
        {
            return null;
        }

        return TypeOf(branch.Body, branchScope, expected);
    }

    /// <summary>
    /// Анализ <c>Иначе => body</c>. Селектор сужается до комплемента
    /// (альтернативы, не покрытые предыдущими ветками).
    /// </summary>
    private Type AnalyzeCaseElse(
        ExprAst elseBody, ExprAst selector, Type selectorType, string? selectorVar,
        Scope scope, Type? expected, HashSet<Type> coveredAlts)
    {
        var elseScope = new NarrowScope(scope);
        if (selectorVar is not null && selectorType is UnionType ut)
        {
            var remaining = ut.Alternatives
                .Where(a => !coveredAlts.Any(cv => SameType(cv, a)))
                .ToList();
            if (remaining.Count > 0)
            {
                var narrowed = remaining.Count == 1
                    ? remaining[0]
                    : new UnionType(remaining);
                var kind = scope.Lookup(selectorVar)?.Kind ?? SymbolKind.Variable;
                elseScope.Shadow(selectorVar, narrowed, kind);
            }
        }
        return TypeOf(elseBody, elseScope, expected);
    }

    /// <summary>
    /// Проверка полноты для <c>Выбор</c> без <c>Иначе</c>.
    /// Union: все альтернативы должны быть покрыты type-паттернами.
    /// Non-union: type-паттерн должен совпадать с типом селектора.
    /// Literals не покрывают — для них нужен <c>Иначе</c>.
    /// </summary>
    private void CheckCaseExhaustive(
        SourceSpan span, Type selectorType,
        HashSet<Type> coveredAlts, bool coveredNonUnion)
    {
        if (selectorType is UnionType ut)
        {
            var uncovered = ut.Alternatives
                .Where(a => !coveredAlts.Any(cv => SameType(cv, a)))
                .ToList();
            if (uncovered.Count > 0)
                Error(span,
                    $"Выбор без Иначе: не покрыты " +
                    string.Join(", ", uncovered) +
                    ". Добавьте ветки или Иначе.");
            return;
        }
        if (!coveredNonUnion)
            Error(span,
                "Выбор без Иначе требует, чтобы type-паттерн покрывал тип селектора " +
                "(либо добавьте Иначе для literal/partial matching).");
    }

    /// <summary>
    /// Резолвит паттерн в Record или primitive-тип.
    /// Qualified (A.Point) → через ProjectContext.Symbols.ResolveQualified.
    /// Unqualified (Point) → через ResolveRecordType (scope + imports).
    /// </summary>
    private Type? ResolveCasePattern(TypeCasePatternAst p, Scope scope)
    {
        if (p.TypeName.Parts.Count >= 2)
        {
            if (_projectContext?.Symbols is not null)
            {
                var mod = p.TypeName.Parts[0];
                var recName = string.Join(".", p.TypeName.Parts.Skip(1));
                if (_projectContext.Symbols.ResolveQualified(mod, recName) is RecordType qr)
                    return qr;
            }
            return null;
        }

        var name = p.TypeName.ToString();
        var rec = ResolveRecordType(name, scope, emitAmbiguityError: false);
        if (rec is not null) return rec;
        var fromName = TypeConversion.FromName(name);
        if (fromName is PrimitiveType) return fromName;
        return null;
    }

    /// <summary>Совместимость pattern-типа с селектором: для union — хотя бы одна альтернатива.</summary>
    private static bool IsCasePatternCompatible(Type selectorType, Type patternType)
    {
        if (selectorType is UnionType ut)
            return ut.Alternatives.Any(a => TypeCompat.IsCompatible(a, patternType));
        return TypeCompat.IsCompatible(selectorType, patternType);
    }

    /// <summary>Достижима ли ветка: не покрыт ли её тип предыдущими.</summary>
    private static bool IsCaseBranchReachable(
        Type guardType, Type selectorType,
        HashSet<Type> coveredAlts, bool coveredNonUnion)
    {
        if (selectorType is UnionType ut)
        {
            var matching = ut.Alternatives
                .Where(a => SameType(a, guardType))
                .ToList();
            if (matching.Count == 0) return true; // несoвместимость — отдельно
            return !matching.All(a => coveredAlts.Any(c => SameType(c, a)));
        }
        return !(coveredNonUnion && SameType(guardType, selectorType));
    }

    /// <summary>
    /// Тип результата <c>Выбор</c>: одиночный, если все ветки дают один тип,
    /// иначе — union. При наличии <c>Unknown</c> в любой ветке — <c>Unknown</c>
    /// (permissive, как в ternary).
    /// </summary>
    private static Type InferCaseReturn(IReadOnlyList<Type> bodyTypes)
    {
        if (bodyTypes.Count == 0) return Type.Unknown;
        if (bodyTypes.Any(t => t is UnknownType)) return Type.Unknown;
        if (bodyTypes.Count == 1) return bodyTypes[0];
        return UnionType.Normalize(bodyTypes);
    }

    private Type TypeOfNew(NewExprAst n, Scope scope)
    {
        if (n.TypeName is null)
            return Type.Unknown;

        var typeName = n.TypeName.ToString();

        var rt = ResolveRecordType(typeName, scope);
        if (rt is not null)
        {
            var ctorType = new FunctionType(rt.Fields.Select(f => f.Type).ToArray(), rt);
            var result = CheckFunctionCallArgs(ctorType, n.Arguments, scope, n.Span);

            // Cross-module: имя "A.Point", текущий модуль ≠ "A" — записываем для RecordResolvePass
            var recordModule = ExtractModulePart(rt.Name);
            if (recordModule is not null
                && !recordModule.Equals(_currentModuleName, StringComparison.OrdinalIgnoreCase))
            {
                _crossModuleRecords.NewExprQualifiedNames[n.Span] = rt.Name;
            }

            return result;
        }

        return new NamedType(typeName);
    }

    // ───────────── Lambda ─────────────

    private Type TypeOfLambda(LambdaExprAst lam, Scope scope, FunctionType? expected)
    {
        var paramTypes = new List<Type>();
        for (int i = 0; i < lam.Params.Count; i++)
        {
            var p = lam.Params[i];
            Type t;
            if (p.Type is not null)
            {
                t = TypeConversion.FromRef(p.Type);
                if (expected is not null && i < expected.Parameters.Count
                    && !IsCompatible(expected.Parameters[i], t))
                {
                    TypeErrorOrWarn(p.Span,
                        $"Параметр лямбды {i + 1} имеет тип '{t}', " +
                        $"но контекст ожидает '{expected.Parameters[i]}'");
                }
            }
            else if (expected is not null && i < expected.Parameters.Count)
                t = expected.Parameters[i];
            else
                t = Type.Unknown;
            paramTypes.Add(t);
            _typeTable[p.Span] = t;  // для hover на параметре
        }

        var lamScope = new Scope(scope);
        for (int i = 0; i < lam.Params.Count; i++)
            lamScope.TryDeclare(lam.Params[i].Name, paramTypes[i], SymbolKind.Parameter);

        // Block-bodied лямбда: обходим блок, чтобы поймать вложенные NewExprAst,
        // HoF-вызовы, и записать их для downstream-проходов (RecordResolvePass
        // и т.п.). Expression-body обходится через TypeOf(lam.Body) ниже.
        if (lam.BlockBody is not null)
            CheckBlock(lam.BlockBody, lamScope, expected?.Return ?? Type.Undefined);

        var returnExpected = expected?.Return;
        var bodyType = TypeOf(lam.Body, lamScope, returnExpected);

        // Если returnExpected содержит TypeVar — здесь не проверяем,
        // снаружи CheckFunctionCallArgs сделает Unify (см. вызов выше).
        if (returnExpected is not null
            && !TypeUnifier.HasTypeVars(returnExpected)
            && !TypeCompat.IsCompatible(returnExpected, bodyType))
        {
            TypeErrorOrWarn(lam.Body.Span,
                $"Lambda body returns '{bodyType}', expected '{returnExpected}'");
        }

        return new FunctionType(paramTypes, bodyType);
    }

    // ───────────── Array literal ─────────────

    private Type TypeOfArrayLiteral(ArrayLiteralExprAst arr, Scope scope)
    {
        if (arr.Elements.Count == 0)
            return Type.Array(Type.Unknown);

        if (arr.Elements.Any(e => e.IsSpread))
        {
            foreach (var el in arr.Elements) TypeOf(el.Value, scope);
            return Type.Array(Type.Unknown);
        }

        var elementTypes = new List<Type>(arr.Elements.Count);
        foreach (var el in arr.Elements)
            elementTypes.Add(TypeOf(el.Value, scope));

        var elementType = UnifyArrayElements(elementTypes, arr.Span);
        return Type.Array(elementType);
    }

    private Type UnifyArrayElements(IReadOnlyList<Type> types, SourceSpan span)
    {
        var known = types.Where(t => t is not UnknownType).ToList();
        if (known.Count == 0) return Type.Unknown;

        var elementType = known[0];
        for (int i = 1; i < known.Count; i++)
        {
            var t = known[i];
            if (IsCompatible(elementType, t) && IsCompatible(t, elementType))
                continue;
            if (IsCompatible(elementType, t)) { elementType = t; continue; }
            if (IsCompatible(t, elementType)) continue;

            // Все элементы — структуры разных форм → fallback на NamedType("Структура")
            if (AllStructLike(known))
                return new NamedType("Структура");

            var message = "Массив содержит элементы несовместимых типов: " +
                          string.Join(", ", types.Select(x => $"'{x}'"));
            if (_strict) Error(span, message);
            else Warn(span, message + " (non-strict: use --strict to fail on this)");
            return Type.Unknown;
        }
        return elementType;
    }

    private static bool AllStructLike(IReadOnlyList<Type> types)
        => types.All(t => t is StructType
            || (t is NamedType nt && nt.QualifiedName == "Структура"));

    // ───────────── Struct literal ─────────────

    private Type TypeOfStructLiteral(StructLiteralExprAst s, Scope scope)
    {
        var fields = new Dictionary<string, Type>(StringComparer.Ordinal);
        bool hasUnknown = false;

        foreach (var f in s.Fields)
        {
            switch (f)
            {
                case NamedStructFieldAst nf:
                    fields[nf.Key.Trim('"')] = TypeOf(nf.Value, scope);
                    break;
                case SpreadStructFieldAst sf:
                    var spread = TypeOf(sf.Value, scope);
                    switch (spread)
                    {
                        case StructType st:
                            foreach (var (k, v) in st.Fields) fields[k] = v;
                            if (st.HasUnknownFields) hasUnknown = true;
                            break;

                        case RecordType rt:
                            // Record — структура с маркером. Spread копирует поля (включая
                            // __typedbsl_type в runtime), результат — обычная StructType:
                            // компилятор не может гарантировать, что после добавления полей
                            // это всё ещё валидный Record.
                            foreach (var fld in rt.Fields)
                                fields[fld.Name] = fld.Type;
                            hasUnknown = true;   // могут быть ещё поля (методы, __typedbsl_type)
                            break;

                        case NamedType nt when nt.QualifiedName == "Структура":
                            hasUnknown = true;
                            break;

                        case UnknownType:
                            hasUnknown = true;
                            break;

                        default:
                            Error(sf.Span,
                                $"Spread-оператор ожидает Структуру, получено '{spread}'");
                            hasUnknown = true;
                            break;
                    }
                    break;
            }
        }
        return new StructType(fields, hasUnknown);
    }

    private static bool HasLambdaArg(CallExprAst c)
    => c.Arguments.Any(a => a is LambdaExprAst);

    private bool IsImportedModuleName(string name, Scope scope)
    {
        // Локальная переменная/параметр с тем же именем выигрывает у импорта
        if (scope.Lookup(name) is not null) return false;
        if (_projectContext is null) return false;
        if (_currentModuleName is null) return false;
        if (!_projectContext.ByName.TryGetValue(_currentModuleName, out var m)) return false;
        return m.Usings.Contains(name, StringComparer.OrdinalIgnoreCase);
    }

    private IReadOnlyList<string> GetCurrentUsings()
        => _projectContext is not null
           && _currentModuleName is not null
           && _projectContext.ByName.TryGetValue(_currentModuleName, out var m)
            ? m.Usings
            : Array.Empty<string>();

    private static string? ExtractModulePart(string qualifiedName)
    {
        var dot = qualifiedName.LastIndexOf('.');
        return dot > 0 ? qualifiedName[..dot] : null;
    }

    /// <summary>
    /// Резолвинг имени в RecordType: сначала локально, потом через импорты.
    /// Возвращает <c>null</c>, если имя не Record (или не найдено).
    /// Ambiguous импорты → <c>null</c> (ошибка выдана в <see cref="TypeOfNew"/>).
    /// </summary>
    private RecordType? ResolveRecordType(string name, Scope scope, bool emitAmbiguityError = true)
    {
        // Если имя есть в scope (переменная, параметр, функция) — это НЕ
        // Record-call. Cross-module поиск не имеет смысла: имя занято.
        // Без этой проверки `X.` (incompleteAccess → Call(X, [])) где X —
        // локальная переменная, а в импортах есть Record X — даёт false
        // error «Record 'X' must be created via 'Новый X(...)'».
        var sym = scope.Lookup(name);
        if (sym is not null)
            return sym.Type as RecordType;

        if (_projectContext?.Symbols is null || _currentModuleName is null)
            return null;

        var resolution = _projectContext.Symbols.ResolveUnqualified(
            _currentModuleName, GetCurrentUsings(), name);

        if (resolution is NameResolution.Resolved resolved && resolved.Type is RecordType rt)
            return rt;

        if (emitAmbiguityError && resolution is NameResolution.Ambiguous ambiguous)
        {
            // Ошибка выдаётся в TypeOfNew / TypeOfCall — здесь только возвращаем null
        }

        return null;
    }

    private Type HandleCrossModuleCall(
        string moduleName, string funcName, CallExprAst c, Scope scope)
    {
        if (_projectContext?.Symbols is null)
        {
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        if (!_projectContext.Symbols.IsExported(moduleName, funcName))
        {
            Error(c.Span,
                $"Function '{funcName}' in module '{moduleName}' is not exported.");
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        var type = _projectContext.Symbols.ResolveQualified(moduleName, funcName);
        if (type is not FunctionType ft)
        {
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        // Cross-module HoF с лямбдой: разрешено только в runtime-режиме
        // (dispatcherModuleName != null). В single-file / форме — ошибка:
        // лямбда материализуется локально, runtime-диспетчер её не знает.
        if (HasLambdaArg(c) && _currentDispatcherModuleName is null)
        {
            Error(c.Span,
                $"Cross-module HoF with lambda is not supported yet. " +
                $"Module '{moduleName}' cannot invoke a lambda defined in the current module.");
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        return CheckFunctionCallArgs(ft, c.Arguments, scope, c.Span);
    }

    private void Error(SourceSpan span, string message)
        => _diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Error));

    private void Warn(SourceSpan span, string message)
        => _diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Warning));

    private void TypeErrorOrWarn(SourceSpan span, string message)
    {
        if (_strict) Error(span, message);
        else Warn(span, message + " (non-strict: use --strict to fail on this)");
    }
}