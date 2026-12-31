using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Metadata;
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

    // P2-10 (generic в теле функции): typeVars/bounds той функции, тело которой
    // анализируется сейчас. Нужны там, где ссылка на тип встречается в выражении,
    // а не в аннотации: `Новый Схема<T>(...)`, `Новый Массив<T>()` (TypeOfNew,
    // ResolveGenericNewType) — иначе `T` резолвится в «Неизвестный тип 'T'».
    private IReadOnlySet<string>? _currentTypeVars;
    private IReadOnlyDictionary<string, Type>? _currentTypeVarBounds;

    // R1: span'ы идентификаторов в позиции `c.Target`, которые семантика
    // разрешила как ЗНАЧЕНИЕ функционального типа (параметр/локальная/поле),
    // а не как имя функции модуля/платформы. По ним lowering (`RewriteHoFBodies`)
    // отличает `Ф(5)` (→ __typedbsl_invoke) от обычного вызова функции.
    private readonly HashSet<SourceSpan> _functionalCallTargets = new();

    /// <summary>
    /// R1: идентификатор в позиции цели вызова — значение функционального типа
    /// (`Ф(5)`, где `Ф` — параметр/переменная), а не имя функции.
    /// </summary>
    public bool IsFunctionalCallTarget(SourceSpan span) => _functionalCallTargets.Contains(span);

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

    // P5-40: контекст выполнения того кода, который анализируется сейчас —
    // директива метода (`&НаКлиенте`/`&НаСервере`…) или контекст модуля по
    // умолчанию. Нужен, чтобы отличить серверный код от клиентского: вызов
    // клиентского общего модуля с сервера в 1С не собрать (см.
    // `CheckClientCommonCall`).
    private MethodContext _currentMethodContext = MethodContext.Server;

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
    /// P2-15h: правая часть объявления <c>Рекорд X = &lt;тип&gt;</c> — Record, из
    /// чьей схемы скопированы поля X (<c>Расширить&lt;Point, {Цвет: Строка}&gt;</c>
    /// либо другой Record). Нужна подсказке LSP: заголовок объявления печатается
    /// в исходной форме — <c>Рекорд X = &lt;тип&gt;</c>.
    /// </summary>
    public RecordType? GetRecordAliasSource(string recordName)
        => _recordAliasSources.TryGetValue(recordName, out var source) ? source : null;

    private readonly Dictionary<string, RecordType> _recordAliasSources =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// P-2, P3-12: алиасы типов модуля
    /// (<c>Псевдоним Схема = Zod_Объект | Zod_Массив;</c>,
    /// <c>Псевдоним X&lt;T&gt; = T | Неопределено;</c>).
    /// До первой итерации fixpoint'а — заглушки с телом <see cref="Type.Unknown"/>:
    /// Record, объявленный выше алиаса, может ссылаться на него в поле
    /// (<c>Рекорд Zod_Массив(Элемент: Схема)</c>), и «Неизвестный тип 'Схема'»
    /// на первой итерации был бы ложным. Дальше каждая итерация разворачивает
    /// тело алиаса на один уровень глубже (как и поля Record'ов).
    /// </summary>
    public IReadOnlyDictionary<string, TypeAlias> ModuleAliases => _moduleAliases;

    private readonly Dictionary<string, TypeAlias> _moduleAliases =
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

    /// <summary>
    /// Разрешён ли сейчас <c>Возврат &lt;значение&gt;;</c> (P4-24e). Обратное к
    /// <see cref="_isFunctionBody"/> не подходит: block-лямбда внутри процедуры
    /// возвращает значение, хотя тело процедуры — нет. Поэтому флаг отдельный:
    /// функции → true, процедуры → false, лямбды → true.
    /// </summary>
    private bool _returnValueAllowed;

    private Scope _moduleScope = new();

    private static readonly HashSet<string> StructPlatformMethods = new(StringComparer.OrdinalIgnoreCase)
    {
        "Вставить", "Удалить", "Свойство", "Получить", "Количество",
        "Ключи", "Значения", "Очистить",
    };

    // P-1/P-15: вид модуля (неявные объявления: `ЭтотОбъект` в модуле объекта),
    // имя объекта 1С для этого вида (ModuleInfo.ObjectName) и вид объекта
    // метаданных (ModuleInfo.MetadataObjectKind) — от него зависит тип `ЭтотОбъект`:
    // `ДокументОбъект.X`, `СправочникОбъект.X`, по умолчанию `ОбработкаОбъект.X`.
    private readonly ModuleKind _moduleKind;
    private readonly string? _objectModuleName;
    private readonly MetadataKind? _objectKind;

    /// <summary>
    /// Модуль — только объявления (<c>.d.tbsl</c>): тел у методов нет по
    /// определению, поэтому lint-правила про тела (нет <c>Возврат</c>,
    /// недостижимый код, code smells) не применяются — остаются правила уровня
    /// сигнатур (неиспользуемый generic-параметр, тип возврата, «Любое»).
    /// </summary>
    private readonly bool _declarationsOnly;

    public SemanticAnalyzer(
        bool strict = false,
        ProjectContext? projectContext = null,
        string? currentDispatcherModuleName = null,
        bool lint = false,
        ModuleKind moduleKind = ModuleKind.Server,
        string? objectModuleName = null,
        bool declarationsOnly = false,
        MetadataKind? objectKind = null)
    {
        _strict = strict;
        _projectContext = projectContext;
        _currentDispatcherModuleName = currentDispatcherModuleName;
        _lint = lint;
        _moduleKind = moduleKind;
        _objectModuleName = objectModuleName;
        _declarationsOnly = declarationsOnly;
        _objectKind = objectKind;
    }

    public IReadOnlyList<Diagnostic> Analyze(ModuleAst module)
    {
        _diagnostics.Clear();
        ClearCheckState();
        _currentModuleName = module.ModuleName;
        _isFunctionBody = false;
        _returnValueAllowed = false;
        _currentMethodContext = _moduleKind.DefaultContext();
        _moduleScope = new Scope();
        CollectModuleDeclarations(module);
        DeclareObjectModuleThis(module);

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
        // Правило 35 на аннотациях уровня модуля (переменные, поля Рекордов,
        // Псевдонимы, bound'ы generic-параметров) — только в lint-режиме.
        // Правила 39–40 (поле Record'а только пишется; `Расширить` без новых
        // полей) тоже смотрят на модуль целиком — там же.
        if (_lint)
        {
            CheckModuleTypeAnnotations(module);
            CheckRecordReliability(module);
        }
        ResetFlowHints();

        CheckBlock(module.TopLevelStatements, _moduleScope, Type.Undefined);
        SaveTableSnapshot(_moduleScope);
        FinalizeArrayElementHints();

        SortScopeList();
        return DedupDiagnostics(_diagnostics).ToArray();
    }

    /// <summary>
    /// P4-24a: тихий вывод типов возврата <c>Экспорт</c>-функций без явной
    /// аннотации — шаг межмодульного fixpoint'а
    /// (<see cref="ProjectSymbolTable.InferReturnTypes(ProjectContext)"/>).
    ///
    /// Модуль разбирается целиком, как в <see cref="Analyze"/> (Records,
    /// объявления, fixpoint <see cref="InferReturnTypes(ModuleAst)"/>), но наружу
    /// отдаётся только карта «имя функции → выведенный тип»: диагностики
    /// отбрасываются, накопленное состояние сбрасывается — основной проход
    /// модуля увидит всё заново, уже с уточнёнными типами чужих модулей.
    /// Функции без единого <c>Возврат X</c> в карту не попадают (их тип остаётся
    /// <see cref="Type.Unknown"/>).
    /// </summary>
    public IReadOnlyDictionary<string, Type> InferExportedReturnTypes(ModuleAst module)
    {
        _diagnostics.Clear();
        ClearCheckState();
        _currentModuleName = module.ModuleName;
        _isFunctionBody = false;
        _returnValueAllowed = false;
        _currentMethodContext = _moduleKind.DefaultContext();
        _moduleScope = new Scope();
        CollectModuleDeclarations(module);
        DeclareObjectModuleThis(module);

        InferReturnTypes(module);

        var inferred = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in module.Declarations)
        {
            if (!f.IsFunction || !f.IsExport || f.ReturnType is not null) continue;
            if (_moduleScope.Lookup(f.Name)?.Type is FunctionType { Return: var returnType }
                && returnType is not UnknownType)
                inferred[f.Name] = returnType;
        }

        _diagnostics.Clear();
        _inferredReturnTypes = null;
        ResetFlowHints();
        ClearCheckState();
        return inferred;
    }

    /// <summary>
    /// P4-13: один и тот же текст на одной и той же позиции — одна диагностика.
    /// Обход выражений (проверка присваивания, HoF-аргументы, narrowing) может
    /// дойти до одного узла дважды; раньше это давало дубли в списке. Код
    /// правила входит в ключ: разные lint-правила с общим текстом не схлопываются.
    /// </summary>
    private static List<Diagnostic> DedupDiagnostics(List<Diagnostic> diagnostics)
    {
        if (diagnostics.Count < 2) return diagnostics;
        var seen = new HashSet<(SourceSpan, string, DiagnosticSeverity, string?)>();
        var result = new List<Diagnostic>(diagnostics.Count);
        foreach (var d in diagnostics)
            if (seen.Add((d.Span, d.Message, d.Severity, d.Code)))
                result.Add(d);
        return result;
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
        _functionalCallTargets.Clear();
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

    /// <summary>
    /// P-1/P-15: в модуле объекта 1С доступна неявная переменная <c>ЭтотОбъект</c>
    /// с типом <c>&lt;Вид&gt;Объект.&lt;Имя&gt;</c> (<c>ОбработкаОбъект.X</c>,
    /// <c>ДокументОбъект.X</c>, <c>СправочникОбъект.X</c> — вид из
    /// <c>config-path</c>, см. <c>ModuleInfo.MetadataObjectKind</c>). Объявляется
    /// до fixpoint'а вывода типов возврата — иначе <c>Возврат ЭтотОбъект</c> и
    /// <c>ЭтотОбъект.Метаданные()</c> в экспортных функциях без аннотации дали бы
    /// Unknown. Пользовательские реквизиты и методы модуля — через
    /// <c>HasUnknownFields</c> специализированного типа: без ложных диагностик.
    ///
    /// В модуле менеджера (<see cref="ModuleKind.ManagerModule"/>) неявной
    /// переменной нет: в 1С модуль менеджера <c>ЭтотОбъект</c> не объявляет.
    /// </summary>
    private void DeclareObjectModuleThis(ModuleAst module)
    {
        if (_moduleKind != ModuleKind.ObjectModule) return;

        var objectName = string.IsNullOrEmpty(_objectModuleName)
            ? module.ModuleName
            : _objectModuleName;
        if (string.IsNullOrEmpty(objectName)) return;

        var kind = _objectKind ?? MetadataKind.ByKind("DataProcessor")!;
        var resolved = PlatformTypeFactory.ResolveObjectType(kind, objectName);
        // Обогащение — как при доступе к членам (`TypeOf`): иначе у переменной
        // «сырой» тип без реквизитов из метаданных и без методов модуля объекта,
        // и `ЭтотОбъект.Метод(` не получает signature help/дополнения.
        var thisType = resolved is null ? Type.Unknown : EnrichWithMetadata(resolved);
        _moduleScope.TryDeclare("ЭтотОбъект", thisType, SymbolKind.Variable);
    }

    private void CollectModuleDeclarations(ModuleAst module)
    {
        // ─── Records ───

        _moduleRecords.Clear();
        _moduleAliases.Clear();
        _recordAliasSources.Clear();
        var recordMap = _moduleRecords;

        // P2-10: typeVars/bounds generic-Record'ов — считаем один раз до fixpoint'а
        // (поля и методы схемы резолвятся с T как TypeVarType).
        var recordGenerics = new Dictionary<string, (IReadOnlySet<string>? Vars,
            IReadOnlyDictionary<string, Type>? Bounds)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in module.RecordsOrEmpty)
        {
            if (r.IsAlias || r.GenericParamsOrEmpty.Count == 0) continue;
            recordGenerics[r.Name] = (
                new HashSet<string>(r.GenericParamsOrEmpty, StringComparer.Ordinal),
                ResolveGenericBounds(r.GenericParamBoundsOrEmpty));
        }

        // Фаза A (P1-3b, P-3): регистрация «заготовок» всех Record'ов до резолва
        // полей. Без этого тип поля, ссылающийся на сам Record (или на соседний),
        // не виден (`Record Node(Next: Node | Неопределено)` → «Неизвестный тип 'Node'`).
        //
        // Заготовка создаётся один раз, а итерации fixpoint'а дозаполняют её
        // на месте (FillFieldsInPlace/FillMethodsInPlace): так поле ссылается на
        // тот же экземпляр Record'а, и взаимная рекурсия разворачивается целиком,
        // а не на глубину числа итераций (P-3). Производные Record'ы
        // (`Рекорд X = <тип>`) тоже получают заготовку — поля им наполняет фаза C.1.
        foreach (var r in module.RecordsOrEmpty)
        {
            recordGenerics.TryGetValue(r.Name, out var gen);
            recordMap[r.Name] = RecordType.CreateSkeleton(
                RecordTypeName(r), r.GenericParams, gen.Bounds,
                r.IsAlias ? 0 : CountOptionalRecordFields(r.Fields));
        }

        // Фаза A′ (P-2, P3-12): union-алиасы типов (`Псевдоним Схема = A | B;`)
        // и generic-алиасы (`Псевдоним X<T> = T | Неопределено;`).
        // Заглушка Unknown регистрируется сразу — см. <see cref="_moduleAliases"/>.
        var aliasList = new List<AliasDeclAst>();
        var recordNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in module.RecordsOrEmpty)
            recordNames.Add(r.Name);

        // P3-12: generic-параметры алиасов — как у generic-Record'ов: тело
        // резолвится с T как TypeVarType (шаблон), а аргументы ссылки
        // (`X<Строка>`) подставляются в шаблон при резолве ссылки.
        var aliasGenerics = new Dictionary<string, (IReadOnlySet<string>? Vars,
            IReadOnlyDictionary<string, Type>? Bounds)>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in module.AliasesOrEmpty)
        {
            if (a.GenericParamsOrEmpty.Count == 0) continue;
            aliasGenerics[a.Name] = (
                new HashSet<string>(a.GenericParamsOrEmpty, StringComparer.Ordinal),
                ResolveGenericBounds(a.GenericParamBoundsOrEmpty));
        }

        foreach (var a in module.AliasesOrEmpty)
        {
            // «Псевдоним» — мягкое ключевое слово: в лексере это IDENTIFIER,
            // поэтому текст первого слова проверяется здесь (см. AstBuilder).
            if (!a.HasAliasKeyword)
            {
                Error(a.Span,
                    "Ожидается ключевое слово 'Псевдоним' перед именем алиаса типа " +
                    "(например: Псевдоним Схема = A | B;).", DiagnosticCodes.InvalidDeclaration);
                continue;
            }
            if (recordNames.Contains(a.Name))
            {
                Error(a.Span, $"Имя типа '{a.Name}' уже занято Record'ом.", DiagnosticCodes.DuplicateName);
                continue;
            }
            // P-6: `ЭтотТип` — зарезервированное имя Self-типа Record'а.
            if (SelfType.IsName(a.Name))
            {
                Error(a.Span,
                    $"Имя типа '{a.Name}' зарезервировано за Self-типом Record'а " +
                    "(ЭтотТип внутри объявления Record'а).", DiagnosticCodes.SelfTypeOutsideRecord);
                continue;
            }
            // P3-12: те же правила параметров типа, что и у generic-Record'а.
            var seenTypeParams = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tp in a.GenericParamsOrEmpty)
                if (!seenTypeParams.Add(tp))
                    Error(a.Span, $"Дублирующийся параметр типа '{tp}' в алиасе '{a.Name}'.", DiagnosticCodes.DuplicateName);

            aliasGenerics.TryGetValue(a.Name, out var aliasGen);
            if (!_moduleAliases.TryAdd(
                    a.Name, new TypeAlias(a.Name, Type.Unknown, a.GenericParams, aliasGen.Bounds)))
            {
                Error(a.Span, $"Дублирующийся тип '{a.Name}'.", DiagnosticCodes.DuplicateName);
                continue;
            }
            aliasList.Add(a);
        }

        // P-2: прямые циклы алиасов (`Псевдоним A = B; Псевдоним B = A;`) — ошибка.
        ReportAliasCycles(aliasList);

        // Фаза B: валидация полей и методов (один раз — без повторов на итерациях).
        var plans = new List<RecordPlan>();
        foreach (var r in module.RecordsOrEmpty)
        {
            // P-6: `ЭтотТип` зарезервирован за Self-типом Record'а.
            if (SelfType.IsName(r.Name))
            {
                Error(r.Span,
                    $"Имя Record'а '{r.Name}' зарезервировано за Self-типом " +
                    "(ЭтотТип внутри объявления Record'а).", DiagnosticCodes.SelfTypeOutsideRecord);
            }
            if (r.IsAlias) continue;
            var validFields = new List<ParamAst>();
            var seenFieldNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // P3-7: значение по умолчанию — только у хвостовых полей (конструктор
            // позиционный), и оно должно быть совместимо с типом поля.
            var seenDefault = false;
            foreach (var f in r.Fields)
            {
                if (f.Type is null)
                {
                    Error(f.Span,
                        $"Поле '{f.Name}' в Record '{r.Name}' должно иметь явный тип.", DiagnosticCodes.MissingFieldType);
                    continue;
                }
                if (f.DefaultValue is not null) seenDefault = true;
                else if (seenDefault)
                {
                    Error(f.Span,
                        $"Поле '{f.Name}' без значения по умолчанию не может идти после поля " +
                        "со значением по умолчанию: конструктор Record'а позиционный.", DiagnosticCodes.RecordFieldOrder);
                }
                if (!seenFieldNames.Add(f.Name))
                {
                    Error(f.Span, $"Дублирующееся поле '{f.Name}' в Record '{r.Name}'.", DiagnosticCodes.DuplicateName);
                    continue;
                }
                validFields.Add(f);
            }

            var validMethods = new List<FuncDeclAst>();
            if (r.Methods is not null)
            {
                var methodNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in r.Methods)
                {
                    if (seenFieldNames.Contains(m.Name))
                    {
                        Error(m.Span,
                            $"Record '{r.Name}': имя '{m.Name}' занято и полем, и методом.", DiagnosticCodes.DuplicateName);
                        continue;
                    }
                    if (!methodNames.Add(m.Name))
                    {
                        Error(m.Span,
                            $"Дублирующийся метод '{m.Name}' в Record '{r.Name}'.", DiagnosticCodes.DuplicateName);
                        continue;
                    }
                    validMethods.Add(m);
                }
            }

            // P2-10: методы generic-Record'а поддержаны — helper метода
            // становится обобщённой функцией от параметров типа Record'а и
            // метода (см. RecordMethodGenerics). Нельзя только одно: называть
            // параметр типа метода так же, как параметр типа Record'а.
            if (r.GenericParamsOrEmpty.Count > 0)
            {
                foreach (var m in validMethods)
                    if (RecordMethodGenerics.HasCollision(r, m))
                        Error(m.Span, RecordMethodGenerics.CollisionMessage(r, m), DiagnosticCodes.DuplicateName);
            }

            // P2-10: параметры типа Record'а — без дубликатов имён.
            var seenTypeParams = new HashSet<string>(StringComparer.Ordinal);
            foreach (var tp in r.GenericParamsOrEmpty)
                if (!seenTypeParams.Add(tp))
                    Error(r.Span, $"Дублирующийся параметр типа '{tp}' в Record '{r.Name}'.", DiagnosticCodes.DuplicateName);

            plans.Add(new RecordPlan(r, validFields, validMethods,
                CountOptionalRecordFields(r.Fields), r.Methods is not null));
        }

        // Методы алиасов (P2-15h): валидируем дубликаты здесь, а поля появятся
        // только после резолва RHS в фазе C.1 (`Рекорд X = Расширить<...>`).
        var aliasPlans = new Dictionary<string, RecordPlan>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in module.RecordsOrEmpty)
        {
            if (!r.IsAlias) continue;
            var validMethods = new List<FuncDeclAst>();
            if (r.Methods is not null)
            {
                var methodNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var m in r.Methods)
                {
                    if (!methodNames.Add(m.Name))
                    {
                        Error(m.Span,
                            $"Дублирующийся метод '{m.Name}' в Record '{r.Name}'.", DiagnosticCodes.DuplicateName);
                        continue;
                    }
                    validMethods.Add(m);
                }
            }
            aliasPlans[r.Name] = new RecordPlan(r, Array.Empty<ParamAst>(), validMethods,
                0, r.Methods is not null);
        }

        // Фаза C: fixpoint типов полей, методов и алиасов (P1-3b, P1-3, P-3).
        //
        // Взаимная рекурсия (`A.Б: B`, `B.А: A`, `A.M(): A`, алиас ← Record,
        // union-алиас ← Record'ы) разрешается итерациями: за одну итерацию
        // разворачивается один уровень ссылок. Схемы-заготовки при этом
        // дозаполняются НА МЕСТЕ (P-3), поэтому после сходимости поле указывает
        // на тот же экземпляр Record'а, и глубина цепочки `X.Б.А.Б.А…` не
        // ограничена числом итераций. Итераций — «объявлений + 2»: этого хватает
        // для сходимости (union-алиасы по-прежнему разворачиваются по итерациям).
        var maxIterations = module.RecordsOrEmpty.Count + module.AliasesOrEmpty.Count + 2;

        for (var iter = 0; iter < maxIterations; iter++)
        {
            foreach (var plan in plans)
            {
                var r = plan.Record;
                recordGenerics.TryGetValue(r.Name, out var gen);
                var fields = new List<RecordField>(plan.Fields.Count);
                foreach (var f in plan.Fields)
                {
                    var t = ResolveTypeRefWithRecords(f.Type, _moduleScope, gen.Vars, recordMap, gen.Bounds);
                    // Дефолт проверяем один раз — на первой итерации (дедуп по span
                    // в CheckRecordFieldDefaultValue страхует от повторов).
                    if (iter == 0) CheckRecordFieldDefaultValue(f, t);
                    fields.Add(new RecordField(f.Name, t));
                }

                Dictionary<string, FunctionType>? methods = null;
                Dictionary<string, IReadOnlyList<string>>? methodParamNames = null;
                if (plan.HasMethods)
                {
                    methods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);
                    methodParamNames = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
                    foreach (var m in plan.Methods)
                    {
                        methods[m.Name] = BuildMethodType(m, recordMap, gen.Vars, gen.Bounds);
                        methodParamNames[m.Name] = m.Params.Select(p => p.Name).ToArray();
                    }
                }

                // P-3: схема-заготовка (фаза A) дозаполняется на месте — identity
                // RecordType не меняется между итерациями.
                recordMap[r.Name].FillFieldsInPlace(fields);
                recordMap[r.Name].FillMethodsInPlace(methods, methodParamNames);
            }

            // Фаза C.1 (P2-15h): именованные производные Record'ы — `Рекорд X = <тип>`.
            // Поля берутся из выражения типа (`Расширить<...>`, `ТолькоПоля<...>`,
            // `БезПолей<...>`, другой Record), а сам X — новый номинальный тип с
            // именем `Модуль.X`, поэтому `Новый X(...)`, `ТаблицаЗначений<X>` и
            // `ЭтоТипЗнч(v, X)` работают как у обычного Record'а.
            // Входит в общий fixpoint: базовый Record может быть объявлен ниже по
            // тексту и/или сам быть алиасом (`X` через `Y`).
            foreach (var r in module.RecordsOrEmpty)
            {
                if (!r.IsAlias) continue;
                var plan = aliasPlans[r.Name];
                var before = _diagnostics.Count;
                var rhs = ResolveTypeRefWithRecords(r.AliasType!, _moduleScope, null, recordMap);
                if (rhs is RecordType source)
                {
                    // Запоминаем источник схемы — для заголовка объявления в LSP
                    // (`Рекорд X = Расширить<Point, {Цвет: Строка}>`).
                    _recordAliasSources[r.Name] = source;
                    // Методы алиаса — как у обычного Record'а (валидированы в фазе B).
                    Dictionary<string, FunctionType>? sourceMethods = null;
                    Dictionary<string, IReadOnlyList<string>>? sourceMethodParamNames = null;
                    if (plan.HasMethods)
                    {
                        sourceMethods = new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase);
                        sourceMethodParamNames = new Dictionary<string, IReadOnlyList<string>>(StringComparer.OrdinalIgnoreCase);
                        foreach (var m in plan.Methods)
                        {
                            if (source.Fields.Any(f =>
                                    f.Name.Equals(m.Name, StringComparison.OrdinalIgnoreCase)))
                            {
                                TypeErrorOrWarnOnce(m.Span,
                                    $"Record '{r.Name}': имя '{m.Name}' занято и полем, и методом.", DiagnosticCodes.DuplicateName);
                                continue;
                            }
                            sourceMethods[m.Name] = BuildMethodType(m, recordMap);
                            sourceMethodParamNames[m.Name] = m.Params.Select(p => p.Name).ToArray();
                        }
                    }
                    // P-3: заготовка производного Record'а дозаполняется на месте
                    // (identity сохраняется, как и у обычных Record'ов).
                    recordMap[r.Name].FillFieldsInPlace(source.Fields);
                    recordMap[r.Name].FillMethodsInPlace(sourceMethods, sourceMethodParamNames);
                    continue;
                }
                // Если `DerivedRecords.Resolve` уже отчитался (конфликт полей,
                // не-структура во втором аргументе и т.п.), вторую диагностику про
                // «должна быть Record'ом» не добавляем — она про следствие, а не
                // про причину. Для «Любое»/generic-параметра диагноза нет — тогда
                // именно здесь. Проверяем только на первой итерации: дальше RHS
                // может достроиться (алиас или базовый Record объявлен ниже).
                if (iter == 0 && _diagnostics.Count == before)
                    TypeErrorOrWarnOnce(r.AliasType!.Span,
                        $"Правая часть объявления Record'а '{r.Name}' должна быть Record'ом, а не '{rhs}'.", DiagnosticCodes.NotARecord);
                recordMap[r.Name].FillFieldsInPlace(Array.Empty<RecordField>());
                recordMap[r.Name].FillMethodsInPlace(null, null);
            }

            // Фаза C.2 (P-2, P3-12): тела union-алиасов. Входят в тот же fixpoint:
            // RHS может ссылаться на Record'ы (в том числе на те, что сами
            // ссылаются на этот алиас полем), и каждая итерация разворачивает
            // алиас на уровень глубже. Generic-алиас резолвится с его параметрами
            // как TypeVarType — шаблон, в который подставляются аргументы ссылки.
            foreach (var a in aliasList)
            {
                aliasGenerics.TryGetValue(a.Name, out var gen);
                _moduleAliases[a.Name] = new TypeAlias(
                    a.Name,
                    ResolveTypeRefWithRecords(a.Type, _moduleScope, gen.Vars, recordMap, gen.Bounds),
                    a.GenericParams,
                    gen.Bounds);
            }
        }

        // Фаза C: регистрация record'ов в type-namespace (P1-6)
        foreach (var r in module.RecordsOrEmpty)
        {
            if (!_moduleScope.TryDeclareType(r.Name, recordMap[r.Name]))
                Error(r.Span, $"Дублирующийся Record '{r.Name}'.", DiagnosticCodes.DuplicateName);
        }

        // P-2: алиасы — в то же пространство имён типов (`ТаблицаЗначений<Схема>`,
        // `ЭтоТипЗнч(X, Схема)` в позиции значения через LookupType).
        foreach (var a in aliasList)
        {
            // В type-namespace — тело с именем алиаса (<see cref="TypeAlias.Named"/>):
            // диагностики по значению такого типа печатают `Статус`, а не `A | B`.
            if (!_moduleScope.TryDeclareType(a.Name, _moduleAliases[a.Name].Named(_moduleAliases[a.Name].Body)))
                Error(a.Span, $"Дублирующийся тип '{a.Name}'.", DiagnosticCodes.DuplicateName);
        }

        // ─── Module variables ───
        foreach (var v in module.Variables)
        {
            var t = ResolveTypeRef(v.Type, _moduleScope);
            if (!_moduleScope.TryDeclare(v.Name, t, SymbolKind.Variable))
                Error(v.Span, $"Дублирующаяся переменная модуля '{v.Name}'.", DiagnosticCodes.DuplicateName);
        }

        // ─── Functions ───
        foreach (var f in module.Declarations)
        {
            if (ReservedFunctionNames.Contains(f.Name))
            {
                Error(f.Span, $"Имя метода '{f.Name}' зарезервировано компилятором.", DiagnosticCodes.ReservedName);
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
                        : $"Дублирующийся метод '{f.Name}'.", DiagnosticCodes.DuplicateName);
        }
    }

    /// <summary>
    /// P-2: обнаружение прямых циклов среди union-алиасов модуля.
    ///
    /// Ребро графа — ссылка на алиас в «верхней» позиции RHS: само имя
    /// (<c>Псевдоним A = B;</c>), альтернатива union'а или имя с аргументами типа
    /// (<c>Псевдоним X&lt;T&gt; = X&lt;T&gt;</c> — тоже цикл). Ссылки внутри
    /// аргументов контейнеров (<c>Массив&lt;JSON&gt;</c>,
    /// <c>Соответствие&lt;Строка, JSON&gt;</c>) рёбрами НЕ считаются:
    /// <c>Псевдоним JSON = Число | Массив&lt;JSON&gt;</c> — законная рекурсия
    /// (как `type Json = number | Json[]` в TS), её разворачивает fixpoint.
    /// </summary>
    private void ReportAliasCycles(IReadOnlyList<AliasDeclAst> aliases)
    {
        if (aliases.Count == 0) return;

        var byName = new Dictionary<string, AliasDeclAst>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in aliases) byName[a.Name] = a;

        // 1 — в текущем стеке обхода, 2 — обход завершён.
        var state = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var a in aliases) Visit(a);

        void Visit(AliasDeclAst a)
        {
            if (state.TryGetValue(a.Name, out var st))
            {
                if (st == 1 && reported.Add(a.Name))
                    Error(a.Span,
                        $"Циклический алиас типа '{a.Name}': правая часть ссылается сама на себя.", DiagnosticCodes.CyclicAlias);
                return;
            }
            state[a.Name] = 1;
            foreach (var next in DirectAliasRefs(a.Type))
                if (byName.TryGetValue(next, out var target))
                    Visit(target);
            state[a.Name] = 2;
        }

        static IEnumerable<string> DirectAliasRefs(TypeRef? tref) => tref switch
        {
            // P3-12: и ссылка без аргументов, и `X<T>` — ребро: тело шаблона
            // ссылается само на себя, разворачивать его некуда.
            NamedTypeRef n => new[] { n.Name.ToString() },
            UnionTypeRef u => u.Alternatives.SelectMany(DirectAliasRefs),
            _ => Array.Empty<string>(),
        };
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
        var wasReturnValueAllowed = _returnValueAllowed;
        var wasTypeVars = _currentTypeVars;
        var wasTypeVarBounds = _currentTypeVarBounds;
        var wasMethodContext = _currentMethodContext;
        _isFunctionBody = f.IsFunction;
        _returnValueAllowed = f.IsFunction;
        _currentTypeVars = typeVars.Count > 0 ? typeVars : null;
        _currentTypeVarBounds = typeVarBounds;
        // P5-40: контекст выполнения — директива метода (`&НаКлиенте` в модуле
        // формы делает клиентский код, а `&НаСервере` — серверный). У методов
        // без директивы `f.Context` = Unknown (до ResolveModuleContextPass
        // такого не бывает, но на всякий случай — контекст модуля).
        _currentMethodContext = f.Context is MethodContext.Unknown
            ? _moduleKind.DefaultContext()
            : f.Context;
        CheckBlock(f.Body, scope, returnType);
        _isFunctionBody = wasFunctionBody;
        _returnValueAllowed = wasReturnValueAllowed;
        _currentTypeVars = wasTypeVars;
        _currentTypeVarBounds = wasTypeVarBounds;
        _currentMethodContext = wasMethodContext;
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
    /// Имя Record'а в системе типов: <c>Модуль.X</c> в многомодульном проекте,
    /// иначе — просто <c>X</c>.
    /// </summary>
    private string RecordTypeName(RecordDeclAst r)
        => string.IsNullOrEmpty(_currentModuleName) ? r.Name : $"{_currentModuleName}.{r.Name}";

    /// <summary>
    /// P1-3b: план сборки Record'а — прошедшие валидацию поля и методы плюс
    /// число хвостовых полей со значением по умолчанию. Строится один раз,
    /// чтобы fixpoint типов не повторял диагностики.
    /// </summary>
    private readonly record struct RecordPlan(
        RecordDeclAst Record,
        IReadOnlyList<ParamAst> Fields,
        IReadOnlyList<FuncDeclAst> Methods,
        int OptionalCount,
        bool HasMethods);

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
            TypeErrorOrWarn(dv.Span, msg, DiagnosticCodes.DefaultValueMismatch);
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
            TypeErrorOrWarn(dv.Span, msg, DiagnosticCodes.DefaultValueMismatch);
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
                Error(v.Span, $"Дублирующаяся локальная переменная '{v.Name}'.", DiagnosticCodes.DuplicateName);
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
                        $"Имя переменной '{vd.Decl.Name}' совпадает с именем функции модуля.", DiagnosticCodes.DuplicateName);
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
                            "требует итерируемый тип (Массив, Соответствие, Структура и т.п.)", DiagnosticCodes.NotIterable);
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
                $"Нельзя присвоить '{valueType}' в '{declared}'.", DiagnosticCodes.TypeMismatch);
        // P4-25: одноимённая функция модуля не мешает объявить переменную
        // (в позиции переменной метод не участвует, см. LookupVariable).
        if (LookupVariable(scope, let.Name) is null
            && !scope.TryDeclare(let.Name, declared, SymbolKind.Variable))
            Error(let.Span,
                $"Имя переменной '{let.Name}' совпадает с именем функции модуля.", DiagnosticCodes.DuplicateName);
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

        // R3: присваивание в переменную с типом-кортежем — литерал проверяется
        // поэлементно (как в аннотации `К: Кортеж<Число, Строка> = [1, "а"]`,
        // которую LetDesugar разворачивает в `Перем К: …; К = […];`).
        // R7: то же для `Массив<"a" | "b">` — литералы элементов не расширяются.
        var targetDeclaredType = a.Target is IdentifierExprAst targetVar
            ? (LookupDeclaredVariable(scope, targetVar.Name)
                ?? LookupVariable(scope, targetVar.Name))?.Type
            : null;
        var valueType = TypeOf(a.Value, scope,
            targetDeclaredType is TupleType or ArrayType ? targetDeclaredType : null);
        // P4-25: цель присваивания — ПЕРЕМЕННАЯ; символ-функция модуля в этой
        // роли не участвует (`Р = Р(...)`: слева новая локальная переменная,
        // справа — вызов одноимённой функции).
        var targetSymbol = a.Target is IdentifierExprAst idTarget
            ? LookupVariable(scope, idTarget.Name) : null;

        if (a.Target is IdentifierExprAst id && targetSymbol is null)
        {
            // R7: `А = "pickup"` — переменная получает базу (Строка), а не
            // литеральный тип: иначе следующее `А = "другое"` не прошло бы.
            // Литеральный тип у переменной — только через аннотацию.
            var declaredValue = LiteralType.Widen(valueType);
            // Одноимённая функция модуля не мешает объявить локальную переменную:
            // она её затеняет. А на верхнем уровне модуля затенять нечем —
            // переменная модуля и метод делят одно пространство имён.
            if (!scope.TryDeclare(id.Name, declaredValue, SymbolKind.Variable))
            {
                Error(id.Span,
                    $"Имя переменной '{id.Name}' совпадает с именем функции модуля.", DiagnosticCodes.DuplicateName);
                return null;
            }
            _typeTable[id.Span] = declaredValue;  // hover на `Запрос` в `Запрос = Новый Запрос`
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
            if (_strict) Error(a.Value.Span, message, DiagnosticCodes.TypeMismatch);
            else Warn(a.Value.Span, message + NonStrictSuffix, DiagnosticCodes.TypeMismatch);
        }

        // P2-1i: присваивание сужает переменную для последующих операторов
        // (`X = Новый Массив` → дальше X: Массив). Unknown не сужаем — иначе
        // потеряли бы объявленный тип и проверки ниже стали бы permissive.
        if (a.Target is not IdentifierExprAst assignedName || valueType is UnknownType)
            return null;
        // R7: сужение по присваиванию сохраняет литерал, только если переменная
        // объявлена литеральным типом (`Вид: "pickup" | "delivery"`); для обычной
        // Строки `Вид = "pickup"` сужает до Строки (как в TS).
        var narrowedValue = LiteralType.IsLiteralish(targetType)
            ? valueType
            : LiteralType.Widen(valueType);
        if (scope.Lookup(assignedName.Name)?.Type is { } current && SameType(current, narrowedValue))
            return null;
        return new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase)
        {
            [assignedName.Name] = narrowedValue,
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
                        $"типа '{columnType}'", DiagnosticCodes.TypeMismatch);
                return;
            }

            // Колонки таблицы известны полностью, а такой колонки нет: в 1С это
            // ошибка времени выполнения («Поле объекта не обнаружено»).
            if (_tableColumnsClosed.Contains(rowTable))
            {
                var colMsg = $"Таблица значений '{rowTable}' не имеет колонки '{target.Member}'.";
                if (_strict) Error(target.Span, colMsg, DiagnosticCodes.UnknownMember);
                else Warn(target.Span, colMsg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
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
                        $"типа '{field.Type}'", DiagnosticCodes.TypeMismatch);
                return;
            }

            var msg = $"Record '{rt.Name}' не имеет поля '{target.Member}'.";
            if (_strict) Error(target.Span, msg, DiagnosticCodes.UnknownMember);
            else Warn(target.Span, msg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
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
                        $"типа '{field.Type}'", DiagnosticCodes.TypeMismatch);
                return;
            }

            if (pt.HasUnknownFields) return;   // пользовательский реквизит

            var msg = $"Платформенный тип '{pt.Name}' не имеет поля '{target.Member}'.";
            if (_strict) Error(target.Span, msg, DiagnosticCodes.UnknownMember);
            else Warn(target.Span, msg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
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
                    $"типа '{fieldType}'", DiagnosticCodes.TypeMismatch);
            return;
        }

        if (st.HasUnknownFields) return;

        var structMsg = $"Структура не имеет поля '{target.Member}'. " +
                        "Для добавления полей объявите переменную как 'Перем X: Структура'.";
        if (_strict) Error(target.Span, structMsg, DiagnosticCodes.UnknownMember);
        else Warn(target.Span, structMsg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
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
                "'Возврат Неопределено;') или объявите метод 'Процедурой'.", DiagnosticCodes.ReturnWithoutValue);
            return;
        }
        var value = r.Value;
        if (value is null) return;   // `Возврат;` в процедуре — без выражения

        // P4-24e: `Возврат <значение>;` в процедуре — тоже синтаксическая ошибка
        // 1С («Выражения в операторе Возврат допустимы только в функции»).
        // `_returnValueAllowed` (а не `_isFunctionBody`): block-лямбда внутри
        // процедуры возвращает значение, оставаясь вне `Функции`.
        if (returnType == Type.Undefined && !_returnValueAllowed)
        {
            Error(r.Span,
                "'Возврат' со значением недопустим в процедуре — в 1С это " +
                "синтаксическая ошибка. Уберите значение из 'Возврат' или " +
                "объявите метод 'Функцией'.", DiagnosticCodes.ReturnWithValue);
            TypeOf(value, scope);
            return;
        }
        if (returnType == Type.Undefined)
        {
            TypeOf(value, scope);
            return;
        }
        var actual = TypeOf(value, scope, returnType);
        if (_inferredReturnTypes is not null)
            _inferredReturnTypes.Add(actual);
        // R4: `Возврат` из функции с объявленным именованным типом — точка утверждения:
        // значение базы (или именованного типа с тем же тегом) допустимо. Другого
        // способа назвать значение в языке нет (ас-выражений и typeof в позиции типа нет).
        if (!IsCompatible(returnType, actual)
            && !(returnType is NamedTagType brandRet && IsCompatible(brandRet.Base, actual)))
            TypeErrorOrWarn(value.Span,
                $"Тип возвращаемого значения '{actual}' несовместим с объявленным '{returnType}'.",
                // P5-46: `T | Неопределено` там, где объявлен `T` — быстрый фикс
                // «проверить на Неопределено перед Возврат».
                DiagnosticCodes.TypeMismatch, NullableReturnFix(returnType, actual));
    }

    /// <summary>
    /// P5-46: данные правки «проверить на <c>Неопределено</c>» — когда
    /// фактический тип возврата это <c>T | Неопределено</c>, а объявленный — <c>T</c>
    /// (после снятия <c>Неопределено</c> совместим). Иначе правки нет.
    /// </summary>
    private static DiagnosticFix? NullableReturnFix(Type declared, Type actual)
    {
        if (actual is not UnionType union) return null;
        if (!union.Alternatives.Any(a => a is PrimitiveType { Kind: PrimitiveKind.Undefined }))
            return null;

        var rest = union.Alternatives
            .Where(a => a is not PrimitiveType { Kind: PrimitiveKind.Undefined })
            .ToList();
        if (rest.Count == 0) return null;

        return IsCompatible(declared, UnionType.Normalize(rest))
            ? new DiagnosticFix(DiagnosticFixKinds.ReturnNullable, Array.Empty<string>())
            : null;
    }

    /// <summary>
    /// Резолвинг TypeRef с учётом текущего scope (records) и generic-параметров.
    ///
    /// P4-3: вся логика — в <see cref="TypeRefResolver"/> (общий конвейер с
    /// <c>ProjectSymbolTable</c>); здесь только колбэки: Records из scope (или
    /// из <paramref name="records"/> — если передан, он приоритетнее scope),
    /// кросс-модульные Records и метаданные проекта, диагностика
    /// (<see cref="TypeErrorOrWarnOnce"/>) и постобработка результата
    /// <see cref="TypeConversion"/> (обогащение реквизитами + проверка
    /// известности типа).
    /// </summary>
    private Type ResolveTypeRef(
        TypeRef? tref,
        Scope scope,
        IReadOnlySet<string>? typeVars = null,
        IReadOnlyDictionary<string, Type>? typeVarBounds = null,
        IReadOnlyDictionary<string, RecordType>? records = null)
        => new TypeRefResolver(
                lookupLocalRecord: name => records is not null && records.TryGetValue(name, out var rt)
                    ? rt
                    : scope.LookupType(name)?.Type as RecordType,
                lookupQualifiedRecord: ResolveQualifiedRecord,
                resolveDefinedType: ResolveDefinedType,
                report: TypeErrorOrWarnOnce,
                finalize: (t, resolved) => CheckResolvedType(t, EnrichWithMetadata(resolved)),
                lookupLocalAlias: ResolveLocalAlias,
                lookupQualifiedAlias: ResolveQualifiedAlias)
            .Resolve(tref, typeVars, typeVarBounds);

    /// <summary>
    /// P-2, P3-12: алиас типа этого модуля. <see cref="_moduleAliases"/> — единый
    /// источник и во время fixpoint'а (<c>Псевдоним Схема = A | B</c> виден полям
    /// Record'ов, объявленных выше), и после него (аннотации, поля, возвраты).
    /// </summary>
    private TypeAlias? ResolveLocalAlias(string name)
        => _moduleAliases.TryGetValue(name, out var alias) ? alias : null;

    /// <summary>P-2: кросс-модульный алиас по квалифицированному имени `Схемы.Zod_Схема`.</summary>
    private TypeAlias? ResolveQualifiedAlias(string qualifiedName)
    {
        if (_projectContext?.Symbols is null) return null;
        var dot = qualifiedName.IndexOf('.');
        if (dot <= 0) return null;
        return _projectContext.Symbols.ResolveAlias(
            qualifiedName[..dot], qualifiedName[(dot + 1)..]);
    }

    /// <summary>P1-5: кросс-модульный Record по квалифицированному имени `A.Point`.</summary>
    private RecordType? ResolveQualifiedRecord(string qualifiedName)
    {
        if (_projectContext?.Symbols is null) return null;
        var dot = qualifiedName.IndexOf('.');
        if (dot <= 0) return null;
        return _projectContext.Symbols.ResolveRecord(
            qualifiedName[..dot], qualifiedName[(dot + 1)..]);
    }

    /// <summary>P2-14: `ОпределяемыйТип.X` → union подтипов из метаданных.</summary>
    private Type? ResolveDefinedType(string name)
        => _projectContext?.Metadata?.ResolveDefinedType(name);

    /// <summary>
    /// P2-10: инстанс generic-Record'а — тонкая обёртка над
    /// <see cref="TypeRefResolver.InstantiateRecord"/> (нужна для
    /// <c>Новый Pair&lt;Число&gt;(…)</c>, где схема уже найдена).
    /// </summary>
    private Type ResolveRecordRef(RecordType rec, NamedTypeRef named, Func<TypeRef, Type> resolveArg)
        => TypeRefResolver.InstantiateRecord(rec, named, resolveArg, TypeErrorOrWarnOnce);

    /// <summary>
    /// Резолвит bounds generic-параметров функции в словарь имя → Type.
    /// Bound резолвится БЕЗ typeVars: в MVP bound не может ссылаться на другой
    /// typeVar (<c>&lt;T: U&gt;</c> — не поддерживается).
    ///
    /// Возвращает <c>null</c>, если bounds нет — чтобы не выделять пустой словарь.
    /// </summary>
    private Dictionary<string, Type>? ResolveGenericBounds(FuncDeclAst f)
        => ResolveGenericBounds(f.GenericParamBoundsOrEmpty);

    /// <summary>
    /// P2-10: bounds generic-параметров Record'а (<c>Рекорд Pair&lt;T: Число&gt;</c>).
    /// </summary>
    private Dictionary<string, Type>? ResolveGenericBounds(RecordDeclAst r)
        => ResolveGenericBounds(r.GenericParamBoundsOrEmpty);

    /// <summary>
    /// P3-12: bounds generic-параметров алиаса типа
    /// (<c>Псевдоним X&lt;T: Число&gt;</c>).
    /// </summary>
    private Dictionary<string, Type>? ResolveGenericBounds(AliasDeclAst a)
        => ResolveGenericBounds(a.GenericParamBoundsOrEmpty);

    private Dictionary<string, Type>? ResolveGenericBounds(IReadOnlyDictionary<string, TypeRef> bounds)
    {
        if (bounds.Count == 0) return null;
        var result = new Dictionary<string, Type>(StringComparer.Ordinal);
        foreach (var (name, boundRef) in bounds)
        {
            // Bound резолвится в _moduleScope без typeVars.
            // Например, <T: Число> → Type.Number; <T: Point> → RecordType(Point).
            result[name] = ResolveTypeRef(boundRef, _moduleScope, typeVars: null);
        }
        return result;
    }

    /// <summary>
    /// То же, но Records берутся из <paramref name="records"/> (схемы модульных
    /// Record'ов на фазе A — их ещё нет в scope). P4-3: отдельной копии резолвера
    /// больше нет — <paramref name="records"/> приоритетнее scope.
    /// </summary>
    private Type ResolveTypeRefWithRecords(
        TypeRef? tref,
        Scope scope,
        IReadOnlySet<string>? typeVars,
        IReadOnlyDictionary<string, RecordType> records,
        IReadOnlyDictionary<string, Type>? typeVarBounds = null)
        => ResolveTypeRef(tref, scope, typeVars, typeVarBounds, records);

    private FunctionType BuildMethodType(
        FuncDeclAst method,
        IReadOnlyDictionary<string, RecordType> recordMap,
        IReadOnlySet<string>? recordTypeVars = null,
        IReadOnlyDictionary<string, Type>? recordTypeVarBounds = null)
    {
        // P3-6: generic-методы Record'ов — как у модульных функций: typeVars
        // из <T, U> + bounds из <T: Число>. Сигнатура получает TypeVarType,
        // а вывод типов делает CheckFunctionCallArgs при вызове.
        // P2-10: к ним добавляются параметры типа самого Record'а (`Рекорд Pair<T>`
        // → метод видит T как TypeVarType).
        HashSet<string>? vars = null;
        if (method.GenericParamsOrEmpty.Count > 0 || recordTypeVars is { Count: > 0 })
        {
            vars = new HashSet<string>(StringComparer.Ordinal);
            if (recordTypeVars is not null) vars.UnionWith(recordTypeVars);
            vars.UnionWith(method.GenericParamsOrEmpty);
        }
        IReadOnlySet<string>? typeVars = vars;
        var typeVarBounds = ResolveGenericBounds(method);
        if (recordTypeVarBounds is { Count: > 0 })
        {
            typeVarBounds ??= new Dictionary<string, Type>(StringComparer.Ordinal);
            foreach (var (boundName, boundType) in recordTypeVarBounds)
                typeVarBounds.TryAdd(boundName, boundType);
        }

        var paramTypes = method.Params
            .Select(p => ResolveTypeRefWithRecords(p.Type, _moduleScope, typeVars, recordMap, typeVarBounds))
            .ToArray();
        // P3-8: void-метод (`Процедура`) ничего не возвращает. Явно Undefined,
        // а не Unknown (как дал бы ResolveTypeRefWithRecords(null)): иначе
        // результат процедуры считался бы динамикой и легко присваивался куда угодно.
        var returnType = method.IsFunction
            ? ResolveTypeRefWithRecords(method.ReturnType, _moduleScope, typeVars, recordMap, typeVarBounds)
            : Type.Undefined;
        return new FunctionType(paramTypes, returnType);
    }
}
