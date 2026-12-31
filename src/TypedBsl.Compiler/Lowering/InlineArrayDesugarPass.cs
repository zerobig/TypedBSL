using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// Разворачивает литералы массивов:
///
///   [a, b, c]              →  __typedbsl_array_3(a, b, c)   (без prologue)
///   [a, ...arr, b]         →  prologue + temp-переменная    (со spread)
///
/// Fast path (без spread) — компактный CallExprAst, работает в любой позиции выражения.
/// Spread path — prologue injection (паттерн Defunctionalizer/LambdaMaterializer):
/// генерирует `__r = Новый Массив; __r.Добавить(...); __typedbsl_append(__r, arr);`
/// перед текущим statement'ом, подставляет temp-переменную вместо литерала.
///
/// Prologue нельзя вставить в:
///   - условие Если/Пока/ИначеЕсли (вычисляется условно/циклично);
///   - границы Для (вычисляется циклично);
///   - ветви тернарного оператора (вычисляется условно).
/// В этих позициях spread-литерал даёт диагностику.
///
/// Исполняется ПЕРВЫМ в пайплайне: до UfcsDesugar, SemanticAnalyze и т.д.
/// </summary>
public sealed class InlineArrayDesugarPass : ILoweringPass
{
    public string Name => "Inline Array Desugar";

    public PassResult Run(ModuleAst module, PassContext context)
        => new InlineArrayDesugarer(module).Run();
}

internal sealed class InlineArrayDesugarer
{
    private readonly ModuleAst _module;
    private readonly Dictionary<(int Length, MethodContext Ctx), string> _helpersByKey = new();
    private readonly HashSet<MethodContext> _appendHelperContexts = new();
    private readonly List<FuncDeclAst> _newHelpers = new();
    private readonly List<Diagnostic> _diagnostics = new();
    private MethodContext _currentContext = MethodContext.Server;
    private int _tempCounter;

    public InlineArrayDesugarer(ModuleAst module) => _module = module;

    public PassResult Run()
    {
        var existing = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var f in _module.Declarations) existing.Add(f.Name);

        var newDecls = new List<FuncDeclAst>(_module.Declarations.Count);
        foreach (var f in _module.Declarations)
        {
            _currentContext = f.Context;
            newDecls.Add(f with { Body = RewriteBlock(f.Body) });
        }

        _currentContext = _module.DefaultContext;
        var newTopLevel = RewriteBlock(_module.TopLevelStatements);

        foreach (var h in _newHelpers)
        {
            if (!existing.Add(h.Name))
                _diagnostics.Add(new Diagnostic(h.Span,
                    $"Сгенерированный хелпер '{h.Name}' конфликтует с существующей функцией модуля.",
                    DiagnosticSeverity.Error, DiagnosticCodes.GeneratedNameConflict));
            else
                newDecls.Add(h);
        }

