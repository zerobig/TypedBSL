using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.Compiler.Lowering;

public enum LambdaMode
{
    Inline,
    Escape,
}

/// <summary>
/// Результат escape-анализа. Две таблицы:
///   - <see cref="Modes"/>: span лямбды → режим (Inline / Escape);
///   - <see cref="EscapeAssignedLocals"/>: span функции → имена локальных переменных,
///     которым в теле присвоена escape-лямбда. Нужна <c>RewriteHoFBodies</c>: после
///     <c>LambdaMaterializer</c> в теле уже нет <c>LambdaExprAst</c> (заменена на
///     <c>CallExprAst(__typedbsl_make_lambda_N)</c>), но вызовы этой переменной
///     по-прежнему надо переписать в <c>__typedbsl_invoke</c>.
/// </summary>
public sealed class LambdaClassification
{
    private static readonly IReadOnlySet<string> EmptySet = new HashSet<string>();

    private readonly IReadOnlyDictionary<SourceSpan, LambdaMode> _modes;
    private readonly IReadOnlyDictionary<SourceSpan, HashSet<string>> _escapeAssigned;

    public LambdaClassification(
        IReadOnlyDictionary<SourceSpan, LambdaMode> modes,
        IReadOnlyDictionary<SourceSpan, HashSet<string>> escapeAssigned)
    {
        _modes = modes;
        _escapeAssigned = escapeAssigned;
    }

    public IReadOnlyDictionary<SourceSpan, LambdaMode> Modes => _modes;

    public LambdaMode ModeOf(LambdaExprAst lam)
        => _modes.TryGetValue(lam.Span, out var m) ? m : LambdaMode.Escape;

    public IReadOnlySet<string> EscapeAssignedLocals(SourceSpan funcSpan)
        => _escapeAssigned.TryGetValue(funcSpan, out var set) ? set : EmptySet;
}

public sealed class EscapeAnalysisPass : ILoweringPass
{
    public string Name => "Escape Analysis";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var classification = new EscapeAnalyzer().Analyze(module);
        context.Set(classification);
        return new PassResult(module, Array.Empty<Diagnostic>());
    }
}

internal sealed class EscapeAnalyzer
{
    private static readonly HashSet<int> EmptyPositions = new();

    private readonly Dictionary<SourceSpan, LambdaMode> _modes = new();
    private readonly Dictionary<SourceSpan, HashSet<string>> _escapeAssigned = new();
    private readonly Dictionary<string, FuncDeclAst> _moduleFuncs = new(StringComparer.OrdinalIgnoreCase);
    private SourceSpan _currentFuncSpan;

    public LambdaClassification Analyze(ModuleAst module)
    {
        _modes.Clear();
        _escapeAssigned.Clear();
        _moduleFuncs.Clear();
        foreach (var f in module.Declarations) _moduleFuncs[f.Name] = f;

        foreach (var f in module.Declarations)
        {
            _currentFuncSpan = f.Span;
            VisitStmt(f.Body);
        }

        // Top-level: ключ — span модуля
        _currentFuncSpan = module.Span;
        VisitStmt(module.TopLevelStatements);

        return new LambdaClassification(_modes, _escapeAssigned);
    }

    // ───────────── statements ─────────────

