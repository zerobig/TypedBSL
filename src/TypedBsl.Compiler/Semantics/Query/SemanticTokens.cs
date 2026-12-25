using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics.Query;

/// <summary>
/// Semantic token для LSP (P5-5): координаты 0-based (line, character UTF-16),
/// как требует протокол <c>textDocument/semanticTokens</c>.
/// </summary>
public sealed record SemanticTokenSpan(
    int Line,
    int StartChar,
    int Length,
    string TokenType,
    IReadOnlyList<string> Modifiers);

/// <summary>
/// Контекстно-зависимая подсветка (semantic tokens). Дополняет tmLanguage:
/// имена типов (<c>Запрос</c>, <c>СправочникСсылка.X</c>) отличаются от имён
/// переменных, чего статическая грамматика подсветки дать не может.
///
/// Классификация:
///   • <see cref="IdentifierExprAst"/> — по scope: переменная / параметр /
///     функция / record (тип).
///   • <see cref="NamedTypeRef"/> в аннотациях — <c>type</c>.
///   • <see cref="NewExprAst.TypeNameSpan"/> (<c>Новый Запрос</c>) — <c>type</c>.
///   • имена объявлений (<c>Функция А</c>, <c>Record Point</c>,
///     <c>Псевдоним X</c>) — function/struct; правая часть
///     <c>Псевдоним X = A | B</c> — <c>type</c>, как аннотация.
///   • <see cref="MemberAccessExprAst"/>.<c>Member</c> — property.
/// </summary>
public static class SemanticTokens
{
    public const string Variable = "variable";
    public const string Parameter = "parameter";
    public const string Function = "function";
    public const string Struct = "struct";
    public const string Type = "type";
    public const string Property = "property";

    public static IReadOnlyList<SemanticTokenSpan> Compute(ModuleAst module, SemanticAnalyzer analyzer)
    {
        var tokens = new List<SemanticTokenSpan>();
        Walk(module, module, analyzer, tokens);

        // LSP требует токены в порядке следования (по строке, затем столбцу).
        tokens.Sort(static (a, b) =>
        {
            var c = a.Line.CompareTo(b.Line);
            return c != 0 ? c : a.StartChar.CompareTo(b.StartChar);
        });
        return tokens;
    }

    private static void Walk(
        AstNode node, ModuleAst module, SemanticAnalyzer analyzer, List<SemanticTokenSpan> tokens)
    {
        switch (node)
        {
            case FuncDeclAst f:
                Add(tokens, f.NameSpan, Function);
                CollectTypeRef(f.ReturnType, tokens);
                break;

            case RecordDeclAst rd:
                Add(tokens, rd.NameSpan, Struct);
                // P2-15h: `Рекорд X = <тип>` — подсвечиваем выражение типа справа
                // (поля такой записи в AST пусты, их даёт семантика).
                CollectTypeRef(rd.AliasType, tokens);
                // Поля Record — property, не параметры функции. Обходим вручную,
                // чтобы не попасть в общий ChildrenOf (ParamAst → parameter).
                foreach (var field in rd.Fields)
                {
                    Add(tokens, field.NameSpan, Property);
                    CollectTypeRef(field.Type, tokens);
                }
                foreach (var m in rd.MethodsOrEmpty)
                    Walk(m, module, analyzer, tokens);
                return;

            case AliasDeclAst a:
                // `Псевдоним X = Zod_Строка | Zod_Число` — имя типа, как у
                // Record'а (struct), а правая часть — `type`: без этого вся
                // строка оставалась неподсвеченной (ChildrenOf аннотации типов
                // не обходит, а для RecordDeclAst правая часть собирается
                // вручную — CollectTypeRef(rd.AliasType)).
                Add(tokens, a.NameSpan, Struct);
                CollectTypeRef(a.Type, tokens);
                return;

            case IdentifierExprAst id:
                ClassifyIdentifier(id, module, analyzer, tokens);
                break;

            case VarDeclAst v:
                Add(tokens, v.NameSpan, Variable);
                CollectTypeRef(v.Type, tokens);
                break;

            case ParamAst p:
                Add(tokens, p.NameSpan, Parameter);
                CollectTypeRef(p.Type, tokens);
                break;

            case NewExprAst n:
                // `Новый Запрос` / `Новый СправочникСсылка.Номенклатура(...)`.
                Add(tokens, n.TypeNameSpan, Type);
                // P3-16: `Новый ТаблицаЗначений<Данные>(...)` — аргументы типа тоже `type`.
                foreach (var arg in n.TypeArgsOrEmpty) CollectTypeRef(arg, tokens);
                break;

            case MemberAccessExprAst m:
                AddMember(tokens, m);
                break;
        }

        foreach (var child in AstQuery.ChildrenOf(node))
            Walk(child, module, analyzer, tokens);
    }

