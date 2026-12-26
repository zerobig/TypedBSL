using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Query;

/// <summary>
/// Одна текстовая правка quick fix: заменить <see cref="Span"/> на
/// <see cref="NewText"/>. Координаты — как у <see cref="SourceSpan"/>
/// (1-based line, 0-based column). Пустой диапазон (начало == конец) — вставка.
/// </summary>
public sealed record CodeActionEdit(SourceSpan Span, string NewText);

/// <summary>
/// Готовое исправление диагностики (в LSP — <c>textDocument/codeAction</c>,
/// kind <c>quickfix</c>). Ядро не знает про LSP: <see cref="Title"/> — пункт
/// в лампочке редактора, <see cref="Code"/> — код lint-правила (<c>null</c>,
/// если правка не привязана к правилу), <see cref="DiagnosticSpan"/> — диапазон
/// диагностики, к которой правка относится.
/// </summary>
public sealed record CodeActionFix(
    string Title,
    string? Code,
    SourceSpan DiagnosticSpan,
    IReadOnlyList<CodeActionEdit> Edits,
    bool IsPreferred = false);

/// <summary>
/// Quick fix'ы линтера: по списку диагностик модуля строит текстовые правки.
///
/// Правка привязана к конкретной диагностике (код правила + span из
/// <see cref="Semantics.Diagnostic"/>), а её текст выводится из AST и
/// исходника: <c>Diagnostic</c> «данных исправления» не хранит, поэтому
/// кандидаты собираются обходом AST, а отбор — по совпадению (код, span) с
/// диагностикой. Это же гарантирует, что лампочка не предложит исправление
/// того, что редактор не подсветил.
///
/// Что умеем:
///   - <c>self-assign</c> — удалить <c>X = X;</c>;
///   - <c>useless-return</c> — удалить лишний <c>Возврат;</c>;
///   - <c>redundant-object-access</c> — убрать <c>ЭтотОбъект.</c>;
///   - <c>yoda-conditions</c> — поменять операнды местами;
///   - <c>compare-with-boolean</c> — свернуть <c>X = Истина</c> к <c>X</c>/<c>Не X</c>;
///   - <c>useless-ternary</c> — свернуть <c>?(У, Истина, Ложь)</c> к <c>У</c>;
///   - <c>redundant-null-comparison</c> — заменить сравнение на <c>Ложь</c>/<c>Истина</c>;
///   - <c>unused-lambda-param</c> — переименовать параметр в <c>_Имя</c>;
///   - для любой lint-диагностики — вставить
///     <c>// typedbsl-lint-disable-next-line &lt;код&gt;</c>
///     (см. <see cref="Compilation.LintSuppressions"/>).
///
/// Текст правки берётся из исходника как есть (без переформатирования):
/// регистр и переносы строк пользователя сохраняются.
/// </summary>
public static class CodeActions
{
    public static IReadOnlyList<CodeActionFix> Compute(
        ModuleAst module, string source, IReadOnlyList<Diagnostic> diagnostics)
    {
        if (diagnostics.Count == 0 || string.IsNullOrEmpty(source))
            return Array.Empty<CodeActionFix>();

        var map = new LineMap(source);
        var wanted = new HashSet<(string Code, SourceSpan Span)>();
        foreach (var d in diagnostics)
        {
            if (d.Span == SourceSpan.None) continue;
            if (LintRuleCodes.Canonical(d.Code) is not { } code) continue;
            wanted.Add((code, d.Span));
        }
        if (wanted.Count == 0) return Array.Empty<CodeActionFix>();

        var fixes = new List<CodeActionFix>();
        var ctx = new Context(map, wanted, fixes);

        Walk(module, ctx);

        // Подавление ортогонально структурным правкам и годится для любого
        // lint-правила, поэтому предлагается для всех lint-диагностик.
        foreach (var d in diagnostics)
        {
            if (LintRuleCodes.Canonical(d.Code) is not { } code) continue;
            if (d.Span == SourceSpan.None || d.Span.Line > map.LineCount) continue;
            fixes.Add(new CodeActionFix(
                $"Отключить правило '{code}' на этой строке",
                code,
                d.Span,
                new[]
                {
                    new CodeActionEdit(
                        new SourceSpan(d.Span.Line, 0, d.Span.Line, 0),
                        map.IndentOf(d.Span.Line)
                            + $"// typedbsl-lint-disable-next-line {code}" + map.NewLine),
                }));
        }

        return fixes;
    }

