using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Lowering;
using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Metadata;

namespace TypedBsl.Compiler.Semantics.Query;

/// <summary>
/// Фасад для LSP: тип выражения в точке.
///
/// Прогоняет **мини-pipeline** (`LetDesugar` + `UfcsDesugar` + `MatchDesugar`)
/// перед семантикой — без desugar hover на 50% узлов даёт Unknown:
///   • LetStmtAst — Y не в LocalVars до LetDesugar
///   • UFCS X.M(args) — не развёрнут в M(X, args), intrinsics не сработают
///   • Match — не If-цепочка, pattern'ы не развёрнуты
///
/// Не прогоняет Defunctionalize/Materialize — они для codegen, не для типов.
///
/// Ограничение (P5-11): hover на type-аннотации (`Число` в `Y: Число`) — null,
/// после LetDesugar аннотация исчезает.
/// </summary>
public sealed partial class TypeInfoProvider
{
    private static readonly IAstPass[] QueryPipeline = new IAstPass[]
    {
        new LetDesugarPass(),
        new UfcsDesugarPass(),
        // P-6: Self-тип Record'а (`ЭтотТип`) → имя самого Record'а, иначе поля
        // и сигнатуры с ним в LSP не резолвятся (`RecordDesugarPass` сюда не
        // входит — он ещё и строит helper'ы методов).
        new SelfTypeSubstitutePass(),
        // MatchDesugarPass НЕ включаем: он превращает CaseExprAst в If-цепочку
        // ДО Analyze, и тогда TypeOfCase/CheckCaseExhaustive не вызываются —
        // exhaustive checking в LSP не работает. TypeOfCase сам обрабатывает
        // CaseExprAst (narrowing в ветках, exhaustive), desugar не нужен.
    };

    private readonly SemanticAnalyzer _analyzer;
    private readonly ModuleAst _module;
    private readonly Func<string, IReadOnlyCollection<string>?>? _knownPlatformNames;
    private readonly ProjectContext? _project;

    /// <summary>P-1: вид модуля — нужен для подсказок по событиям типа
    /// (<see cref="GetEventHandlerCompletions"/>).</summary>
    private readonly ModuleKind _moduleKind;

    /// <summary>
    /// P-15/P-16: вид объекта метаданных 1С (справочник, документ, ...) — из него
    /// берутся события для подсказок (<c>СправочникОбъект</c> → события объекта
    /// справочника, <c>СправочникМенеджер</c> → события менеджера).
    /// </summary>
    private readonly MetadataKind? _objectKind;

    /// <summary>
    /// Исходник модуля (тот, что в редакторе, с несохранёнными правками):
    /// нужен bsldoc — комментарий есть только в тексте, в AST его нет.
    /// </summary>
    private readonly string? _sourceText;

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <param name="knownPlatformNames">
    /// P2-11a: делегат «root name → известные имена» (Справочники → [...],
    /// Документы → [...]). Передаётся из LSP-слоя (KnownPlatformNames).
    /// <c>null</c> — без root completion (как сейчас).
    /// </param>
    /// <param name="lint">
    /// Включить lint-правила (<c>--lint</c> в CLI): 1–32 и 35 — правила
    /// <see cref="SemanticAnalyzer"/>, 33 (bsldoc) — <see cref="BsldocLint"/>.
    /// По умолчанию выключено: LSP считает основной анализ без линтера, а
    /// линтер запускает вторым заходом в фоне (см. <c>AnalysisCache</c>), чтобы
    /// ошибки синтаксиса и типов не ждали линтер.
    /// </param>
    /// <param name="sourceText">
    /// Исходник модуля. Нужен правилу 33 (bsldoc): комментарий над объявлением
    /// есть только в тексте, в AST его нет.
    /// </param>
    /// <param name="moduleKind">
    /// P-1: вид модуля из манифеста (модуль объекта обработки — неявный
    /// <c>ЭтотОбъект</c>). Без манифеста — <see cref="ModuleKind.Server"/>.
    /// </param>
    /// <param name="objectModuleName">
    /// P-1: имя объекта 1С для модуля объекта (<c>ModuleInfo.ObjectName</c>);
    /// <c>null</c> — имя берётся из <c>ModuleAst.ModuleName</c>.
    /// </param>
    /// <param name="objectKind">
    /// P-15/P-16: вид объекта метаданных 1С (<c>ModuleInfo.MetadataObjectKind</c>):
    /// им задаются тип <c>ЭтотОбъект</c> и список событий в подсказках.
    /// <c>null</c> — вид не известен (single-file-режим): у модуля объекта это
    /// обработка.
    /// </param>
    public TypeInfoProvider(
        ModuleAst module,
        bool strict = false,
        ProjectContext? project = null,
        string? dispatcherModuleName = null,
        Func<string, IReadOnlyCollection<string>?>? knownPlatformNames = null,
        bool lint = false,
        string? sourceText = null,
        ModuleKind moduleKind = ModuleKind.Server,
        string? objectModuleName = null,
        bool declarationsOnly = false,
        MetadataKind? objectKind = null)
    {
        _knownPlatformNames = knownPlatformNames;
        _project = project;
        _sourceText = sourceText;
        _moduleKind = moduleKind;
        _objectKind = objectKind;
        var passCtx = new PassContext(
            strict, moduleKind, sourceText: null, project, dispatcherModuleName);
        var diags = new List<Diagnostic>();
        // Правило 33 (bsldoc) проверяет исходный AST (до QueryPipeline) по
        // тексту модуля.
        if (lint && sourceText is not null)
            diags.AddRange(BsldocLint.Check(module, sourceText));
        var current = module;
        foreach (var pass in QueryPipeline)
        {
            var r = pass.Run(current, passCtx);
            diags.AddRange(r.Diagnostics);
            current = r.Module;
            if (diags.Any(d => d.Severity == DiagnosticSeverity.Error)) break;
        }
        _module = current;

        _analyzer = new SemanticAnalyzer(strict, project, dispatcherModuleName,
            lint: lint, moduleKind: moduleKind, objectModuleName: objectModuleName,
            declarationsOnly: declarationsOnly, objectKind: objectKind);
        diags.AddRange(_analyzer.Analyze(_module));
        Diagnostics = diags;
    }

    /// <summary>Тип выражения в (line, col) — 1-based line, 0-based col.
    /// <c>null</c> — позиция не в expression или тип не резолвится.</summary>
    public Type? GetTypeAtPosition(int line, int col)
    {
        // Читаем из таблицы типов (заполнена во время Analyze с правильным
        // expected-контекстом). Раньше вызывали TypeOf с null expected —
        // для лямбд давало (?) => ? вместо (Employee) => Boolean.
        var node = AstQuery.NodeAtPosition(_module, line, col)
                ?? AstQuery.NodeAtPosition(_module, line, col - 1);

        // Имя в объявлении Record'а (`Рекорд Данные(…)`, `Рекорд Алиас = …`):
        // само объявление — не выражение, в таблице типов его нет. Показываем
        // схему Record'а (как на переменной его типа).
        if (node is RecordDeclAst recordDecl
            && NameSpanContains(recordDecl.NameSpan, line, col)
            && _analyzer.ModuleRecords.TryGetValue(recordDecl.Name, out var recordType))
        {
            return recordType;
        }

        if (node is not null && _analyzer.TryGetType(node.Span) is { } nodeType)
            return nodeType;

        // Переменная цикла (Для Каждого X Из / Для X = A По B) — не AST-узел:
        // тип хранится по VariableSpan (P4-18).
        var loopVarSpan = AstQuery.LoopVariableSpanAtPosition(_module, line, col);
        return loopVarSpan is { } lvs ? _analyzer.TryGetType(lvs) : null;
    }

