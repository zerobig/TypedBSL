using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Query;
using static TypedBsl.Compiler.Semantics.Types.TypeCompat;

namespace TypedBsl.Compiler.Semantics.Analysis;

public sealed partial class SemanticAnalyzer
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
    private readonly bool _lint;
    private readonly ProjectContext? _projectContext;
    private readonly string? _currentDispatcherModuleName;
    private string? _currentModuleName;

    private readonly List<RecordMethodCallInfo> _recordMethodCalls = new();

    /// <summary>Вызовы методов record'ов, зарегистрированные при анализе.</summary>
    public IReadOnlyList<RecordMethodCallInfo> RecordMethodCalls => _recordMethodCalls;
    private readonly CrossModuleRecordUsage _crossModuleRecords = new();

    public CrossModuleRecordUsage CrossModuleRecords => _crossModuleRecords;

    /// <summary>
    /// P2-15h: Record'ы модуля после сбора (имя → <see cref="RecordType"/> с
    /// полями и методами). Нужны lowering'у (<c>RecordAliasMaterializePass</c>):
    /// у именованного производного Record'а (`Рекорд X = Расширить&lt;...&gt;`)
    /// поля вычисляет семантика, а кодогенератору нужны их имена — для
    /// хелпера-конструктора и списка ключей <c>Структура(...)</c>.
    /// </summary>
    public IReadOnlyDictionary<string, RecordType> ModuleRecords => _moduleRecords;

    private readonly Dictionary<string, RecordType> _moduleRecords =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// P4-9: выведенный тип элемента для нетипизированных массивов.
    /// <c>Arr = Новый Массив; Arr.Добавить(X)</c> → <c>Arr: Массив&lt;T&gt;</c>.
    /// Ключ — имя переменной. Тип элемента — union по всем вызовам-мутаторам
    /// (sound over-approximation, не зависит от control flow). Сбрасывается
    /// в начале каждого <see cref="CheckFunction"/> и перед top-level кодом.
    /// </summary>
    private readonly Dictionary<string, Type> _arrayElementHints =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// P4-9: span'ы всех вхождений нетипизированного массива (переменной
    /// <c>NamedType("Массив")</c>) — чтобы после анализа пропатчить
    /// <c>_typeTable</c> финальным типом элемента (консистентный hover
    /// во всех строках, где используется переменная).
    /// </summary>
    private readonly Dictionary<string, List<SourceSpan>> _arrayVariableSpans =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// P2-8: колонки переменных типа <c>ТаблицаЗначений</c>, известные из
    /// <c>ТЗ.Колонки.Добавить("Имя", ОписаниеТипов(...))</c> / <c>Вставить(...)</c>
    /// (аналог <see cref="_arrayElementHints"/> для массивов). Ключ — имя
    /// переменной-таблицы, значение — имя колонки → тип.
    /// </summary>
    private readonly Dictionary<string, Dictionary<string, Type>> _tableColumns =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// P2-8: переменные-таблицы, для которых набор колонок считается <b>полным</b>
    /// (известны все колонки): таблица создана через <c>Новый ТаблицаЗначений</c>
    /// в этой функции, все <c>Колонки.Добавить/Вставить/Удалить</c> — с
    /// литеральными именами, и таблица не «утекла» (не передавалась в вызовы,
    /// не присваивалась другой переменной). Только для таких таблиц присваивание
    /// в неизвестную колонку — диагностика «не имеет колонки»; иначе — молчим,
    /// чтобы не давать ложных срабатываний (колонки могли добавить извне).
    /// </summary>
    private readonly HashSet<string> _tableColumnsClosed =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// P2-8: переменная-строка таблицы значений → имя переменной-таблицы:
    /// <c>Стр = ТЗ.Добавить()</c> → <c>"Стр" → "ТЗ"</c>. По этой связи
    /// <c>Стр.Сумма</c> получает тип колонки (в <c>СтрокаТаблицыЗначений</c>
    /// колонки — wildcard <c>&lt;Имя колонки&gt;: Любое</c>).
    /// </summary>
    private readonly Dictionary<string, string> _rowOwners =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// P2-8: переменные с <c>ОписаниеТипов</c>:
    /// <c>Описание = Новый ОписаниеТипов("Число", ...)</c> → <c>"Описание" → Число</c>.
    /// Используется, когда описание типа передаётся в <c>Колонки.Добавить</c>
    /// через переменную.
    /// </summary>
    private readonly Dictionary<string, Type> _typeDescriptions =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// P2-8b: снимок <see cref="_tableColumns"/> / <see cref="_rowOwners"/> на конец
    /// функции (ключ — scope функции; для top-level кода — <see cref="_moduleScope"/>).
    ///
    /// Зачем: сами flow-словари живые и сбрасываются на каждую функцию
    /// (<see cref="ResetFlowHints"/>), а LSP-запросы (completion колонок после
    /// <c>Стр.|</c>) выполняются <b>после</b> <see cref="Analyze"/> — к этому
    /// моменту в них осталась бы только последняя функция модуля. Снимок даёт
    /// колонки для той функции, в которой стоит курсор. Flow-insensitive (как и
    /// <see cref="_arrayElementHints"/>): попадут колонки, добавленные в функции
    /// и после курсора, — для подсказки это полезнее, чем пустой список.
    /// </summary>
    private readonly Dictionary<Scope, TableFlowSnapshot> _tableSnapshots = new();

    /// <summary>P2-8b: снимок табличных подсказок одной функции (см. <see cref="_tableSnapshots"/>).</summary>
    private sealed record TableFlowSnapshot(
        IReadOnlyDictionary<string, Dictionary<string, Type>> TableColumns,
        IReadOnlyDictionary<string, string> RowOwners);

    /// <summary>
    /// Типы возвращаемых значений, собранные для вывода типа Функции без явной
    /// аннотации возврата. <c>null</c> — не собираем (аннотация задана, либо это
    /// Процедура). После анализа `CheckBlock` union этих типов становится типом
    /// возврата функции (см. <see cref="ApplyInferredReturnType"/>).
    /// </summary>
    private List<Type>? _inferredReturnTypes;

    /// <summary>
    /// Идёт ли сейчас проверка тела <c>Функции</c> (не <c>Процедуры</c>). Нужно
    /// для <c>Возврат;</c> без значения: в процедуре это корректно, в функции —
    /// синтаксическая ошибка платформы 1С («Ожидается выражение»), независимо
    /// от аннотации возврата (<c>: Неопределено</c> тоже не даёт права на
    /// голый <c>Возврат;</c>).
    /// </summary>
    private bool _isFunctionBody;

    private Scope _moduleScope = new();

    private static readonly HashSet<string> StructPlatformMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "Вставить", "Удалить", "Свойство", "Получить", "Количество",
        "Ключи", "Значения", "Очистить",
    };

    public SemanticAnalyzer(
        bool strict = false,
        ProjectContext? projectContext = null,
        string? currentDispatcherModuleName = null,
        bool lint = false)
    {
        _strict = strict;
        _projectContext = projectContext;
        _currentDispatcherModuleName = currentDispatcherModuleName;
        _lint = lint;
    }

    public IReadOnlyList<Diagnostic> Analyze(ModuleAst module)
    {
        _diagnostics.Clear();
        ClearCheckState();
        _currentModuleName = module.ModuleName;
        _isFunctionBody = false;
        _moduleScope = new Scope();
        CollectModuleDeclarations(module);

        // P4-24b: предварительный (тихий) fixpoint-вывод типов возврата Функций
        // без аннотации — до основного прохода. Основной проход идёт по тексту
        // модуля сверху вниз, поэтому без него вызываемая функция, объявленная
        // НИЖЕ вызывающей (обычный стиль 1С: служебные — под экспортными), была
        // бы видна как Unknown. Диагностики тихого прохода отбрасываются: всё,
        // что он «увидел», основной проход увидит заново, уже с выведенными
        // типами (а его собственные ошибки — по одному разу).
        var diagMark = _diagnostics.Count;
        InferReturnTypes(module);
        if (_diagnostics.Count > diagMark)
            _diagnostics.RemoveRange(diagMark, _diagnostics.Count - diagMark);
        ClearCheckState();

        foreach (var f in module.Declarations) CheckFunction(f);
        ResetFlowHints();

        CheckBlock(module.TopLevelStatements, _moduleScope, Type.Undefined);
        SaveTableSnapshot(_moduleScope);
        FinalizeArrayElementHints();

        SortScopeList();
        return _diagnostics.ToArray();
    }

    /// <summary>
    /// Сброс состояния, накопленного проходом <see cref="CheckFunction"/>:
    /// таблица типов узлов (hover/completion), список scope'ов (P5-23), вызовы
    /// методов record'ов, cross-module использования и снимки табличных
    /// подсказок. Нужен дважды: в начале <see cref="Analyze"/> и после тихого
    /// вывода типов возврата (P4-24b), чтобы основной проход начал с чистого листа.
    /// </summary>
    private void ClearCheckState()
    {
        _typeTable.Clear();
        _scopeList.Clear();
        _scopeListSorted = null;
        _recordMethodCalls.Clear();
        _crossModuleRecords.NewExprQualifiedNames.Clear();
        _crossModuleRecords.EtoTipZnchIdentifiers.Clear();
        _tableSnapshots.Clear();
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

    /// <summary>
    /// P4-25: поиск <b>переменной</b> (не метода) по имени. В 1С позиция имени
    /// различает сущности: <c>Р = …</c> — присваивание переменной, <c>Р(…)</c> —
    /// вызов метода, поэтому переменная и функция модуля могут носить одно имя
    /// (<c>Р = Р(…)</c> — обычный приём, в т.ч. в БСП). В позиции переменной
    /// символ-функция в поиске не участвует.
    /// </summary>
    private static Symbol? LookupVariable(Scope scope, string name)
    {
        for (var s = scope; s is not null; s = s.Parent)
            if (s.LookupLocal(name) is { Kind: not SymbolKind.Function } sym)
                return sym;
        return null;
    }

    /// <summary>
    /// P2-1i: поиск <b>объявленного</b> символа переменной — в обход flow-сужений
    /// (<see cref="NarrowScope"/>: в них лежат только shadow'ы, объявления же идут
    /// в function-scope). Нужен для проверки присваивания: совместимость
    /// проверяется по объявленному типу, а не по сужению (сужение относится к
    /// чтению — см. <see cref="CheckAssignment"/>).
    /// </summary>
    private static Symbol? LookupDeclaredVariable(Scope scope, string name)
    {
        for (var s = scope; s is not null; s = s.Parent)
            if (s is not NarrowScope && s.LookupLocal(name) is { Kind: not SymbolKind.Function } sym)
                return sym;
        return null;
    }

    /// <summary>
    /// P4-25: поиск <b>функции модуля</b> по имени в обход затеняющих её
    /// переменных/параметров (см. <see cref="LookupVariable"/>). Нужен для
    /// вызова <c>Р(…)</c> после <c>Р = Р()</c>: переменная вызов не перехватывает.
    /// </summary>
    private static Symbol? LookupFunction(Scope scope, string name)
    {
        for (var s = scope; s is not null; s = s.Parent)
            if (s.LookupLocal(name) is { Kind: SymbolKind.Function } fn)
                return fn;
        return null;
    }

    // ───────────── Collection pass ─────────────

    private static readonly HashSet<string> ReservedFunctionNames
        = new(StringComparer.OrdinalIgnoreCase) { GeneratedNames.Invoke };

    private static readonly Dictionary<string, Type> EmptyNarrowings
        = new(StringComparer.OrdinalIgnoreCase);

    private void CollectModuleDeclarations(ModuleAst module)
    {
        // ─── Records ───

        _moduleRecords.Clear();
        var recordMap = _moduleRecords;

        // Фаза A: только поля
        foreach (var r in module.RecordsOrEmpty)
        {
            if (r.IsAlias) continue;   // схема производного — фаза A.2
            var fields = new List<RecordField>();
            var seenFieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // P3-7: значение по умолчанию — только у хвостовых полей (конструктор
            // позиционный), и оно должно быть совместимо с типом поля.
            var seenDefault = false;
            foreach (var f in r.Fields)
            {
                if (f.Type is null)
                {
                    Error(f.Span,
                        $"Поле '{f.Name}' в Record '{r.Name}' должно иметь явный тип.");
                    continue;
                }
                var t = ResolveTypeRefWithRecords(f.Type, _moduleScope, null, recordMap);
                if (f.DefaultValue is not null)
                {
                    seenDefault = true;
                    CheckRecordFieldDefaultValue(f, t);
                }
                else if (seenDefault)
                {
                    Error(f.Span,
                        $"Поле '{f.Name}' без значения по умолчанию не может идти после поля " +
                        "со значением по умолчанию: конструктор Record'а позиционный.");
                }
                if (!seenFieldNames.Add(f.Name))
                {
                    Error(f.Span, $"Дублирующееся поле '{f.Name}' в Record '{r.Name}'.");
                    continue;
                }
                fields.Add(new RecordField(f.Name, t));
            }
            var optionalCount = CountOptionalRecordFields(r.Fields);
            var rtName = string.IsNullOrEmpty(_currentModuleName)
                ? r.Name
                : $"{_currentModuleName}.{r.Name}";
            recordMap[r.Name] = new RecordType(rtName, fields, null,
                MethodParamNames: null, OptionalFieldCount: optionalCount);
        }

        // Фаза A.2 (P2-15h): именованные производные Record'ы — `Рекорд X = <тип>`.
        // Поля берутся из выражения типа (`Расширить<...>`, `ТолькоПоля<...>`,
        // `БезПолей<...>`, другой Record), а сам X — новый номинальный тип с
        // именем `Модуль.X`, поэтому `Новый X(...)`, `ТаблицаЗначений<X>` и
        // `ЭтоТипЗнч(v, X)` работают как у обычного Record'а.
        // Идёт после обычных Record'ов: базовый Record может быть объявлен и
        // ниже по тексту; цепочка алиасов (`X` через `Y`) — только снизу вверх.
        foreach (var r in module.RecordsOrEmpty)
        {
            if (!r.IsAlias) continue;
            var rtName = string.IsNullOrEmpty(_currentModuleName)
                ? r.Name
                : $"{_currentModuleName}.{r.Name}";
            var before = _diagnostics.Count;
            var rhs = ResolveTypeRefWithRecords(r.AliasType!, _moduleScope, null, recordMap);
            if (rhs is RecordType source)
            {
                recordMap[r.Name] = new RecordType(rtName, source.Fields, null);
                continue;
            }
            // Если `DerivedRecords.Resolve` уже отчитался (конфликт полей,
            // не-структура во втором аргументе и т.п.), вторую диагностику про
            // «должна быть Record'ом» не добавляем — она про следствие, а не
            // про причину. Для «Любое»/generic-параметра диагноза нет — тогда
            // именно здесь. Ключ — само выражение RHS резолвится один раз, в
            // этой фазе, поэтому счётчик диагностик — честный признак.
            if (_diagnostics.Count == before)
                TypeErrorOrWarnOnce(r.AliasType!.Span,
                    $"Правая часть объявления Record'а '{r.Name}' должна быть Record'ом, а не '{rhs}'.");
            recordMap[r.Name] = new RecordType(rtName, Array.Empty<RecordField>(), null);
        }

        // Фаза B: методы
        foreach (var r in module.RecordsOrEmpty)
        {
            if (r.Methods is null) continue;
            var existing = recordMap[r.Name];
            var methods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);
            var methodParamNames = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);

            foreach (var m in r.Methods)
            {
                if (m.GenericParamsOrEmpty.Count > 0)
                {
                    Error(m.Span,
                        $"Обобщённые методы в Record'ах пока не поддерживаются ('{m.Name}').");
                    continue;
                }
                if (existing.Fields.Any(f =>
                        f.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    Error(m.Span,
                        $"Record '{r.Name}': имя '{m.Name}' занято и полем, и методом.");
                    continue;
                }
                if (methods.ContainsKey(m.Name))
                {
                    Error(m.Span,
                        $"Дублирующийся метод '{m.Name}' в Record '{r.Name}'.");
                    continue;
                }
                methods[m.Name] = BuildMethodType(m, recordMap);
                methodParamNames[m.Name] = m.Params.Select(p => p.Name).ToArray();
            }
            recordMap[r.Name] = existing with { Methods = methods, MethodParamNames = methodParamNames };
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
                var methodParamNames = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in r.Methods)
                {
                    // Только методы, прошедшие валидацию в фазе B
                    if (existing.Methods?.ContainsKey(m.Name) != true) continue;
                    methods[m.Name] = BuildMethodType(m, recordMap);
                    methodParamNames[m.Name] = m.Params.Select(p => p.Name).ToArray();
                }
                recordMap[r.Name] = existing with { Methods = methods, MethodParamNames = methodParamNames };
            }
        }

        // Фаза C: регистрация record'ов в scope
        foreach (var r in module.RecordsOrEmpty)
        {
            if (!_moduleScope.TryDeclare(r.Name, recordMap[r.Name], SymbolKind.Record))
                Error(r.Span, $"Дублирующийся Record '{r.Name}'.");
        }

        // ─── Module variables ───
        foreach (var v in module.Variables)
        {
            var t = ResolveTypeRef(v.Type, _moduleScope);
            if (!_moduleScope.TryDeclare(v.Name, t, SymbolKind.Variable))
                Error(v.Span, $"Дублирующаяся переменная модуля '{v.Name}'.");
        }

        // ─── Functions ───
        foreach (var f in module.Declarations)
        {
            if (ReservedFunctionNames.Contains(f.Name))
            {
                Error(f.Span, $"Имя метода '{f.Name}' зарезервировано компилятором.");
                continue;
            }

            var typeVars = new HashSet<string>(f.GenericParamsOrEmpty, StringComparer.Ordinal);
            var typeVarBounds = ResolveGenericBounds(f);

            var paramTypes = f.Params
                .Select(p => ResolveParamType(p, _moduleScope, typeVars, typeVarBounds))
                .ToArray();
            var returnType = f.IsFunction
                ? ResolveTypeRef(f.ReturnType, _moduleScope, typeVars, typeVarBounds)
                : Type.Undefined;
            var ft = new FunctionType(paramTypes, returnType, CountOptionalParams(f));
            if (!_moduleScope.TryDeclare(f.Name, ft, SymbolKind.Function))
                Error(f.Span,
                    _moduleScope.LookupLocal(f.Name)?.Kind == SymbolKind.Variable
                        // P4-25: на верхнем уровне модуля переменная и метод делят
                        // одно пространство имён (`Р: Соответствие = Р();` + `Функция Р()`).
                        ? $"Имя функции '{f.Name}' совпадает с именем переменной модуля."
                        : $"Дублирующийся метод '{f.Name}'.");
        }
    }

    // ───────────── Check pass ─────────────

    /// <summary>
    /// Сброс flow-подсказок (`_arrayElementHints` / `_tableColumns` / `_rowOwners` /
    /// `_typeDescriptions`): у каждой функции (и у top-level) свой контекст —
    /// переменные и их типы не перетекают между функциями.
    /// </summary>
    private void ResetFlowHints()
    {
        _arrayElementHints.Clear();
        _arrayVariableSpans.Clear();
        _tableColumns.Clear();
        _tableColumnsClosed.Clear();
        _rowOwners.Clear();
        _typeDescriptions.Clear();
    }

    /// <summary>
    /// P4-24b: тихий fixpoint-вывод типов возврата Функций без явной аннотации
    /// <b>до</b> основного прохода (по образцу fixpoint'а методов Records, P1-3).
    ///
    /// <see cref="CheckFunction"/> идёт по тексту модуля сверху вниз и применяет
    /// выведенный тип возврата (<see cref="ApplyInferredReturnType"/>) сразу после
    /// тела функции. Поэтому вызываемая функция, объявленная НИЖЕ вызывающей,
    /// видна как <c>Unknown</c>, и вывод не срабатывает. В 1С это обычный стиль:
    /// служебные функции и процедуры — под экспортными.
    ///
    /// Каждая итерация только уточняет тип (Unknown не затирает известный, а
    /// объединение альтернатив растёт), поэтому процесс сходится. Предел —
    /// «число функций + 1» итераций (столько шагов у самой длинной цепочки
    /// вызовов) плюс подтверждающая итерация, на которой изменений уже нет.
    /// </summary>
    private void InferReturnTypes(ModuleAst module)
    {
        var candidates = new List<FuncDeclAst>();
        foreach (var f in module.Declarations)
            if (f.IsFunction && f.ReturnType is null) candidates.Add(f);
        if (candidates.Count == 0) return;

        // Направление обхода чередуется: в 1С служебные функции лежат НИЖЕ
        // вызывающих, поэтому первый проход идёт по тексту вверх (от конца
        // модуля) — для типичного модуля типы выводятся за одну итерацию.
        // Если же модуль написан «сверху вниз» (калька выше вызывающей), типы
        // добирает парный проход в прямом порядке.
        var reverse = true;
        for (var iter = 0; iter <= candidates.Count + 1; iter++)
        {
            var changed = false;
            if (reverse)
            {
                for (var i = candidates.Count - 1; i >= 0; i--)
                    changed |= CheckFunction(candidates[i], inferenceOnly: true);
            }
            else
            {
                foreach (var f in candidates)
                    changed |= CheckFunction(f, inferenceOnly: true);
            }
            if (!changed) break;
            reverse = !reverse;
        }
    }

    /// <summary>
    /// Проверка тела функции. Возвращает <c>true</c>, если выведенный тип
    /// возврата (Функция без явной аннотации) изменился — используется
    /// fixpoint'ом <see cref="InferReturnTypes"/>.
    ///
    /// <paramref name="inferenceOnly"/> — «тихий» проход (P4-24b): без
    /// дублирующих диагностик и lint-правил; накопленное состояние
    /// (типы узлов, scope'ы, снимки) сбрасывает <see cref="ClearCheckState"/>.
    /// </summary>
    private bool CheckFunction(FuncDeclAst f, bool inferenceOnly = false)
    {
        ResetFlowHints();

        var scope = BuildFunctionScope(f, emitDiagnostics: !inferenceOnly);
        _scopeList.Add((f.Span, scope));
        var typeVars = new HashSet<string>(f.GenericParamsOrEmpty, StringComparer.Ordinal);
        var typeVarBounds = ResolveGenericBounds(f);

        var hasExplicitReturn = f.IsFunction && f.ReturnType is not null;
        var returnType = f.IsFunction
            ? (hasExplicitReturn
                ? ResolveTypeRef(f.ReturnType, _moduleScope, typeVars, typeVarBounds)
                : Type.Unknown)   // выведем из `Возврат` ниже
            : Type.Undefined;

        // Собираем типы `Возврат` только для Функций без явной аннотации.
        _inferredReturnTypes = (f.IsFunction && !hasExplicitReturn)
            ? new List<Type>()
            : null;

        var wasFunctionBody = _isFunctionBody;
        _isFunctionBody = f.IsFunction;
        CheckBlock(f.Body, scope, returnType);
        _isFunctionBody = wasFunctionBody;
        if (!inferenceOnly)
        {
            SaveTableSnapshot(scope);
            FinalizeArrayElementHints();
        }

        // P4-24d: код может «провалиться» в конец функции (не все ветки
        // завершаются `Возврат`/`ВызватьИсключение`) — такой путь в 1С вернёт
        // `Неопределено`, поэтому он обязан попасть в выведенный тип. Иначе
        // `Функция Ф(У: Булево) Если У Тогда Возврат 1; КонецЕсли; КонецФункции`
        // типизировалась бы как `Число`, а вызов возвращал `Неопределено`.
        // Добавляем только если хоть один тип уже выведен: функция без
        // `Возврат X` вовсе остаётся `Unknown` (не сужаем до `Неопределено` —
        // это отдельное решение, см. lint-правило 6).
        if (_inferredReturnTypes is { } collected
            && collected.Any(t => t is not UnknownType)
            && !AllPathsReturn(f.Body))
            collected.Add(Type.Undefined);

        var changed = f.IsFunction && !hasExplicitReturn && ApplyInferredReturnType(f);

        if (_lint && !inferenceOnly) CheckFunctionLint(f, returnType);
        return changed;
    }

    /// <summary>
    /// P2-8b: сохраняет текущее состояние табличных подсказок функции
    /// (<see cref="_tableColumns"/> / <see cref="_rowOwners"/>) под её scope'ом —
    /// чтобы LSP-запросы могли получить колонки после <see cref="Analyze"/>
    /// (см. <see cref="TryGetRowColumns"/>).
    /// </summary>
    private void SaveTableSnapshot(Scope functionScope)
    {
        if (_tableColumns.Count == 0 && _rowOwners.Count == 0) return;
        var columns = new Dictionary<string, Dictionary<string, Type>>(StringComparer.OrdinalIgnoreCase);
        foreach (var (name, map) in _tableColumns)
            columns[name] = new Dictionary<string, Type>(map, StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<string, string>(_rowOwners, StringComparer.OrdinalIgnoreCase);
        _tableSnapshots[functionScope] = new TableFlowSnapshot(columns, owners);
    }

    /// <summary>
    /// Вывод типа возврата Функции без явной аннотации: union типов всех
    /// <c>Возврат X</c>. Обновляет тип функции в <see cref="_moduleScope"/>,
    /// чтобы вызовы (<c>Б = А()</c>) видели выведенный тип. Если нет ни одного
    /// <c>Возврат X</c> — тип остаётся <see cref="Type.Unknown"/>.
    ///
    /// Возвращает <c>true</c>, если тип возврата в самом деле изменился
    /// (нужно fixpoint'у <see cref="InferReturnTypes"/>: Unknown не затирает
    /// уже известный тип, повторный вывод того же типа — не изменение).
    /// </summary>
    private bool ApplyInferredReturnType(FuncDeclAst f)
    {
        var known = _inferredReturnTypes?
            .Where(t => t is not UnknownType)
            .ToList();
        if (known is null || known.Count == 0) return false;

        var inferred = UnionType.Normalize(known);
        if (inferred is UnknownType) return false;

        var sym = _moduleScope.Lookup(f.Name);
        if (sym?.Type is not FunctionType existing) return false;
        if (existing.Return.Equals(inferred)) return false;

        _moduleScope.Shadow(f.Name,
            new FunctionType(existing.Parameters, inferred, existing.OptionalCount),
            SymbolKind.Function);
        return true;
    }

    /// <summary>
    /// Строит локальный scope функции: parent — <see cref="_moduleScope"/>,
    /// внутри — params и locals. Используется в <see cref="CheckFunction"/>
    /// (с диагностиками на дубликаты) и в <see cref="GetScopeAtPosition"/>
    /// (без диагностик — LSP не должен генерировать ошибки из collect-фазы).
    /// </summary>
    /// <summary>
    /// Тип параметра функции: явная аннотация, либо (если её нет) — тип значения
    /// по умолчанию (<c>Знач X = 1</c> → Число). Без обоих — Unknown.
    /// </summary>
    private Type ResolveParamType(
        ParamAst p, Scope scope, IReadOnlySet<string>? typeVars, IReadOnlyDictionary<string, Type>? typeVarBounds)
    {
        if (p.Type is not null)
        {
            var declared = ResolveTypeRef(p.Type, scope, typeVars, typeVarBounds);
            CheckParamDefaultValue(p, declared, scope);
            return declared;
        }
        if (p.DefaultValue is not null)
            return TypeOf(p.DefaultValue, scope);
        return Type.Unknown;
    }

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
    /// P3-7: число <b>хвостовых</b> полей Record'а со значением по умолчанию.
    /// Только их можно не передавать в <c>Новый X(...)</c> (конструктор позиционный).
    /// </summary>
    private static int CountOptionalRecordFields(IReadOnlyList<ParamAst> fields)
    {
        var count = 0;
        for (var i = fields.Count - 1; i >= 0; i--)
        {
            if (fields[i].DefaultValue is null) break;
            count++;
        }
        return count;
    }

    /// <summary>
    /// P3-7: значение по умолчанию поля Record'а должно быть совместимо с его
    /// типом (<c>Record R(X: Число = "нет")</c> → ошибка). Unknown с любой стороны —
    /// permissive, как и у параметров (<see cref="CheckParamDefaultValue"/>).
    /// </summary>
    private void CheckRecordFieldDefaultValue(ParamAst f, Type declared)
    {
        var dv = f.DefaultValue;
        if (dv is null) return;
        var dvType = TypeOf(dv, _moduleScope);
        if (dvType is UnknownType || declared is UnknownType) return;
        if (IsCompatible(declared, dvType)) return;

        var msg = $"Значение по умолчанию '{dvType}' несовместимо с типом поля '{declared}'.";
        if (!_diagnostics.Any(d => d.Span == dv.Span && d.Message == msg))
            TypeErrorOrWarn(dv.Span, msg);
    }

    /// <summary>
    /// Проверяет совместимость значения по умолчанию с аннотированным типом
    /// параметра (<c>Знач В: Строка = 1</c> → ошибка). Unknown с любой стороны —
    /// permissive (тип не выведен — не за что цепляться).
    /// </summary>
    private void CheckParamDefaultValue(ParamAst p, Type declared, Scope scope)
    {
        var dv = p.DefaultValue;
        if (dv is null) return;
        var dvType = TypeOf(dv, scope);
        if (dvType is UnknownType || declared is UnknownType) return;
        if (IsCompatible(declared, dvType)) return;

        var msg = $"Значение по умолчанию '{dvType}' несовместимо с типом параметра '{declared}'.";
        // Дедуп: параметр резолвится дважды (CollectModuleDeclarations + BuildFunctionScope).
        if (!_diagnostics.Any(d => d.Span == dv.Span && d.Message == msg))
            TypeErrorOrWarn(dv.Span, msg);
    }

    private Scope BuildFunctionScope(FuncDeclAst f, bool emitDiagnostics = false)
    {
        var scope = new Scope(_moduleScope);
        var typeVars = new HashSet<string>(f.GenericParamsOrEmpty, StringComparer.Ordinal);
        var typeVarBounds = ResolveGenericBounds(f);

        foreach (var p in f.Params)
        {
            var t = ResolveParamType(p, _moduleScope, typeVars, typeVarBounds);
            scope.TryDeclare(p.Name, t, SymbolKind.Parameter);
            _typeTable[p.Span] = t;
        }
        foreach (var v in f.LocalVars)
        {
            var t = ResolveTypeRef(v.Type, _moduleScope, typeVars, typeVarBounds);
            if (!scope.TryDeclare(v.Name, t, SymbolKind.Variable) && emitDiagnostics)
                Error(v.Span, $"Дублирующаяся локальная переменная '{v.Name}'.");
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

    /// <summary>
    /// Проверяет блок операторов. Возвращает flow-сужения, установленные по ходу
    /// блока (P2-1i: присваивание, «ранний выход» и комплемент guard'а после
    /// <c>Если</c>), — по ним ветви «Если» считают join. Сужения применяются к
    /// последующим операторам этого же блока через новый <see cref="NarrowScope"/>
    /// (для LSP scope в точке берётся из <see cref="_scopeList"/> по оператору).
    /// </summary>
    private Dictionary<string, Type> CheckBlock(BlockStmtAst block, Scope scope, Type returnType)
    {
        _scopeList.Add((block.Span, scope));
        var state = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        foreach (var stmt in block.Statements)
        {
            var changed = CheckStmt(stmt, scope, returnType);
            if (changed is not { Count: > 0 }) continue;
            scope = MaterializeNarrowings(scope, changed);
            foreach (var (name, type) in changed) state[name] = type;
        }
        return state;
    }

    /// <summary>
    /// P2-1i: переносит flow-сужения в дочерний <see cref="NarrowScope"/> — чтобы
    /// последующие операторы блока (и LSP-запросы в их позициях) видели суженный
    /// тип, а предыдущие — исходный (chain scope'ов, как у ветвей <c>Если</c>).
    /// </summary>
    private static Scope MaterializeNarrowings(Scope scope, IReadOnlyDictionary<string, Type> changes)
    {
        var child = new NarrowScope(scope);
        foreach (var (name, type) in changes)
            child.Shadow(name, type, scope.Lookup(name)?.Kind ?? SymbolKind.Variable);
        return child;
    }

    /// <summary>
    /// Анализ оператора. Возвращает сужения, действующие для <b>последующих</b>
    /// операторов того же блока (P2-1i), либо <c>null</c> (нет изменений).
    /// </summary>
    private Dictionary<string, Type>? CheckStmt(StmtAst stmt, Scope scope, Type returnType)
    {
        _scopeList.Add((stmt.Span, scope));
        Dictionary<string, Type>? changed = null;
        switch (stmt)
        {
            case VarDeclStmtAst vd:
                // Обычно объявления подняты в LocalVars (LetDesugarPass), но внутри
                // block-лямбды `{ Y: Число = …; }` LetDesugar оставляет
                // VarDeclStmtAst на месте, а direct-analyze (без desugar) — везде.
                // Объявляем, если ещё нет: повтор из LocalVars — no-op.
                // P4-25: одноимённая функция модуля не мешает объявить переменную.
                if (LookupVariable(scope, vd.Decl.Name) is null
                    && !scope.TryDeclare(vd.Decl.Name,
                        ResolveTypeRef(vd.Decl.Type, scope), SymbolKind.Variable))
                    Error(vd.Decl.NameSpan ?? vd.Span,
                        $"Имя переменной '{vd.Decl.Name}' совпадает с именем функции модуля.");
                break;
            case LetStmtAst let:
                CheckLet(let, scope);
                break;
            case BlockStmtAst nested:
                // Вложенный блок (block-лямбда: LetDesugar оборачивает `let` в
                // BlockStmtAst; также if/else-ветки как statement).
                changed = CheckBlock(nested, scope, returnType);
                break;
            case AssignmentStmtAst a:
                changed = CheckAssignment(a, scope);
                break;
            case CallStmtAst c:
                TypeOf(c.Call, scope);
                RecordArrayElementHint(c.Call, scope);
                break;
            case IfStmtAst i:
                // Narrowing внутри ветвей + сужения после «Если» (P2-1i) —
                // см. CheckIf (SemanticAnalyzer.Flow.cs).
                changed = CheckIf(i, scope, returnType);
                break;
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
                // Переменная цикла `Для X = A По B` — счётчик (Число). Shadowing
                // через NarrowScope, как у `Для Каждого` (C#-стиль, см. limitations.md).
                var forScope = new NarrowScope(scope);
                forScope.Shadow(fs.Variable, Type.Number, SymbolKind.Variable);
                _typeTable[fs.VariableSpan] = Type.Number;   // hover на переменной цикла
                CheckBlock(fs.Body, forScope, returnType);
                break;
            case ForEachStmtAst fe:
                {
                    // Переменная цикла — shadowing через NarrowScope:
                    //   • внутри тела X = элемент коллекции (ElementTypeOf)
                    //   • снаружи цикла — как было (function-scoped семантика 1С
                    //     для *новых* переменных через NarrowScope.TryDeclare → parent;
                    //     для X — shadowing, отличается от 1С, см. limitations.md)
                    var inType = TypeOf(fe.In, scope);
                    if (IsDefinitelyNotIterable(inType))
                        Error(fe.In.Span,
                            $"Тип '{inType}' не является коллекцией — 'Для Каждого' " +
                            "требует итерируемый тип (Массив, Соответствие, Структура и т.п.)");
                    var elemType = ElementTypeOf(inType);
                    var iterScope = new NarrowScope(scope);
                    iterScope.Shadow(fe.Variable, elemType, SymbolKind.Variable);
                    _typeTable[fe.VariableSpan] = elemType;   // hover на переменной цикла

                    // P2-8: `Для Каждого Стр Из ТЗ Цикл` — переменная цикла есть
                    // строка таблицы значений (колонки — из этой же таблицы).
                    // Иначе — снимаем прежнюю связь (переменная переиспользована
                    // в цикле по другой коллекции).
                    if (fe.In is IdentifierExprAst tableIn && IsTableOfValuesVar(tableIn.Name, scope))
                        _rowOwners[fe.Variable] = tableIn.Name;
                    else
                        _rowOwners.Remove(fe.Variable);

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
                if (lbl.Inner is not null) changed = CheckStmt(lbl.Inner, scope, returnType);
                break;
            case ContinueStmtAst:
            case BreakStmtAst:
            case GotoStmtAst:
            case RegionStmtAst:
            case EndRegionStmtAst:
                break;
        }
        return changed;
    }

    // ───────────── Assignment ─────────────

    /// <summary>
    /// <c>X: T = expr;</c> — объявление с инициализацией. В штатном пайплайне
    /// <c>LetDesugarPass</c> разворачивает его в <c>Перем X: T;</c> + <c>X = expr;</c>
    /// до семантики; сюда попадает только при прямом вызове
    /// <see cref="Analyze"/> на не-desugar'енном модуле (тесты, будущие
    /// потребители API). Ведём себя так же: проверяем совместимость и объявляем.
    /// </summary>
    private void CheckLet(LetStmtAst let, Scope scope)
    {
        var declared = ResolveTypeRef(let.Type, scope);
        var valueType = TypeOf(let.Initializer, scope, declared);
        if (!IsCompatible(declared, valueType))
            TypeErrorOrWarn(let.Initializer.Span,
                $"Нельзя присвоить '{valueType}' в '{declared}'.");
        // P4-25: одноимённая функция модуля не мешает объявить переменную
        // (в позиции переменной метод не участвует, см. LookupVariable).
        if (LookupVariable(scope, let.Name) is null
            && !scope.TryDeclare(let.Name, declared, SymbolKind.Variable))
            Error(let.Span,
                $"Имя переменной '{let.Name}' совпадает с именем функции модуля.");
    }

    /// <summary>
    /// Проверяет присваивание. Возвращает flow-сужение для последующих операторов
    /// блока (P2-1i): после <c>X = expr</c> переменная <c>X</c> имеет тип
    /// <c>expr</c> (как в TS/C#). <c>null</c> — присваивание ничего не сужает
    /// (поле, объявление новой переменной, неизвестный тип значения).
    /// </summary>
    private Dictionary<string, Type>? CheckAssignment(AssignmentStmtAst a, Scope scope)
    {
        // X.f = v — поле структуры
        if (a.Target is MemberAccessExprAst memberTarget)
        {
            CheckFieldAssignment(memberTarget, a.Value, scope);
            return null;
        }

        var valueType = TypeOf(a.Value, scope);
        // P4-25: цель присваивания — ПЕРЕМЕННАЯ; символ-функция модуля в этой
        // роли не участвует (`Р = Р(...)`: слева новая локальная переменная,
        // справа — вызов одноимённой функции).
        var targetSymbol = a.Target is IdentifierExprAst idTarget
            ? LookupVariable(scope, idTarget.Name) : null;

        if (a.Target is IdentifierExprAst id && targetSymbol is null)
        {
            // Одноимённая функция модуля не мешает объявить локальную переменную:
            // она её затеняет. А на верхнем уровне модуля затенять нечем —
            // переменная модуля и метод делят одно пространство имён.
            if (!scope.TryDeclare(id.Name, valueType, SymbolKind.Variable))
            {
                Error(id.Span,
                    $"Имя переменной '{id.Name}' совпадает с именем функции модуля.");
                return null;
            }
            _typeTable[id.Span] = valueType;  // hover на `Запрос` в `Запрос = Новый Запрос`
            if (valueType is NamedType { QualifiedName: "Массив" })
                RecordArrayVariableSpan(id.Name, id.Span);
            RecordTableHints(id.Name, a.Value, scope);

            return null;
        }

        // Переприсваивание существующей переменной: тоже обновляем flow-подсказки
        // (`Стр = ТЗ.Добавить()` после объявления, `Описание = Новый ОписаниеТипов(...)`).
        if (a.Target is IdentifierExprAst reassigned)
            RecordTableHints(reassigned.Name, a.Value, scope);

        // P2-1i: совместимость — по ОБЪЯВЛЕННОМУ типу, а не по сужению. Сужение
        // относится к чтению: `X: Структура | Массив`, внутри ветки с guard'ом
        // `X: Структура` присваивание `X = Новый Массив` допустимо (как в TS/C#,
        // где `x = 5` внутри `if (typeof x === "string")` легально).
        var declaredSymbol = a.Target is IdentifierExprAst idForDeclared
            ? LookupDeclaredVariable(scope, idForDeclared.Name) : null;
        var targetType = declaredSymbol?.Type ?? targetSymbol?.Type ?? TypeOf(a.Target, scope);
        if (!IsCompatible(targetType, valueType))
        {
            var message = $"Нельзя присвоить '{valueType}' в '{targetType}'.";
            if (_strict) Error(a.Value.Span, message);
            else Warn(a.Value.Span, message + NonStrictSuffix);
        }

        // P2-1i: присваивание сужает переменную для последующих операторов
        // (`X = Новый Массив` → дальше X: Массив). Unknown не сужаем — иначе
        // потеряли бы объявленный тип и проверки ниже стали бы permissive.
        if (a.Target is not IdentifierExprAst assignedName || valueType is UnknownType)
            return null;
        if (scope.Lookup(assignedName.Name)?.Type is { } current && SameType(current, valueType))
            return null;
        return new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase)
        {
            [assignedName.Name] = valueType,
        };
    }

    private void CheckFieldAssignment(MemberAccessExprAst target, ExprAst value, Scope scope)
    {
        var objType = TypeOf(target.Target, scope);
        var valueType = TypeOf(value, scope);

        // P2-8: колонка строки таблицы значений
        // (`Стр = ТЗ.Добавить(); Стр.Сумма = "…"` → тип колонки Число).
        if (target.Target is IdentifierExprAst rowVar
            && _rowOwners.TryGetValue(rowVar.Name, out var rowTable)
            && _tableColumns.TryGetValue(rowTable, out var rowTableColumns))
        {
            if (rowTableColumns.TryGetValue(target.Member, out var columnType))
            {
                if (columnType is not UnknownType)
                    _typeTable[target.Span] = columnType;  // hover на `Стр.Колонка`
                if (columnType is not UnknownType
                    && !TypeCompat.IsCompatible(columnType, valueType))
                    TypeErrorOrWarn(value.Span,
                        $"Нельзя присвоить '{valueType}' в колонку '{target.Member}' " +
                        $"типа '{columnType}'");
                return;
            }

            // Колонки таблицы известны полностью, а такой колонки нет: в 1С это
            // ошибка времени выполнения («Поле объекта не обнаружено»).
            if (_tableColumnsClosed.Contains(rowTable))
            {
                var colMsg = $"Таблица значений '{rowTable}' не имеет колонки '{target.Member}'.";
                if (_strict) Error(target.Span, colMsg);
                else Warn(target.Span, colMsg + NonStrictSuffix);
                return;
            }
        }

        // Record: nominal-поля
        if (objType is RecordType rt)
        {
            var field = rt.GetField(target.Member);
            if (field is not null)
            {
                _typeTable[target.Span] = field.Type;  // hover на `Стр.Поле`
                if (!TypeCompat.IsCompatible(field.Type, valueType))
                    TypeErrorOrWarn(value.Span,
                        $"Нельзя присвоить '{valueType}' в поле '{target.Member}' " +
                        $"типа '{field.Type}'");
                return;
            }

            var msg = $"Record '{rt.Name}' не имеет поля '{target.Member}'.";
            if (_strict) Error(target.Span, msg);
            else Warn(target.Span, msg + NonStrictSuffix);
            return;
        }

        // PlatformType: стандартные поля и пользовательские реквизиты.
        if (objType is PlatformType pt)
        {
            var field = pt.GetField(target.Member);
            if (field is not null)
            {
                _typeTable[target.Span] = field.Type;  // hover на `Объект.Реквизит`
                if (!TypeCompat.IsCompatible(field.Type, valueType))
                    TypeErrorOrWarn(value.Span,
                        $"Нельзя присвоить '{valueType}' в поле '{target.Member}' " +
                        $"типа '{field.Type}'");
                return;
            }

            if (pt.HasUnknownFields) return;   // пользовательский реквизит

            var msg = $"Платформенный тип '{pt.Name}' не имеет поля '{target.Member}'.";
            if (_strict) Error(target.Span, msg);
            else Warn(target.Span, msg + NonStrictSuffix);
            return;
        }

        // StructType: как было
        if (objType is not StructType st)
            return;

        if (st.Fields.TryGetValue(target.Member, out var fieldType))
        {
            _typeTable[target.Span] = fieldType;  // hover на `Структура.Поле`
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
        else Warn(target.Span, structMsg + NonStrictSuffix);
    }

    private void CheckReturn(ReturnStmtAst r, Scope scope, Type returnType)
    {
        // P4-24c: `Возврат;` в функции — не «вернуть Неопределено», а
        // синтаксическая ошибка платформы 1С («Ожидается выражение»). Генерируем
        // ошибку всегда, независимо от аннотации возврата (в том числе для
        // `Функция Ф(): Неопределено`): иначе на выходе получился бы BSL,
        // который 1С не примет.
        if (r.Value is null && _isFunctionBody)
        {
            Error(r.Span,
                "'Возврат' без значения недопустим в функции — в 1С это синтаксическая " +
                "ошибка «Ожидается выражение». Верните значение (в том числе " +
                "'Возврат Неопределено;') или объявите метод 'Процедурой'.");
            return;
        }
        var value = r.Value;
        if (value is null) return;   // `Возврат;` в процедуре — без выражения
        if (returnType == Type.Undefined)
        {
            TypeOf(value, scope);
            return;
        }
        var actual = TypeOf(value, scope, returnType);
        if (_inferredReturnTypes is not null)
            _inferredReturnTypes.Add(actual);
        if (!IsCompatible(returnType, actual))
            TypeErrorOrWarn(value.Span,
                $"Тип возвращаемого значения '{actual}' несовместим с объявленным '{returnType}'.");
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

        // P2-15g: строковый литерал — не тип; допустим только как имя поля в
        // аргументах БезПолей/ТолькоПоля (там его разбирает DerivedRecords.Resolve).
        if (tref is StringLiteralTypeRef literal)
        {
            TypeErrorOrWarnOnce(literal.Span,
                $"Строковый литерал '{literal.Value}' не является типом: он допустим только " +
                $"как имя поля в {DerivedRecords.WithoutFields}/{DerivedRecords.OnlyFields}.");
            return Type.Unknown;
        }

        if (tref is NamedTypeRef badq
            && badq.Name.Parts.Count > 1
            && (badq.Name.Parts[0] == "Неопределено" || badq.Name.Parts[0] == "Null"))
        {
            // Дедуп: params резолвятся дважды (CollectModuleDeclarations +
            // CheckFunction), плюс рекурсия из UnionTypeRef — без дедупа
            // одна ошибка в аннотации даёт 2+ диагностики подряд.
            TypeErrorOrWarnOnce(badq.Span,
                $"'{badq.Name.Parts[0]}' не может быть квалифицированным именем типа");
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

            // P2-15g: производные Record'ы — БезПолей/ТолькоПоля/Расширить.
            if (DerivedRecords.IsConstructor(name))
                return DerivedRecords.Resolve(named,
                    arg => ResolveTypeRef(arg, scope, typeVars, typeVarBounds),
                    TypeErrorOrWarnOnce);

            // P2-14: ОпределяемыйТип.X → union подтипов из метаданных.
            // Резолвится здесь (не в TypeConversion): требуется MetadataIndex.
            if (name.StartsWith("ОпределяемыйТип.", StringComparison.OrdinalIgnoreCase)
                && _projectContext?.Metadata is { } metadata
                && metadata.ResolveDefinedType(name) is { } defined)
                return defined;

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

            // P2-15a: ТаблицаЗначений<Record> — схема строки (колонки = поля Record'а).
            if (name.Equals("ТаблицаЗначений", StringComparison.OrdinalIgnoreCase)
                && named.TypeArgsOrEmpty.Count == 1)
            {
                return ResolveValueTableSchema(
                    named.TypeArgsOrEmpty[0],
                    arg => ResolveTypeRef(arg, scope, typeVars, typeVarBounds));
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

            // Cross-module Record пишется квалифицированно (`A.Point`, P1-5) —
            // обработано выше; неквалифицированных импортов в языке нет.
        }
        var result = typeVars is not null
            ? TypeConversion.FromRefWithTypeVars(tref, typeVars, typeVarBounds)
            : TypeConversion.FromRef(tref);
        result = EnrichWithMetadata(result);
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

            // P2-15g: производные Record'ы — БезПолей/ТолькоПоля/Расширить.
            if (DerivedRecords.IsConstructor(name))
                return DerivedRecords.Resolve(named,
                    arg => ResolveTypeRefWithRecords(arg, scope, typeVars, records),
                    TypeErrorOrWarnOnce);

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

            // P2-15a: ТаблицаЗначений<Record> — схема строки.
            if (name.Equals("ТаблицаЗначений", StringComparison.OrdinalIgnoreCase)
                && named.TypeArgsOrEmpty.Count == 1)
            {
                return ResolveValueTableSchema(
                    named.TypeArgsOrEmpty[0],
                    arg => ResolveTypeRefWithRecords(arg, scope, typeVars, records));
            }

            if (records.TryGetValue(name, out var rt))
                return rt;
        }
        return ResolveTypeRef(tref, scope, typeVars);
    }

    /// <summary>
    /// P2-15a: аргумент <c>ТаблицаЗначений&lt;X&gt;</c> → схема строки.
    /// Record → <see cref="ValueTableType"/> с этой схемой; <c>Любое</c>
    /// (<see cref="UnknownType"/>) и generic-параметр (<see cref="TypeVarType"/>)
    /// → обычная <c>NamedType("ТаблицаЗначений")</c> (динамика, без диагностик:
    /// схема generic-параметра не выводится). Любой другой тип схемой быть не
    /// может: в 1С колонки таблицы значений — имена полей, а не произвольный
    /// тип. После диагностики возвращаем динамику, чтобы не плодить ошибки
    /// каскадом (несовместимость с динамикой не проверяется).
    /// </summary>
    private Type ResolveValueTableSchema(TypeRef schemaRef, Func<TypeRef, Type> resolve)
    {
        var resolved = resolve(schemaRef);
        if (resolved is RecordType record)
            return new ValueTableType(record);
        if (resolved is UnknownType or TypeVarType)
            return new NamedType("ТаблицаЗначений");

        // Дедуп: params резолвятся дважды (CollectModuleDeclarations + CheckFunction).
        TypeErrorOrWarnOnce(schemaRef.Span,
            $"Схема строки 'ТаблицаЗначений<...>' должна быть Record'ом, а не '{resolved}'.");
        return new NamedType("ТаблицаЗначений");
    }

    private FunctionType BuildMethodType(
        FuncDeclAst method,
        IReadOnlyDictionary<string, RecordType> recordMap)
    {
        var paramTypes = method.Params
            .Select(p => ResolveTypeRefWithRecords(p.Type, _moduleScope, null, recordMap))
            .ToArray();
        // P3-8: void-метод (`Процедура`) ничего не возвращает. Явно Undefined,
        // а не Unknown (как дал бы ResolveTypeRefWithRecords(null)): иначе
        // результат процедуры считался бы динамикой и легко присваивался куда угодно.
        var returnType = method.IsFunction
            ? ResolveTypeRefWithRecords(method.ReturnType, _moduleScope, null, recordMap)
            : Type.Undefined;
        return new FunctionType(paramTypes, returnType);
    }
}