    // ───────────── обход AST ─────────────

    private sealed class Context
    {
        public Context(
            LineMap map, HashSet<(string Code, SourceSpan Span)> wanted, List<CodeActionFix> fixes)
        {
            Map = map;
            Wanted = wanted;
            Fixes = fixes;
        }

        public LineMap Map { get; }
        public HashSet<(string Code, SourceSpan Span)> Wanted { get; }
        public List<CodeActionFix> Fixes { get; }

        /// <summary>Есть ли диагностика правила <paramref name="code"/> на этом спане.</summary>
        public bool Wants(string code, SourceSpan span) => Wanted.Contains((code, span));

        public string Text(SourceSpan span) => Map.TextOf(span);

        /// <summary>Текст выражения как операнд: составные выражения — в скобках,
        /// иначе перестановка/сворачивание меняет приоритеты
        /// (<c>?(A + B, Истина, Ложь) * 2</c> → <c>(A + B) * 2</c>).</summary>
        public string OperandText(ExprAst expr)
        {
            var text = Map.TextOf(expr.Span);
            return expr is BinaryExprAst or UnaryExprAst or TernaryExprAst
                ? "(" + text + ")"
                : text;
        }

        public void Add(
            string title, string code, SourceSpan diagnosticSpan,
            IReadOnlyList<CodeActionEdit> edits, bool preferred = false)
            => Fixes.Add(new CodeActionFix(title, code, diagnosticSpan, edits, preferred));

        /// <summary>
        /// Удалить оператор: если он занимает строку целиком (до него только
        /// отступ, после — <c>;</c>, пробелы и/или комментарий), удаляется
        /// строка целиком; иначе — только сам оператор (с <c>;</c>), чтобы не
        /// задеть соседний код в той же строке
        /// (<c>Если X Тогда Y = Y; КонецЕсли;</c>).
        /// </summary>
        public CodeActionEdit DeleteStatement(SourceSpan span)
        {
            var end = Map.OffsetOf(span.EndLine, span.EndColumn);
            // Точка с запятой — не часть AST-спана оператора, но часть текста.
            if (end < Map.Text.Length && Map.Text[end] == ';') end++;

            var endColumn = end - Map.LineStartOffset(span.EndLine);
            if (span.Line == span.EndLine
                && Map.IsBlankRange(span.Line, 0, span.Column)
                && Map.IsTrailingBlank(span.EndLine, endColumn))
            {
                var next = span.Line + 1;
                return next <= Map.LineCount
                    ? new CodeActionEdit(new SourceSpan(span.Line, 0, next, 0), "")
                    : new CodeActionEdit(
                        new SourceSpan(span.Line, 0, span.Line, Map.LineLength(span.Line)), "");
            }

            return new CodeActionEdit(
                new SourceSpan(span.Line, span.Column, span.EndLine, endColumn), "");
        }
    }

    private static void Walk(AstNode node, Context ctx)
    {
        switch (node)
        {
            case AssignmentStmtAst a: AddSelfAssign(a, ctx); break;
            case ReturnStmtAst r: AddUselessReturn(r, ctx); break;
            case MemberAccessExprAst m: AddRedundantObjectAccess(m, ctx); break;
            case BinaryExprAst b:
                AddYodaCondition(b, ctx);
                AddCompareWithBoolean(b, ctx);
                AddRedundantNullComparison(b, ctx);
                break;
            case TernaryExprAst t: AddUselessTernary(t, ctx); break;
            case LambdaExprAst lam: AddUnusedLambdaParams(lam, ctx); break;
        }

        foreach (var child in AstQuery.ChildrenOf(node))
            Walk(child, ctx);
    }

