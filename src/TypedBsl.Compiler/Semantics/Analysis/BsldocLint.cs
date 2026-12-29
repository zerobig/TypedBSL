using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;

namespace TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// Правило 33 (lint): bsldoc-комментарий (std453) у экспортных методов.
///
/// Проверяются:
///   • <c>Функция</c>/<c>Процедура … Экспорт</c> модуля;
///   • методы <c>Рекорд</c>ов — они публичный API типа (у методов Рекорда
///     <c>Экспорт</c> в языке не пишется).
///
/// Наличие: блок подряд идущих <c>//</c>-строк непосредственно над объявлением
/// (аннотации <c>&amp;…</c> и <c>#Область</c> между комментарием и методом не
/// разрывают блок; пустая строка — разрывает; <c>/* … */</c> bsldoc не
/// считается, как и в <c>BslDocParser</c>). Нет блока — <c>missing-bsldoc</c>.
///
/// Формат (<c>invalid-bsldoc</c>):
///   • нет описания перед секциями («Параметры:»/«Возвращаемое значение:»);
///   • у метода есть параметры, а секции «Параметры:» нет или описаны не все
///     (или описаны лишние, которых нет в сигнатуре);
///   • функция без секции «Возвращаемое значение:» (у процедуры — наоборот,
///     лишняя секция).
/// Заголовки секций — русские и английские (<c>Параметры:</c>/<c>Parameters:</c>,
/// <c>Возвращаемое значение:</c>/<c>Returns:</c>), строка параметра —
/// <c>* Имя - Тип - описание</c> (дефис или тире). Служебные комментарии
/// <c>// typedbsl-lint-…</c> в блок bsldoc не входят.
///
/// Severity — всегда Warning (code smell, не блокер). Работает только при
/// наличии исходника (<see cref="PassContext.SourceText"/>): без него диагностик нет.
/// </summary>
public static class BsldocLint
{
    private const string LintCommentPrefix = "// typedbsl-lint-";

    /// <summary>Проверить bsldoc у экспортных методов модуля и методов Рекордов.</summary>
    public static IReadOnlyList<Diagnostic> Check(ModuleAst module, string sourceText)
    {
        var diagnostics = new List<Diagnostic>();
        var source = new SourceIndex(sourceText);

        foreach (var f in module.Declarations)
        {
            if (!f.IsExport) continue;
            CheckMethod(diagnostics, source, f, Subject(f, recordName: null));
        }

        foreach (var rec in module.RecordsOrEmpty)
            foreach (var m in rec.MethodsOrEmpty)
                CheckMethod(diagnostics, source, m, Subject(m, rec.Name));

        return diagnostics;
    }

    /// <summary>Кто это — для текста диагностики: «экспортная функция 'Ф'», «метод 'Sum' Рекорда 'Point'».</summary>
    private static string Subject(FuncDeclAst f, string? recordName)
        => recordName is not null
            ? $"метод '{f.Name}' Рекорда '{recordName}'"
            : $"{(f.IsFunction ? "экспортная функция" : "экспортная процедура")} '{f.Name}'";

    private static void CheckMethod(
        List<Diagnostic> diagnostics, SourceIndex source, FuncDeclAst f, string subject)
    {
        var block = source.DocBlockAbove(f.Span.Line);
        if (block.Count == 0)
        {
            Add(diagnostics, f.Span, LintRuleCodes.MissingBsldoc,
                $"Нет bsldoc-комментария (std453) — {subject}. Опишите назначение метода, " +
                "параметры («Параметры:») и возвращаемое значение («Возвращаемое значение:»).");
            return;
        }

        var doc = Parse(block);

        if (!doc.HasDescription)
            Add(diagnostics, f.Span, LintRuleCodes.InvalidBsldoc,
                $"bsldoc — {subject}: нет описания перед секциями " +
                "«Параметры:»/«Возвращаемое значение:».");

        if (f.Params.Count > 0 && !doc.HasParamsSection)
            Add(diagnostics, f.Span, LintRuleCodes.InvalidBsldoc,
                $"bsldoc — {subject}: нет секции «Параметры:», а у метода есть параметры: " +
                string.Join(", ", f.Params.Select(p => p.Name)) + ".");
        else
        {
            var missing = f.Params
                .Where(p => !doc.ParamNames.Contains(p.Name, StringComparer.OrdinalIgnoreCase))
                .Select(p => p.Name)
                .ToList();
            if (missing.Count > 0)
                Add(diagnostics, f.Span, LintRuleCodes.InvalidBsldoc,
                    $"bsldoc — {subject}: не описаны параметры: " +
                    string.Join(", ", missing) + ".");

            var extra = doc.ParamNames
                .Where(n => !f.Params.Any(p =>
                    string.Equals(p.Name, n, StringComparison.OrdinalIgnoreCase)))
                .ToList();
            if (extra.Count > 0)
                Add(diagnostics, f.Span, LintRuleCodes.InvalidBsldoc,
                    $"bsldoc — {subject}: описаны параметры, которых нет в сигнатуре: " +
                    string.Join(", ", extra) + ".");
        }

        if (f.IsFunction && !doc.HasReturnsSection)
            Add(diagnostics, f.Span, LintRuleCodes.InvalidBsldoc,
                $"bsldoc — {subject}: нет секции «Возвращаемое значение:».");
        else if (!f.IsFunction && doc.HasReturnsSection)
            Add(diagnostics, f.Span, LintRuleCodes.InvalidBsldoc,
                $"bsldoc — {subject}: секция «Возвращаемое значение:» у процедуры — " +
                "она не возвращает значение.");
    }

