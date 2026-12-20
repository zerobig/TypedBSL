using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics.Query;

/// <summary>Узел цепочки «расширить/сузить выделение»: диапазон и внешний
/// (родительский) диапазон.</summary>
public sealed record SelectionRangeInfo(SourceSpan Span, SelectionRangeInfo? Parent);

/// <summary>
/// «Расширить выделение» (Shift+Alt+→) по AST: от самого узкого узла,
/// содержащего позицию, к модулю целиком. В отличие от VS Code по словам,
/// выделяет синтаксические конструкции (вызов, аргумент, оператор, блок).
/// </summary>
public static class SelectionRanges
{
    public static SelectionRangeInfo? Compute(ModuleAst module, int line, int col)
    {
        var spans = new List<SourceSpan>();
        Collect(module, line, col, spans);
        if (spans.Count == 0) return null;

        // От самого узкого к самому широкому; дубликаты диапазонов убираем.
        spans.Sort(static (a, b) => Size(a).CompareTo(Size(b)));
        var ranges = new List<SourceSpan>();
        foreach (var span in spans)
            if (ranges.Count == 0 || ranges[^1] != span)
                ranges.Add(span);

        // LSP: возвращаем самый узкий диапазон, Parent ведёт наружу.
        SelectionRangeInfo? outer = null;
        for (var i = ranges.Count - 1; i >= 0; i--)
            outer = new SelectionRangeInfo(ranges[i], outer);
        return outer;
    }

    private static int Size(SourceSpan s)
        => s.EndLine != s.Line
            ? (s.EndLine - s.Line) * 1_000_000 + s.EndColumn
            : s.EndColumn - s.Column;

    private static void Collect(AstNode node, int line, int col, List<SourceSpan> spans)
    {
        if (!AstQuery.SpanContains(node.Span, line, col)) return;
        if (node.Span != SourceSpan.None) spans.Add(node.Span);

        foreach (var child in ChildrenWithTypes(node))
            Collect(child, line, col, spans);
    }

    /// <summary>Дети узла + type-аннотации (<see cref="AstQuery.ChildrenOf"/> их не
    /// обходит): выделение должно расти и по типам (<c>X: Массив&lt;Строка&gt;</c>).</summary>
    private static IEnumerable<AstNode> ChildrenWithTypes(AstNode node)
    {
        foreach (var child in AstQuery.ChildrenOf(node)) yield return child;

        switch (node)
        {
            case VarDeclAst v when v.Type is not null: yield return v.Type; break;
            case ParamAst p when p.Type is not null: yield return p.Type; break;
            case LetStmtAst l when l.Type is not null: yield return l.Type; break;
            case FuncDeclAst f when f.ReturnType is not null: yield return f.ReturnType; break;
            case RecordDeclAst r when r.AliasType is not null: yield return r.AliasType; break;

            case NamedTypeRef n:
                foreach (var arg in n.TypeArgsOrEmpty) yield return arg;
                break;
            case UnionTypeRef u:
                foreach (var alt in u.Alternatives) yield return alt;
                break;
            case FunctionTypeRef ft:
                foreach (var p in ft.Parameters) yield return p;
                yield return ft.Return;
                break;
            case StructTypeRef s:
                foreach (var f in s.Fields.Values) yield return f;
                break;
        }
    }
}
