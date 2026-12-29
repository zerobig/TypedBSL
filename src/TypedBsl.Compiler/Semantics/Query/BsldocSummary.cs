using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;

namespace TypedBsl.Compiler.Semantics.Query;

/// <summary>Параметр из секции «Параметры:» bsldoc-комментария.</summary>
public sealed record BsldocParamDoc(string Name, string? Type, string? Description);

/// <summary>
/// Разобранный bsldoc-комментарий (std453) над объявлением: описание,
/// параметры и возвращаемое значение <b>с описаниями</b> — для hover и
/// документации в редакторе. Отличается от <c>Extern.BslDocParser</c>: тот
/// нужен генератору <c>.d.tbsl</c> и берёт из комментария только типы.
///
/// Формат (std453):
/// <code>
/// // Сумма координат точки.
/// //
/// // Параметры:
/// //   * К - Число - коэффициент
/// //   * С - Строка - подпись (необязательный)
/// //
/// // Возвращаемое значение:
/// //   Число - сумма, умноженная на коэффициент
/// </code>
/// </summary>
public sealed record BsldocSummary(
    string? Description,
    IReadOnlyList<BsldocParamDoc> Parameters,
    string? ReturnsDescription)
{
    public bool IsEmpty => string.IsNullOrEmpty(Description)
        && Parameters.Count == 0
        && string.IsNullOrEmpty(ReturnsDescription);

    /// <summary>
    /// Комментарий над строкой объявления (<paramref name="declarationLine"/> —
    /// 1-based, как <c>SourceSpan.Line</c>). <c>null</c> — блока нет или он пуст.
    /// Директивы (<c>&amp;НаСервере</c>) и препроцессор (<c>#Область</c>) блок не
    /// разрывают — как в <c>BslDocParser.Extract</c>.
    /// </summary>
    public static BsldocSummary? Above(string source, int declarationLine)
    {
        var lines = source.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var commentLines = new List<string>();
        for (var i = declarationLine - 2; i >= 0 && i < lines.Length; i--)
        {
            var trimmed = lines[i].Trim();
            if (trimmed.StartsWith('&') || trimmed.StartsWith('#')) continue;
            if (trimmed.StartsWith("//"))
                commentLines.Insert(0, trimmed);
            else
                break;
        }
        if (commentLines.Count == 0) return null;

        var description = new List<string>();
        var parameters = new List<BsldocParamDoc>();
        string? returns = null;
        var section = Section.Description;

        foreach (var raw in commentLines)
        {
            var text = StripComment(raw);
            if (text.Length == 0) continue;

            if (IsHeader(text, "Параметры", "Parameters")) { section = Section.Params; continue; }
            if (IsHeader(text, "Возвращаемое значение", "Returns", "Return value")) { section = Section.Returns; continue; }
            if (IsHeader(text, "Пример", "Example", "См. также", "See also")) { section = Section.Other; continue; }

            switch (section)
            {
                case Section.Params when TryParseParam(text, out var param):
                    parameters.Add(param);
                    break;
                case Section.Returns when returns is null:
                    returns = text;
                    break;
                case Section.Description:
                    description.Add(text);
                    break;
            }
        }

        var summary = new BsldocSummary(
            description.Count == 0 ? null : string.Join(" ", description),
            parameters,
            returns);
        return summary.IsEmpty ? null : summary;
    }

    /// <summary>
    /// bsldoc над объявлением в другом модуле проекта: текст — из
    /// <see cref="ModuleInfo.SourceText"/> (AST комментариев не хранит).
    /// <c>null</c> — текста нет или блока нет.
    /// </summary>
    public static BsldocSummary? Above(ModuleInfo module, int declarationLine)
        => module.SourceText is { } text ? Above(text, declarationLine) : null;

    /// <summary>
    /// Строка объявления функции модуля (1-based, как <c>SourceSpan.Line</c>) —
    /// для bsldoc там, где известны только модуль и имя (completion, signature
    /// help, кросс-модульный hover). <c>null</c> — такой функции в модуле нет.
    /// </summary>
    public static int? FunctionLine(ModuleAst module, string name)
    {
        foreach (var f in module.Declarations)
            if (string.Equals(f.Name, name, StringComparison.OrdinalIgnoreCase))
                return f.NameSpan?.Line;
        return null;
    }

    /// <summary>Строка объявления Record'а модуля; <c>null</c> — Record'а нет.</summary>
    public static int? RecordLine(ModuleAst module, string name)
    {
        foreach (var r in module.RecordsOrEmpty)
            if (string.Equals(r.Name, name, StringComparison.OrdinalIgnoreCase))
                return r.NameSpan?.Line;
        return null;
    }

    /// <summary>Строка объявления метода Record'а; <c>null</c> — метода нет.</summary>
    public static int? RecordMethodLine(ModuleAst module, string recordName, string methodName)
    {
        foreach (var r in module.RecordsOrEmpty)
        {
            if (!string.Equals(r.Name, recordName, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var m in r.MethodsOrEmpty)
                if (string.Equals(m.Name, methodName, StringComparison.OrdinalIgnoreCase))
                    return m.NameSpan?.Line;
            return null;
        }
        return null;
    }

    /// <summary>Строка объявления union-алиаса типа; <c>null</c> — алиаса нет.</summary>
    public static int? AliasLine(ModuleAst module, string name)
    {
        foreach (var a in module.AliasesOrEmpty)
            if (string.Equals(a.Name, name, StringComparison.OrdinalIgnoreCase))
                return a.NameSpan?.Line;
        return null;
    }

    /// <summary>
    /// Markdown для hover/документации: описание, параметры, возврат.
    /// </summary>
    public string ToMarkdown()
    {
        var parts = new List<string>();
        if (!string.IsNullOrEmpty(Description)) parts.Add(Description!);

        if (Parameters.Count > 0)
        {
            var rows = Parameters.Select(p =>
            {
                var head = p.Type is null ? $"`{p.Name}`" : $"`{p.Name}` (`{p.Type}`)";
                return p.Description is null ? $"- {head}" : $"- {head} — {p.Description}";
            });
            parts.Add("**Параметры:**\n" + string.Join("\n", rows));
        }

        if (!string.IsNullOrEmpty(ReturnsDescription))
            parts.Add($"**Возвращает:** {ReturnsDescription}");

        return string.Join("\n\n", parts);
    }

    private enum Section { Description, Params, Returns, Other }

    private static string StripComment(string raw)
    {
        var t = raw.Trim();
        if (t.StartsWith("//")) t = t[2..];
        return t.Trim();
    }

    private static bool IsHeader(string text, params string[] headers)
        => headers.Any(h => text.StartsWith(h, StringComparison.OrdinalIgnoreCase));

    /// <summary>Строка параметра: <c>* Имя - Тип - описание</c> (дефис или тире).</summary>
    private static bool TryParseParam(string text, out BsldocParamDoc param)
    {
        param = new BsldocParamDoc("", null, null);
        var t = text.Trim();
        if (t.StartsWith("*")) t = t[1..].Trim();

        // Разделители — « - » или « — » (с пробелами по краям, T-8). Берём
        // только первые два: остальное — описание как есть, вместе с тире
        // внутри него (`… - описание — по имени`).
        var dashes = DashSeparators(t);
        var name = (dashes.Count > 0 ? t[..dashes[0]] : t).Trim();
        if (name.Length == 0) return false;

        string? type = dashes.Count > 0
            ? (dashes.Count > 1 ? t[(dashes[0] + 1)..dashes[1]] : t[(dashes[0] + 1)..]).Trim()
            : null;
        string? description = dashes.Count > 1
            ? t[(dashes[1] + 1)..].Trim()
            : null;
        if (string.IsNullOrEmpty(type)) type = null;
        if (string.IsNullOrEmpty(description)) description = null;

        param = new BsldocParamDoc(name, type, description);
        return true;
    }

    /// <summary>
    /// Позиции разделителей «Имя - Тип - Описание»: дефис или тире, окружённые
    /// пробелами. Дефис внутри слова и тире внутри описания разделителями не
    /// считаются — раньше строка резалась по любому тире, и параметр
    /// <c>* Значения - Структура, Массив, Неопределено - описание — по имени</c>
    /// разбирался с именем «Значения - Структура, …» и типом «по имени» (T-8).
    /// </summary>
    private static List<int> DashSeparators(string t)
    {
        var result = new List<int>();
        for (var i = 1; i < t.Length - 1; i++)
        {
            if (t[i] != '-' && t[i] != '—' && t[i] != '–') continue;
            if (char.IsWhiteSpace(t[i - 1]) && char.IsWhiteSpace(t[i + 1]))
                result.Add(i);
        }
        return result;
    }
}
