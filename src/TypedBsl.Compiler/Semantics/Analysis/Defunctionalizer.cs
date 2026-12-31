using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Lowering;

namespace TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// Устраняет Inline-лямбды из AST мономорфизацией. Каждая функция с
/// функциональным параметром (HoF) сохраняется в выходе как шаблон; для
/// каждой уникальной комбинации (HoF, набор Inline-лямбд) добавляется
/// специализированная функция без функциональных параметров.
///
/// Классификацию лямбд (Inline / Escape) предоставляет <see cref="LambdaClassification"/>
/// (результат <c>EscapeAnalysisPass</c>). Escape-лямбды — не забота этого прохода:
/// их материализует <c>LambdaMaterializer</c> (шаг 4).
///
/// Интринсики (Преобразовать/Фильтр/Свернуть) не трогаются — их inline-ит
/// кодогенератор.
/// </summary>
public sealed class Defunctionalizer
{
    private readonly LambdaClassification _classification;
    private readonly List<Diagnostic> _diagnostics = new();
    private readonly Dictionary<string, FuncDeclAst> _moduleFuncs = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _globalNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<SpecKey, string> _specs = new();
    private readonly Dictionary<LambdaExprAst, int> _lambdaIds = new(ReferenceEqualityComparer.Instance);
    private readonly List<FuncDeclAst> _specializations = new();
    private int _specCounter;
    private int _tempCounter;

    public Defunctionalizer(LambdaClassification classification)
        => _classification = classification;

    public (ModuleAst Lowered, IReadOnlyList<Diagnostic> Diagnostics) Lower(ModuleAst module)
    {
        Reset();

        foreach (var v in module.Variables) _globalNames.Add(v.Name);
        foreach (var f in module.Declarations)
        {
            _moduleFuncs[f.Name] = f;
            _globalNames.Add(f.Name);
        }

        // Все декларации, включая HoF-шаблоны, остаются в выходе.
        // Тела HoF с вызовами функциональных параметров остаются как есть;
        // RewriteHoFBodies (шаг 5) заменит `Ф(X)` на `__typedbsl_invoke(Ф, X)`.
        var keptDecls = new List<FuncDeclAst>();
        foreach (var f in module.Declarations)
            keptDecls.Add(ProcessFunction(f));

        var newTopLevel = ProcessBlock(module.TopLevelStatements, new HoFContext());
        keptDecls.AddRange(_specializations);

        var lowered = module with
        {
            Declarations = keptDecls,
            TopLevelStatements = newTopLevel,
        };
        return (lowered, _diagnostics.ToArray());
    }

    private void Reset()
    {
        _diagnostics.Clear();
        _moduleFuncs.Clear();
        _globalNames.Clear();
        _specs.Clear();
        _lambdaIds.Clear();
        _specializations.Clear();
        _specCounter = 0;
        _tempCounter = 0;
    }

    private static bool IsHof(FuncDeclAst f) => f.Params.Any(p => p.Type is FunctionTypeRef);

    // ───────────── Function-level rewrite ─────────────

    private FuncDeclAst ProcessFunction(FuncDeclAst f)
    {
        var functionalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in f.Params)
            if (p.Type is FunctionTypeRef) functionalNames.Add(p.Name);
        foreach (var v in f.LocalVars)
            if (v.Type is FunctionTypeRef) functionalNames.Add(v.Name);

