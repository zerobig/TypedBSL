using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Lowering;
using TypedBsl.Compiler.Semantics.Platform;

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
public sealed class TypeInfoProvider
{
    private static readonly IAstPass[] QueryPipeline = new IAstPass[]
    {
        new LetDesugarPass(),
        new UfcsDesugarPass(),
        // MatchDesugarPass НЕ включаем: он превращает CaseExprAst в If-цепочку
        // ДО Analyze, и тогда TypeOfCase/CheckCaseExhaustive не вызываются —
        // exhaustive checking в LSP не работает. TypeOfCase сам обрабатывает
        // CaseExprAst (narrowing в ветках, exhaustive), desugar не нужен.
    };

    private readonly SemanticAnalyzer _analyzer;
    private readonly ModuleAst _module;
    private readonly Func<string, IReadOnlyCollection<string>?>? _knownPlatformNames;

    public IReadOnlyList<Diagnostic> Diagnostics { get; }

    /// <param name="knownPlatformNames">
    /// P2-11a: делегат «root name → известные имена» (Справочники → [...],
    /// Документы → [...]). Передаётся из LSP-слоя (KnownPlatformNames).
    /// <c>null</c> — без root completion (как сейчас).
    /// </param>
    public TypeInfoProvider(
        ModuleAst module,
        bool strict = false,
        ProjectContext? project = null,
        string? dispatcherModuleName = null,
        Func<string, IReadOnlyCollection<string>?>? knownPlatformNames = null)
    {
        _knownPlatformNames = knownPlatformNames;
        var passCtx = new PassContext(
            strict, ModuleKind.Server, sourceText: null, project, dispatcherModuleName);
        var diags = new List<Diagnostic>();
        var current = module;
        foreach (var pass in QueryPipeline)
        {
            var r = pass.Run(current, passCtx);
            diags.AddRange(r.Diagnostics);
            current = r.Module;
            if (diags.Any(d => d.Severity == DiagnosticSeverity.Error)) break;
        }
        _module = current;

        _analyzer = new SemanticAnalyzer(strict, project, dispatcherModuleName);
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
        if (node is null) return null;
        return _analyzer.TryGetType(node.Span);
    }

    /// <summary>
    /// Сигнатура платформенной функции/метода под cursor, либо <c>null</c>.
    /// Работает для <c>CallExprAst</c>: <c>СтрДлина("x")</c> → сигнатура функции;
    /// <c>arr.Добавить(x)</c> → сигнатура метода.
    /// </summary>
    public string? GetSignatureAtPosition(int line, int col)
    {
        var node = AstQuery.NodeAtPosition(_module, line, col)
                ?? AstQuery.NodeAtPosition(_module, line, col - 1);
        if (node is not CallExprAst call) return null;

        // Глобальная функция: СтрДлина(...)
        if (call.Target is IdentifierExprAst id
            && PlatformFunctionRegistry.TryGet(id.Name, out var fn))
            return fn.Signature;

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

            // User Record: генерим из FunctionType (имён параметров нет).
            if (objType is RecordType rt)
            {
                var method = rt.GetMethod(m.Member);
                if (method is not null)
                {
                    var parts = method.Parameters
                        .Select((p, i) => $"a{i}: {p}");
                    return $"{m.Member}({string.Join(", ", parts)}): {method.Return}";
                }
            }

            // Platform-метод.
            if (objType is not null
                && NormalizePlatformName(objType) is { } pn
                && PlatformTypeRegistry.TryGet(pn, out var pt)
                && pt.Methods.TryGetValue(m.Member, out var pm))
                return pm.Signature;
        }