    /// <summary>Semantic tokens всего модуля (P5-5): имена типов vs переменных.</summary>
    public IReadOnlyList<SemanticTokenSpan> GetSemanticTokens()
        => SemanticTokens.Compute(_module, _analyzer);

    /// <summary>
    /// Текст типа для показа человеку (hover, detail completion): краткий, как в
    /// TS/C# — Record называется по имени, без разворота в поля
    /// (<see cref="TypeText.FormatShort"/>), union — перечислением имён
    /// альтернатив (длинный сворачивается в «… (+K)»). Record'ы <b>этого</b>
    /// модуля — без префикса модуля (<c>Данные</c>, а не <c>Модуль.Данные</c>):
    /// в исходнике их пишут без префикса. Чужие модули остаются
    /// квалифицированными.
    /// </summary>
    public string FormatType(Type t) => TypeText.FormatShort(t, _module.ModuleName);

    /// <summary>
    /// Заголовок объявления типа, если курсор на его имени — как quick info
    /// TS/C# на <c>interface Point</c> / <c>type Result = …</c>:
    /// <c>Рекорд Точка</c>, <c>Рекорд Полный = Расширить&lt;Point, {Цвет: Строка}&gt;</c>,
    /// <c>Псевдоним Результат = Успех | Ошибка | Ожидание</c>.
    ///
    /// Список полей Record'а здесь не печатается: подсказка на объявлении — это
    /// само объявление (как в TS/C#), а схема видна в completion после точки и в
    /// подсказке на значении этого типа. <c>null</c> — курсор не на имени
    /// Record'а или псевдонима.
    /// </summary>
    public string? GetTypeDeclarationHeaderAtPosition(int line, int col)
    {
        foreach (var record in _module.RecordsOrEmpty)
        {
            if (!NameSpanContains(record.NameSpan, line, col)) continue;
            return RecordDeclarationHeader(record);
        }

        foreach (var alias in _module.AliasesOrEmpty)
        {
            if (!NameSpanContains(alias.NameSpan, line, col)) continue;
            return AliasDeclarationHeader(alias);
        }

        return null;
    }

    /// <summary>
    /// Заголовок объявления типа, если курсор на <b>ссылке</b> на него — на имени
    /// типа в аннотации (<c>С: СостояниеСхемы</c>, <c>): Схема</c>, тип поля
    /// Record'а, альтернатива union'а, аргумент <c>Расширить&lt;Точка, …&gt;</c>).
    /// Quick info TS/C# на <c>interface</c>/<c>type</c>: <c>Рекорд СостояниеСхемы</c>,
    /// <c>Рекорд Пара&lt;T&gt;</c>, <c>Псевдоним Схема = A | B</c> — имя в позиции
    /// типа само по себе тавтология (<c>СостояниеСхемы</c>).
    ///
    /// <paramref name="target"/> — цель вхождения из навигационного индекса
    /// (<see cref="OccurrenceRole.TypeReference"/>). Поля Record'а, как и на
    /// объявлении, не печатаются: схема видна в completion после точки.
    /// <c>null</c> — цель не Record/псевдоним этого модуля (платформенный тип,
    /// неизвестное имя, чужой псевдоним — для него тип под курсором уже
    /// показывает развёрнутый union).
    /// </summary>
    public string? GetTypeReferenceHeader(NavigationSymbol target)
    {
        var foreign = target.ModuleName is { } targetModule
            && !targetModule.Equals(_module.ModuleName, StringComparison.OrdinalIgnoreCase);

        if (target.Kind == NavigationKind.Record)
        {
            var ast = foreign ? ForeignModuleAst(target.ModuleName) : _module;
            var decl = ast?.RecordsOrEmpty.FirstOrDefault(r => r.NameSpan == target.NameSpan)
                    ?? ast?.RecordsOrEmpty.FirstOrDefault(
                            r => r.Name.Equals(target.Name, StringComparison.OrdinalIgnoreCase));
            if (decl is null) return null;

            var qualified = foreign ? $"{target.ModuleName}.{target.Name}" : target.Name;
            var header = $"Рекорд {qualified}{TypeParamsSuffix(decl.GenericParamsOrEmpty)}";
            // Источник производной схемы (`Рекорд X = Расширить<…>`) — только для
            // своего модуля: в чужом его тип этим анализом уже не разрешить.
            return !foreign && decl.IsAlias && _analyzer.GetRecordAliasSource(decl.Name) is { } source
                ? $"{header} = {FormatType(source)}"
                : header;
        }

        if (!foreign && target.Kind == NavigationKind.Alias)
        {
            var alias = _module.AliasesOrEmpty.FirstOrDefault(a => a.NameSpan == target.NameSpan)
                     ?? _module.AliasesOrEmpty.FirstOrDefault(
                            a => a.Name.Equals(target.Name, StringComparison.OrdinalIgnoreCase));
            return alias is null ? null : AliasDeclarationHeader(alias);
        }

        return null;
    }

    /// <summary>AST чужого модуля проекта (по имени модуля) — для заголовков
    /// объявлений, на которые ссылаются через <c>Модуль.Тип</c>.</summary>
    private ModuleAst? ForeignModuleAst(string? moduleName)
        => moduleName is not null && _project is not null
           && _project.ByName.TryGetValue(moduleName, out var info)
            ? info.Ast
            : null;

    /// <summary><c>Рекорд Имя&lt;T&gt;</c>; у именованного производного Record'а
    /// (<c>Рекорд X = &lt;тип&gt;</c>) — с правой частью, как в исходнике.</summary>
    private string RecordDeclarationHeader(RecordDeclAst record)
    {
        var header = $"Рекорд {record.Name}{TypeParamsSuffix(record.GenericParamsOrEmpty)}";
        // Правая часть — Record, из которого скопированы поля (каноническое имя
        // производной схемы: `Расширить<Point, {Цвет: Строка}>`).
        return record.IsAlias && _analyzer.GetRecordAliasSource(record.Name) is { } source
            ? $"{header} = {FormatType(source)}"
            : header;
    }

    /// <summary><c>Псевдоним Имя&lt;T&gt; = &lt;тело&gt;</c>: тело — в краткой
    /// форме (<c>Успех | Ошибка | Ожидание</c>). Не резолвилось (ошибка в
    /// объявлении) — остаётся сам заголовок.</summary>
    private string AliasDeclarationHeader(AliasDeclAst alias)
    {
        var header = $"Псевдоним {alias.Name}{TypeParamsSuffix(alias.GenericParamsOrEmpty)}";
        return _analyzer.ModuleAliases.TryGetValue(alias.Name, out var resolved)
            ? $"{header} = {FormatType(resolved.Body)}"
            : header;
    }

    /// <summary>Параметры типа для заголовка: <c>&lt;T, U&gt;</c> либо пусто.</summary>
    private static string TypeParamsSuffix(IReadOnlyList<string> typeParams)
        => typeParams.Count == 0 ? string.Empty : $"<{string.Join(", ", typeParams)}>";