    private void VisitStmt(StmtAst stmt)
    {
        switch (stmt)
        {
            case BlockStmtAst b:
                foreach (var s in b.Statements) VisitStmt(s);
                break;
            case VarDeclStmtAst:
                break;
            case AssignmentStmtAst a:
                VisitExpr(a.Target);
                VisitExpr(a.Value);
                // После VisitExpr значение-лямбда уже промаркировано.
                // Если это escape-лямбда — записываем имя как функциональное.
                if (a.Target is IdentifierExprAst id
                    && a.Value is LambdaExprAst lam
                    && _modes.TryGetValue(lam.Span, out var m)
                    && m == LambdaMode.Escape)
                {
                    GetOrCreateEscapeSet(_currentFuncSpan).Add(id.Name);
                }
                break;
            case CallStmtAst c:
                VisitCall(c.Call);
                break;
            case IfStmtAst i:
                VisitExpr(i.Condition);
                VisitStmt(i.ThenBody);
                foreach (var (cond, body) in i.ElseIfs)
                {
                    VisitExpr(cond);
                    VisitStmt(body);
                }
                if (i.ElseBody is not null) VisitStmt(i.ElseBody);
                break;
            case WhileStmtAst w:
                VisitExpr(w.Condition);
                VisitStmt(w.Body);
                break;
            case ForStmtAst f:
                VisitExpr(f.From);
                VisitExpr(f.To);
                VisitStmt(f.Body);
                break;
            case ForEachStmtAst fe:
                VisitExpr(fe.In);
                VisitStmt(fe.Body);
                break;
            case TryStmtAst t:
                VisitStmt(t.TryBody);
                VisitStmt(t.ExceptBody);
                break;
            case ReturnStmtAst r:
                if (r.Value is not null) VisitExpr(r.Value);
                break;
            case RaiseStmtAst ra:
                if (ra.Value is not null) VisitExpr(ra.Value);
                break;
            case ExecuteStmtAst ex:
                VisitExpr(ex.Arg);
                break;
            case AddHandlerStmtAst ah:
                VisitExpr(ah.Event);
                VisitExpr(ah.Handler);
                break;
            case RemoveHandlerStmtAst rh:
                VisitExpr(rh.Event);
                VisitExpr(rh.Handler);
                break;
            case WaitStmtAst ws:
                VisitExpr(ws.Operand);
                break;
            case LabelStmtAst lbl:
                if (lbl.Inner is not null) VisitStmt(lbl.Inner);
                break;
            case ContinueStmtAst:
            case BreakStmtAst:
            case GotoStmtAst:
            case RegionStmtAst:
            case EndRegionStmtAst:
                break;
        }
    }

    private HashSet<string> GetOrCreateEscapeSet(SourceSpan funcSpan)
    {
        if (!_escapeAssigned.TryGetValue(funcSpan, out var set))
        {
            set = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            _escapeAssigned[funcSpan] = set;
        }
        return set;
    }

    // ───────────── expressions ─────────────

    private void VisitExpr(ExprAst expr)
    {
        switch (expr)
        {
            case LiteralExprAst:
            case IdentifierExprAst:
                break;

            case LambdaExprAst lam:
                Mark(lam, LambdaMode.Escape);
                if (lam.IsBlockBody)
                {
                    if (lam.BlockBody is not null) VisitStmt(lam.BlockBody);
                }
                else
                {
                    VisitExpr(lam.Body);
                }
                break;

            case MemberAccessExprAst m:
                VisitExpr(m.Target);
                break;
            case IndexAccessExprAst ix:
                VisitExpr(ix.Target);
                VisitExpr(ix.Index);
                break;
            case BinaryExprAst b:
                VisitExpr(b.Left);
                VisitExpr(b.Right);
                break;
            case UnaryExprAst u:
                VisitExpr(u.Operand);
                break;
            case TernaryExprAst t:
                VisitExpr(t.Condition);
                VisitExpr(t.Then);
                VisitExpr(t.Else);
                break;
            case NewExprAst n:
                if (n.TypeExpr is not null) VisitExpr(n.TypeExpr);
                foreach (var a in n.Arguments) if (a is not null) VisitExpr(a);
                break;
            case WaitExprAst w:
                VisitExpr(w.Operand);
                break;
            case CallExprAst c:
                VisitCall(c);
                break;
        }
    }

