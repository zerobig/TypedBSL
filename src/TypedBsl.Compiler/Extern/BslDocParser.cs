namespace TypedBsl.Compiler.Extern;

/// <summary>
/// Парсинг bsldoc-комментария (std453) над функцией:
///   <c>// Параметры:</c>  → <c>//  * Имя - Тип - описание</c>
///   <c>// Возвращаемое значение:</c> → <c>//  * Тип - описание</c>
/// </summary>
public static class BslDocParser
{
    public sealed record BslDoc(
        string? Description,
        IReadOnlyDictionary<string, string> ParamTypes,
        string? ReturnType);

    public static BslDoc Extract(string[] sourceLines, int functionLine)
    {
        // Собираем подряд идущие //-комментарии над функцией (functionLine — 1-based).
        // Директивы компиляции (`&НаСервере`) и препроцессор (`#Область`) блок не
        // разрывают — как в BsldocLint.SourceIndex.DocBlockAbove: в сгенерированном
        // модуле формы/одиночном файле комментарий закономерно стоит ВЫШЕ директивы.
        var commentLines = new List<string>();
        for (int i = functionLine - 2; i >= 0; i--)
        {
            var line = sourceLines[i];
            var trimmed = line.Trim();
            if (trimmed.StartsWith('&') || trimmed.StartsWith('#')) continue;
            if (trimmed.StartsWith("//"))
                commentLines.Insert(0, trimmed);
            else
                break;
        }

        var description = new List<string>();
        var paramTypes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string? returnType = null;
        var section = Section.Description;

        foreach (var raw in commentLines)
        {
            var text = StripComment(raw);
            if (text.Length == 0) continue;

            if (IsHeader(text, "Параметры", "Parameters")) { section = Section.Params; continue; }
            if (IsHeader(text, "Возвращаемое значение", "Returns", "Return value")) { section = Section.Returns; continue; }

            switch (section)
            {
                case Section.Params when TryParseParamLine(text, out var name, out var type):
                    paramTypes[name] = type;
                    break;
                case Section.Returns when TryParseTypeLine(text, out var ret):
                    returnType = ret;
                    break;
                case Section.Description:
                    description.Add(text);
                    break;
            }
        }

        return new BslDoc(description.FirstOrDefault(), paramTypes, returnType);
    }

    private enum Section { Description, Params, Returns }

    private static string StripComment(string raw)
    {
        var t = raw.Trim();
        if (t.StartsWith("//")) t = t[2..];
        return t.Trim();
    }

    private static bool IsHeader(string text, params string[] headers)
        => headers.Any(h => text.StartsWith(h, StringComparison.OrdinalIgnoreCase));

    /// <summary>Строка параметра: <c>* Имя - Тип - описание</c> (или без <c>*</c>, с табами).</summary>
    private static bool TryParseParamLine(string text, out string name, out string type)
    {
        name = ""; type = "";
        var t = text.Trim();
        if (t.StartsWith("*")) t = t[1..].Trim();
        var parts = SplitByDash(t);
        if (parts.Count < 2) return false;
        name = parts[0].Trim();
        type = parts[1].Trim();
        return name.Length > 0;
    }

    /// <summary>Строка возврата: <c>* Тип - описание</c>.</summary>
    private static bool TryParseTypeLine(string text, out string type)
    {
        type = "";
        var t = text.Trim();
        if (t.StartsWith("*")) t = t[1..].Trim();
        var parts = SplitByDash(t);
        if (parts.Count == 0) return false;
        type = parts[0].Trim();
        return type.Length > 0;
    }

    /// <summary>
    /// Делит строку bsldoc по разделителям « - » / « — » — дефис или тире,
    /// окружённые пробелами (T-8). Раньше строка резалась по любому тире, и
    /// <c>* Значения - Структура, Массив, Неопределено - описание — по имени</c>
    /// давал имя «Значения - Структура, …» и тип «по имени»: параметр считался
    /// недокументированным. Дефис внутри слова разделителем тоже не считается.
    /// </summary>
    private static IReadOnlyList<string> SplitByDash(string t)
    {
        var parts = new List<string>();
        var start = 0;
        for (var i = 1; i < t.Length - 1; i++)
        {
            if (t[i] != '-' && t[i] != '—' && t[i] != '–') continue;
            if (!char.IsWhiteSpace(t[i - 1]) || !char.IsWhiteSpace(t[i + 1])) continue;
            parts.Add(t[start..i]);
            start = i + 1;
        }
        parts.Add(t[start..]);
        return parts;
    }
}
