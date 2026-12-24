using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Query;

/// <summary>
/// Position-based запросы к AST. Координаты — 1-based line, 0-based column
/// (как в <see cref="SourceSpan"/> и ANTLR IToken).
///
/// Внешние потребители (LSP, playground) конвертируют в свою систему:
///   LSP: 0-based line, 0-based col.
///   Monaco: 1-based line, 0-based col (как здесь).
/// </summary>
public static class AstQuery
{
    /// <summary>
    /// Самый глубокий узел AST, чей Span содержит (line, col).
    /// На токене — сам токен (лист). Между токенами — объёмлющее выражение.
    /// На whitespace между statement'ами, на <c>;</c> вне узла, на EOF — <c>null</c>.
    /// Структурные контейнеры (<see cref="ModuleAst"/>, <see cref="BlockStmtAst"/>)
    /// не возвращаются как leaf — только как обёртка над реальным узлом.
    /// </summary>
    public static AstNode? NodeAtPosition(ModuleAst module, int line, int col)
        => Descend(module, line, col);

    /// <summary>
    /// Проверка: попадает ли (line, col) в Span. End исключающий
    /// (как Monaco/LSP): <c>[Start, End)</c>. <see cref="SourceSpan.None"/> — false.
    /// </summary>
    public static bool SpanContains(SourceSpan span, int line, int col)
    {
        if (span == SourceSpan.None) return false;
        if (line < span.Line || line > span.EndLine) return false;
        if (line == span.Line && col < span.Column) return false;
        if (line == span.EndLine && col >= span.EndColumn) return false;
        return true;
    }

    // ───────────── traversal ─────────────

    private static AstNode? Descend(AstNode node, int line, int col)
    {
        if (!SpanContains(node.Span, line, col)) return null;

        // Структурные контейнеры — не leaf для hover/completion.
        // Но всё равно спускаемся: statement/expression внутри — вернём их.
        AstNode? best = IsStructuralContainer(node) ? null : node;

        foreach (var child in ChildrenOf(node))
        {
            var inner = Descend(child, line, col);
            if (inner is null) continue;

            // Smallest span wins. Защита от pre-existing bug в AstBuilder:
            // IdentifierExprAst в complexIdentifier / call-target получает
            // span всего выражения (R.Field, G(args)), а не только токена.
            // Без этого на `G(1 + 2)` cursor на `1` возвращал бы Ident(G),
            // а не Literal(1). См. P4-18 в backlog.
            if (best is null || IsSmallerSpan(inner.Span, best.Span))
                best = inner;
        }
        return best;
    }

    /// <summary>
    /// «Уже» ли span a, чем span b. Приоритет: меньший EndLine, меньший EndColumn,
    /// больший StartLine, больший StartColumn. Это даёт «самый глубокий» узел,
    /// не полагаясь на порядок обхода.
    /// </summary>
    private static bool IsSmallerSpan(SourceSpan a, SourceSpan b)
    {
        if (a.EndLine != b.EndLine) return a.EndLine < b.EndLine;
        if (a.EndColumn != b.EndColumn) return a.EndColumn < b.EndColumn;
        if (a.Line != b.Line) return a.Line > b.Line;
        return a.Column > b.Column;
    }

    private static bool IsStructuralContainer(AstNode node) => node switch
    {
        // FuncDeclAst — обёртка (params + body). На имени функции возвращать
        // сам FuncDeclAst не нужно (нет NameSpan; hover на именах — отдельный
        // API DeclarationAtPosition, позже). В whitespace внутри тела FuncDeclAst
        // тоже не должен быть leaf.
        ModuleAst or BlockStmtAst or FuncDeclAst => true,
        _ => false,
    };

