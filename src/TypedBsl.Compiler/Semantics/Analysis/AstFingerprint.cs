using System.Globalization;
using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// Структурный «отпечаток» узла AST — канонический текст без позиций
/// (<see cref="SourceSpan"/>) и форматирования, но со всем остальным: имена
/// (в нижнем регистре — лексер BSL case-insensitive), литералы, операторы,
/// ключи полей и порядок детей (<see cref="AstQuery.ChildrenOf"/>).
///
/// Нужен правилам-дублям (<see cref="LintRuleCodes.DuplicateCondition"/>,
/// <see cref="LintRuleCodes.DuplicateBranch"/>,
/// <see cref="LintRuleCodes.DuplicateAlternative"/>): сравнивать узлы «в лоб»
/// нельзя — у двух одинаковых на вид выражений различаются span'ы и списки
/// (record-равенство сравнивает их по ссылке).
/// </summary>
internal static class AstFingerprint
{
    /// <summary>Отпечаток узла (для <c>null</c> — <c>"null"</c>).</summary>
    public static string Of(AstNode? node)
    {
        var sb = new StringBuilder();
        Append(node, sb);
        return sb.ToString();
    }

    /// <summary>
    /// Отпечаток аннотации типа. <see cref="TypeRef"/> не входит в
    /// <see cref="AstQuery.ChildrenOf"/>, поэтому обход у него свой.
    /// </summary>
    public static string OfType(TypeRef? typeRef) => TypeKey(typeRef);

    private static void Append(AstNode? node, StringBuilder sb)
    {
        if (node is null)
        {
            sb.Append("null");
            return;
        }
        sb.Append('(').Append(Describe(node));
        foreach (var child in AstQuery.ChildrenOf(node))
        {
            sb.Append(' ');
            Append(child, sb);
        }
        sb.Append(')');
    }

    /// <summary>
    /// Скалярные поля узла — то, чего нет в детях <see cref="AstQuery.ChildrenOf"/>.
    /// Имена и ключи — в нижнем регистре, литералы — в инвариантной культуре.
    /// </summary>
    private static string Describe(AstNode node) => node switch
    {
        LiteralExprAst l => $"Lit:{l.Kind}:{ValueKey(l.Value)}",
        IdentifierExprAst i => $"Id:{Lower(i.Name)}",
        MemberAccessExprAst m => $"Member:{Lower(m.Member)}",
        BinaryExprAst b => $"Bin:{b.Op}",
        UnaryExprAst u => $"Un:{u.Op}",
        CallExprAst c => c.Incomplete ? "Call:incomplete" : "Call",
        NewExprAst n => $"New:{TypeNameKey(n.TypeName)}:{TypeExprKey(n.TypeExpr)}",
        VarDeclStmtAst v => $"Var:{Lower(v.Decl.Name)}:{TypeKey(v.Decl.Type)}:{v.Decl.IsExport}",
        LetStmtAst let => $"Let:{Lower(let.Name)}:{TypeKey(let.Type)}",
        ForStmtAst f => $"For:{Lower(f.Variable)}",
        ForEachStmtAst fe => $"ForEach:{Lower(fe.Variable)}",
        GotoStmtAst g => $"Goto:{Lower(g.Label)}",
        LabelStmtAst lbl => $"Label:{Lower(lbl.Name)}",
        NamedStructFieldAst nf => $"Field:{Lower(nf.Key)}",
        SpreadStructFieldAst => "Spread",
        ArrayElementAst => "ArrayElem",
        ParamAst p => $"Param:{Lower(p.Name)}:{p.ByVal}:{TypeKey(p.Type)}",
        LambdaExprAst lam => $"Lambda:block={lam.IsBlockBody}",
        TypeCasePatternAst tp => $"TypeCase:{TypeNameKey(tp.TypeName)}",
        LiteralCasePatternAst => "LitCase",
        CaseBranchAst => "Branch",
        FuncDeclAst f => $"Func:{Lower(f.Name)}",
        RecordDeclAst r => $"Record:{Lower(r.Name)}",
        ModuleAst m => $"Module:{Lower(m.ModuleName ?? "")}",
        _ => node.GetType().Name,
    };

    private static string TypeExprKey(ExprAst? typeExpr)
        => typeExpr is null ? "" : Of(typeExpr);

    private static string TypeKey(TypeRef? t) => t switch
    {
        null => "",
        NamedTypeRef n =>
            $"N:{TypeNameKey(n.Name)}({string.Join(",", n.TypeArgsOrEmpty.Select(TypeKey))})",
        UnionTypeRef u => $"U({string.Join("|", u.Alternatives.Select(TypeKey))})",
        FunctionTypeRef f =>
            $"F({string.Join(",", f.Parameters.Select(TypeKey))})->{TypeKey(f.Return)}",
        StructTypeRef s => $"S{{{string.Join(",", s.Fields
            .OrderBy(kv => kv.Key, StringComparer.OrdinalIgnoreCase)
            .Select(kv => Lower(kv.Key) + ":" + TypeKey(kv.Value)))}}}",
        StringLiteralTypeRef sl => $"L:{sl.Value}",
        _ => t.GetType().Name,
    };

    private static string TypeNameKey(QualifiedName? name)
        => name is null ? "" : string.Join(".", name.Parts.Select(Lower));

    private static string Lower(string? s) => (s ?? "").ToLowerInvariant();

    private static string ValueKey(object? value) => value switch
    {
        null => "null",
        bool b => b ? "true" : "false",
        string s => "\"" + s + "\"",
        IFormattable f => f.ToString(null, CultureInfo.InvariantCulture),
        _ => value.ToString() ?? "",
    };
}