        var ctx = new HoFContext { CurrentFuncFunctionalNames = functionalNames };
        var newBody = ProcessBlock(f.Body, ctx);
        return f with { Body = newBody };
    }

    /// <summary>
    /// HoF-контекст для тела block-лямбды. Параметры лямбды функционального
    /// типа становятся «функциональными параметрами текущей функции»: если
    /// внутри тела встретится `F(X)` где `F` — параметр, оно будет распознано
    /// как pass-through вызов. Bindings пустые — специализация вложенных
    /// лямбд не поддерживается в MVP, но и не требуется (block-лямбды всегда
    /// материализуются, а не инлайнятся).
    /// </summary>
    private static HoFContext LambdaContextFor(LambdaExprAst lam)
    {
        var functionalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var p in lam.Params)
            if (p.Type is FunctionTypeRef) functionalNames.Add(p.Name);
        return new HoFContext { CurrentFuncFunctionalNames = functionalNames };
    }

    // ───────────── Block / statement rewrite ─────────────

    private BlockStmtAst ProcessBlock(BlockStmtAst block, HoFContext ctx)
    {
        var newStmts = new List<StmtAst>(block.Statements.Count);
        foreach (var stmt in block.Statements)
        {
            var prologue = new List<StmtAst>();
            var rewritten = ProcessStmt(stmt, ctx, prologue);
            newStmts.AddRange(prologue);
            if (rewritten is not null) newStmts.Add(rewritten);
        }
        return block with { Statements = newStmts };
    }

    private StmtAst? ProcessStmt(StmtAst stmt, HoFContext ctx, List<StmtAst> prologue)
    {
        switch (stmt)
        {
            case AssignmentStmtAst a:
                return a with
                {
                    Target = ProcessExpr(a.Target, ctx, prologue),
                    Value = ProcessExpr(a.Value, ctx, prologue),
                };

            case CallStmtAst c:
                {
                    var processed = ProcessCallExpr(c.Call, ctx, prologue);
                    if (processed is CallExprAst newCall)
                        return c with { Call = newCall };
                    // Инлайн лямбды дал не-вызов — присваиваем в discard-переменную.
                    prologue.Add(new AssignmentStmtAst(
                        stmt.Span,
                        new IdentifierExprAst(stmt.Span, $"__discard_{_tempCounter++}"),
                        processed));
                    return null;
                }

            case ReturnStmtAst r:
                return r with { Value = r.Value is null ? null : ProcessExpr(r.Value, ctx, prologue) };

            case IfStmtAst i:
                {
                    var cond = ProcessExpr(i.Condition, ctx, prologue);
                    var thenB = ProcessBlock(i.ThenBody, ctx);
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (c0, b0) in i.ElseIfs)
                    {
                        var eipPrologue = new List<StmtAst>();
                        var newCond = ProcessExpr(c0, ctx, eipPrologue);
                        if (eipPrologue.Count > 0)
                            Error(c0.Span,
                                "Вызов функционального параметра в условии 'ИначеЕсли' " +
                                "с нетривиальными аргументами не поддерживается.",
                                DiagnosticCodes.UnsupportedFeature);
                        newElseIfs.Add((newCond, ProcessBlock(b0, ctx)));
                    }
                    var elseB = i.ElseBody is null ? null : ProcessBlock(i.ElseBody, ctx);
                    return i with
                    {
                        Condition = cond,
                        ThenBody = thenB,
                        ElseIfs = newElseIfs,
                        ElseBody = elseB,
                    };
                }

            case WhileStmtAst w:
                {
                    var condPrologue = new List<StmtAst>();
                    var newCond = ProcessExpr(w.Condition, ctx, condPrologue);
                    if (condPrologue.Count > 0)
                        Error(w.Condition.Span,
                            "Вызов функционального параметра в условии 'Пока' " +
                            "с нетривиальными аргументами не поддерживается.",
                            DiagnosticCodes.UnsupportedFeature);
                    return w with { Condition = newCond, Body = ProcessBlock(w.Body, ctx) };
                }

            case ForStmtAst f:
                {
                    var fromP = new List<StmtAst>();
                    var toP = new List<StmtAst>();
                    var newFrom = ProcessExpr(f.From, ctx, fromP);
                    var newTo = ProcessExpr(f.To, ctx, toP);
                    if (fromP.Count > 0 || toP.Count > 0)
                        Error(f.Span,
                            "Вызов функционального параметра в границах 'Для' не поддерживается.",
                            DiagnosticCodes.UnsupportedFeature);
                    return f with { From = newFrom, To = newTo, Body = ProcessBlock(f.Body, ctx) };
                }

            case ForEachStmtAst fe:
                return fe with
                {
                    In = ProcessExpr(fe.In, ctx, prologue),
                    Body = ProcessBlock(fe.Body, ctx),
                };

            case TryStmtAst t:
                return t with
                {
                    TryBody = ProcessBlock(t.TryBody, ctx),
                    ExceptBody = ProcessBlock(t.ExceptBody, ctx),
                };

            case RaiseStmtAst ra:
                return ra with { Value = ra.Value is null ? null : ProcessExpr(ra.Value, ctx, prologue) };

            case ExecuteStmtAst ex:
                return ex with { Arg = ProcessExpr(ex.Arg, ctx, prologue) };

            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = ProcessExpr(ah.Event, ctx, prologue),
                    Handler = ProcessExpr(ah.Handler, ctx, prologue),
                };

            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = ProcessExpr(rh.Event, ctx, prologue),
                    Handler = ProcessExpr(rh.Handler, ctx, prologue),
                };

            case WaitStmtAst ws:
                return ws with { Operand = ProcessExpr(ws.Operand, ctx, prologue) };

            case LabelStmtAst lbl:
                {
                    if (lbl.Inner is null) return lbl;
                    var innerPrologue = new List<StmtAst>();
                    var inner = ProcessStmt(lbl.Inner, ctx, innerPrologue);
                    if (innerPrologue.Count > 0)
                        Error(lbl.Span,
                            "Вызов функционального параметра в теле помеченного оператора " +
                            "не поддерживается.",
                            DiagnosticCodes.UnsupportedFeature);
                    return lbl with { Inner = inner };
                }

            case BlockStmtAst b:
                return ProcessBlock(b, ctx);

            case ContinueStmtAst:
            case BreakStmtAst:
            case GotoStmtAst:
            case VarDeclStmtAst:
            default:
                return stmt;
        }
    }

    // ───────────── Expression rewrite ─────────────

    private ExprAst ProcessExpr(ExprAst expr, HoFContext ctx, List<StmtAst> prologue)
    {
        switch (expr)
        {
            case LiteralExprAst:
                return expr;

            case IdentifierExprAst id:
                if (ctx.Bindings.ContainsKey(id.Name))
                    Error(id.Span,
                        $"Функциональный параметр '{id.Name}' используется как значение. " +
                        "Функциональные значения в качестве переменных не поддерживаются.",
                        DiagnosticCodes.UnsupportedFeature);
                return expr;

            case MemberAccessExprAst m:
                return m with { Target = ProcessExpr(m.Target, ctx, prologue) };

            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = ProcessExpr(ix.Target, ctx, prologue),
                    Index = ProcessExpr(ix.Index, ctx, prologue),
                };

            case CallExprAst c:
                return ProcessCallExpr(c, ctx, prologue);

            case BinaryExprAst b:
                return b with
                {
                    Left = ProcessExpr(b.Left, ctx, prologue),
                    Right = ProcessExpr(b.Right, ctx, prologue),
                };

            case UnaryExprAst u:
                return u with { Operand = ProcessExpr(u.Operand, ctx, prologue) };

            case TernaryExprAst t:
                {
                    var condP = new List<StmtAst>();
                    var newCond = ProcessExpr(t.Condition, ctx, condP);
                    var thenP = new List<StmtAst>();
                    var newThen = ProcessExpr(t.Then, ctx, thenP);
                    var elseP = new List<StmtAst>();
                    var newElse = ProcessExpr(t.Else, ctx, elseP);
                    if (thenP.Count > 0 || elseP.Count > 0)
                    {
                        Error(t.Span,
                            "Вызов функционального параметра в ветви тернарного оператора " +
                            "не поддерживается.",
                            DiagnosticCodes.UnsupportedFeature);
                        return t;
                    }
                    prologue.AddRange(condP);
                    return t with { Condition = newCond, Then = newThen, Else = newElse };
                }

            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : ProcessExpr(n.TypeExpr, ctx, prologue),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : ProcessExpr(a, ctx, prologue))
                        .ToList(),
                };

            case WaitExprAst w:
                return w with { Operand = ProcessExpr(w.Operand, ctx, prologue) };

            case LambdaExprAst lam:
                {
                    if (_classification.ModeOf(lam) == LambdaMode.Escape)
                    {
                        // Block-форма: обходим весь блок, чтобы inner HoF-вызовы внутри
                        // тела лямбды получили специализации до материализации.
                        if (lam.BlockBody is not null)
                        {
                            var newBlock = ProcessBlock(lam.BlockBody, LambdaContextFor(lam));
                            return lam with { BlockBody = newBlock };
                        }

                        // Expression-форма: как раньше
                        var newBody = ProcessExpr(lam.Body, ctx, prologue);
                        return lam with { Body = newBody };
                    }

                    Error(lam.Span,
                        "[internal] INLINE лямбда дошла до ProcessExpr вне позиции аргумента HoF. " +
                        "Проверьте escape-анализ или AST.",
                        DiagnosticCodes.InternalError);
                    return lam;
                }

            default:
                return expr;
        }
    }

    // ───────────── Call rewrite ─────────────

    private ExprAst ProcessCallExpr(CallExprAst c, HoFContext ctx, List<StmtAst> prologue)
    {
        // 1. Вызов функционального параметра из текущей специализации
        if (c.Target is IdentifierExprAst id && ctx.Bindings.TryGetValue(id.Name, out var binding))
            return InlineLambda(binding, c.Arguments, ctx, prologue);

        // 2. Вызов пользовательской HoF — специализация (если аргументы inline)
        if (c.Target is IdentifierExprAst hofId
            && _moduleFuncs.TryGetValue(hofId.Name, out var hofFunc)
            && IsHof(hofFunc))
            return ProcessHoFCall(hofFunc, c, ctx, prologue);

        // 3. Вызов интринсика — обрабатываем аргументы, лямбды оставляем как есть
        if (c.Target is IdentifierExprAst intrId && IntrinsicRegistry.TryGet(intrId.Name, out _))
        {
            var newArgs = new List<ExprAst?>(c.Arguments.Count);
            foreach (var arg in c.Arguments)
            {
                if (arg is null) { newArgs.Add(null); continue; }
                if (arg is LambdaExprAst lamArg)
                {
                    if (lamArg.BlockBody is not null)
                    {
                        var newBlock = ProcessBlock(lamArg.BlockBody, LambdaContextFor(lamArg));
                        newArgs.Add(lamArg with { BlockBody = newBlock });
                    }
                    else
                    {
                        var newBody = ProcessExpr(lamArg.Body, ctx, prologue);
                        newArgs.Add(lamArg with { Body = newBody });
                    }
                }
                else
                {
                    newArgs.Add(ProcessExpr(arg, ctx, prologue));
                }
            }
            return c with { Arguments = newArgs };
        }

        // 4. Обычный вызов: лямбда в аргументах — escape, передаём как есть
        //    (материализуется в шаге 4, пока диагностика придёт из кодогенератора).
        var finalArgs = new List<ExprAst?>(c.Arguments.Count);
        foreach (var arg in c.Arguments)
            finalArgs.Add(arg is null ? null : ProcessExpr(arg, ctx, prologue));
        return c with { Target = ProcessExpr(c.Target, ctx, prologue), Arguments = finalArgs };
    }

    // ───────────── HoF call → specialization ─────────────

    // Порядок guard-проверок важен:
    // 1. Block-форма → pass-through (runtime, не специализируем)
    // 2. Escape в HoF-позиции → [internal] (это баг escape-анализа)
    // 3. Capture functional param → error (не поддерживается)
    // 4. Иначе — специализация
    private ExprAst ProcessHoFCall(FuncDeclAst hof, CallExprAst call, HoFContext ctx, List<StmtAst> prologue)
    {
        if (call.Arguments.Count != hof.Params.Count)
        {
            Error(call.Span,
                $"Несовпадение числа аргументов в вызове '{hof.Name}': " +
                $"ожидается {hof.Params.Count}, передано {call.Arguments.Count}",
                DiagnosticCodes.WrongArgCount);
            return call;
        }

        var lambdaArgs = new List<LambdaExprAst>();
        var freeVarRefs = new List<IReadOnlyList<string>>();
        var processedArgs = new List<ExprAst?>(call.Arguments.Count);
        bool hasPassThrough = false;

        for (int i = 0; i < hof.Params.Count; i++)
        {
            var param = hof.Params[i];
            var arg = call.Arguments[i];
            if (arg is null)
            {
                processedArgs.Add(null);
                continue;
            }

            if (param.Type is FunctionTypeRef)
            {
                LambdaExprAst? lam = null;
                IReadOnlyList<string>? fvRefs = null;

                if (arg is LambdaExprAst direct)
                {
                    lam = direct;
                    fvRefs = FreeVarCollector.Collect(direct, _globalNames);
                }
                else if (arg is IdentifierExprAst argId
                         && ctx.Bindings.TryGetValue(argId.Name, out var bound))
                {
                    lam = bound.Lambda;
                    fvRefs = bound.CaptureNames;
                }

                // Проверяем обе переменные: они присваиваются вместе, но анализатор
                // этого не выводит из ветвлений выше.
                if (lam is null || fvRefs is null)
                {
                    // Не лямбда-литерал и не биндинг специализации: функциональное
                    // значение как результат выражения — параметр HoF (pass-through),
                    // поле-функция (`О.Ф`), ссылка на функцию модуля, локальная
                    // переменная. Значение уже существует в рантайме (материализуется
                    // в структуру), поэтому специализировать нечего: вызов остаётся
                    // как есть, а тело HoF-шаблона RewriteHoFBodies перепишет в
                    // __typedbsl_invoke.
                    hasPassThrough = true;
                    processedArgs.Add(ProcessExpr(arg, ctx, prologue));
                    continue;
                }

                // Block-лямбда: не специализируем. Pass-through — LambdaMaterializer её
                // материализует в runtime-структуру, RewriteHoFBodies перепишет вызов
                // функционального параметра в __typedbsl_invoke.
                if (lam.IsBlockBody)
                {
                    hasPassThrough = true;
                    processedArgs.Add(arg);
                    continue;
                }

                // Escape-лямбда в позиции HoF-аргумента: HoF экранирует
                // функциональный параметр (escape-анализ это увидел), значит
                // аргумент обязан существовать в рантайме — как и block-лямбда,
                // идёт pass-through без специализации.
                if (_classification.ModeOf(lam) == LambdaMode.Escape)
                {
                    hasPassThrough = true;
                    processedArgs.Add(ProcessExpr(arg, ctx, prologue));
                    continue;
                }

                foreach (var fv in fvRefs)
                {
                    if (ctx.Bindings.ContainsKey(fv))
                    {
                        Error(arg.Span,
                            $"Лямбда захватывает функциональный параметр '{fv}'. " +
                            "Вложенные функциональные значения не поддерживаются.",
                            DiagnosticCodes.UnsupportedFeature);
                        return call;
                    }
                }

                lambdaArgs.Add(lam);
                freeVarRefs.Add(fvRefs);
                processedArgs.Add(null);
            }
            else
            {
                processedArgs.Add(ProcessExpr(arg, ctx, prologue));
            }
        }

        if (hasPassThrough)
        {
            // Вызов остаётся как есть (с обработанными не-функциональными аргументами).
            // В базовом HoF-теле это валидно: callee перепишет свой вызов через
            // __typedbsl_invoke (шаг 5), и передача пройдёт как значение.
            return call with { Arguments = processedArgs };
        }

        var specName = GetOrCreateSpecialization(hof, lambdaArgs);

        var finalArgs = new List<ExprAst>();
        for (int i = 0; i < hof.Params.Count; i++)
            if (hof.Params[i].Type is not FunctionTypeRef && processedArgs[i] is { } pa)
                finalArgs.Add(pa);
        foreach (var fvSet in freeVarRefs)
            foreach (var fv in fvSet)
                finalArgs.Add(new IdentifierExprAst(call.Span, fv));

        return new CallExprAst(call.Span, new IdentifierExprAst(call.Span, specName), finalArgs);
    }

    // ───────────── Specialization construction ─────────────

    private string GetOrCreateSpecialization(FuncDeclAst hof, IReadOnlyList<LambdaExprAst> lambdaArgs)
    {
        var lambdaIds = lambdaArgs.Select(GetOrAssignLambdaId).ToList();
        var key = new SpecKey(hof.Name, lambdaIds);

        if (_specs.TryGetValue(key, out var existing)) return existing;

        var specName = $"{GeneratedNames.SpecPrefix}{Sanitize(hof.Name)}_{_specCounter++}";
        _specs[key] = specName;
        BuildSpecialization(hof, lambdaArgs, specName);
        return specName;
    }

    private void BuildSpecialization(FuncDeclAst hof, IReadOnlyList<LambdaExprAst> lambdaArgs, string specName)
    {
        var nonFuncParams = new List<ParamAst>();
        var captureParams = new List<ParamAst>();
        var bindings = new Dictionary<string, LambdaBinding>(StringComparer.OrdinalIgnoreCase);

        int lambdaIdx = 0;
        foreach (var p in hof.Params)
        {
            if (p.Type is FunctionTypeRef)
            {
                var lam = lambdaArgs[lambdaIdx];
                var freeVars = FreeVarCollector.Collect(lam, _globalNames);
                var captureNames = new List<string>(freeVars.Count);
                for (int i = 0; i < freeVars.Count; i++)
                {
                    var capName = $"{GeneratedNames.CaptureParamPrefix}{lambdaIdx}_{i}";
                    captureNames.Add(capName);
                    captureParams.Add(new ParamAst(lam.Span, capName, null, null, ByVal: false));
                }
                bindings[p.Name] = new LambdaBinding(lam, freeVars, captureNames);
                lambdaIdx++;
            }
            else
            {
                nonFuncParams.Add(p);
            }
        }

        var allParams = nonFuncParams.Concat(captureParams).ToList();
        var specCtx = new HoFContext { Bindings = bindings };
        var specBody = ProcessBlock(hof.Body, specCtx);

        var specDecl = new FuncDeclAst(
            hof.Span,
            specName,
            allParams,
            hof.LocalVars,
            hof.ReturnType,
            specBody,
            hof.IsFunction,
            IsExport: false,
            hof.IsAsync,
            CompilerDirectives: Array.Empty<string>(),
            Context: hof.Context);

        _specializations.Add(specDecl);
    }

    // ───────────── Lambda inlining ─────────────

    private ExprAst InlineLambda(
        LambdaBinding binding,
        IReadOnlyList<ExprAst?> args,
        HoFContext ctx,
        List<StmtAst> prologue)
    {
        var lam = binding.Lambda;
        if (args.Count != lam.Params.Count)
        {
            Error(lam.Span,
                $"Несовпадение числа аргументов при вызове функционального параметра: " +
                $"ожидается {lam.Params.Count}, передано {args.Count}",
                DiagnosticCodes.WrongArgCount);
            return lam.Body;
        }

        var rewrittenArgs = new List<ExprAst>(args.Count);
        foreach (var a in args)
            rewrittenArgs.Add(a is null
                ? new LiteralExprAst(lam.Span, null, LiteralKind.Undefined)
                : ProcessExpr(a, ctx, prologue));

        var subst = new Dictionary<string, ExprAst>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < lam.Params.Count; i++)
        {
            var paramName = lam.Params[i].Name;
            var arg = rewrittenArgs[i];
            if (arg is IdentifierExprAst || arg is LiteralExprAst)
            {
                subst[paramName] = arg;
            }
            else
            {
                var tmpName = $"__tmp_{_tempCounter++}";
                prologue.Add(new AssignmentStmtAst(
                    arg.Span,
                    new IdentifierExprAst(arg.Span, tmpName),
                    arg));
                subst[paramName] = new IdentifierExprAst(arg.Span, tmpName);
            }
        }

        for (int i = 0; i < binding.FreeVars.Count; i++)
            subst[binding.FreeVars[i]] = new IdentifierExprAst(lam.Span, binding.CaptureNames[i]);

        var inlined = RewriteWithSubst(lam.Body, subst);
        return ProcessExpr(inlined, ctx, prologue);
    }

    private static ExprAst RewriteWithSubst(ExprAst expr, IReadOnlyDictionary<string, ExprAst> subst)
    {
        switch (expr)
        {
            case IdentifierExprAst id:
                if (!subst.TryGetValue(id.Name, out var repl)) return id;
                // R1: подставляемый идентификатор сохраняет span исходного
                // вхождения — по нему lowering узнаёт семантическую роль
                // (`__cap_0_0(X)` в специализации: вызов значения → invoke).
                return repl is IdentifierExprAst replId ? replId with { Span = id.Span } : repl;
            case LiteralExprAst:
                return expr;
            case MemberAccessExprAst m:
                return m with { Target = RewriteWithSubst(m.Target, subst) };
            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = RewriteWithSubst(ix.Target, subst),
                    Index = RewriteWithSubst(ix.Index, subst),
                };
            case CallExprAst c:
                return c with
                {
                    Target = RewriteWithSubst(c.Target, subst),
                    Arguments = c.Arguments
                        .Select(a => a is null ? null : RewriteWithSubst(a, subst))
                        .ToList(),
                };
            case BinaryExprAst b:
                return b with
                {
                    Left = RewriteWithSubst(b.Left, subst),
                    Right = RewriteWithSubst(b.Right, subst),
                };
            case UnaryExprAst u:
                return u with { Operand = RewriteWithSubst(u.Operand, subst) };
            case TernaryExprAst t:
                return t with
                {
                    Condition = RewriteWithSubst(t.Condition, subst),
                    Then = RewriteWithSubst(t.Then, subst),
                    Else = RewriteWithSubst(t.Else, subst),
                };
            case NewExprAst n:
                return n with
                {
                    TypeExpr = n.TypeExpr is null ? null : RewriteWithSubst(n.TypeExpr, subst),
                    Arguments = n.Arguments
                        .Select(a => a is null ? null : RewriteWithSubst(a, subst))
                        .ToList(),
                };
            case WaitExprAst w:
                return w with { Operand = RewriteWithSubst(w.Operand, subst) };
            case LambdaExprAst lam:
                {
                    var bound = new HashSet<string>(
                        lam.Params.Select(p => p.Name), StringComparer.OrdinalIgnoreCase);
                    var filtered = new Dictionary<string, ExprAst>(StringComparer.OrdinalIgnoreCase);
                    foreach (var (k, v) in subst)
                        if (!bound.Contains(k)) filtered[k] = v;
                    return lam with { Body = RewriteWithSubst(lam.Body, filtered) };
                }
            default:
                return expr;
        }
    }

    // ───────────── misc helpers ─────────────

    private int GetOrAssignLambdaId(LambdaExprAst lam)
    {
        if (!_lambdaIds.TryGetValue(lam, out var id))
        {
            id = _lambdaIds.Count;
            _lambdaIds[lam] = id;
        }
        return id;
    }

    private static string Sanitize(string name)
    {
        var sb = new StringBuilder(name.Length);
        foreach (var ch in name)
            sb.Append(char.IsLetterOrDigit(ch) || ch == '_' ? ch : '_');
        return sb.ToString();
    }

    private void Error(SourceSpan span, string message, string code)
        => _diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Error, code));

    private sealed record SpecKey(string FunctionName, IReadOnlyList<int> LambdaIds);
    private sealed record LambdaBinding(
        LambdaExprAst Lambda,
        IReadOnlyList<string> FreeVars,
        IReadOnlyList<string> CaptureNames);

    private sealed class HoFContext
    {
        public Dictionary<string, LambdaBinding> Bindings { get; init; }
            = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Имена функциональных параметров и функциональных локальных переменных
        /// текущей функции. Нужны, чтобы отличить pass-through (`Применить(g, 5)`
        /// в базовом теле HoF, где `g` — параметр) от ошибки «не лямбда-литерал».
        /// </summary>
        public HashSet<string> CurrentFuncFunctionalNames { get; init; }
            = new(StringComparer.OrdinalIgnoreCase);
    }
}
