using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Extern;

/// <summary>
/// Обратный ход к <see cref="BslDocTypeMapper"/>: аннотация TypedBSL
/// (<see cref="TypeRef"/>) → текст типа для bsldoc-комментария в сгенерированном
/// BSL.
///
/// Зачем: скомпилированный модуль живёт в конфигурации 1С, и читает его в том
/// числе программист обычного BSL. Аннотации типов при кодогенерации исчезают,
/// а bsldoc (<c>// Параметры:</c> / <c>// Возвращаемое значение:</c>) остаётся
/// текстом модуля: его видят EDT и BSL Language Server, и его же читает
/// <c>--gen-extern</c>, когда из скомпилированной библиотеки строят <c>.d.tbsl</c>.
///
/// Что рендерится:
///   • <c>Массив&lt;X&gt;</c> → <c>Массив из X</c> (канон 1С, обратно читается
///     <see cref="BslDocTypeMapper"/>);
///   • <c>A | B</c> → <c>A | B</c> (union, тоже читается маппером);
///   • <c>(A, B) =&gt; C</c> — как в исходнике (в <c>.d.tbsl</c> без правки
///     руки не переносится: маппер такие типы не знает и сообщает о них);
///   • <c>{Поле: Тип}</c> — как в исходнике;
///   • имя как написано (<c>Строка</c>, <c>Схемы.ОшибкаПроверки</c>, <c>ПоляВ&lt;…&gt;</c>).
/// </summary>
public static class BslDocTypeRenderer
{
    /// <summary>Текст типа для bsldoc; <c>null</c> — аннотации нет (параметр без типа).</summary>
    public static string? Render(TypeRef? type) => type switch
    {
        null => null,
        NamedTypeRef n => RenderNamed(n),
        FunctionTypeRef f =>
            $"({string.Join(", ", f.Parameters.Select(RenderOrAny))}) => {RenderOrAny(f.Return)}",
        UnionTypeRef u => string.Join(" | ", u.Alternatives.Select(RenderOrAny)),
        StructTypeRef s =>
            "{" + string.Join(", ",
                s.Fields.Select(kv => $"{kv.Key}: {RenderOrAny(kv.Value)}")) + "}",
        StringLiteralTypeRef lit => $"\"{lit.Value}\"",
        _ => null,
    };

    private static string RenderOrAny(TypeRef? type) => Render(type) ?? "Любое";

    private static string RenderNamed(NamedTypeRef n)
    {
        var name = n.Name.ToString();
        var args = n.TypeArgsOrEmpty;
        if (args.Count == 0) return name;

        // `Массив<X>` → `Массив из X`: так тип записан в справке 1С и так его
        // понимает BslDocTypeMapper (обратный ход --gen-extern).
        if (args.Count == 1
            && name.Equals("Массив", StringComparison.OrdinalIgnoreCase))
            return $"Массив из {RenderOrAny(args[0])}";

        return $"{name}<{string.Join(", ", args.Select(RenderOrAny))}>";
    }
}