    // ───────────── правила ─────────────

    /// <summary>8. <c>X = X;</c> → удалить оператор.</summary>
    private static void AddSelfAssign(AssignmentStmtAst a, Context ctx)
    {
        if (a.Target is not IdentifierExprAst target || a.Value is not IdentifierExprAst value) return;
        if (!target.Name.Equals(value.Name, StringComparison.OrdinalIgnoreCase)) return;
        if (!ctx.Wants(LintRuleCodes.SelfAssign, a.Span)) return;

        ctx.Add($"Удалить присваивание '{target.Name} = {value.Name}'",
            LintRuleCodes.SelfAssign, a.Span,
            new[] { ctx.DeleteStatement(a.Span) }, preferred: true);
    }

    /// <summary>13. Лишний <c>Возврат;</c> в конце процедуры → удалить.</summary>
    private static void AddUselessReturn(ReturnStmtAst r, Context ctx)
    {
        if (r.Value is not null) return;
        if (!ctx.Wants(LintRuleCodes.UselessReturn, r.Span)) return;

        ctx.Add("Удалить лишний 'Возврат'", LintRuleCodes.UselessReturn, r.Span,
            new[] { ctx.DeleteStatement(r.Span) }, preferred: true);
    }

    /// <summary>27. <c>ЭтотОбъект.Метод()</c> → <c>Метод()</c> (снести префикс).</summary>
    private static void AddRedundantObjectAccess(MemberAccessExprAst m, Context ctx)
    {
        if (m.Target is not IdentifierExprAst { Name: var name }) return;
        if (!name.Equals("ЭтотОбъект", StringComparison.OrdinalIgnoreCase)
            && !name.Equals("ThisObject", StringComparison.OrdinalIgnoreCase)) return;
        if (m.MemberSpan is not { } member) return;
        if (!ctx.Wants(LintRuleCodes.RedundantObjectAccess, m.Span)) return;
        if (Compare(m.Span, member) >= 0) return;   // член не правее начала — сносить нечего

        ctx.Add($"Убрать '{name}.'", LintRuleCodes.RedundantObjectAccess, m.Span,
            new[]
            {
                new CodeActionEdit(
                    new SourceSpan(m.Span.Line, m.Span.Column, member.Line, member.Column), ""),
            }, preferred: true);
    }

    /// <summary>28. <c>5 = X</c> → <c>X = 5</c> (со сменой знака на обратный).</summary>
    private static void AddYodaCondition(BinaryExprAst b, Context ctx)
    {
        if (b.Op is not (BinaryOp.Eq or BinaryOp.Neq or BinaryOp.Lt
            or BinaryOp.Gt or BinaryOp.Lte or BinaryOp.Gte)) return;
        if (!IsConstantLiteral(b.Left) || IsConstantLiteral(b.Right)) return;
        if (!ctx.Wants(LintRuleCodes.YodaConditions, b.Span)) return;

        var op = Flip(b.Op) switch
        {
            BinaryOp.Eq => "=",
            BinaryOp.Neq => "<>",
            BinaryOp.Lt => "<",
            BinaryOp.Gt => ">",
            BinaryOp.Lte => "<=",
            BinaryOp.Gte => ">=",
            _ => null,
        };
        if (op is null) return;

        ctx.Add("Поменять операнды местами", LintRuleCodes.YodaConditions, b.Span,
            new[]
            {
                new CodeActionEdit(b.Span, $"{ctx.Text(b.Right.Span)} {op} {ctx.Text(b.Left.Span)}"),
            },
            preferred: true);
    }