    private static void ClassifyIdentifier(
        IdentifierExprAst id, ModuleAst module, SemanticAnalyzer analyzer, List<SemanticTokenSpan> tokens)
    {
        var scope = analyzer.GetScopeAtPosition(module, id.Span.Line, id.Span.Column);
        var symbol = scope?.Lookup(id.Name);
        // P1-6: Records — в отдельном type-namespace, значение ищется первым
        // (одноимённые `Функция X()` и `Рекорд X` различаются по контексту).
        var type = symbol is not null
            ? symbol.Kind switch
            {
                SymbolKind.Function => Function,
                SymbolKind.Record => Type,
                SymbolKind.Parameter => Parameter,
                SymbolKind.Variable => Variable,
                _ => Variable,
            }
            : scope?.LookupType(id.Name) is not null ? Type : Variable;
        // Длина — по имени, а не по span: `AstBuilder`/desugar'ы дают
        // IdentifierExprAst span всего выражения (`Сообщить(Запрос)` →
        // `new IdentifierExprAst(span, name)`), и такой токен перекрывает
        // соседей (типы в `X: Тип = …`, аргументы вызова). LSP-клиент
        // перекрытые токены отбрасывает — подсветка внутри выражения терялась.
        Add(tokens, id.Span, type, length: id.Name.Length);
    }

    private static void CollectTypeRef(TypeRef? typeRef, List<SemanticTokenSpan> tokens)
    {
        switch (typeRef)
        {
            case NamedTypeRef n:
                Add(tokens, n.Span, Type);
                foreach (var arg in n.TypeArgsOrEmpty) CollectTypeRef(arg, tokens);
                break;
            case UnionTypeRef u:
                foreach (var alt in u.Alternatives) CollectTypeRef(alt, tokens);
                break;
            case FunctionTypeRef ft:
                foreach (var p in ft.Parameters) CollectTypeRef(p, tokens);
                CollectTypeRef(ft.Return, tokens);
                break;
        }
    }

    /// <summary>Правая часть <c>X.Поле</c> — подсвечивается как property.</summary>
    private static void AddMember(List<SemanticTokenSpan> tokens, MemberAccessExprAst m)
    {
        if (string.IsNullOrEmpty(m.Member)) return;

        // Точный span имени из AstBuilder. Span самого MemberAccess включает
        // «хвост» вызова (`Запрос.Выполнить()` → от `Запрос` до `)`), поэтому
        // по нему позицию имени вычислить нельзя.
        if (m.MemberSpan is { } ms)
        {
            Add(tokens, ms, Property);
            return;
        }

        // Fallback для синтетических узлов (desugar) без MemberSpan.
        var start = m.Span.EndColumn - m.Member.Length;
        if (start < 0) return;
        tokens.Add(new SemanticTokenSpan(
            m.Span.EndLine - 1, start, m.Member.Length, Property, Array.Empty<string>()));
    }

    private static void Add(
        List<SemanticTokenSpan> tokens, SourceSpan? span, string type, params string[] modifiers)
        => Add(tokens, span, type, length: null, modifiers: modifiers);

    /// <summary>
    /// Добавляет токен; <paramref name="length"/> — для случаев, когда известна
    /// настоящая длина имени, а span узла шире (см. <see cref="ClassifyIdentifier"/>).
    /// </summary>
    private static void Add(
        List<SemanticTokenSpan> tokens, SourceSpan? span, string type, int? length, params string[] modifiers)
    {
        if (span is not { } s || s == SourceSpan.None || s.Line < 1) return;
        // Span — одна строка (имя/идентификатор/имя типа); длина — по столбцам.
        var width = length ?? s.EndColumn - s.Column;
        if (width <= 0) return;
        tokens.Add(new SemanticTokenSpan(s.Line - 1, s.Column, width, type, modifiers));
    }
}