    /// <summary>
    /// Дети узла в AST-иерархии. Порядок — как в исходнике (для
    /// детерминированной работы при коллизиях на границах).
    /// Type-аннотации (NamedTypeRef / FunctionTypeRef / StructTypeRef / UnionTypeRef)
    /// не возвращаются — для hover на типах отдельный API (будет позже).
    /// </summary>
    public static IEnumerable<AstNode> ChildrenOf(AstNode node) => node switch
    {
        // ─── declarations ───
        ModuleAst m => m.Variables.Cast<AstNode>()
            .Concat(m.Declarations)
            .Concat(m.RecordsOrEmpty)
            .Concat(m.AliasesOrEmpty)
            .Concat(new AstNode[] { m.TopLevelStatements }),

        // Body ДО LocalVars: у AssignmentStmtAst и VarDeclAst одинаковый
        // span (LetDesugar копирует), но Assignment содержит Value — полезен
        // для completion (`X = Y.|`). VarDeclAst — просто объявление.
        FuncDeclAst f => f.Params.Cast<AstNode>()
            .Concat(new AstNode[] { f.Body })
            .Concat(f.LocalVars)
            .Concat(f.PreprocessorsOrEmpty),

        RecordDeclAst rd => rd.Fields.Cast<AstNode>()
            .Concat(rd.Methods ?? (IReadOnlyList<FuncDeclAst>)Array.Empty<FuncDeclAst>()),

        ParamAst p => p.DefaultValue is null
            ? Array.Empty<AstNode>()
            : new AstNode[] { p.DefaultValue },

        VarDeclAst => Array.Empty<AstNode>(),

        // ─── statements ───
        BlockStmtAst b => b.Statements,

        LetStmtAst l => new AstNode[] { l.Initializer },

        AssignmentStmtAst a => new AstNode[] { a.Target, a.Value },

        CallStmtAst c => new AstNode[] { c.Call },

        ReturnStmtAst r => r.Value is null
            ? Array.Empty<AstNode>()
            : new AstNode[] { r.Value },

        IfStmtAst i => new AstNode[] { i.Condition, i.ThenBody }
            .Concat(i.ElseIfs.SelectMany(ei =>
                new AstNode[] { ei.Condition, ei.Body }))
            .Concat(i.ElseBody is null
                ? Array.Empty<AstNode>()
                : new AstNode[] { i.ElseBody }),

        WhileStmtAst w => new AstNode[] { w.Condition, w.Body },

        ForStmtAst f => new AstNode[] { f.From, f.To, f.Body },

        ForEachStmtAst fe => new AstNode[] { fe.In, fe.Body },

        TryStmtAst t => new AstNode[] { t.TryBody, t.ExceptBody },

        RaiseStmtAst ra => ra.Value is null
            ? Array.Empty<AstNode>()
            : new AstNode[] { ra.Value },

        ExecuteStmtAst ex => new AstNode[] { ex.Arg },

        AddHandlerStmtAst ah => new AstNode[] { ah.Event, ah.Handler },
        RemoveHandlerStmtAst rh => new AstNode[] { rh.Event, rh.Handler },
        WaitStmtAst ws => new AstNode[] { ws.Operand },

        LabelStmtAst lbl => lbl.Inner is null
            ? Array.Empty<AstNode>()
            : new AstNode[] { lbl.Inner },

        // ─── expressions ───
        IdentifierExprAst => Array.Empty<AstNode>(),
        LiteralExprAst => Array.Empty<AstNode>(),

        MemberAccessExprAst m => new AstNode[] { m.Target },

        IndexAccessExprAst ix => new AstNode[] { ix.Target, ix.Index },

        CallExprAst c => new AstNode[] { c.Target }
            .Concat(c.Arguments.Where(a => a is not null).Cast<AstNode>()),

        BinaryExprAst b => new AstNode[] { b.Left, b.Right },
        UnaryExprAst u => new AstNode[] { u.Operand },
        TernaryExprAst t => new AstNode[] { t.Condition, t.Then, t.Else },

        NewExprAst n => (n.TypeExpr is null
                ? Array.Empty<AstNode>()
                : new AstNode[] { n.TypeExpr })
            .Concat(n.Arguments.Where(a => a is not null).Cast<AstNode>()),

        WaitExprAst w => new AstNode[] { w.Operand },

        LambdaExprAst lam => lam.Params.Cast<AstNode>()
            .Concat(new AstNode[] { lam.Body })
            .Concat(lam.BlockBody is null
                ? Array.Empty<AstNode>()
                : new AstNode[] { lam.BlockBody }),

        ArrayLiteralExprAst arr => arr.Elements,

        StructLiteralExprAst s => s.Fields.Cast<AstNode>(),

        CaseExprAst c => new AstNode[] { c.Selector }
            .Concat(c.Branches)
            .Concat(c.Else is null
                ? Array.Empty<AstNode>()
                : new AstNode[] { c.Else }),

        CaseBranchAst b => b.Patterns.Cast<AstNode>()
            .Concat(b.Guard is null
                ? Array.Empty<AstNode>()
                : new AstNode[] { b.Guard })
            .Concat(new AstNode[] { b.Body }),

        LiteralCasePatternAst lp => new AstNode[] { lp.Value },

        TypeCasePatternAst => Array.Empty<AstNode>(),

        ArrayElementAst el => new AstNode[] { el.Value },
        NamedStructFieldAst nf => new AstNode[] { nf.Value },
        SpreadStructFieldAst sf => new AstNode[] { sf.Value },

        _ => Array.Empty<AstNode>(),
    };