    private static void Add(
        List<Diagnostic> diagnostics, SourceSpan span, string code, string message)
        => diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Warning, code));

    // ───────────── разбор bsldoc ─────────────

    private enum Section { Description, Params, Returns, Other }

    private sealed class Doc
    {
        public bool HasDescription;
        public bool HasParamsSection;
        public bool HasReturnsSection;
        public readonly List<string> ParamNames = new();
    }

    private static readonly (string Header, Section Section)[] Headers =
    {
        ("Параметры", Section.Params),
        ("Parameters", Section.Params),
        ("Возвращаемое значение", Section.Returns),
        ("Возвращаемое значение функции", Section.Returns),
        ("Returns", Section.Returns),
        ("Return value", Section.Returns),
        ("Пример вызова", Section.Other),
        ("Пример", Section.Other),
        ("Examples", Section.Other),
        ("Example", Section.Other),
        ("См. также", Section.Other),
        ("See also", Section.Other),
    };

    private static Doc Parse(IReadOnlyList<string> lines)
    {
        var doc = new Doc();
        var section = Section.Description;
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var raw in lines)
        {
            var text = StripComment(raw);
            if (text.Length == 0) continue;

            if (TryHeader(text, out var next))
            {
                section = next;
                if (next == Section.Params) doc.HasParamsSection = true;
                if (next == Section.Returns) doc.HasReturnsSection = true;
                continue;
            }

            switch (section)
            {
                case Section.Description:
                    doc.HasDescription = true;
                    break;

                case Section.Params:
                    var name = ParseParamName(text);
                    if (name is not null && names.Add(name)) doc.ParamNames.Add(name);
                    break;
            }
        }

        return doc;
    }

    private static string StripComment(string raw)
    {
        var t = raw.Trim();
        if (t.StartsWith("//", StringComparison.Ordinal)) t = t[2..];
        return t.Trim();
    }

    /// <summary>Заголовок секции: <c>Параметры:</c>, <c>Возвращаемое значение:</c>, …</summary>
    private static bool TryHeader(string text, out Section section)
    {
        foreach (var (header, value) in Headers)
        {
            if (!text.StartsWith(header, StringComparison.OrdinalIgnoreCase)) continue;
            var rest = text[header.Length..].TrimStart();
            if (!rest.StartsWith(":", StringComparison.Ordinal)) continue;
            section = value;
            return true;
        }
        section = Section.Other;
        return false;
    }

    /// <summary>
    /// Имя параметра из строки <c>* Имя - Тип - описание</c>. Разделитель — дефис
    /// или тире, окружённые пробелами (T-8): тире внутри описания
    /// (<c>* А - Структура - описание — по имени</c>) границей имени не считается.
    /// Раньше строка резалась по первому попавшемуся тире, именем оказывалось
    /// «А - Структура - описание», а параметр считался неописанным.
    /// </summary>
    private static string? ParseParamName(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("*", StringComparison.Ordinal)) t = t[1..].Trim();

        var cut = DashSeparator(t);
        if (cut < 0) return null;   // строки без разделителя параметром не считаются

        var name = t[..cut].Trim();
        return IsIdentifier(name) ? name : null;
    }

    /// <summary>Позиция первого разделителя « - » / « — » (дефис или тире в пробелах); -1 — нет.</summary>
    private static int DashSeparator(string t)
    {
        for (var i = 1; i < t.Length - 1; i++)
        {
            if (t[i] != '-' && t[i] != '—' && t[i] != '–') continue;
            if (char.IsWhiteSpace(t[i - 1]) && char.IsWhiteSpace(t[i + 1])) return i;
        }
        return -1;
    }

    private static bool IsIdentifier(string s)
    {
        if (s.Length == 0) return false;
        if (!(char.IsLetter(s[0]) || s[0] == '_')) return false;
        foreach (var ch in s)
            if (!(char.IsLetterOrDigit(ch) || ch == '_')) return false;
        return true;
    }

    // ───────────── исходник ─────────────

    /// <summary>
    /// Строки исходника + комментарии лексера по строкам (через
    /// <see cref="SourceComments"/> — «комментарий» внутри строкового литерала
    /// не сработает).
    /// </summary>
    private sealed class SourceIndex
    {
        private readonly string[] _lines;
        private readonly Dictionary<int, SourceComments.Comment> _byLine = new();

        public SourceIndex(string sourceText)
        {
            _lines = sourceText.Replace("\r\n", "\n").Split('\n');
            foreach (var c in SourceComments.Read(sourceText))
                if (c.Text.StartsWith("//", StringComparison.Ordinal))
                    _byLine[c.Line] = c;
        }

        /// <summary>
        /// Блок <c>//</c>-комментариев непосредственно над строкой объявления
        /// <paramref name="declLine"/> (1-based), сверху вниз.
        /// </summary>
        public List<string> DocBlockAbove(int declLine)
        {
            var result = new List<string>();
            for (var line = declLine - 1; line >= 1 && line <= _lines.Length; line--)
            {
                if (_byLine.TryGetValue(line, out var c)
                    && _lines[line - 1].TrimStart().StartsWith("//", StringComparison.Ordinal))
                {
                    // Управляющий комментарий линтера — не часть bsldoc,
                    // но и не разрыв блока (директива прямо над методом).
                    if (c.Text.StartsWith(LintCommentPrefix, StringComparison.Ordinal))
                        continue;
                    result.Insert(0, c.Text);
                    continue;
                }

                var text = _lines[line - 1].TrimStart();
                // Аннотация (&НаСервере, &Перед(…)) или директива препроцессора
                // (#Область) между комментарием и объявлением — не разрыв.
                if (text.StartsWith("&", StringComparison.Ordinal)
                    || text.StartsWith("#", StringComparison.Ordinal))
                    continue;

                break;
            }
            return result;
        }
    }
}
