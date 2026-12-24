using System.Text;
using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Extern;

/// <summary>
/// P-7: генератор <c>.d.tbsl</c> из TypedBSL-модуля — в отличие от
/// <see cref="ExternDeclarationGenerator"/> (тот читает <b>BSL</b> и берёт типы
/// из bsldoc), здесь типы уже в AST: Record'ы с полями и методами,
/// union-алиасы, обобщения, функциональные типы, литеральные типы, Self-тип
/// <c>ЭтотТип</c>. Тела и комментарии не переносятся.
///
///   Рекорд Точка(X: Число, Y: Число) Экспорт
///       Функция Сдвиг(DX: Число): ЭтотТип
///           Возврат Новый ЭтотТип(this.X + DX, this.Y);
///       КонецФункции
///   КонецРекорда
///
///   ↓
///
///   Рекорд Точка(X: Число, Y: Число) Экспорт
///       Функция Сдвиг(DX: Число): ЭтотТип
///       КонецФункции
///   КонецРекорда
///
/// Что попадает в декларацию: <c>Экспорт</c>-функции, <c>Экспорт</c>-Record'ы и
/// <c>Экспорт</c>-алиасы, а также всё, на что они ссылаются по типу (замыкание
/// по именам: Record в поле/сигнатуре, алиас в аннотации, база производного
/// Record'а) — иначе декларация не собралась бы у потребителя.
/// </summary>
public sealed class TypedBslDeclarationGenerator
{
    public ExternDeclarationGenerator.Result Generate(string source, string moduleName)
    {
        var parse = new BslParserService().Parse(source);
        if (!parse.Success)
            throw new InvalidOperationException(
                "TypedBSL parse failed: " + string.Join("; ", parse.Errors));

        var module = new AstBuilder().Build(parse.Tree);
        var selected = SelectDeclarations(module);

        var sb = new StringBuilder();
        sb.AppendLine($"// Внешняя декларация общего модуля {moduleName}.");

        foreach (var r in module.RecordsOrEmpty)
        {
            if (!selected.Records.Contains(r.Name)) continue;
            sb.AppendLine();
            EmitRecord(sb, r);
        }

        foreach (var a in module.AliasesOrEmpty)
        {
            if (!selected.Aliases.Contains(a.Name)) continue;
            sb.AppendLine();
            EmitAlias(sb, a);
        }

        foreach (var f in module.Declarations)
        {
            if (!f.IsExport) continue;
            sb.AppendLine();
            EmitFunction(sb, f);
        }

        return new ExternDeclarationGenerator.Result(sb.ToString(), Array.Empty<string>());
    }

    // ───────────── Что попадает в декларацию ─────────────