    /// <summary>
    /// Span переменной цикла (<c>Для X = ...</c> / <c>Для Каждого X Из ...</c>),
    /// содержащий (line, col). Переменная цикла — не AST-узел (это <c>string</c>),
    /// поэтому hover находит её тип отдельно через <c>VariableSpan</c> (P4-18).
    /// <c>null</c> — позиция не на переменной цикла.
    /// </summary>
    public static SourceSpan? LoopVariableSpanAtPosition(ModuleAst module, int line, int col)
        => FindLoopVariable(module, line, col);

    private static SourceSpan? FindLoopVariable(AstNode node, int line, int col)
    {
        if (node is ForStmtAst f && SpanContains(f.VariableSpan, line, col))
            return f.VariableSpan;
        if (node is ForEachStmtAst fe && SpanContains(fe.VariableSpan, line, col))
            return fe.VariableSpan;
        foreach (var child in ChildrenOf(node))
        {
            var span = FindLoopVariable(child, line, col);
            if (span is not null) return span;
        }
        return null;
    }

    /// <summary>
    /// Самый глубокий <see cref="CallExprAst"/>, содержащий (line, col).
    /// Для signature help: cursor может быть после <c>(</c> или <c>,</c> — это
    /// не узел AST, <see cref="NodeAtPosition"/> вернёт null или не-CallExpr.
    /// Traversal ищет enclosing CallExpr. При нескольких (nested) — побеждает
    /// самый глубокий (наименьший span, см. <see cref="IsSmallerSpan"/>):
    /// сравнение по одной колонке ломалось на многострочных вложенных вызовах
    /// (<c>СтрШаблон(\n СтрДлина(|))</c> — внутренний начинается левее внешнего).
    /// </summary>
    public static CallExprAst? FindDeepestCallAtPosition(ModuleAst module, int line, int col)
    {
        CallExprAst? best = null;
        WalkCalls(module, line, col, ref best);
        return best;
    }

    private static void WalkCalls(AstNode node, int line, int col, ref CallExprAst? best)
    {
        if (node is CallExprAst c && SpanContains(c.Span, line, col))
        {
            if (best is null || IsSmallerSpan(c.Span, best.Span))
                best = c;
        }
        foreach (var child in ChildrenOf(node))
            WalkCalls(child, line, col, ref best);
    }

    /// <summary>
    /// Самый глубокий <see cref="NewExprAst"/>, содержащий (line, col) — для
    /// signature help конструктора (<c>Новый ОписаниеТипов(|)</c>). Аналог
    /// <see cref="FindDeepestCallAtPosition"/>: cursor после <c>(</c> или
    /// <c>,</c> — не узел AST, поэтому ищем объемлющий <c>Новый</c>.
    /// Вложенные конструкторы: побеждает самый глубокий (наименьший span) —
    /// <c>Новый ОписаниеТипов(\n "Число", Новый КвалификаторыЧисла(10, |0))</c>
    /// даёт подсказку внутреннего до его закрывающей <c>)</c>, затем снова внешнего.
    /// </summary>
    public static NewExprAst? FindDeepestNewAtPosition(ModuleAst module, int line, int col)
    {
        NewExprAst? best = null;
        WalkNews(module, line, col, ref best);
        return best;
    }

    private static void WalkNews(AstNode node, int line, int col, ref NewExprAst? best)
    {
        if (node is NewExprAst n && SpanContains(n.Span, line, col))
        {
            if (best is null || IsSmallerSpan(n.Span, best.Span))
                best = n;
        }
        foreach (var child in ChildrenOf(node))
            WalkNews(child, line, col, ref best);
    }
}