    /// <summary>
    /// Сигнатура платформенной функции/метода под cursor, либо <c>null</c>.
    /// Работает для <c>CallExprAst</c>: <c>СтрДлина("x")</c> → сигнатура функции;
    /// <c>arr.Добавить(x)</c> → сигнатура метода.
    /// </summary>
    public string? GetSignatureAtPosition(int line, int col)
    {
        // Имя в объявлении функции/процедуры (`Функция СобратьСтраны(...)`):
        // NodeAtPosition имени не возвращает (FuncDeclAst — структурный
        // контейнер), поэтому ищем по NameSpan объявлений.
        if (DeclarationSignatureAt(line, col) is { } declared) return declared;

        var node = AstQuery.NodeAtPosition(_module, line, col)
                ?? AstQuery.NodeAtPosition(_module, line, col - 1);

        // `Новый ОписаниеТипов(...)` — сигнатура конструктора (Record или
        // платформенный тип с данными в platform-overrides.json).
        if (node is NewExprAst newExpr)
        {
            var newScope = _analyzer.GetScopeAtPosition(_module, line, Math.Max(0, col - 1))
                        ?? _analyzer.GetScopeAtPosition(_module, line, col);
            // P3-16: `Новый ТаблицаЗначений<Данные>()` — показываем собранный
            // тип со схемой (`ТаблицаЗначений<Данные>`), а не конструктор без
            // параметров типа (`ТаблицаЗначений()`).
            if (newExpr.TypeArgsOrEmpty.Count > 0
                && _analyzer.TryGetType(newExpr.Span) is { } constructed)
                return FormatType(constructed);
            return BuildConstructorSignatureHelp(newExpr, activeParam: 0, newScope)?.Signature;
        }

        if (node is not CallExprAst call) return null;

        // P2-7h: у перегруженной платформенной сигнатуры показываем тот вариант,
        // по которому компилятор проверяет этот вызов (`Дата("20240101")` →
        // «По строке», `Дата(2024, 1, 1)` → «По составляющим»).
        var activeArg = CountArgumentsBefore(call, line, col);
        var callScope = _analyzer.GetScopeAtPosition(_module, line, Math.Max(0, col - 1))
                     ?? _analyzer.GetScopeAtPosition(_module, line, col);

        // Глобальная функция: СтрДлина(...)
        if (call.Target is IdentifierExprAst id
            && PlatformFunctionRegistry.TryGet(id.Name, out var fn))
            return OverloadSignatureAt(call, callScope, activeArg, fn.Signatures) ?? fn.Signature;

        // Метод: obj.Метод(...)
        if (call.Target is MemberAccessExprAst m)
        {
            var scope = _analyzer.GetScopeAtPosition(_module, line, Math.Max(0, col - 1))
                     ?? _analyzer.GetScopeAtPosition(_module, line, col);
            if (scope is null) return null;

            var objType = _analyzer.TypeOf(m.Target, scope);
            if (objType is NamedType pnt && PlatformTypeFactory.IsPlatformRefType(pnt.QualifiedName)
                && PlatformTypeFactory.ResolvePlatformType(pnt.QualifiedName) is { } resolved)
                objType = resolved;

            // User Record: имена параметров берём из MethodParamNames.
            if (objType is RecordType rt)
            {
                var method = rt.GetMethod(m.Member);
                if (method is not null)
                {
                    var paramNames = rt.GetMethodParamNames(m.Member);
                    var parts = method.Parameters
                        .Select((p, i) => $"{ParamName(paramNames, i)}: {TypeDisplayName(p)}");
                    return $"{m.Member}({string.Join(", ", parts)}): {TypeDisplayName(method.Return)}";
                }
            }

            // PlatformType: стандартный метод платформенного объекта.
            if (objType is PlatformType platform)
            {
                if (platform.GetMethodInfo(m.Member) is { } mi)
                    return OverloadSignatureAt(call, scope, activeArg, mi.Signatures) ?? mi.Signature;
                var method = platform.GetMethod(m.Member);
                if (method is not null)
                {
                    var parts = method.Parameters
                        .Select((p, i) => $"a{i}: {TypeDisplayName(p)}");
                    return $"{m.Member}({string.Join(", ", parts)}): {TypeDisplayName(method.Return)}";
                }
            }

            // Platform-метод.
            if (objType is not null
                && NormalizePlatformName(objType) is { } pn
                && PlatformTypeRegistry.TryGet(pn, out var pt)
                && pt.Methods.TryGetValue(m.Member, out var pm))
                return OverloadSignatureAt(call, scope, activeArg, pm.Signatures, objType)
                    ?? PlatformTypeRegistry.SubstitutePlaceholders(pm.Signature, objType);
        }

        return null;
    }

    /// <summary>
    /// P2-7h: сигнатура перегруженного платформенного метода/функции для hover
    /// (<c>Дата("20240101")</c> → «По строке», <c>Дата(2024, 1, 1)</c> → «По
    /// составляющим»). Вариант выбирается по фактическим типам аргументов — тем
    /// же правилом, что в семантике (<see cref="PlatformOverloads.Pick"/>). Типов
    /// нет (не в scope) — по номеру аргумента под курсором, как в signature help.
    /// <c>null</c> — вариантов нет (подпись одна, показывается основной).
    /// <paramref name="containerType"/> — тип-контейнер для подстановки
    /// <c>$Element</c>/<c>$Key</c>/<c>$Value</c>.
    /// </summary>
    private string? OverloadSignatureAt(
        CallExprAst call, Scope? scope, int activeArg,
        IReadOnlyList<PlatformSignature> signatures, Type? containerType = null)
    {
        if (signatures.Count == 0) return null;

        PlatformSignature pick;
        if (scope is not null && call.Arguments.Count > 0)
        {
            var argTypes = new List<Type?>(call.Arguments.Count);
            foreach (var arg in call.Arguments)
                argTypes.Add(arg is null ? null : _analyzer.TypeOf(arg, scope));
            pick = PlatformOverloads.Pick(signatures, argTypes);
        }
        else
        {
            pick = signatures[0];
            foreach (var sig in signatures)
                if (activeArg < sig.Params.Count)
                {
                    pick = sig;
                    break;
                }
        }

        return containerType is null
            ? pick.Signature
            : PlatformTypeRegistry.SubstitutePlaceholders(pick.Signature, containerType);
    }

    /// <summary>
    /// Сигнатура функции/процедуры или метода Record'а, если курсор на имени в
    /// объявлении (<c>Функция СобратьСтраны(...)</c>). <c>null</c> — позиция не
    /// на имени объявления либо тип не резолвится.
    /// </summary>
    private string? DeclarationSignatureAt(int line, int col)
    {
        foreach (var decl in _module.Declarations)
        {
            if (!NameSpanContains(decl.NameSpan, line, col)) continue;
            var scope = _analyzer.GetScopeAtPosition(_module, line, col);
            if (scope?.Lookup(decl.Name)?.Type is FunctionType fn)
                return TypeMembers.BuildFunctionSignature(
                    decl.Name, fn, decl.Params.Select(p => p.Name).ToList(),
                    _module.ModuleName);
            return null;
        }

        foreach (var record in _module.RecordsOrEmpty)
        {
            if (!_analyzer.ModuleRecords.TryGetValue(record.Name, out var rt)) continue;
            foreach (var method in record.MethodsOrEmpty)
            {
                if (!NameSpanContains(method.NameSpan, line, col)) continue;
                if (rt.GetMethod(method.Name) is not { } fn) return null;
                var names = rt.GetMethodParamNames(method.Name);
                var parts = fn.Parameters
                    .Select((p, i) => $"{ParamName(names, i)}: {TypeDisplayName(p)}");
                return $"{method.Name}({string.Join(", ", parts)}): {TypeDisplayName(fn.Return)}";
            }
        }

        return null;
    }

    private static bool NameSpanContains(SourceSpan? span, int line, int col)
        => span is { } s && s != SourceSpan.None
            && (AstQuery.SpanContains(s, line, col) || AstQuery.SpanContains(s, line, col - 1));

    private static string? NormalizePlatformName(Type t) => t switch
    {
        ArrayType => "Массив",
        MapType => "Соответствие",
        StructType => "Структура",
        NamedType nt => nt.QualifiedName,
        _ => null,
    };

