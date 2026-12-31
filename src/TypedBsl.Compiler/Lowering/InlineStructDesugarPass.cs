using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// Разворачивает литералы структур:
///
///   {a: 1, b: 2}          →  Новый Структура("a, b", 1, 2)         (fast path)
///   {...base, a: 2}       →  prologue + temp-переменная            (spread path)
///
/// Fast path — только когда нет spread-полей. Включает compile-time
/// проверку дублей ключей: <c>{a: 1, a: 2}</c> — ошибка компиляции.
///
/// Spread path — prologue injection: temp-переменная + <c>__typedbsl_struct_set</c>
/// для каждого поля и <c>Для Каждого</c> над каждым spread-источником.
/// Семантика "last wins" (JS-семантика object spread).
///
/// Контекст: helper <c>__typedbsl_struct_set</c> генерируется по одному на
/// каждый <see cref="MethodContext"/>, в котором встречается spread. Имя
/// получает суффикс: <c>__typedbsl_struct_set_client</c>,
/// <c>__typedbsl_struct_set_server_nocontext</c>, для Server — без суффикса.
///
/// Ограничения:
///   - prologue не вставляется в condition/ternary-ветви — диагностика;
///   - ключи-ключевые слова (Функция, Если, ...) требуют кавычек: {"Функция": 1};
///   - spread ожидает Структуру; тип <c>Не Структура</c> даст runtime-ошибку.
/// </summary>
public sealed class InlineStructDesugarPass : ILoweringPass
{
    public string Name => "Inline Struct Desugar";

    public PassResult Run(ModuleAst module, PassContext context)
        => new InlineStructDesugarer(module).Run();
}

internal sealed class InlineStructDesugarer
{
    private readonly ModuleAst _module;
    private readonly List<Diagnostic> _diagnostics = new();
    private readonly HashSet<MethodContext> _structSetContexts = new();
    private readonly List<FuncDeclAst> _newHelpers = new();
    private MethodContext _currentContext = MethodContext.Server;
    private int _tempCounter;