        return new PassResult(_module with
        {
            Declarations = newDecls,
            TopLevelStatements = newTopLevel,
        }, _diagnostics.ToArray());
    }

    // ───────────── statements ─────────────

    private BlockStmtAst RewriteBlock(BlockStmtAst block)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements)
        {
            var prologue = new List<StmtAst>();
            var newStmt = RewriteStmt(s, prologue);
            stmts.AddRange(prologue);
            if (newStmt is not null) stmts.Add(newStmt);
        }
        return block with { Statements = stmts };
    }

    private StmtAst? RewriteStmt(StmtAst stmt, List<StmtAst> prologue)
    {
        switch (stmt)
        {
            case AssignmentStmtAst a:
                return a with
                {
                    Target = RewriteExpr(a.Target, prologue),
                    Value = RewriteExpr(a.Value, prologue),
                };
            case CallStmtAst c:
                return c with { Call = (CallExprAst)RewriteExpr(c.Call, prologue) };
            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : RewriteExpr(r.Value, prologue) };
            case IfStmtAst i:
                {
                    var cp = new List<StmtAst>();
                    var newCond = RewriteExpr(i.Condition, cp);
                    if (cp.Count > 0)
                        Error(i.Condition.Span,
                            "Spread-литерал в условии 'Если' не поддерживается. Вынесите в переменную.");
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (cond, body) in i.ElseIfs)
                    {
                        var ep = new List<StmtAst>();
                        var newEic = RewriteExpr(cond, ep);
                        if (ep.Count > 0)
                            Error(cond.Span, "Spread-литерал в условии 'ИначеЕсли' не поддерживается.");
                        newElseIfs.Add((newEic, RewriteBlock(body)));
                    }
                    return i with
                    {
                        Condition = newCond,
                        ThenBody = RewriteBlock(i.ThenBody),
                        ElseIfs = newElseIfs,
                        ElseBody = i.ElseBody is null ? null : RewriteBlock(i.ElseBody),
                    };
                }
            case WhileStmtAst w:
                {
                    var cp = new List<StmtAst>();
                    var newCond = RewriteExpr(w.Condition, cp);
                    if (cp.Count > 0)
                        Error(w.Condition.Span, "Spread-литерал в условии 'Пока' не поддерживается.");
                    return w with { Condition = newCond, Body = RewriteBlock(w.Body) };
                }
            case ForStmtAst f:
                {
                    var fp = new List<StmtAst>();
                    var tp = new List<StmtAst>();
                    var newFrom = RewriteExpr(f.From, fp);
                    var newTo = RewriteExpr(f.To, tp);
                    if (fp.Count > 0 || tp.Count > 0)
                        Error(f.Span, "Spread-литерал в границах 'Для' не поддерживается.");
                    return f with { From = newFrom, To = newTo, Body = RewriteBlock(f.Body) };
                }
            case ForEachStmtAst fe:
                return fe with
                {
                    In = RewriteExpr(fe.In, prologue),
                    Body = RewriteBlock(fe.Body),
                };
            case TryStmtAst t:
                return t with { TryBody = RewriteBlock(t.TryBody), ExceptBody = RewriteBlock(t.ExceptBody) };
            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : RewriteExpr(ra.Value, prologue) };
            case ExecuteStmtAst ex:
                return ex with { Arg = RewriteExpr(ex.Arg, prologue) };
            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = RewriteExpr(ah.Event, prologue),
                    Handler = RewriteExpr(ah.Handler, prologue),
                };
            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = RewriteExpr(rh.Event, prologue),
                    Handler = RewriteExpr(rh.Handler, prologue),
                };
            case WaitStmtAst ws:
                return ws with { Operand = RewriteExpr(ws.Operand, prologue) };
            case LabelStmtAst lbl:
                {
                    if (lbl.Inner is null) return lbl;
                    var ip = new List<StmtAst>();
                    var inner = RewriteStmt(lbl.Inner, ip);
                    if (ip.Count > 0)
                        Error(lbl.Span, "Spread-литерал в теле помеченного оператора не поддерживается.");
                    return lbl with { Inner = inner };
                }
            case BlockStmtAst b:
                return RewriteBlock(b);
            default:
                return stmt;
        }
    }

    // ───────────── expressions ─────────────

    private ExprAst RewriteExpr(ExprAst expr, List<StmtAst> prologue)
    {
        switch (expr)
        {
            case LiteralExprAst:
            case IdentifierExprAst:
                return expr;
            case ArrayLiteralExprAst arr:
                return DesugarArrayLiteral(arr, prologue);
            case StructLiteralExprAst s:
                // Z1: литерал структуры разворачивает InlineStructDesugarPass
                // (он идёт после нас), но значения его полей могут содержать
                // литералы массивов (`{...К.Проба, Проверки: [...К.Проба.Проверки, Ф]}`).
                // Раньше структура проваливалась в default() вместе с вложенными
                // выражениями, и массив со spread молча становился `Неопределено`.
                return RewriteStructLiteralFields(s, prologue);
            case MemberAccessExprAst m:
                return m with { Target = RewriteExpr(m.Target, prologue) };
            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = RewriteExpr(ix.Target, prologue),
                    Index = RewriteExpr(ix.Index, prologue),
                };
            case CallExprAst c:
                return c with
                {
                    Target = RewriteExpr(c.Target, prologue),
                    Arguments = c.Arguments
                        .Select(a => a is null ? null : RewriteExpr(a, prologue))
                        .ToList(),
                };
            case BinaryExprAst b:
                return b with
                {
                    Left = RewriteExpr(b.Left, prologue),
                    Right = RewriteExpr(b.Right, prologue),
                };
            case UnaryExprAst u:
                return u with { Operand = RewriteExpr(u.Operand, prologue) };
            case TernaryExprAst t:
                {
                    var cp = new List<StmtAst>();
                    var newCond = RewriteExpr(t.Condition, cp);
                    var tp = new List<StmtAst>();
                    var newThen = RewriteExpr(t.Then, tp);
                    var ep = new List<StmtAst>();
                    var newElse = RewriteExpr(t.Else, ep);
                    if (tp.Count > 0 || ep.Count > 0)
                    {
                        Error(t.Span, "Spread-литерал в ветви тернарного оператора не поддерживается.");
                        return t;
                    }
                    prologue.AddRange(cp);
                    return t with { Condition = newCond, Then = newThen, Else = newElse };
                }
            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : RewriteExpr(n.TypeExpr, prologue),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : RewriteExpr(a, prologue))
                        .ToList(),
                };
            case WaitExprAst w:
                return w with { Operand = RewriteExpr(w.Operand, prologue) };
            case LambdaExprAst lam:
                {
                    if (lam.BlockBody is not null)
                    {
                        var newBlock = RewriteBlock(lam.BlockBody);
                        return lam with { BlockBody = newBlock };
                    }
                    // В лямбду-выражение пролог вставить некуда (`x => [0, ...x]`):
                    // temp остался бы необъявленным. Диагностика — как для условий
                    // и ветвей тернарника; лечится блочным телом.
                    var bodyPrologue = new List<StmtAst>();
                    var newBody = RewriteExpr(lam.Body, bodyPrologue);
                    if (bodyPrologue.Count > 0)
                        Error(lam.Span,
                            "Spread-литерал в лямбде-выражении не поддерживается. " +
                            "Сделайте тело блочным: '(x) => { Возврат [...]; }'.");
                    return lam with { Body = newBody };
                }
            default:
                return expr;
        }
    }

    /// <summary>
    /// Z1: поля литерала структуры — те же выражения, что и везде: литерал
    /// массива (в т.ч. со spread) должен быть развёрнут до того, как до него
    /// дойдёт <see cref="InlineStructDesugarPass"/>. Пролог уходит в тот же
    /// statement (литерал — часть его выражения), порядок вычисления сохраняется.
    /// </summary>
    private ExprAst RewriteStructLiteralFields(StructLiteralExprAst s, List<StmtAst> prologue)
        => s with
        {
            Fields = s.Fields.Select(f => f switch
            {
                NamedStructFieldAst nf => nf with { Value = RewriteExpr(nf.Value, prologue) },
                SpreadStructFieldAst sf => sf with { Value = RewriteExpr(sf.Value, prologue) },
                _ => f,
            }).ToList(),
        };

    private ExprAst DesugarArrayLiteral(ArrayLiteralExprAst arr, List<StmtAst> prologue)
    {
        // Пустой литерал [] → Новый Массив.
        // Helper __typedbsl_array_0() — избыточная обёртка. В отличие от [X, Y, ...],
        // здесь нет ни элементов для добавления, ни spread'а. Семантически это
        // литерал с известным типом (ArrayType, проверен семантикой раньше).
        if (arr.Elements.Count == 0)
            return new NewExprAst(
                arr.Span,
                new QualifiedName(new[] { "Массив" }),
                TypeExpr: null,
                Arguments: Array.Empty<ExprAst?>());

        var rewritten = new List<ArrayElementAst>(arr.Elements.Count);
        foreach (var el in arr.Elements)
            rewritten.Add(el with { Value = RewriteExpr(el.Value, prologue) });

        var hasSpread = rewritten.Any(e => e.IsSpread);

        if (!hasSpread)
        {
            var helperName = GetOrCreateArrayHelper(arr.Elements.Count, arr.Span);
            return new CallExprAst(arr.Span,
                new IdentifierExprAst(arr.Span, helperName),
                rewritten.Select(e => (ExprAst?)e.Value).ToList());
        }

        var tempName = $"__arr_{_tempCounter++}";
        var tempId = new IdentifierExprAst(arr.Span, tempName);

        prologue.Add(new AssignmentStmtAst(arr.Span, tempId,
            new NewExprAst(arr.Span, new QualifiedName(new[] { "Массив" }), null,
                Array.Empty<ExprAst?>())));

        foreach (var el in rewritten)
        {
            if (el.IsSpread)
            {
                var appendName = GetOrCreateAppendHelper(el.Span);
                prologue.Add(new CallStmtAst(el.Span,
                    new CallExprAst(el.Span,
                        new IdentifierExprAst(el.Span, appendName),
                        new List<ExprAst?> { tempId, el.Value })));
            }
            else
            {
                prologue.Add(new CallStmtAst(el.Span,
                    new CallExprAst(el.Span,
                        new MemberAccessExprAst(el.Span, tempId, "Добавить"),
                        new List<ExprAst?> { el.Value })));
            }
        }

        return tempId;
    }

    // ───────────── helpers (per-context) ─────────────

    private string GetOrCreateArrayHelper(int length, SourceSpan span)
    {
        var key = (length, _currentContext);
        if (_helpersByKey.TryGetValue(key, out var existing)) return existing;
        var helperName = GeneratedNames.WithContextSuffix(
            $"{GeneratedNames.ArrayPrefix}{length}", _currentContext.Suffix());
        _helpersByKey[key] = helperName;
        _newHelpers.Add(BuildArrayHelper(helperName, length, span, _currentContext));
        return helperName;
    }

    private string GetOrCreateAppendHelper(SourceSpan span)
    {
        var helperName = GeneratedNames.WithContextSuffix(
            GeneratedNames.Append, _currentContext.Suffix());
        if (_appendHelperContexts.Add(_currentContext))
            _newHelpers.Add(BuildAppendHelper(helperName, span, _currentContext));
        return helperName;
    }

    private static FuncDeclAst BuildArrayHelper(string name, int length, SourceSpan span, MethodContext ctx)
    {
        var paramNames = Enumerable.Range(0, length).Select(i => $"__e{i}").ToList();
        var params_ = paramNames.Select(n => new ParamAst(span, n, null, null, ByVal: false)).ToList();
        var stmts = new List<StmtAst>();
        var resultVar = new IdentifierExprAst(span, "__r");
        stmts.Add(new AssignmentStmtAst(span, resultVar,
            new NewExprAst(span, new QualifiedName(new[] { "Массив" }), null,
                Array.Empty<ExprAst?>())));
        foreach (var p in paramNames)
            stmts.Add(new CallStmtAst(span,
                new CallExprAst(span,
                    new MemberAccessExprAst(span, resultVar, "Добавить"),
                    new List<ExprAst?> { new IdentifierExprAst(span, p) })));
        stmts.Add(new ReturnStmtAst(span, resultVar));

        return new FuncDeclAst(span, name, params_,
            Array.Empty<VarDeclAst>(), ReturnType: null,
            Body: new BlockStmtAst(span, stmts),
            IsFunction: true, IsExport: false, IsAsync: false,
            CompilerDirectives: Array.Empty<string>(), Context: ctx);
    }

    private static FuncDeclAst BuildAppendHelper(string name, SourceSpan span, MethodContext ctx)
    {
        var target = new IdentifierExprAst(span, "__target");
        var source = new IdentifierExprAst(span, "__source");
        var elVar = "el";
        var loopBody = new BlockStmtAst(span, new[]
        {
            (StmtAst)new CallStmtAst(span,
                new CallExprAst(span,
                    new MemberAccessExprAst(span, target, "Добавить"),
                    new List<ExprAst?> { new IdentifierExprAst(span, elVar) })),
        });
        return new FuncDeclAst(span, name,
            new List<ParamAst>
            {
                new(span, "__target", null, null, ByVal: false),
                new(span, "__source", null, null, ByVal: false),
            },
            Array.Empty<VarDeclAst>(), ReturnType: null,
            Body: new BlockStmtAst(span, new[] { (StmtAst)new ForEachStmtAst(span, elVar, SourceSpan.None, source, loopBody) }),
            IsFunction: false, IsExport: false, IsAsync: false,
            CompilerDirectives: Array.Empty<string>(), Context: ctx);
    }

    /// <summary>Все диагностики этого прохода — «конструкция не поддерживается
    /// в этой позиции» (spread/лямбда), см.
    /// <see cref="DiagnosticCodes.UnsupportedFeature"/>.</summary>
    private void Error(SourceSpan span, string message)
        => _diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Error,
            DiagnosticCodes.UnsupportedFeature));
}