    /// <summary>22. <c>Флаг = Истина</c> → <c>Флаг</c>, <c>Флаг = Ложь</c> → <c>Не Флаг</c>.</summary>
    private static void AddCompareWithBoolean(BinaryExprAst b, Context ctx)
    {
        if (b.Op is not (BinaryOp.Eq or BinaryOp.Neq)) return;
        var left = BooleanLiteral(b.Left);
        var right = BooleanLiteral(b.Right);
        if (left is null == right is null) return;
        if (!ctx.Wants(LintRuleCodes.CompareWithBoolean, b.Span)) return;

        var value = left ?? right!.Value;
        var other = left is not null ? b.Right : b.Left;
        // X = Истина / X <> Ложь → X; X = Ложь / X <> Истина → Не X.
        var negate = (b.Op == BinaryOp.Eq) != value;
        var text = ctx.OperandText(other);

        ctx.Add(value ? "Упростить сравнение с 'Истина'" : "Упростить сравнение с 'Ложь'",
            LintRuleCodes.CompareWithBoolean, b.Span,
            new[] { new CodeActionEdit(b.Span, negate ? "Не " + text : text) },
            preferred: true);
    }

    /// <summary>23. <c>?(У, Истина, Ложь)</c> → <c>У</c>, <c>?(У, Ложь, Истина)</c> → <c>Не У</c>.</summary>
    private static void AddUselessTernary(TernaryExprAst t, Context ctx)
    {
        var then = BooleanLiteral(t.Then);
        var els = BooleanLiteral(t.Else);
        if (then is null || els is null || then == els) return;
        if (!ctx.Wants(LintRuleCodes.UselessTernary, t.Span)) return;

        var text = ctx.OperandText(t.Condition);
        ctx.Add(then == true ? "Заменить на условие" : "Заменить на 'Не условие'",
            LintRuleCodes.UselessTernary, t.Span,
            new[] { new CodeActionEdit(t.Span, then == true ? text : "Не " + text) },
            preferred: true);
    }

    /// <summary>20. <c>X = Неопределено</c> (где X не бывает Неопределено) → <c>Ложь</c>.</summary>
    private static void AddRedundantNullComparison(BinaryExprAst b, Context ctx)
    {
        if (b.Op is not (BinaryOp.Eq or BinaryOp.Neq)) return;
        if (IsUndefinedOrNullLiteral(b.Left) == IsUndefinedOrNullLiteral(b.Right)) return;
        if (!ctx.Wants(LintRuleCodes.RedundantNullComparison, b.Span)) return;

        ctx.Add("Заменить сравнение на константу", LintRuleCodes.RedundantNullComparison, b.Span,
            new[] { new CodeActionEdit(b.Span, b.Op == BinaryOp.Eq ? "Ложь" : "Истина") },
            preferred: true);
    }

    /// <summary>30. Неиспользуемый параметр лямбды → <c>_Имя</c> (соглашение об
    /// игнорируемых параметрах из правила 30).</summary>
    private static void AddUnusedLambdaParams(LambdaExprAst lam, Context ctx)
    {
        foreach (var p in lam.Params)
        {
            if (p.Name.StartsWith('_')) continue;
            var span = p.NameSpan ?? p.Span;
            if (!ctx.Wants(LintRuleCodes.UnusedLambdaParam, span)) continue;
            // У параметров лямбды Span — ровно токен имени (без аннотации типа).
            ctx.Add($"Переименовать '{p.Name}' в '_{p.Name}'",
                LintRuleCodes.UnusedLambdaParam, span,
                new[] { new CodeActionEdit(span, "_" + p.Name) });
        }
    }

    // ───────────── вспомогательное ─────────────

    private static bool? BooleanLiteral(ExprAst expr)
        => expr is LiteralExprAst { Kind: LiteralKind.Boolean, Value: bool value } ? value : null;

    private static bool IsUndefinedOrNullLiteral(ExprAst expr)
        => expr is LiteralExprAst { Kind: LiteralKind.Undefined or LiteralKind.Null };

    private static bool IsConstantLiteral(ExprAst expr) => expr switch
    {
        LiteralExprAst => true,
        UnaryExprAst { Op: UnaryOp.Minus or UnaryOp.Plus, Operand: LiteralExprAst } => true,
        _ => false,
    };

