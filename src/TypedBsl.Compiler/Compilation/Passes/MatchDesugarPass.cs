using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using BslType = TypedBsl.Compiler.Semantics.Types.Type;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Platform;

namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// Десугаризация <see cref="CaseExprAst"/> в statement-последовательность.
///
/// <code>
/// X = Выбор R
///     Когда Ok  => R.Value
///     Когда Err => 0
/// КонецВыбора;
/// </code>
/// →
/// <code>
/// __match_0 = Неопределено;
/// Если ЭтоТипЗнч(R, Ok) Тогда
///     __match_0 = R.Value;
/// ИначеЕсли ЭтоТипЗнч(R, Err) Тогда
///     __match_0 = 0;
/// КонецЕсли;
/// X = __match_0;
/// </code>
///
/// Паттерн → условие:
///   literal → <c>Y = literal</c>
///   Record  → <c>ЭтоТипЗнч(Y, Ok)</c> (или <c>ЭтоТипЗнч(Y, "A.Ok")</c> для cross-module)
///   primitive → <c>ТипЗнч(Y) = Тип("Строка")</c>
///   Иначе → <c>Иначе</c> в If-цепочке (или отсутствие ветки, если exhaustive)
///
/// Разрешено только в позициях <c>X = CaseExprAst</c> и <c>Возврат CaseExprAst</c>.
/// Вложенные в другие выражения (<c>f(Case)</c>, <c>Если Case Тогда</c>) —
/// диагностика с подсказкой вынести в переменную.
/// </summary>
public sealed class MatchDesugarPass : IAstPass
{
    public string Name => "MatchDesugar";

    public PassResult Run(ModuleAst module, PassContext ctx)
    {
        var diagnostics = new List<Diagnostic>();
        var counter = new Counter();

        var newDecls = new List<FuncDeclAst>();
        foreach (var f in module.Declarations)
            newDecls.Add(DesugarFunc(f, module, diagnostics, counter));

        var newTopLevel = DesugarBlock(
            module.TopLevelStatements, module, diagnostics, counter);

        return new PassResult(
            module with
            {
                Declarations = newDecls,
                TopLevelStatements = newTopLevel,
            },
            diagnostics);
    }

    private sealed class Counter { public int Value; }

    // ───────────── func / block / stmt ─────────────

    private FuncDeclAst DesugarFunc(
        FuncDeclAst f, ModuleAst module,
        List<Diagnostic> diags, Counter counter)
    {
        var newBody = DesugarBlock(f.Body, module, diags, counter);
        return f with { Body = newBody };
    }

    private BlockStmtAst DesugarBlock(
        BlockStmtAst block, ModuleAst module,
        List<Diagnostic> diags, Counter counter)
    {
        var newStmts = new List<StmtAst>();
        foreach (var s in block.Statements)
            newStmts.AddRange(DesugarStmt(s, module, diags, counter));
        return block with { Statements = newStmts };
    }

    private IReadOnlyList<StmtAst> DesugarStmt(
        StmtAst stmt, ModuleAst module,
        List<Diagnostic> diags, Counter counter)
    {
        switch (stmt)
        {
            case AssignmentStmtAst a when a.Value is CaseExprAst c:
                return DesugarCaseCore(a.Span, c, module,
                    tmp => new AssignmentStmtAst(a.Span, a.Target, tmp),
                    diags, counter);

            case ReturnStmtAst r when r.Value is CaseExprAst c:
                return DesugarCaseCore(r.Span, c, module,
                    tmp => new ReturnStmtAst(r.Span, tmp),
                    diags, counter);

            case IfStmtAst i:
                CheckNoNestedCase(i.Condition, diags);
                return new[] { DesugarIf(i, module, diags, counter) };

            case WhileStmtAst w:
                CheckNoNestedCase(w.Condition, diags);
                return new[]
                {
                    w with { Body = DesugarBlock(w.Body, module, diags, counter) }
                };

            case ForStmtAst fs:
                CheckNoNestedCase(fs.From, diags);
                CheckNoNestedCase(fs.To, diags);
                return new[]
                {
                    fs with { Body = DesugarBlock(fs.Body, module, diags, counter) }
                };

            case ForEachStmtAst fe:
                CheckNoNestedCase(fe.In, diags);
                return new[]
                {
                    fe with { Body = DesugarBlock(fe.Body, module, diags, counter) }
                };

            case TryStmtAst t:
                return new[]
                {
                    t with
                    {
                        TryBody = DesugarBlock(t.TryBody, module, diags, counter),
                        ExceptBody = DesugarBlock(t.ExceptBody, module, diags, counter),
                    }
                };

            case LabelStmtAst lbl when lbl.Inner is not null:
                {
                    var inner = DesugarStmt(lbl.Inner, module, diags, counter);
                    var innerStmt = inner.Count == 1
                        ? inner[0]
                        : new BlockStmtAst(lbl.Inner.Span, inner);
                    return new[] { lbl with { Inner = innerStmt } };
                }

            case AssignmentStmtAst a2:
                CheckNoNestedCase(a2.Value, diags);
                return new[] { stmt };

            case CallStmtAst c2:
                CheckNoNestedCase(c2.Call, diags);
                return new[] { stmt };

            case ReturnStmtAst r2 when r2.Value is not null:
                CheckNoNestedCase(r2.Value, diags);
                return new[] { stmt };

            default:
                return new[] { stmt };
        }
    }

