using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// Захватывает <c>LINE_COMMENT</c> из скрытого канала ANTLR и привязывает
/// к AST-узлам:
///
///   Header             — блок комментариев до первой декларации, отделённый
///                        пустой строкой. Лицензии, шапка модуля.
///   LeadingDeclaration — непосредственно перед декларацией (Функция/Record/Перем).
///   LeadingStatement   — непосредственно перед statement в теле.
///   TrailingStatement  — на той же строке после statement (эмитится со следующей
///                        строки в MVP).
///
/// Для trailing привязка идёт только к statement-спанам (не к вложенным
/// expression-спанам), иначе trailing приклеится к последнему литералу.
///
/// Control comments <c>// typedbsl ...</c> пропускаются — обработаны
/// <see cref="ControlCommentApplyPass"/>. В BSL-вывод они не попадают, поэтому и
/// разрывом блока не считаются (T-10): bsldoc над объявлением остаётся
/// привязанным, даже если между ними стоит
/// <c>// typedbsl-lint-disable-next-line …</c> — иначе блок считался отделённым
/// «пустой строкой» и отбрасывался.
///
/// P3-17: блочные комментарии <c>/* … */</c> (<c>BLOCK_COMMENT</c>) разворачиваются
/// в <c>//</c>-строки (в BSL блочных комментариев нет): одна строка блока — одна
/// <c>//</c>-строка, ведущие <c>*</c> снимаются.
///
/// Первый проход в pipeline: работает на исходном AST до lowering.
/// Требует <see cref="PassContext.SourceText"/>; если null — no-op.
/// </summary>
public sealed class CommentCapturePass : IAstPass
{
    public string Name => "Comment Capture";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        if (string.IsNullOrEmpty(context.SourceText))
            return new PassResult(module, Array.Empty<Diagnostic>());

        var rawComments = ReadComments(context.SourceText, out var serviceLines);
        if (rawComments.Count == 0)
            return new PassResult(module, Array.Empty<Diagnostic>());

        var allSpans = new List<SourceSpan>();
        var declSpans = new HashSet<SourceSpan>();
        var stmtSpans = new HashSet<SourceSpan>();
        CollectSpans(module, allSpans, declSpans, stmtSpans);
        allSpans.Sort((a, b) =>
            a.Line != b.Line ? a.Line.CompareTo(b.Line) : a.Column.CompareTo(b.Column));

        var diagnostics = new List<Diagnostic>();
        var header = new List<string>();
        var byAnchor = new Dictionary<SourceSpan, List<AttachedComment>>();

        foreach (var block in GroupIntoBlocks(rawComments, serviceLines))
        {
            var firstLine = block[0].Line;
            var lastLine = block[^1].Line;
            var firstCol = block[0].Column;

            // Trailing: на той же строке, что и блок, есть statement-узел,
            // заканчивающийся до комментария
            var trailingNode = allSpans
                .Where(s => s.Line == lastLine
                            && s.EndColumn <= firstCol
                            && (stmtSpans.Contains(s) || declSpans.Contains(s)))
                .Cast<SourceSpan?>()
                .LastOrDefault();

            if (trailingNode is { } tn)
            {
                Attach(byAnchor, tn, block, CommentPlacement.TrailingStatement, tn);
                continue;
            }

            // Next: первый AST-узел после блока
            var nextNode = allSpans
                .Where(s => s.Line > lastLine)
                .Cast<SourceSpan?>()
                .FirstOrDefault();

            if (nextNode is not { } nn)
            {
                // P3-17: комментарий внутри выражения (`Возврат 1 + /* к */ 2;`) —
                // привязываем к объемлющему оператору как ведущий, иначе он
                // терялся бы с предупреждением.
                if (TryFindContainer(allSpans, stmtSpans, declSpans, firstLine, firstCol, lastLine)
                    is { } container)
                {
                    Attach(byAnchor, container, block, CommentPlacement.LeadingStatement, container);
                    continue;
                }

                diagnostics.Add(new Diagnostic(
                    new SourceSpan(firstLine, block[0].Column, lastLine, 0),
                    $"Блок комментариев в строке {firstLine} не привязан ни к одному узлу AST.",
                    DiagnosticSeverity.Warning, DiagnosticCodes.OrphanComment));
                continue;
            }

            var blankLineBetween = HasGap(lastLine, nn.Line, serviceLines);

            // Header: блок до первой декларации, отделён пустой строкой
            if (blankLineBetween && IsBeforeFirstDeclaration(module, nn))
            {
                foreach (var c in block) header.Add(c.Text);
                continue;
            }

            // Leading (нужна смежность, без пустой строки)
            if (!blankLineBetween)
            {
                var placement = declSpans.Contains(nn)
                    ? CommentPlacement.LeadingDeclaration
                    : CommentPlacement.LeadingStatement;
                Attach(byAnchor, nn, block, placement, nn);
                continue;
            }

            // P3-17: тот же приём для комментария внутри выражения, отделённого от
            // «следующего узла» пустой строкой (`X = А + /* к */ 5;`).
            if (TryFindContainer(allSpans, stmtSpans, declSpans, firstLine, firstCol, lastLine)
                is { } inlineContainer)
            {
                Attach(byAnchor, inlineContainer, block,
                    CommentPlacement.LeadingStatement, inlineContainer);
                continue;
            }

            diagnostics.Add(new Diagnostic(
                new SourceSpan(firstLine, block[0].Column, lastLine, 0),
                $"Блок комментариев в строке {firstLine} отделён пустой строкой от " +
                $"следующего узла AST (строка {nn.Line}) и отброшен.",
                DiagnosticSeverity.Warning, DiagnosticCodes.OrphanComment));
        }