    private sealed class Selected
    {
        public HashSet<string> Records { get; } = new(StringComparer.OrdinalIgnoreCase);
        public HashSet<string> Aliases { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Замыкание по типам: экспортные функции/Record'ы/алиасы плюс всё, на что
    /// они ссылаются (по неквалифицированному имени). Ссылки на другие модули
    /// (<c>Модуль.Record</c>) остаются как написаны — их описывает декларация
    /// того модуля.
    /// </summary>
    private static Selected SelectDeclarations(ModuleAst module)
    {
        var records = module.RecordsOrEmpty
            .ToDictionary(r => r.Name, StringComparer.OrdinalIgnoreCase);
        var aliases = module.AliasesOrEmpty
            .ToDictionary(a => a.Name, StringComparer.OrdinalIgnoreCase);

        var selected = new Selected();
        var pending = new Queue<string>();

        void EnqueueType(TypeRef? tref)
        {
            foreach (var name in ReferencedNames(tref))
                pending.Enqueue(name);
        }

        foreach (var f in module.Declarations)
        {
            if (!f.IsExport) continue;
            foreach (var p in f.Params) EnqueueType(p.Type);
            EnqueueType(f.ReturnType);
        }
        foreach (var r in module.RecordsOrEmpty)
        {
            if (!r.IsExport) continue;
            pending.Enqueue(r.Name);
            EnqueueType(r.AliasType);   // `Рекорд X = Расширить<База, …>`
        }
        foreach (var a in module.AliasesOrEmpty)
        {
            if (!a.IsExport) continue;
            pending.Enqueue(a.Name);
            EnqueueType(a.Type);
        }

        while (pending.Count > 0)
        {
            var name = pending.Dequeue();
            if (records.TryGetValue(name, out var rec))
            {
                if (!selected.Records.Add(rec.Name)) continue;
                foreach (var f in rec.Fields) EnqueueType(f.Type);
                EnqueueType(rec.AliasType);
                foreach (var m in rec.MethodsOrEmpty)
                {
                    foreach (var p in m.Params) EnqueueType(p.Type);
                    EnqueueType(m.ReturnType);
                }
            }
            else if (aliases.TryGetValue(name, out var alias))
            {
                if (!selected.Aliases.Add(alias.Name)) continue;
                EnqueueType(alias.Type);
            }
        }

        return selected;
    }

    /// <summary>
    /// Неквалифицированные имена типов из выражения типа (<c>Массив&lt;Точка&gt;</c>
    /// → <c>Точка</c>, <c>Расширить&lt;База, {…}&gt;</c> → <c>База</c> и поля
    /// структуры). Имя с точкой (<c>Модуль.Record</c>) — чужой модуль, не наше
    /// объявление.
    /// </summary>
    private static IEnumerable<string> ReferencedNames(TypeRef? tref)
    {
        switch (tref)
        {
            case NamedTypeRef named:
                if (named.Name.Parts.Count == 1) yield return named.Name.Parts[0];
                foreach (var arg in named.TypeArgsOrEmpty)
                    foreach (var n in ReferencedNames(arg))
                        yield return n;
                yield break;

            case UnionTypeRef union:
                foreach (var alt in union.Alternatives)
                    foreach (var n in ReferencedNames(alt))
                        yield return n;
                yield break;

            case FunctionTypeRef fn:
                foreach (var p in fn.Parameters)
                    foreach (var n in ReferencedNames(p))
                        yield return n;
                foreach (var n in ReferencedNames(fn.Return))
                    yield return n;
                yield break;

            case StructTypeRef st:
                foreach (var field in st.Fields.Values)
                    foreach (var n in ReferencedNames(field))
                        yield return n;
                yield break;
        }
    }

    // ───────────── Эмиссия объявлений ─────────────

    private static void EmitRecord(StringBuilder sb, RecordDeclAst rec)
    {
        var header = $"Рекорд {rec.Name}" +
            RenderGenericParams(rec.GenericParamsOrEmpty, rec.GenericParamBoundsOrEmpty);
        if (rec.IsAlias)
        {
            // `Рекорд X = Расширить<База, {…}>` — правая часть как написана.
            header += $" = {RenderType(rec.AliasType)}";
        }
        else
        {
            header += "(" + string.Join(", ", rec.Fields.Select(RenderField)) + ")";
        }
        if (rec.IsExport) header += " Экспорт";

        if (rec.Methods is null)
        {
            // Короткая форма: `Рекорд Точка(X: Число, Y: Число) Экспорт;`.
            sb.AppendLine(header + ";");
            return;
        }

        sb.AppendLine(header);
        foreach (var m in rec.Methods)
        {
            var method = new StringBuilder();
            EmitFunction(method, m);
            foreach (var line in method.ToString().Split('\n'))
            {
                var trimmed = line.TrimEnd('\r');
                if (trimmed.Length == 0) continue;
                sb.Append("    ").AppendLine(trimmed);
            }
        }
        sb.AppendLine("КонецРекорда");
    }

    private static void EmitAlias(StringBuilder sb, AliasDeclAst alias)
    {
        var export = alias.IsExport ? " Экспорт" : "";
        // P3-12: параметры типа алиаса печатаются как есть (`Псевдоним X<T: Число> = ...`).
        var generic = RenderGenericParams(
            alias.GenericParamsOrEmpty, alias.GenericParamBoundsOrEmpty);
        sb.AppendLine($"Псевдоним {alias.Name}{generic} = {RenderType(alias.Type)}{export};");
    }

    private static void EmitFunction(StringBuilder sb, FuncDeclAst f)
    {
        var keyword = f.IsFunction ? "Функция" : "Процедура";
        var endKeyword = f.IsFunction ? "КонецФункции" : "КонецПроцедуры";
        var generic = RenderGenericParams(f.GenericParamsOrEmpty, f.GenericParamBoundsOrEmpty);
        var ps = string.Join(", ", f.Params.Select(RenderParam));
        var ret = f.IsFunction ? $": {RenderType(f.ReturnType)}" : "";
        var export = f.IsExport ? " Экспорт" : "";

        sb.AppendLine($"{keyword} {f.Name}{generic}({ps}){ret}{export}");
        sb.AppendLine(endKeyword);
    }

    private static string RenderField(ParamAst field)
    {
        var sb = new StringBuilder(field.Name);
        if (field.Type is not null) sb.Append(": ").Append(RenderType(field.Type));
        if (field.DefaultValue is not null)
            sb.Append(" = ").Append(RenderDefault(field.DefaultValue));
        return sb.ToString();
    }

    private static string RenderParam(ParamAst p)
    {
        var sb = new StringBuilder();
        if (p.ByVal) sb.Append("Знач ");
        sb.Append(p.Name);
        if (p.Type is not null) sb.Append(": ").Append(RenderType(p.Type));
        if (p.DefaultValue is not null)
            sb.Append(" = ").Append(RenderDefault(p.DefaultValue));
        return sb.ToString();
    }

    private static string RenderGenericParams(
        IReadOnlyList<string> genericParams,
        IReadOnlyDictionary<string, TypeRef> bounds)
    {
        if (genericParams.Count == 0) return "";
        var parts = genericParams.Select(p =>
            bounds.TryGetValue(p, out var bound) ? $"{p}: {RenderType(bound)}" : p);
        return "<" + string.Join(", ", parts) + ">";
    }

    // ───────────── Типы и значения ─────────────

    /// <summary>
    /// <see cref="TypeRef"/> → текст TypedBSL (в отличие от
    /// <see cref="BslDocTypeRenderer"/>: там bsldoc-канон <c>Массив из X</c>,
    /// здесь — синтаксис языка, <c>Массив&lt;X&gt;</c>).
    /// </summary>
    public static string RenderType(TypeRef? type) => type switch
    {
        NamedTypeRef n => n.TypeArgsOrEmpty.Count == 0
            ? n.Name.ToString()
            : $"{n.Name}<{string.Join(", ", n.TypeArgsOrEmpty.Select(RenderType))}>",
        UnionTypeRef u => string.Join(" | ", u.Alternatives.Select(RenderType)),
        FunctionTypeRef f =>
            $"({string.Join(", ", f.Parameters.Select(RenderType))}) => {RenderType(f.Return)}",
        StructTypeRef s => "{" + string.Join(", ",
            s.Fields.Select(kv => $"{kv.Key}: {RenderType(kv.Value)}")) + "}",
        StringLiteralTypeRef lit => $"\"{lit.Value}\"",
        _ => "Любое",
    };

    private static string RenderDefault(ExprAst expr) => expr switch
    {
        LiteralExprAst { Kind: LiteralKind.Boolean, Value: true } => "Истина",
        LiteralExprAst { Kind: LiteralKind.Boolean, Value: false } => "Ложь",
        LiteralExprAst { Kind: LiteralKind.Undefined } => "Неопределено",
        LiteralExprAst { Kind: LiteralKind.Null } => "Null",
        LiteralExprAst { Kind: LiteralKind.String, Value: string s } => $"\"{s}\"",
        LiteralExprAst lit => lit.Value?.ToString() ?? "Неопределено",
        _ => "Неопределено",
    };
}