    private IfStmtAst DesugarIf(
        IfStmtAst i, ModuleAst module,
        List<Diagnostic> diags, Counter counter)
    {
        var thenBody = DesugarBlock(i.ThenBody, module, diags, counter);
        var elseIfs = new List<(ExprAst, BlockStmtAst)>();
        foreach (var (cond, body) in i.ElseIfs)
        {
            CheckNoNestedCase(cond, diags);
            elseIfs.Add((cond, DesugarBlock(body, module, diags, counter)));
        }
        var elseBody = i.ElseBody is not null
            ? DesugarBlock(i.ElseBody, module, diags, counter)
            : null;
        return i with { ThenBody = thenBody, ElseIfs = elseIfs, ElseBody = elseBody };
    }

    // ───────────── case core ─────────────

    private IReadOnlyList<StmtAst> DesugarCaseCore(
        SourceSpan span, CaseExprAst caseExpr, ModuleAst module,
        Func<ExprAst, StmtAst> makeFinal,
        List<Diagnostic> diags, Counter counter)
    {
        // Без Перем и без init = Неопределено:
        //  • Exhaustive check гарантирует, что хотя бы одна ветка исполнится —
        //    иначе semantic Error до codegen'а.
        //  • В 1С `__match_0 = ...` внутри функции создаёт local автоматически,
        //    как и в других helper'ах (`__res`, `__acc`, `__cap_N`).
        var result = new List<StmtAst>();
        var tempName = $"__match_{counter.Value++}";
        var tempId = new IdentifierExprAst(span, tempName);

        // Selector temp (если не identifier)
        var (selector, selectorInit) = PrepareSelector(caseExpr.Selector, counter);
        if (selectorInit is not null) result.Add(selectorInit);

        // If-цепочка: temp = body в каждой ветке
        var ifStmt = BuildIfChain(caseExpr, selector, module,
            body => new AssignmentStmtAst(body.Span, tempId, body),
            diags, counter);
        result.Add(ifStmt);

        // Финальный statement: X = temp или Возврат temp
        result.Add(makeFinal(tempId));
        return result;
    }

    private (ExprAst Selector, StmtAst? Init) PrepareSelector(
        ExprAst selector, Counter counter)
    {
        if (selector is IdentifierExprAst id)
            return (id, null);

        var tempName = $"__sel_{counter.Value++}";
        var init = new AssignmentStmtAst(
            selector.Span,
            new IdentifierExprAst(selector.Span, tempName),
            selector);
        return (new IdentifierExprAst(selector.Span, tempName), init);
    }

    private IfStmtAst BuildIfChain(
        CaseExprAst caseExpr, ExprAst selector, ModuleAst module,
        Func<ExprAst, StmtAst> makeTarget,
        List<Diagnostic> diags, Counter counter)
    {
        var branches = caseExpr.Branches;
        var first = branches[0];
        var firstCond = BuildCondition(selector, first, module);
        var firstBody = BuildBodyBlock(first.Body, makeTarget, module, diags, counter);

        var elseIfs = new List<(ExprAst, BlockStmtAst)>();
        for (int i = 1; i < branches.Count; i++)
        {
            var b = branches[i];
            var cond = BuildCondition(selector, b, module);
            var body = BuildBodyBlock(b.Body, makeTarget, module, diags, counter);
            elseIfs.Add((cond, body));
        }

        BlockStmtAst? elseBody = null;
        if (caseExpr.Else is not null)
            elseBody = BuildBodyBlock(caseExpr.Else, makeTarget, module, diags, counter);

        return new IfStmtAst(caseExpr.Span, firstCond, firstBody, elseIfs, elseBody);
    }