        var byAnchorReadonly = byAnchor.ToDictionary(
            kv => kv.Key,
            kv => (IReadOnlyList<AttachedComment>)kv.Value);
        context.Set(new CommentAttachments(header, byAnchorReadonly));
        return new PassResult(module, diagnostics);
    }

    // ───────────── lexer ─────────────

    /// <summary>Комментарий из исходника: готовая <c>//</c>-строка + место в тексте.</summary>
    private readonly record struct RawComment(string Text, int Line, int Column);

    private static List<RawComment> ReadComments(string source, out HashSet<int> serviceLines)
    {
        var result = new List<RawComment>();
        serviceLines = new HashSet<int>();
        foreach (var c in SourceComments.Read(source))
        {
            var raw = c.Text;

            if (raw.StartsWith("//", StringComparison.Ordinal))
            {
                // Control comments (`// typedbsl …`) и управляющие комментарии
                // линтера (`// typedbsl-lint-…`, P4-14d) — служебные: их
                // разбирают ControlCommentParser / LintSuppressions, в AST и
                // BSL-вывод они не переносятся. Строки запоминаем: для
                // группировки блоков и проверки смежности они прозрачны (T-10).
                if (raw.StartsWith("// typedbsl", StringComparison.Ordinal))
                {
                    serviceLines.Add(c.Line);
                    continue;
                }
                result.Add(new RawComment(raw, c.Line, c.Column));
                continue;
            }

            // P3-17: `/* … */` → несколько `//`-строк. Строка последней
            // `//`-строки — последняя строка блока, иначе «следующий узел
            // после комментария» считался бы по первой строке и привязка
            // leading/trailing ломалась.
            var endLine = c.Line + CountNewlines(raw);
            var lines = ToLineComments(raw);
            for (var i = 0; i < lines.Count; i++)
                result.Add(new RawComment(
                    lines[i], Math.Min(c.Line + i, endLine), c.Column));
        }
        return result;
    }

    private static int CountNewlines(string text)
    {
        var count = 0;
        foreach (var ch in text)
            if (ch == '\n') count++;
        return count;
    }

    /// <summary>
    /// P3-17: тело блочного комментария → строки <c>// …</c>. Снимаются маркеры
    /// <c>/*</c>/<c>*/</c>, отступы каждой строки и ведущая <c>*</c> (стиль JSDoc),
    /// пустые строки по краям отбрасываются, внутренние остаются <c>//</c>.
    /// </summary>
    private static List<string> ToLineComments(string raw)
    {
        var body = raw;
        if (body.StartsWith("/*", StringComparison.Ordinal)) body = body[2..];
        if (body.EndsWith("*/", StringComparison.Ordinal)) body = body[..^2];

        var parts = body.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var lines = new List<string>(parts.Length);
        for (var i = 0; i < parts.Length; i++)
        {
            var line = parts[i].Trim();
            // Первая строка продолжает `/*`, последующие могут начинаться с `*`.
            if (i > 0 && line.StartsWith("*", StringComparison.Ordinal))
                line = line[1..].TrimStart();
            lines.Add(line);
        }

        while (lines.Count > 0 && lines[0].Length == 0) lines.RemoveAt(0);
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);

        for (var i = 0; i < lines.Count; i++)
            lines[i] = lines[i].Length == 0 ? "//" : "// " + lines[i];

        return lines;
    }

    // ───────────── grouping ─────────────

    private static List<List<RawComment>> GroupIntoBlocks(
        List<RawComment> comments, HashSet<int> serviceLines)
    {
        var blocks = new List<List<RawComment>>();
        List<RawComment>? current = null;
        int? prevLine = null;

        foreach (var c in comments)
        {
            if (current is null || HasGap(prevLine!.Value, c.Line, serviceLines))
            {
                current = new List<RawComment>();
                blocks.Add(current);
            }
            current.Add(c);
            prevLine = c.Line;
        }
        return blocks;
    }

    /// <summary>
    /// Между строками <paramref name="fromLine"/> и <paramref name="toLine"/>
    /// есть настоящий разрыв — пустая строка или код. Служебные комментарии
    /// (<c>// typedbsl …</c>, <see cref="serviceLines"/>) разрывом не считаются
    /// (T-10): в BSL-вывод они не переносятся, поэтому bsldoc и объявление под
    /// ними остаются смежными.
    /// </summary>
    private static bool HasGap(int fromLine, int toLine, HashSet<int> serviceLines)
    {
        for (var line = fromLine + 1; line < toLine; line++)
            if (!serviceLines.Contains(line)) return true;
        return false;
    }

    private static void Attach(
        Dictionary<SourceSpan, List<AttachedComment>> map,
        SourceSpan anchor,
        List<RawComment> block,
        CommentPlacement placement,
        SourceSpan anchorSpan)
    {
        if (!map.TryGetValue(anchor, out var list))
        {
            list = new List<AttachedComment>();
            map[anchor] = list;
        }
        foreach (var c in block)
        {
            list.Add(new AttachedComment(
                c.Text,
                new SourceSpan(c.Line, c.Column, c.Line, c.Column + c.Text.Length),
                placement,
                anchorSpan));
        }
    }

    /// <summary>
    /// P3-17: объемлющий statement/declaration для комментария внутри выражения
    /// (<c>Возврат 1 + /* к */ 2;</c>). Берётся только оператор, начинающийся на
    /// той же строке, что и комментарий, и самый внутренний из них: иначе
    /// «хвостовой» комментарий в конце тела функции притянулся бы к самой функции
    /// и уехал бы в её начало.
    /// </summary>
    private static SourceSpan? TryFindContainer(
        List<SourceSpan> allSpans,
        HashSet<SourceSpan> stmtSpans,
        HashSet<SourceSpan> declSpans,
        int line,
        int col,
        int endLine)
    {
        SourceSpan? best = null;
        foreach (var s in allSpans)
        {
            if (s.Line != line || s.Column > col) continue;
            if (!stmtSpans.Contains(s) && !declSpans.Contains(s)) continue;
            if (s.EndLine < endLine) continue;

            if (best is not { } b
                || s.Column > b.Column
                || (s.Column == b.Column && s.EndColumn < b.EndColumn))
                best = s;
        }
        return best;
    }

    private static bool IsBeforeFirstDeclaration(ModuleAst module, SourceSpan span)
    {
        int firstDeclLine = int.MaxValue;
        if (module.Variables.Count > 0)
            firstDeclLine = Math.Min(firstDeclLine, module.Variables[0].Span.Line);
        if (module.AliasesOrEmpty.Count > 0)
            firstDeclLine = Math.Min(firstDeclLine, module.AliasesOrEmpty[0].Span.Line);
        if (module.RecordsOrEmpty.Count > 0)
            firstDeclLine = Math.Min(firstDeclLine, module.RecordsOrEmpty[0].Span.Line);
        if (module.Declarations.Count > 0)
            firstDeclLine = Math.Min(firstDeclLine, module.Declarations[0].Span.Line);

        return firstDeclLine == int.MaxValue || span.Line <= firstDeclLine;
    }

    // ───────────── AST traversal ─────────────

    private static void CollectSpans(
        ModuleAst module,
        List<SourceSpan> all,
        HashSet<SourceSpan> decls,
        HashSet<SourceSpan> stmts)
    {
        foreach (var v in module.Variables)
        {
            // Line-based anchor: VarDeclAst.Span указывает на имя (2:6),
            // а комментарий привязывается к началу строки (2:0).
            var anchor = new SourceSpan(v.Span.Line, 0, v.Span.EndLine, v.Span.EndColumn);
            all.Add(anchor);
            decls.Add(anchor);
            stmts.Add(anchor);
        }
        // Z2: алиас типа (`Псевдоним X = A | B;`) — такое же объявление: без него
        // комментарий над ним искал «следующий узел AST» через всё объявление
        // и падал с предупреждением «отделён пустой строкой … и отброшен».
        foreach (var a in module.AliasesOrEmpty)
        {
            all.Add(a.Span);
            decls.Add(a.Span);
            stmts.Add(a.Span);
        }
        foreach (var r in module.RecordsOrEmpty)
        {
            all.Add(r.Span);
            decls.Add(r.Span);
            stmts.Add(r.Span);
            foreach (var f in r.Fields) all.Add(f.Span);

            foreach (var method in r.MethodsOrEmpty)
            {
                all.Add(method.Span);
                decls.Add(method.Span);
                stmts.Add(method.Span);
                foreach (var p in method.Params) all.Add(p.Span);
                foreach (var lv in method.LocalVars) all.Add(lv.Span);
                CollectStmt(method.Body, all, stmts);
            }
        }
        foreach (var f in module.Declarations)
        {
            all.Add(f.Span);
            decls.Add(f.Span);
            stmts.Add(f.Span);
            foreach (var p in f.Params) all.Add(p.Span);
            foreach (var lv in f.LocalVars) all.Add(lv.Span);
            CollectStmt(f.Body, all, stmts);
        }
        CollectStmt(module.TopLevelStatements, all, stmts);
    }

    private static void CollectStmt(
        StmtAst stmt, List<SourceSpan> all, HashSet<SourceSpan> stmts)
    {
        // BlockStmtAst — контейнер, не anchor. Его Span совпадает по началу
        // с первым вложенным statement, что ломает выбор nextNode при сортировке
        // (блок оказывается раньше и «съедает» комментарий). Рекурсируем сразу.
        if (stmt is BlockStmtAst block)
        {
            foreach (var s in block.Statements) CollectStmt(s, all, stmts);
            return;
        }

        all.Add(stmt.Span);
        stmts.Add(stmt.Span);

        switch (stmt)
        {
            case LetStmtAst let:
                CollectExpr(let.Initializer, all);
                break;
            case VarDeclStmtAst:
            case RegionStmtAst:
            case EndRegionStmtAst:
                break;
            case AssignmentStmtAst a:
                CollectExpr(a.Target, all);
                CollectExpr(a.Value, all);
                break;
            case CallStmtAst c:
                CollectExpr(c.Call, all);
                break;
            case ReturnStmtAst r:
                if (r.Value is not null) CollectExpr(r.Value, all);
                break;
            case IfStmtAst i:
                CollectExpr(i.Condition, all);
                CollectStmt(i.ThenBody, all, stmts);
                foreach (var (cond, body) in i.ElseIfs)
                {
                    CollectExpr(cond, all);
                    CollectStmt(body, all, stmts);
                }
                if (i.ElseBody is not null) CollectStmt(i.ElseBody, all, stmts);
                break;
            case WhileStmtAst w:
                CollectExpr(w.Condition, all);
                CollectStmt(w.Body, all, stmts);
                break;
            case ForStmtAst f:
                CollectExpr(f.From, all);
                CollectExpr(f.To, all);
                CollectStmt(f.Body, all, stmts);
                break;
            case ForEachStmtAst fe:
                CollectExpr(fe.In, all);
                CollectStmt(fe.Body, all, stmts);
                break;
            case TryStmtAst t:
                CollectStmt(t.TryBody, all, stmts);
                CollectStmt(t.ExceptBody, all, stmts);
                break;
            case RaiseStmtAst ra:
                if (ra.Value is not null) CollectExpr(ra.Value, all);
                break;
            case ExecuteStmtAst ex:
                CollectExpr(ex.Arg, all);
                break;
            case WaitStmtAst ws:
                CollectExpr(ws.Operand, all);
                break;
            case LabelStmtAst lbl:
                if (lbl.Inner is not null) CollectStmt(lbl.Inner, all, stmts);
                break;
        }
    }

    private static void CollectExpr(ExprAst expr, List<SourceSpan> all)
    {
        all.Add(expr.Span);
        switch (expr)
        {
            case MemberAccessExprAst m:
                CollectExpr(m.Target, all);
                break;
            case IndexAccessExprAst ix:
                CollectExpr(ix.Target, all);
                CollectExpr(ix.Index, all);
                break;
            case CallExprAst c:
                CollectExpr(c.Target, all);
                foreach (var a in c.Arguments) if (a is not null) CollectExpr(a, all);
                break;
            case BinaryExprAst b:
                CollectExpr(b.Left, all);
                CollectExpr(b.Right, all);
                break;
            case UnaryExprAst u:
                CollectExpr(u.Operand, all);
                break;
            case TernaryExprAst t:
                CollectExpr(t.Condition, all);
                CollectExpr(t.Then, all);
                CollectExpr(t.Else, all);
                break;
            case NewExprAst n:
                if (n.TypeExpr is not null) CollectExpr(n.TypeExpr, all);
                foreach (var a in n.Arguments) if (a is not null) CollectExpr(a, all);
                break;
            case WaitExprAst w:
                CollectExpr(w.Operand, all);
                break;
            case LambdaExprAst lam:
                CollectExpr(lam.Body, all);
                if (lam.BlockBody is not null) CollectStmt(lam.BlockBody, all, new HashSet<SourceSpan>());
                break;
        }
    }
}