        return null;
    }

    private static string? NormalizePlatformName(Type t) => t switch
    {
        ArrayType => "Массив",
        MapType => "Соответствие",
        StructType => "Структура",
        NamedType nt => nt.QualifiedName,
        RecordType rt when rt.Name.Contains('.') =>
            rt.Name[(rt.Name.IndexOf('.') + 1)..],  // "СправочникСсылка.X" → уже RecordType, не сюда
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
    /// <b>Не поддерживается</b> (MVP): cursor после <c>P.</c> без member
    /// (buffer не парсится — `P.` невалидный синтаксис). Error recovery — P4-21.
    /// </summary>
    public IReadOnlyList<MemberInfo> GetMemberCompletionsAtPosition(int line, int col)
    {
        var node = AstQuery.NodeAtPosition(_module, line, col)
                ?? AstQuery.NodeAtPosition(_module, line, col - 1);

        ExprAst? baseExpr = node switch
        {
            MemberAccessExprAst ma => ma.Target,
            CallExprAst { Arguments.Count: 0 } call => call.Target,
            CallStmtAst { Call: CallExprAst { Arguments.Count: 0 } c } => c.Target,
            // `X = Y.|` — trailing dot в assignment: `Assignment.Value = Ident(Y)`.
            AssignmentStmtAst { Value: IdentifierExprAst _id } => _id,
            // `X = Y.|` где Y — переменная (не root). Тот же путь.
            IdentifierExprAst _id => _id,
            _ => null,
        };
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

        var baseType = _analyzer.TypeOf(baseExpr, scope);
        return TypeMembers.MembersOf(baseType).ToList();
    }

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
                }));
            }
            current = current.Parent;
        }
        return result;
    }

    /// <summary>
    /// Signature help для вызова под cursor. <c>СтрДлина(|)</c>,
    /// <c>СтрДлина("abc"|)</c>, <c>arr.Добавить(|)</c>.
    /// Возвращает <c>null</c>, если cursor не в <c>CallExprAst</c>.
    /// </summary>
    public SignatureHelpData? GetSignatureHelpAtPosition(int line, int col)
    {
        var call = AstQuery.FindDeepestCallAtPosition(_module, line, col);
        if (call is null) return null;

        var activeParam = CountArgumentsBefore(call, line, col);
        var scope = _analyzer.GetScopeAtPosition(_module, line, Math.Max(0, col - 1))
                 ?? _analyzer.GetScopeAtPosition(_module, line, col);

        return BuildSignatureHelp(call, activeParam, scope);
    }

    private SignatureHelpData? BuildSignatureHelp(
        CallExprAst call, int activeParam, Scope? scope)
    {
        // Глобальная функция
        if (call.Target is IdentifierExprAst id
            && PlatformFunctionRegistry.TryGet(id.Name, out var fn))
        {
            var ps = fn.Params
                .Select(p => new SignatureParameterInfo(p.Name, p.TypeName, p.IsOptional, p.Default))
                .ToList();
            return new SignatureHelpData(fn.Signature, ps, ClampActive(activeParam, ps.Count));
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
                    var ps = method.Parameters
                        .Select((p, i) => new SignatureParameterInfo(
                            $"a{i}", p.ToString(), false, null))
                        .ToList();
                    var sig = BuildRecordSignature(m.Member, method);
                    return new SignatureHelpData(sig, ps, ClampActive(activeParam, ps.Count));
                }
            }

            if (objType is not null
                && NormalizePlatformName(objType) is { } pn
                && PlatformTypeRegistry.TryGet(pn, out var pt)
                && pt.Methods.TryGetValue(m.Member, out var pm))
            {
                var ps = pm.Params
                    .Select(p => new SignatureParameterInfo(p.Name, p.TypeName, p.IsOptional, p.Default))
                    .ToList();
                return new SignatureHelpData(pm.Signature, ps, ClampActive(activeParam, ps.Count));
            }
        }

        return null;
    }

    private static int CountArgumentsBefore(CallExprAst call, int line, int col)
    {
        var count = 0;
        foreach (var arg in call.Arguments)
        {
            if (arg is null) continue;
            if (arg.Span.EndLine < line
                || (arg.Span.EndLine == line && arg.Span.EndColumn < col))
                count++;
            else
                break;
        }
        return count;
    }

    private static int ClampActive(int active, int total)
        => total == 0 ? 0 : Math.Min(active, total - 1);

    private static string BuildRecordSignature(string name, FunctionType ft)
    {
        var parts = ft.Parameters
            .Select((p, i) => $"a{i}: {p}");
        return $"{name}({string.Join(", ", parts)}): {ft.Return}";
    }
}