    private BlockStmtAst BuildBodyBlock(
        ExprAst body, Func<ExprAst, StmtAst> makeTarget,
        ModuleAst module,
        List<Diagnostic> diags, Counter counter)
    {
        var stmts = new List<StmtAst>();
        if (body is CaseExprAst nested)
        {
            // Nested Case — рекурсивно, с тем же makeTarget в листьях
            var (nestedSel, nestedInit) = PrepareSelector(nested.Selector, counter);
            if (nestedInit is not null) stmts.Add(nestedInit);
            var nestedIf = BuildIfChain(nested, nestedSel, module,
                makeTarget, diags, counter);
            stmts.Add(nestedIf);
        }
        else
        {
            CheckNoNestedCase(body, diags);
            stmts.Add(makeTarget(body));
        }
        return new BlockStmtAst(body.Span, stmts);
    }

    // ───────────── condition ─────────────

    /// <summary>
    /// Условие ветки: or-паттерн (P2-2c) разворачивается в цепочку
    /// <c>Or(cond(A), cond(B))</c>, guard (P2-2b) приклеивается сверху через
    /// <c>And</c>: <c>Когда A | B Если g</c> → <c>(cond(A) ИЛИ cond(B)) И g</c>.
    /// Скобки расставляет кодогенератор по приоритетам операторов.
    /// </summary>
    private ExprAst BuildCondition(
        ExprAst selector, CaseBranchAst branch, ModuleAst module)
    {
        var patterns = branch.Patterns;
        var cond = BuildPatternCondition(selector, patterns[0], module);
        for (int i = 1; i < patterns.Count; i++)
        {
            var next = BuildPatternCondition(selector, patterns[i], module);
            cond = new BinaryExprAst(patterns[i].Span, cond, BinaryOp.Or, next);
        }
        if (branch.Guard is { } guard)
            cond = new BinaryExprAst(guard.Span, cond, BinaryOp.And, guard);
        return cond;
    }