    private void VisitCall(CallExprAst c)
    {
        VisitExpr(c.Target);
        var inlineArgIdxs = GetInlineArgIndices(c);
        for (int i = 0; i < c.Arguments.Count; i++)
        {
            var arg = c.Arguments[i];
            if (arg is null) continue;

            if (arg is LambdaExprAst lam && inlineArgIdxs.Contains(i))
            {
                // Block-форма не может быть inline: её тело — не выражение,
                // а последовательность операторов. Всегда материализуется.
                if (lam.IsBlockBody)
                {
                    Mark(lam, LambdaMode.Escape);
                    if (lam.BlockBody is not null) VisitStmt(lam.BlockBody);
                }
                else
                {
                    Mark(lam, LambdaMode.Inline);
                    VisitExpr(lam.Body);
                }
            }
            else
            {
                VisitExpr(arg);
            }
        }
    }

    private HashSet<int> GetInlineArgIndices(CallExprAst c)
    {
        if (c.Target is IdentifierExprAst id)
        {
            if (IntrinsicRegistry.TryGet(id.Name, out var kind))
                return IntrinsicInlinePositions(kind);
            if (_moduleFuncs.TryGetValue(id.Name, out var func))
                return UserHoFInlinePositions(func);
        }
        return EmptyPositions;
    }

    private static HashSet<int> IntrinsicInlinePositions(IntrinsicKind kind) => kind switch
    {
        IntrinsicKind.Map or IntrinsicKind.Filter or IntrinsicKind.Reduce or IntrinsicKind.ForEach
            => new HashSet<int> { 1 },
        _ => EmptyPositions,
    };

    private static HashSet<int> UserHoFInlinePositions(FuncDeclAst func)
    {
        HashSet<int>? result = null;
        var escaped = EscapedFunctionalParamIndices(func);
        for (int i = 0; i < func.Params.Count; i++)
            if (func.Params[i].Type is FunctionTypeRef && !escaped.Contains(i))
                (result ??= new HashSet<int>()).Add(i);
        return result ?? EmptyPositions;
    }

    /// <summary>
    /// Индексы функциональных параметров HoF, значение которых «экранирует»
    /// (передаётся дальше как значение, возвращается, сохраняется в поле или
    /// захватывается вложенной лямбдой). Такой аргумент нельзя инлайнить и
    /// специализировать: он должен существовать в рантайме, значит лямбда на
    /// этом месте — escape.
    /// </summary>
    private static HashSet<int> EscapedFunctionalParamIndices(FuncDeclAst func)
    {
        var byName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < func.Params.Count; i++)
            if (func.Params[i].Type is FunctionTypeRef)
                byName[func.Params[i].Name] = i;

        var escaped = new HashSet<int>();
        if (byName.Count == 0) return escaped;

        Walk(func.Body, insideLambda: false);
        return escaped;

        void Walk(AstNode? node, bool insideLambda)
        {
            if (node is null) return;

            if (node is LambdaExprAst lam)
            {
                // Всё упомянутое внутри вложенной лямбды — захват, то есть
                // значение должно пережить текущий кадр.
                if (lam.BlockBody is not null) Walk(lam.BlockBody, insideLambda: true);
                else Walk(lam.Body, insideLambda: true);
                return;
            }

            if (node is CallExprAst c
                && c.Target is IdentifierExprAst targetId
                && byName.TryGetValue(targetId.Name, out var callIdx))
            {
                // Прямой вызов `Ф(...)` — не экранирование (но внутри
                // вложенной лямбды это уже захват).
                if (insideLambda) escaped.Add(callIdx);
                foreach (var a in c.Arguments) Walk(a, insideLambda);
                return;
            }

            if (node is IdentifierExprAst id && byName.TryGetValue(id.Name, out var useIdx))
            {
                escaped.Add(useIdx);
                return;
            }

            foreach (var child in AstQuery.ChildrenOf(node))
                Walk(child, insideLambda);
        }
    }

    private void Mark(LambdaExprAst lam, LambdaMode mode)
        => _modes.TryAdd(lam.Span, mode);
}