    public InlineStructDesugarer(ModuleAst module) => _module = module;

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
                            "Spread-структура в условии 'Если' не поддерживается. " +
                            "Вынесите литерал в переменную.");
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (cond, body) in i.ElseIfs)
                    {
                        var ep = new List<StmtAst>();
                        var newEic = RewriteExpr(cond, ep);
                        if (ep.Count > 0)
                            Error(cond.Span,
                                "Spread-структура в условии 'ИначеЕсли' не поддерживается.");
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
                        Error(w.Condition.Span,
                            "Spread-структура в условии 'Пока' не поддерживается.");
                    return w with { Condition = newCond, Body = RewriteBlock(w.Body) };
                }

            case ForStmtAst f:
                {
                    var fp = new List<StmtAst>();
                    var tp = new List<StmtAst>();
                    var newFrom = RewriteExpr(f.From, fp);
                    var newTo = RewriteExpr(f.To, tp);
                    if (fp.Count > 0 || tp.Count > 0)
                        Error(f.Span,
                            "Spread-структура в границах 'Для' не поддерживается.");
                    return f with { From = newFrom, To = newTo, Body = RewriteBlock(f.Body) };
                }

            case ForEachStmtAst fe:
                return fe with
                {
                    In = RewriteExpr(fe.In, prologue),
                    Body = RewriteBlock(fe.Body),
                };

            case TryStmtAst t:
                return t with
                {
                    TryBody = RewriteBlock(t.TryBody),
                    ExceptBody = RewriteBlock(t.ExceptBody),
                };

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
                        Error(lbl.Span,
                            "Spread-структура в теле помеченного оператора не поддерживается.");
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

            case StructLiteralExprAst s:
                return DesugarStructLiteral(s, prologue);

            case ArrayLiteralExprAst arr:
                // Литерал массива к этому моменту уже развёрнут
                // InlineArrayDesugarPass — в том числе внутри полей литералов
                // структур (Z1: `{...X, Поле: [...X.Поле, Ф]}`). Оставшийся
                // литерал — дыра в InlineArrayDesugar: кодогенератор скажет об
                // этом internal-диагностикой. Но в элементы всё равно заходим:
                // внутри массива может остаться структура со spread.
                return arr with
                {
                    Elements = arr.Elements
                        .Select(e => e with { Value = RewriteExpr(e.Value, prologue) })
                        .ToList(),
                };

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
                        Error(t.Span,
                            "Spread-структура в ветви тернарного оператора не поддерживается. " +
                            "Вынесите литерал в переменную.");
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
                    // В лямбду-выражение пролог вставить некуда (`x => {...x, a: 1}`):
                    // temp остался бы необъявленным. Диагностика — как для условий
                    // и ветвей тернарника; лечится блочным телом.
                    var bodyPrologue = new List<StmtAst>();
                    var newBody = RewriteExpr(lam.Body, bodyPrologue);
                    if (bodyPrologue.Count > 0)
                        Error(lam.Span,
                            "Spread-структура в лямбде-выражении не поддерживается. " +
                            "Сделайте тело блочным: '(x) => { Возврат {...}; }'.");
                    return lam with { Body = newBody };
                }

            default:
                return expr;
        }
    }

    private ExprAst DesugarStructLiteral(StructLiteralExprAst s, List<StmtAst> prologue)
    {
        // 1. Рекурсивно обрабатываем значения полей (могут быть вложенные структуры)
        var rewritten = new List<StructFieldAst>(s.Fields.Count);
        foreach (var f in s.Fields)
        {
            switch (f)
            {
                case NamedStructFieldAst nf:
                    rewritten.Add(nf with { Value = RewriteExpr(nf.Value, prologue) });
                    break;
                case SpreadStructFieldAst sf:
                    rewritten.Add(sf with { Value = RewriteExpr(sf.Value, prologue) });
                    break;
            }
        }

        var hasSpread = rewritten.Any(f => f is SpreadStructFieldAst);

        // 2. Compile-time проверка дублей (только когда ключи статически известны)
        if (!hasSpread)
        {
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var nf in rewritten.OfType<NamedStructFieldAst>())
            {
                if (!seen.Add(nf.Key))
                    _diagnostics.Add(new Diagnostic(nf.Span,
                        $"Дублирующийся ключ {nf.Key} в литерале структуры.",
                        DiagnosticSeverity.Error, DiagnosticCodes.DuplicateStructKey));
            }
        }

        // 3. Fast path — без spread
        if (!hasSpread)
        {
            var values = new List<ExprAst?>();
            foreach (var f in rewritten)
            {
                var nf = (NamedStructFieldAst)f;
                values.Add(nf.Value);
            }

            var keyListStr = string.Join(", ", rewritten
                .OfType<NamedStructFieldAst>()
                .Select(nf => nf.Key.Trim('"')));
            var keyListLit = new LiteralExprAst(s.Span, "\"" + keyListStr + "\"", LiteralKind.String);

            var allArgs = new List<ExprAst?> { keyListLit };
            allArgs.AddRange(values);
            return new NewExprAst(s.Span, new QualifiedName(new[] { "Структура" }), null, allArgs);
        }

        // 4. Spread path — prologue + temp
        var tempName = $"__struct_{_tempCounter++}";
        var tempId = new IdentifierExprAst(s.Span, tempName);

        prologue.Add(new AssignmentStmtAst(s.Span, tempId,
            new NewExprAst(s.Span, new QualifiedName(new[] { "Структура" }), null,
                Array.Empty<ExprAst?>())));

        var setterName = GetOrCreateStructSetHelper(s.Span);

        foreach (var f in rewritten)
        {
            if (f is NamedStructFieldAst nf)
            {
                prologue.Add(new CallStmtAst(nf.Span,
                    new CallExprAst(nf.Span,
                        new IdentifierExprAst(nf.Span, setterName),
                        new List<ExprAst?>
                        {
                            tempId,
                            new LiteralExprAst(nf.Span, nf.Key, LiteralKind.String),
                            nf.Value,
                        })));
            }
            else if (f is SpreadStructFieldAst sf)
            {
                var keyVar = $"__k_{_tempCounter++}";
                var keyId = new IdentifierExprAst(sf.Span, keyVar);
                var setCall = new CallStmtAst(sf.Span,
                    new CallExprAst(sf.Span,
                        new IdentifierExprAst(sf.Span, setterName),
                        new List<ExprAst?>
                        {
                            tempId,
                            new MemberAccessExprAst(sf.Span, keyId, "Ключ"),
                            new MemberAccessExprAst(sf.Span, keyId, "Значение"),
                        }));
                var loop = new ForEachStmtAst(sf.Span, keyVar, SourceSpan.None, sf.Value,
                    new BlockStmtAst(sf.Span, new[] { (StmtAst)setCall }));
                prologue.Add(loop);
            }
        }

        return tempId;
    }

    // ───────────── helper (per-context) ─────────────

    private string GetOrCreateStructSetHelper(SourceSpan span)
    {
        var helperName = GeneratedNames.WithContextSuffix(
            GeneratedNames.StructSet, _currentContext.Suffix());
        if (_structSetContexts.Add(_currentContext))
            _newHelpers.Add(BuildStructSetHelper(helperName, span, _currentContext));
        return helperName;
    }

    private static FuncDeclAst BuildStructSetHelper(string name, SourceSpan span, MethodContext ctx)
    {
        // Процедура __typedbsl_struct_set[<ctx-suffix>](__target, __key, __value)
        //     Если __target.Свойство(__key) Тогда
        //         __target.Удалить(__key);
        //     КонецЕсли;
        //     __target.Вставить(__key, __value);
        // КонецПроцедуры

        var target = new IdentifierExprAst(span, "__target");
        var key = new IdentifierExprAst(span, "__key");
        var value = new IdentifierExprAst(span, "__value");

        var hasKey = new CallExprAst(span,
            new MemberAccessExprAst(span, target, "Свойство"),
            new List<ExprAst?> { key });

        var removeCall = new CallStmtAst(span,
            new CallExprAst(span,
                new MemberAccessExprAst(span, target, "Удалить"),
                new List<ExprAst?> { key }));

        var ifStmt = new IfStmtAst(
            span, hasKey,
            new BlockStmtAst(span, new[] { (StmtAst)removeCall }),
            Array.Empty<(ExprAst, BlockStmtAst)>(),
            ElseBody: null);

        var insertCall = new CallStmtAst(span,
            new CallExprAst(span,
                new MemberAccessExprAst(span, target, "Вставить"),
                new List<ExprAst?> { key, value }));

        return new FuncDeclAst(
            span,
            name,
            new List<ParamAst>
            {
                new(span, "__target", null, null, ByVal: false),
                new(span, "__key", null, null, ByVal: false),
                new(span, "__value", null, null, ByVal: false),
            },
            Array.Empty<VarDeclAst>(), ReturnType: null,
            Body: new BlockStmtAst(span, new[] { (StmtAst)ifStmt, (StmtAst)insertCall }),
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