    private ExprAst BuildPatternCondition(
        ExprAst selector, CasePatternAst pattern, ModuleAst module)
    {
        switch (pattern)
        {
            case LiteralCasePatternAst lp:
                return new BinaryExprAst(lp.Span, selector, BinaryOp.Eq, lp.Value);

            case TypeCasePatternAst tp:
                {
                    var name = tp.TypeName.ToString();

                    // Primitive? → ТипЗнч(selector) = Тип("...")
                    var fromName = TypeConversion.FromName(name);
                    if (fromName is PrimitiveType pt)
                        return TypeEqualsTypeCall(tp, selector, MapPrimitiveTypeName(pt.Kind));

                    // P2-2y: платформенный тип (`Запрос`, `Массив`, `СправочникСсылка.X`)
                    // → ТипЗнч(selector) = Тип("<имя типа 1С>"). Локальный Record с тем
                    // же именем приоритетнее: Record'ы — пользовательские типы.
                    var isLocalRecord = module.RecordsOrEmpty.Any(
                        r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                    if (!isLocalRecord
                        && (name.Contains('.')
                            ? fromName is PlatformType
                            : PlatformTypeRegistry.TryGet(name, out _)))
                        return TypeEqualsTypeCall(tp, selector, name);

                    // Record (local или cross-module) → ЭтоТипЗнч(selector, Ok | "A.Ok")
                    var recordArg = ResolveRecordArg(name, module);
                    return new CallExprAst(
                        tp.Span,
                        new IdentifierExprAst(tp.Span, "ЭтоТипЗнч"),
                        new ExprAst?[] { selector, recordArg });
                }

            default:
                throw new InvalidOperationException("Unknown CasePattern type");
        }
    }

    /// <summary>
    /// <c>ТипЗнч(selector) = Тип("&lt;имя&gt;")</c> — проверка типа значения
    /// (primitive или платформенный тип; Record проверяется через ЭтоТипЗнч).
    /// </summary>
    private static ExprAst TypeEqualsTypeCall(
        TypeCasePatternAst tp, ExprAst selector, string typeName)
    {
        var typeOfCall = new CallExprAst(
            tp.Span,
            new IdentifierExprAst(tp.Span, "ТипЗнч"),
            new ExprAst?[] { selector });
        var typeNameLit = new LiteralExprAst(
            tp.Span, "\"" + typeName + "\"", LiteralKind.String);
        var typeCall = new CallExprAst(
            tp.Span,
            new IdentifierExprAst(tp.Span, "Тип"),
            new ExprAst?[] { typeNameLit });
        return new BinaryExprAst(tp.Span, typeOfCall, BinaryOp.Eq, typeCall);
    }

    private static ExprAst ResolveRecordArg(string name, ModuleAst module)
    {
        // Qualified (A.Point) — литерал напрямую: cross-module Record пишется
        // квалифицированно (модули видны по манифесту, импортов нет).
        if (name.Contains('.'))
            return new LiteralExprAst(
                SourceSpan.None, "\"" + name + "\"", LiteralKind.String);

        // Local Record — identifier. Codegen (EmitEtoTipZnch + _recordNames)
        // развернёт его в литерал с qualified name.
        if (module.RecordsOrEmpty.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
            return new IdentifierExprAst(SourceSpan.None, name);

        return new IdentifierExprAst(SourceSpan.None, name);
    }

    private static string MapPrimitiveTypeName(PrimitiveKind kind) => kind switch
    {
        PrimitiveKind.Number => "Число",
        PrimitiveKind.String => "Строка",
        PrimitiveKind.Boolean => "Булево",
        PrimitiveKind.Date => "Дата",
        PrimitiveKind.Undefined => "Неопределено",
        PrimitiveKind.Null => "Null",
        _ => throw new InvalidOperationException(),
    };

    // ───────────── nested-case check ─────────────

    private static void CheckNoNestedCase(ExprAst expr, List<Diagnostic> diags)
    {
        switch (expr)
        {
            case CaseExprAst c:
                diags.Add(new Diagnostic(
                    c.Span,
                    "Выбор в этой позиции не поддерживается. " +
                    "Присвойте результат переменной: 'T = Выбор ... КонецВыбора;'",
                    DiagnosticSeverity.Error));
                return;
            case BinaryExprAst b:
                CheckNoNestedCase(b.Left, diags);
                CheckNoNestedCase(b.Right, diags);
                break;
            case UnaryExprAst u:
                CheckNoNestedCase(u.Operand, diags);
                break;
            case TernaryExprAst t:
                CheckNoNestedCase(t.Condition, diags);
                CheckNoNestedCase(t.Then, diags);
                CheckNoNestedCase(t.Else, diags);
                break;
            case MemberAccessExprAst m:
                CheckNoNestedCase(m.Target, diags);
                break;
            case IndexAccessExprAst ix:
                CheckNoNestedCase(ix.Target, diags);
                CheckNoNestedCase(ix.Index, diags);
                break;
            case CallExprAst c2:
                CheckNoNestedCase(c2.Target, diags);
                foreach (var a in c2.Arguments)
                    if (a is not null) CheckNoNestedCase(a, diags);
                break;
            case NewExprAst n:
                if (n.TypeExpr is not null) CheckNoNestedCase(n.TypeExpr, diags);
                foreach (var a in n.Arguments)
                    if (a is not null) CheckNoNestedCase(a, diags);
                break;
            case LambdaExprAst lam:
                CheckNoNestedCase(lam.Body, diags);
                break;
            case ArrayLiteralExprAst arr:
                foreach (var el in arr.Elements) CheckNoNestedCase(el.Value, diags);
                break;
            case StructLiteralExprAst s:
                foreach (var f in s.Fields)
                    switch (f)
                    {
                        case NamedStructFieldAst nf: CheckNoNestedCase(nf.Value, diags); break;
                        case SpreadStructFieldAst sf: CheckNoNestedCase(sf.Value, diags); break;
                    }
                break;
            case WaitExprAst w:
                CheckNoNestedCase(w.Operand, diags);
                break;
        }
    }
}