    private static BinaryOp Flip(BinaryOp op) => op switch
    {
        BinaryOp.Lt => BinaryOp.Gt,
        BinaryOp.Gt => BinaryOp.Lt,
        BinaryOp.Lte => BinaryOp.Gte,
        BinaryOp.Gte => BinaryOp.Lte,
        _ => op,
    };

    /// <summary>Сравнение позиций: отрицательное — <paramref name="a"/> раньше.</summary>
    private static int Compare(SourceSpan a, SourceSpan b)
    {
        var c = a.Line.CompareTo(b.Line);
        return c != 0 ? c : a.Column.CompareTo(b.Column);
    }

    /// <summary>
    /// Карта строк исходника: перевод (line, column) ↔ смещение в тексте.
    /// Строки — 1-based, колонки — 0-based (как <see cref="SourceSpan"/>;
    /// <c>\r</c> перед <c>\n</c> в длину строки не входит).
    /// </summary>
    private sealed class LineMap
    {
        private readonly int[] _starts;
        private readonly int[] _lengths;

        public LineMap(string text)
        {
            Text = text;
            var lines = text.Split('\n');
            _starts = new int[lines.Length];
            _lengths = new int[lines.Length];
            var offset = 0;
            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];
                _starts[i] = offset;
                _lengths[i] = line.EndsWith('\r') ? line.Length - 1 : line.Length;
                offset += line.Length + 1;   // + '\n'
            }
            NewLine = text.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
        }

        public string Text { get; }
        public string NewLine { get; }
        public int LineCount => _starts.Length;

        public int LineLength(int line) => _lengths[line - 1];
        public int LineStartOffset(int line) => _starts[line - 1];

        public int OffsetOf(int line, int column)
        {
            if (line < 1) return 0;
            if (line > _starts.Length) return Text.Length;
            // Колонка за концом строки (например, «до \r») прижимается к концу строки.
            var offset = _starts[line - 1] + Math.Min(Math.Max(column, 0), _lengths[line - 1]);
            return Math.Min(offset, Text.Length);
        }

        /// <summary>Текст исходника в диапазоне <paramref name="span"/>.</summary>
        public string TextOf(SourceSpan span)
        {
            if (span == SourceSpan.None) return "";
            var start = OffsetOf(span.Line, span.Column);
            var end = OffsetOf(span.EndLine, span.EndColumn);
            return end <= start ? "" : Text[start..end];
        }

        /// <summary>Отступ строки (ведущие пробелы/табы).</summary>
        public string IndentOf(int line)
        {
            if (line < 1 || line > _starts.Length) return "";
            var offset = _starts[line - 1];
            var i = offset;
            while (i < offset + _lengths[line - 1] && (Text[i] == ' ' || Text[i] == '\t')) i++;
            return Text[offset..i];
        }

        /// <summary>Только пробелы/табы в диапазоне колонок [from, to) строки.</summary>
        public bool IsBlankRange(int line, int from, int to)
        {
            var start = OffsetOf(line, from);
            var end = OffsetOf(line, to);
            for (var i = start; i < end; i++)
                if (Text[i] != ' ' && Text[i] != '\t') return false;
            return true;
        }

        /// <summary>После оператора на строке — только пробелы и, возможно,
        /// комментарий (<c>;</c>, <c>//</c>, <c>'</c>): строку можно удалить целиком.</summary>
        public bool IsTrailingBlank(int line, int fromColumn)
        {
            var start = OffsetOf(line, fromColumn);
            var end = OffsetOf(line, LineLength(line));
            var i = start;
            while (i < end && (Text[i] == ' ' || Text[i] == '\t')) i++;
            if (i < end && Text[i] == ';') i++;
            while (i < end && (Text[i] == ' ' || Text[i] == '\t')) i++;
            return i >= end || Text[i] == '/' || Text[i] == '\'';
        }
    }
}