    /// <summary>
    /// Completion после <c>.</c>: <c>R.|X</c> или <c>R.X|</c> (cursor внутри
    /// member-access span).
    ///
    /// Использует <see cref="AstQuery.NodeAtPosition"/> (smallest-wins): для
    /// <c>P.X</c> с cursor между <c>.</c> и <c>X</c> возвращается
    /// <see cref="MemberAccessExprAst"/> (span <c>.X</c> — меньше, чем widened
    /// span <c>P.X</c> у base <c>P</c>, см. P4-18). Из него берём
    /// <c>.Target</c> — базовый identifier.
    ///
    /// <b>Trailing dot</b> (<c>P.|</c>): <c>incompleteAccess</c> (P4-21a) даёт
    /// узел-получатель без правой части, base берётся из fallback-цепочки
    /// (col, col-1, col-2). Имя модуля проекта (<c>Модуль.|</c>) — не переменная:
    /// члены берутся из symbol table проекта (E1/E2), импорт не требуется (E3).
    /// </summary>
    public IReadOnlyList<MemberInfo> GetMemberCompletionsAtPosition(int line, int col)
    {
        // Fallback chain: trailing dot / cursor на границе span не попадает
        // ни в один узел. Пробуем col, col-1, col-2 — первый непустой
        // baseExpr выигрывает.
        ExprAst? baseExpr = null;
        foreach (var c in new[] { col, col - 1, col - 2 })
        {
            if (c < 0) break;
            var node = AstQuery.NodeAtPosition(_module, line, c);
            if (node is null) continue;
            baseExpr = node switch
            {
                // Cursor внутри MemberAccess → base = .Target (например, `P.X|`
                // → members of P, фильтр по X в VS Code). Cursor после
                // MemberAccess (trailing dot, fallback) → base = ma itself
                // (`Справочники.Номенклатура.|` → members of TypeOf(ma)).
                MemberAccessExprAst ma => AstQuery.SpanContains(ma.Span, line, col)
                    ? ma.Target
                    : ma,
                CallExprAst { Arguments.Count: 0 } call => call.Target,
                CallStmtAst { Call: CallExprAst { Arguments.Count: 0 } c2 } => c2.Target,
                // `X = Y.|` / `А: T = Y.Z.|` / `Возврат Y.|` — cursor за
                // пределами Value/Initializer (end-exclusive), NodeAtPosition
                // вернёт stmt. Берём вложенное выражение.
                AssignmentStmtAst { Value: ExprAst v } => v,
                LetStmtAst { Initializer: ExprAst v } => v,
                ReturnStmtAst { Value: ExprAst v } => v,
                RaiseStmtAst { Value: ExprAst v } => v,
                WaitStmtAst { Operand: ExprAst v } => v,
                IdentifierExprAst _id => _id,
                _ => null,
            };
            if (baseExpr is not null) break;
        }
        if (baseExpr is null) return Array.Empty<MemberInfo>();

        // P2-11a: `Справочники.` → имена из project scan (KnownPlatformNames).
        // Передаётся через делегат из LSP-слоя (TypeInfoProvider в compiler —
        // без dependency на LSP-класс).
        if (baseExpr is IdentifierExprAst id
            && _knownPlatformNames?.Invoke(id.Name) is { } known
            && known is not null)
        {
            return known
                .Select(n => new MemberInfo(n, Type.Unknown, MemberKind.Field))
                .ToList();
        }

        var scope = _analyzer.GetScopeAtPosition(_module, line, Math.Max(0, col - 1))
                 ?? _analyzer.GetScopeAtPosition(_module, line, col);
        if (scope is null) return Array.Empty<MemberInfo>();

        // Системные перечисления: `ДопустимыйЗнак.|` → значения перечисления
        // (`Любой`, `Неотрицательный`). Имя перечисления — не переменная,
        // поэтому TypeOf(IdentifierExprAst) дал бы Unknown и пустой список.
        if (baseExpr is IdentifierExprAst enumId
            && scope.Lookup(enumId.Name) is null
            && PlatformTypeRegistry.TryGet(enumId.Name, out var enumInfo)
            && PlatformTypeRegistry.IsEnumLike(enumInfo))
        {
            return enumInfo.Properties
                .Select(kv => new MemberInfo(kv.Key, TypeConversion.FromName(kv.Value), MemberKind.Field))
                .ToList();
        }

        // Модуль проекта (`Модуль.|`), в т.ч. external-декларация (E1/E2):
        // экспортированные функции и Records из symbol table проекта. Имя
        // модуля — не переменная (в scope его нет), поэтому TypeOf(Identifier)
        // дал бы Unknown и пустой список. Видимость модулей — по манифесту,
        // импортов в языке нет.
        if (baseExpr is IdentifierExprAst moduleId
            && scope.Lookup(moduleId.Name) is null
            && _analyzer.ResolveModuleMembers(moduleId.Name) is { Count: > 0 } moduleMembers)
        {
            return moduleMembers
                .Select(kv => kv.Value is FunctionType fn
                    ? new MemberInfo(
                        kv.Key, fn, MemberKind.Method,
                        Signature: TypeMembers.BuildFunctionSignature(
                            kv.Key, fn,
                            _analyzer.ResolveCrossModuleSignature(moduleId.Name, kv.Key)?.ParamNames,
                            _module.ModuleName),
                        // Документация — bsldoc из файла этого модуля.
                        Documentation: DocMarkdown(ModuleDocumentation(moduleId.Name,
                            m => BsldocSummary.FunctionLine(m, kv.Key))))
                    : new MemberInfo(kv.Key, kv.Value, MemberKind.Field))
                .OrderBy(m => m.Name, StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        var baseType = _analyzer.TypeOf(baseExpr, scope);

        // «Библиотеки значений» глобального контекста (`БиблиотекаКартинок.|`,
        // `ЦветаСтиля.|`, `WebЦвета.|`): члены — значения фиксированного типа
        // (`Картинка`, `Цвет`, `Строка`), а не члены экземпляра. К предопределённым
        // именам платформы добавляются объекты конфигурации (`<CommonPicture>`,
        // `<StyleItem>` из Configuration.xml).
        if (baseType is NamedType libraryType
            && PlatformTypeRegistry.TryGetValueLibrary(libraryType.QualifiedName, out var library))
            return ValueLibraryMembers(library);

        // P2-16c: `Метаданные.Справочники.|` — имена объектов конфигурации этого
        // вида (из выгрузки) плюс методы платформенной коллекции.
        if (baseType is MetadataCollectionType metadataCollection)
            return MetadataCollectionMembers(metadataCollection);

        var members = TypeMembers.MembersOf(baseType, _module.ModuleName).ToList();

        // Члены Record'а: методам — документация из bsldoc (свой или чужой
        // модуль). Поля остаются без документации: bsldoc у полей не бывает.
        if (baseType is RecordType recordBaseType)
        {
            for (var i = 0; i < members.Count; i++)
            {
                if (members[i].Kind != MemberKind.Method) continue;
                var memberDoc = DocMarkdown(RecordMethodDocumentation(recordBaseType, members[i].Name));
                if (memberDoc is not null)
                    members[i] = members[i] with { Documentation = memberDoc };
            }
        }

        // P2-8b: колонки строки таблицы значений (`Стр.|`). В самом
        // `СтрокаТаблицыЗначений` они — wildcard `<Имя колонки>: Любое` (в члены
        // типа не попадают), но известны из `ТЗ.Колонки.Добавить("Имя",
        // ОписаниеТипов(...))` (P2-8). Показываем их как поля с типом колонки
        // (`Любой`, если тип не задан). Колонки-однофамильцы методов не дублируем.
        if (_analyzer.TryGetRowColumns(scope, baseExpr) is { Count: > 0 } columns)
        {
            var existing = new HashSet<string>(
                members.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
            members.InsertRange(0, columns
                .Where(c => !existing.Contains(c.Key))
                .Select(c => new MemberInfo(
                    c.Key, c.Value, MemberKind.Field, Detail: ColumnTypeDisplay(c.Value))));
        }

        return members;
    }

    /// <summary>
    /// Члены «библиотеки значений» глобального контекста (<c>БиблиотекаКартинок</c>,
    /// <c>ЦветаСтиля</c>, <c>WebЦвета</c>): предопределённые платформой имена из
    /// <c>platform-types.json</c> (wildcard-ключи <c>&lt;Имя ...&gt;</c> пропускаем —
    /// это шаблон «произвольное имя») плюс имена объектов конфигурации
    /// (<c>&lt;CommonPicture&gt;</c>, <c>&lt;StyleItem&gt;</c>). Тип каждого значения —
    /// <see cref="ValueLibraryInfo.ValueType"/>, вид — <see cref="MemberKind.Field"/>
    /// (это значения, а не свойства экземпляра).
    /// </summary>
    private IReadOnlyList<MemberInfo> ValueLibraryMembers(ValueLibraryInfo library)
    {
        var valueType = TypeConversion.FromName(library.ValueType);
        var result = new List<MemberInfo>();
        if (PlatformTypeRegistry.TryGet(library.Name, out var info))
            foreach (var name in info.Properties.Keys)
            {
                if (name.Length == 0 || name.Contains('<')) continue;
                result.Add(new MemberInfo(name, valueType, MemberKind.Field));
            }

        if (library.MetadataKind is not null)
        {
            var existing = new HashSet<string>(
                result.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
            foreach (var name in _analyzer.GetConfigurationNames(library.MetadataKind))
                if (existing.Add(name))
                    result.Add(new MemberInfo(name, valueType, MemberKind.Field));
        }
        return result;
    }

    /// <summary>
    /// P2-16c: члены коллекции объектов метаданных одного вида
    /// (<c>Метаданные.Справочники.|</c>): методы платформенной
    /// <c>КоллекцияОбъектовМетаданных</c> (<c>Найти</c>, <c>Получить</c>,
    /// <c>Количество</c>, <c>Индекс</c>) плюс имена объектов конфигурации этого
    /// вида из выгрузки — тип каждого такой же, как <see cref="Type"/> элемента
    /// коллекции (<c>ОбъектМетаданных.Справочник</c>).
    /// </summary>
    private IReadOnlyList<MemberInfo> MetadataCollectionMembers(MetadataCollectionType collection)
    {
        var result = new List<MemberInfo>();
        if (PlatformTypeRegistry.TryGet(MetadataCollectionType.RegistryName, out var info))
        {
            foreach (var (name, method) in info.Methods)
                result.Add(new MemberInfo(name, method.Type, MemberKind.Method,
                    Signature: method.Signature));
            foreach (var (name, propertyTypeName) in info.Properties)
            {
                if (name.Length == 0 || name.Contains('<')) continue;
                result.Add(new MemberInfo(
                    name, TypeConversion.FromName(propertyTypeName), MemberKind.Property));
            }
        }

        var existing = new HashSet<string>(result.Select(m => m.Name), StringComparer.OrdinalIgnoreCase);
        foreach (var name in _analyzer.GetMetadataEntityNames(collection.Kind.Kind))
            if (existing.Add(name))
                result.Add(new MemberInfo(name, collection.ElementType, MemberKind.Property));
        return result;
    }

    /// <summary>
    /// P2-8b: отображаемое имя типа колонки таблицы значений для completion:
    /// русские имена (<c>Число</c>, <c>Строка</c>, ...), <c>Любой</c> — тип
    /// колонки не задан / не распознан.
    /// </summary>
    private string ColumnTypeDisplay(Type t)
        => t is UnknownType ? "Любой" : TypeDisplayName(t);

    /// <summary>
    /// Completion в expression-позиции: locals (params, let, for-each),
    /// module vars, module functions, Records.
    /// <paramref name="line"/>, <paramref name="col"/> — позиция cursor.
    /// </summary>
    public IReadOnlyList<MemberInfo> GetExpressionCompletionsAtPosition(int line, int col)
    {
        var scope = _analyzer.GetScopeAtPosition(_module, line, col);
        if (scope is null) return Array.Empty<MemberInfo>();

        var result = new List<MemberInfo>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var current = scope;
        while (current is not null)
        {
            foreach (var sym in current.AllSymbols())
            {
                if (!seen.Add(sym.Name)) continue;
                result.Add(new MemberInfo(sym.Name, sym.Type, sym.Kind switch
                {
                    SymbolKind.Function => MemberKind.Method,
                    SymbolKind.Record => MemberKind.Field,
                    _ => MemberKind.Field,
                },
                    // Документация — только у функций: bsldoc пишется над
                    // объявлением функции, у переменных/параметров его не бывает.
                    Documentation: sym.Kind == SymbolKind.Function
                        ? LocalFunctionDocumentation(sym.Name)
                        : null));
            }
            current = current.Parent;
        }

        // P1-6: Records живут в отдельном type-namespace — в value-completion
        // они тоже видны (как имена типов), т.к. TypeInfoProvider обслуживает
        // и comprehension-контексты (`Новый |`, `ЭтоТипЗнч(X, |)`).
        current = scope;
        while (current is not null)
        {
            foreach (var sym in current.AllTypes())
            {
                if (!seen.Add(sym.Name)) continue;
                result.Add(new MemberInfo(sym.Name, sym.Type, MemberKind.Field));
            }
            current = current.Parent;
        }
        return result;
    }

    /// <summary>
    /// P2-7g/P-15/P-16: имена событий (обработчиков) типа модуля — для completion
    /// после ключевого слова <c>Процедура</c>/<c>Функция</c> (<c>Процедура П…</c>).
    /// События берутся из справки 1С (<c>platform-types.json → events</c>) у типа
    /// модуля: у модуля объекта — <c>&lt;Вид&gt;Объект.&lt;Имя&gt;</c>
    /// (<c>ОбработкаПроверкиЗаполнения</c> у обработки, <c>ПередЗаписью</c> у
    /// документа), у модуля менеджера — <c>&lt;Вид&gt;Менеджер.&lt;Имя&gt;</c>
    /// (<c>ОбработкаПолученияФормы</c> и т.п.). Вид объекта — из манифеста
    /// (<c>config-path</c>); у модуля объекта без вида — обработка. У прочих
    /// модулей список пуст.
    /// </summary>
    public IReadOnlyList<MemberInfo> GetEventHandlerCompletions()
    {
        if (!_moduleKind.IsMetadataObjectModule()) return Array.Empty<MemberInfo>();

        var kind = _objectKind ?? (_moduleKind == ModuleKind.ObjectModule
            ? MetadataKind.ByKind("DataProcessor")
            : null);
        if (kind is null) return Array.Empty<MemberInfo>();

        // Имя префикса — из таблицы видов (`ОбработкаОбъект`, `СправочникМенеджер`),
        // как и в PlatformTypeFactory.ResolveObjectType/ResolveManagerType.
        var prefix = _moduleKind == ModuleKind.ObjectModule
            ? kind.ObjectTypePrefix
            : kind.ManagerTypePrefix;
        if (prefix is null) return Array.Empty<MemberInfo>();
        if (!PlatformTypeRegistry.TryGet(prefix, out var info) || info.Events.Count == 0)
            return Array.Empty<MemberInfo>();

        return info.Events
            .Select(e => new MemberInfo(e, Type.Unknown, MemberKind.Method,
                Detail: $"событие {prefix}"))
            .ToList();
    }

    /// <summary>
    /// Signature help для вызова/конструктора под cursor. <c>СтрДлина(|)</c>,
    /// <c>СтрДлина("abc"|)</c>, <c>arr.Добавить(|)</c>, <c>Новый ОписаниеТипов(|)</c>.
    /// Возвращает <c>null</c>, если cursor не в <c>CallExprAst</c>/<c>NewExprAst</c>.
    /// </summary>
    public SignatureHelpData? GetSignatureHelpAtPosition(int line, int col)
    {
        var call = AstQuery.FindDeepestCallAtPosition(_module, line, col);
        var newExpr = AstQuery.FindDeepestNewAtPosition(_module, line, col);

        var scope = _analyzer.GetScopeAtPosition(_module, line, Math.Max(0, col - 1))
                 ?? _analyzer.GetScopeAtPosition(_module, line, col);

        // Вложенность: `Новый ОписаниеТипов(СтрШаблон(|))` — Call внутри New,
        // `Новый ОписаниеТипов(…, Новый КвалификаторыЧисла(|))` — New внутри New.
        // Глубже тот, чей span начинается позже.
        if (newExpr is not null && (call is null || StartsAfter(newExpr.Span, call.Span)))
        {
            var activeCtorArg = CountArgumentsBefore(
                newExpr.ArgumentSeparators, newExpr.Arguments, line, col);
            return BuildConstructorSignatureHelp(newExpr, activeCtorArg, scope);
        }

        if (call is null) return null;

        var activeParam = CountArgumentsBefore(call, line, col);
        return BuildSignatureHelp(call, activeParam, scope);
    }

    private static bool StartsAfter(SourceSpan a, SourceSpan b)
        => a.Line > b.Line || (a.Line == b.Line && a.Column > b.Column);

    /// <summary>
    /// Signature help конструктора <c>Новый X(...)</c>: Record (параметры —
    /// поля) либо платформенный тип с данными конструктора
    /// (<see cref="PlatformTypeRegistry"/> → <c>constructors</c> из
    /// <c>platform-overrides.json</c>). <c>null</c> — данных нет.
    /// </summary>
    private SignatureHelpData? BuildConstructorSignatureHelp(
        NewExprAst n, int activeParam, Scope? scope)
    {
        if (n.TypeName is null) return null;
        var typeName = n.TypeName.ToString();

        // Record: `Новый Point(X: Число, Y: Число)`. P1-6: Records — в type-namespace.
        if (scope?.LookupType(typeName)?.Type is RecordType rt)
        {
            // bsldoc над объявлением Record'а: описание — у подписи, описания
            // полей (`Параметры:`) — у самих параметров.
            var doc = RecordDocumentation(rt);
            var sb = new StringBuilder();
            sb.Append(typeName).Append('(');
            var recParams = new List<SignatureParameterInfo>();
            for (var i = 0; i < rt.Fields.Count; i++)
            {
                if (i > 0) sb.Append(", ");
                var start = sb.Length;
                var typeText = TypeDisplayName(rt.Fields[i].Type);
                sb.Append(rt.Fields[i].Name).Append(": ").Append(typeText);
                recParams.Add(new SignatureParameterInfo(
                    rt.Fields[i].Name, typeText, false, null, start, sb.Length,
                    ParamDoc(doc, rt.Fields[i].Name)));
            }
            sb.Append("): ").Append(typeName);
            return new SignatureHelpData(
                sb.ToString(), recParams, ClampActive(activeParam, recParams.Count),
                DocMarkdown(doc));
        }

        if (!PlatformTypeRegistry.TryGet(typeName, out var info) || info.Constructors.Count == 0)
            return null;

        // Несколько конструкторов (overload): берём тот, куда попадает активный
        // аргумент (первый с достаточным числом параметров).
        var ctor = info.Constructors.Count == 1
            ? info.Constructors[0]
            : info.Constructors.FirstOrDefault(c => activeParam < c.Params.Count)
              ?? info.Constructors[0];

        var parameters = ctor.Params
            .Select(p => new SignatureParameterInfo(p.Name, p.TypeName, p.IsOptional, p.Default))
            .ToList();
        return new SignatureHelpData(
            ctor.Signature, parameters, ClampActive(activeParam, parameters.Count));
    }

    private SignatureHelpData? BuildSignatureHelp(
        CallExprAst call, int activeParam, Scope? scope)
    {
        // Глобальная функция
        if (call.Target is IdentifierExprAst id
            && PlatformFunctionRegistry.TryGet(id.Name, out var fn))
        {
            // P2-7h: перегруженная сигнатура (`Дата`, `ОткрытьФорму`, ...) —
            // все варианты сразу, активный выбирается по номеру аргумента.
            if (fn.Signatures.Count > 1)
                return BuildOverloadHelp(fn.Signatures, activeParam);

            var ps = fn.Params
                .Select(p => new SignatureParameterInfo(p.Name, p.TypeName, p.IsOptional, p.Default))
                .ToList();
            return new SignatureHelpData(fn.Signature, ps, ClampActive(activeParam, ps.Count));
        }

        // Локальная функция (пользовательская)
        if (call.Target is IdentifierExprAst localId && scope is not null)
        {
            var sym = scope.Lookup(localId.Name);
            if (sym?.Type is FunctionType localFn)
            {
                var decl = _module.Declarations.FirstOrDefault(
                    f => f.Name.Equals(localId.Name, StringComparison.OrdinalIgnoreCase));
                var paramNames = decl?.Params.Select(p => p.Name).ToList();
                var defaults = decl?.Params.Select(p => p.DefaultValue).ToList();
                // bsldoc над объявлением этой функции: описание — у подписи,
                // описания параметров — у самих параметров.
                var doc = decl?.NameSpan is { } declSpan
                    ? LocalDocumentation(declSpan.Line)
                    : null;
                var (sig, ranges) = BuildSignatureWithRanges(localId.Name, localFn, paramNames, defaults);
                var ps = localFn.Parameters
                    .Select((p, i) =>
                    {
                        var def = defaults is not null && i < defaults.Count ? defaults[i] : null;
                        return new SignatureParameterInfo(
                            ParamName(paramNames, i), TypeDisplayName(p),
                            def is not null, DefaultText(def),
                            ranges[i].Start, ranges[i].End,
                            ParamDoc(doc, ParamName(paramNames, i)));
                    })
                    .ToList();
                return new SignatureHelpData(sig, ps, ClampActive(activeParam, ps.Count),
                    DocMarkdown(doc));
            }
        }

        // Cross-module: Модуль.Функция(...)
        if (call.Target is MemberAccessExprAst cm && cm.Target is IdentifierExprAst modId)
        {
            var sig = _analyzer.ResolveCrossModuleSignature(modId.Name, cm.Member);
            if (sig is { } s)
            {
                // Документация — bsldoc из файла того модуля (кросс-модульный).
                var doc = ModuleDocumentation(modId.Name,
                    m => BsldocSummary.FunctionLine(m, cm.Member));
                var (label, ranges) = BuildSignatureWithRanges(
                    $"{modId.Name}.{cm.Member}", s.Type, s.ParamNames);
                var ps = s.Type.Parameters
                    .Select((p, i) => new SignatureParameterInfo(
                        ParamName(s.ParamNames, i), TypeDisplayName(p), false, null,
                        ranges[i].Start, ranges[i].End,
                        ParamDoc(doc, ParamName(s.ParamNames, i))))
                    .ToList();
                return new SignatureHelpData(label, ps, ClampActive(activeParam, ps.Count),
                    DocMarkdown(doc));
            }
        }

        // Метод obj.М(...)
        if (call.Target is MemberAccessExprAst m && scope is not null)
        {
            var objType = _analyzer.TypeOf(m.Target, scope);
            if (objType is NamedType pnt && PlatformTypeFactory.IsPlatformRefType(pnt.QualifiedName)
                && PlatformTypeFactory.ResolvePlatformType(pnt.QualifiedName) is { } resolved)
                objType = resolved;

            if (objType is RecordType rt)
            {
                var method = rt.GetMethod(m.Member);
                if (method is not null)
                {
                    // bsldoc — над объявлением метода в Record'е (свой или чужой модуль).
                    var doc = RecordMethodDocumentation(rt, m.Member);
                    var paramNames = rt.GetMethodParamNames(m.Member);
                    var (sig, ranges) = BuildSignatureWithRanges(m.Member, method, paramNames);
                    var ps = method.Parameters
                        .Select((p, i) => new SignatureParameterInfo(
                            ParamName(paramNames, i), TypeDisplayName(p), false, null,
                            ranges[i].Start, ranges[i].End,
                            ParamDoc(doc, ParamName(paramNames, i))))
                        .ToList();
                    return new SignatureHelpData(sig, ps, ClampActive(activeParam, ps.Count),
                        DocMarkdown(doc));
                }
            }

            if (objType is PlatformType platform)
            {
                if (platform.GetMethodInfo(m.Member) is { } mi)
                {
                    if (mi.Signatures.Count > 1)
                        return BuildOverloadHelp(mi.Signatures, activeParam);

                    var ps = mi.Params
                        .Select(p => new SignatureParameterInfo(
                            p.Name, p.TypeName, p.IsOptional, p.Default))
                        .ToList();
                    return new SignatureHelpData(mi.Signature, ps, ClampActive(activeParam, ps.Count));
                }
                var method = platform.GetMethod(m.Member);
                if (method is not null)
                {
                    var (sig, ranges) = BuildSignatureWithRanges(m.Member, method);
                    var ps = method.Parameters
                        .Select((p, i) => new SignatureParameterInfo(
                            $"a{i}", TypeDisplayName(p), false, null,
                            ranges[i].Start, ranges[i].End))
                        .ToList();
                    return new SignatureHelpData(sig, ps, ClampActive(activeParam, ps.Count));
                }
            }

            if (objType is not null
                && NormalizePlatformName(objType) is { } pn
                && PlatformTypeRegistry.TryGet(pn, out var pt)
                && pt.Methods.TryGetValue(m.Member, out var pm))
            {
                if (pm.Signatures.Count > 1)
                    return BuildOverloadHelp(pm.Signatures, activeParam, objType);

                var ps = pm.Params
                    .Select(p => new SignatureParameterInfo(
                        p.Name, PlatformTypeRegistry.SubstitutePlaceholders(p.TypeName, objType),
                        p.IsOptional, p.Default))
                    .ToList();
                return new SignatureHelpData(
                    PlatformTypeRegistry.SubstitutePlaceholders(pm.Signature, objType),
                    ps, ClampActive(activeParam, ps.Count));
            }
        }

        return null;
    }

    /// <summary>
    /// P2-7h: подсказка по перегруженной платформенной сигнатуре — все варианты
    /// в <see cref="SignatureHelpData.Overloads"/>, активный — первый, у которого
    /// есть параметр под текущий аргумент (то же правило, что у конструкторов с
    /// несколькими подписями, <see cref="BuildConstructorSignatureHelp"/>).
    /// <paramref name="containerType"/> — тип-контейнер для подстановки
    /// <c>$Element</c>/<c>$Key</c>/<c>$Value</c> в имена типов и подписи.
    /// </summary>
    private static SignatureHelpData BuildOverloadHelp(
        IReadOnlyList<PlatformSignature> signatures, int activeParam, Type? containerType = null)
    {
        var overloads = new List<SignatureHelpData>(signatures.Count);
        foreach (var sig in signatures)
        {
            var parameters = sig.Params
                .Select(p => new SignatureParameterInfo(
                    p.Name,
                    containerType is null
                        ? p.TypeName
                        : PlatformTypeRegistry.SubstitutePlaceholders(p.TypeName, containerType),
                    p.IsOptional, p.Default))
                .ToList();
            var label = containerType is null
                ? sig.Signature
                : PlatformTypeRegistry.SubstitutePlaceholders(sig.Signature, containerType);
            overloads.Add(new SignatureHelpData(
                label, parameters, ClampActive(activeParam, parameters.Count)));
        }

        var active = 0;
        for (var i = 0; i < overloads.Count; i++)
            if (activeParam < overloads[i].Parameters.Count)
            {
                active = i;
                break;
            }

        return overloads[active] with { Overloads = overloads, ActiveSignature = active };
    }

    // ───────────── bsldoc: документация объявлений ─────────────

    /// <summary>
    /// bsldoc над объявлением этого модуля (строка — 1-based, как
    /// <c>SourceSpan.Line</c>): текст берётся из исходника редактора — AST
    /// комментариев не хранит.
    /// </summary>
    private BsldocSummary? LocalDocumentation(int declarationLine)
        => _sourceText is null ? null : BsldocSummary.Above(_sourceText, declarationLine);

    /// <summary>
    /// bsldoc объявления в модуле по имени: свой модуль — по исходнику
    /// редактора (в нём несохранённые правки), чужой — по
    /// <see cref="ProjectContext.ByName"/> (текст модуля из манифеста).
    /// <paramref name="findLine"/> — строка объявления в AST модуля.
    /// </summary>
    private BsldocSummary? ModuleDocumentation(string? moduleName, Func<ModuleAst, int?> findLine)
    {
        if (string.IsNullOrEmpty(moduleName)
            || string.Equals(moduleName, _module.ModuleName, StringComparison.OrdinalIgnoreCase))
        {
            var line = findLine(_module);
            return line is null ? null : LocalDocumentation(line.Value);
        }
        var context = _project;
        if (context is null || !context.ByName.TryGetValue(moduleName, out var module)) return null;
        var foreignLine = findLine(module.Ast);
        return foreignLine is null ? null : BsldocSummary.Above(module, foreignLine.Value);
    }

    /// <summary>
    /// bsldoc над объявлением Record'а (<c>Рекорд Точка</c>): Record ищется в
    /// модуле из его nominal-имени (<c>Модуль.Точка</c>), без префикса — в своём.
    /// У производных Record'ов и проекций объявления нет.
    /// </summary>
    private BsldocSummary? RecordDocumentation(RecordType rt)
    {
        if (DerivedRecords.IsDerivedName(rt.Name) || TypeProjections.IsProjectionName(rt.Name)) return null;
        var (module, name) = SplitRecordName(rt.Name);
        return ModuleDocumentation(module, m => BsldocSummary.RecordLine(m, name));
    }

    /// <summary>bsldoc над объявлением функции этого модуля (markdown для completion).</summary>
    private string? LocalFunctionDocumentation(string functionName)
    {
        if (_sourceText is null) return null;
        var line = BsldocSummary.FunctionLine(_module, functionName);
        return line is null ? null : DocMarkdown(LocalDocumentation(line.Value));
    }

    /// <summary>bsldoc над объявлением метода Record'а.</summary>
    private BsldocSummary? RecordMethodDocumentation(RecordType rt, string methodName)
    {
        if (DerivedRecords.IsDerivedName(rt.Name) || TypeProjections.IsProjectionName(rt.Name)) return null;
        var (module, name) = SplitRecordName(rt.Name);
        return ModuleDocumentation(module, m => BsldocSummary.RecordMethodLine(m, name, methodName));
    }

    /// <summary>
    /// Nominal-имя Record'а → (модуль, имя): <c>Модуль.Точка</c> → («Модуль»,
    /// «Точка»); без точки — Record своего модуля.
    /// </summary>
    private static (string? Module, string Name) SplitRecordName(string recordTypeName)
    {
        var dot = recordTypeName.IndexOf('.');
        return dot < 0
            ? (null, recordTypeName)
            : (recordTypeName[..dot], recordTypeName[(dot + 1)..]);
    }

    /// <summary>
    /// Markdown-документация bsldoc для completion/signature help. <c>null</c> —
    /// комментария нет; в отличие от hover разделитель <c>---</c> не нужен:
    /// подсказка и так отдельный блок.
    /// </summary>
    private static string? DocMarkdown(BsldocSummary? summary)
        => summary is { IsEmpty: false } ? summary.ToMarkdown() : null;

    /// <summary>
    /// Описание параметра из bsldoc (<c>Параметры:</c>) по имени — для
    /// <c>ParameterInformation.documentation</c>.
    /// </summary>
    private static string? ParamDoc(BsldocSummary? summary, string? name)
    {
        if (summary is null || string.IsNullOrEmpty(name)) return null;
        foreach (var p in summary.Parameters)
            if (string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))
                return string.IsNullOrEmpty(p.Description) ? null : p.Description;
        return null;
    }

    private static int CountArgumentsBefore(CallExprAst call, int line, int col)
        => CountArgumentsBefore(call.ArgumentSeparators, call.Arguments, line, col);

    private static int CountArgumentsBefore(
        IReadOnlyList<SourceSpan>? separators,
        IReadOnlyList<ExprAst?> args,
        int line, int col)
    {
        // Точный подсчёт по позициям запятых: число запятых до курсора = индекс
        // активного параметра. Работает и с пропусками (`X(а,,,г)`), где
        // null-аргументы не имеют собственного span.
        if (separators is not null)
        {
            var count = 0;
            foreach (var sep in separators)
            {
                if (sep.EndLine < line || (sep.EndLine == line && sep.EndColumn <= col))
                    count++;
                else
                    break;
            }
            return count;
        }

        // Fallback: подсчёт по span аргументов (без учёта пропусков).
        var c = 0;
        foreach (var arg in args)
        {
            if (arg is null) continue;
            if (arg.Span.EndLine < line
                || (arg.Span.EndLine == line && arg.Span.EndColumn < col))
                c++;
            else
                break;
        }
        return c;
    }

    private static int ClampActive(int active, int total)
        => total == 0 ? 0 : Math.Min(active, total - 1);

    /// <summary>Текст значения по умолчанию для подсказки параметра.</summary>
    private static string? DefaultText(ExprAst? e) => e switch
    {
        LiteralExprAst { Kind: LiteralKind.Undefined } => "Неопределено",
        LiteralExprAst { Kind: LiteralKind.Null } => "Null",
        LiteralExprAst { Kind: LiteralKind.Boolean, Value: bool b } => b ? "Истина" : "Ложь",
        LiteralExprAst { Value: not null } lit => lit.Value.ToString(),
        _ => null,
    };

    /// <summary>Сколько альтернатив union показывать в подсказке до сворачивания.</summary>
    private const int MaxShownUnionAlternatives = 4;

    /// <summary>Максимальная длина имени типа до обрезки в подсказке.</summary>
    private const int MaxTypeNameLength = 40;

    /// <summary>
    /// Русское отображаемое имя типа для подсказки. Длинный union сворачивается
    /// в «первые N | … (+K)» (по аналогии с сокращением типов в IDE C#/TS),
    /// чтобы подсказка оставалась читаемой. Record'ы текущего модуля — без
    /// префикса модуля (как в исходнике).
    /// </summary>
    private string TypeDisplayName(Type t)
    {
        switch (t)
        {
            // Примитивы печатают себя сами — «Число»/«Строка»/… (см. PrimitiveType.ToString).
            case PrimitiveType p: return p.ToString();
            // R7: литеральный тип показывается литералом: `"pickup"`.
            case LiteralType lit: return $"\"{lit.Value}\"";
            case ArrayType at: return $"Массив<{TypeDisplayName(at.Element)}>";
            case MapType mt: return $"Соответствие<{TypeDisplayName(mt.Key)}, {TypeDisplayName(mt.Value)}>";
            case RecordType rt: return TypeText.RecordName(rt.Name, _module.ModuleName);
            case ValueTableType vt: return $"ТаблицаЗначений<{TypeDisplayName(vt.Row)}>";
            case QuerySelectionType qs: return $"ВыборкаИзРезультатаЗапроса<{TypeDisplayName(qs.Row)}>";
            // P2-15i: результат запроса и дерево по группировкам — схема в
            // угловых скобках, как у таблицы и выборки.
            case QueryResultType qr: return $"{QueryResultType.RegistryName}<{TypeDisplayName(qr.Row)}>";
            case TreeValueType tv: return $"{TreeValueType.RegistryName}<{TypeDisplayName(tv.Row)}>";
            case TreeRowType tr: return $"{TreeRowType.RegistryName}<{TypeDisplayName(tr.Row)}>";
            case TreeRowCollectionType tc:
                return $"{TreeRowCollectionType.RegistryName}<{TypeDisplayName(tc.Row)}>";
            // P2-16c: коллекция метаданных одного вида — вид в угловых скобках.
            case MetadataCollectionType mc:
                return $"{MetadataCollectionType.RegistryName}<{mc.ElementType.QualifiedName}>";
            case StructType: return "Структура";
            case PlatformType pt: return pt.Name;
            case UnionType u: return FormatUnion(u);
            default:
                return t.ToString();
        }
    }

    /// <summary>
    /// Компактное отображение union: общий префикс NamedType/PlatformType-альтернатив
    /// (<c>СправочникСсылка</c>) выносится за скобки, длинные имена обрезаются.
    /// </summary>
    private string FormatUnion(UnionType u)
    {
        var alts = u.Alternatives;

        // Полные имена альтернатив (NamedType → QualifiedName, PlatformType → Name).
        var fullNames = alts.Select(a => a switch
        {
            NamedType nt => nt.QualifiedName,
            PlatformType pt => pt.Name,
            _ => null,
        }).ToList();

        string? prefix = null;
        if (alts.Count > 2 && fullNames.All(n => n is not null))
        {
            var first = fullNames[0]!;
            var dot = first.LastIndexOf('.');
            if (dot > 0 && fullNames.All(n => n!.Length > dot
                && n[..dot].Equals(first[..dot], StringComparison.OrdinalIgnoreCase)))
            {
                prefix = first[..dot];
            }
        }

        var shown = Math.Min(alts.Count, MaxShownUnionAlternatives - 1);
        var parts = alts.Take(shown).Select((a, i) =>
        {
            var name = prefix is not null && fullNames[i] is { } fn
                ? fn[(prefix.Length + 1)..]
                : TypeDisplayName(a);
            return Truncate(name);
        });

        var joined = string.Join(" | ", parts);
        if (alts.Count > shown)
            joined += $" | … (+{alts.Count - shown})";

        return prefix is null ? joined : $"{prefix}.<{joined}>";
    }

    /// <summary>Обрезает длинное имя типа до <see cref="MaxTypeNameLength"/> символов.</summary>
    private static string Truncate(string name)
        => name.Length <= MaxTypeNameLength
            ? name
            : name[..(MaxTypeNameLength - 1)] + "…";

    private (string Signature, List<(int Start, int End)> Ranges) BuildSignatureWithRanges(
        string name, FunctionType ft, IReadOnlyList<string>? paramNames = null,
        IReadOnlyList<ExprAst?>? defaults = null)
    {
        var sb = new StringBuilder();
        sb.Append(name).Append('(');
        var ranges = new List<(int Start, int End)>();
        for (var i = 0; i < ft.Parameters.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            var start = sb.Length;
            sb.Append(ParamName(paramNames, i)).Append(": ").Append(TypeDisplayName(ft.Parameters[i]));
            if (defaults is not null && i < defaults.Count && defaults[i] is { } dv)
                sb.Append(" = ").Append(DefaultText(dv));
            ranges.Add((start, sb.Length));
        }
        sb.Append("): ").Append(TypeDisplayName(ft.Return));
        return (sb.ToString(), ranges);
    }

    private static string ParamName(IReadOnlyList<string>? names, int i)
        => names is not null && i < names.Count ? names[i] : $"a{i}";
}
