using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation;

/// <summary>
/// Управляющие комментарии линтера (P4-14d) — подавление правил в точке кода,
/// по аналогии с ESLint (<c>// eslint-disable-next-line</c>) и BSL LS
/// (<c>// BSLLS:…-off</c>):
///
///   // typedbsl-lint-disable-next-line self-assign
///   X = X;
///
///   X = X; // typedbsl-lint-disable-line self-assign
///
///   // typedbsl-lint-disable constant-condition
///   …
///   // typedbsl-lint-enable constant-condition
///
/// Правила разбора:
///   - после ключевого слова — коды правил (<see cref="LintRuleCodes"/>) через
///     запятую и/или пробел; пусто или <c>*</c> — все правила;
///   - в конце можно оставить пояснение через <c>--</c>
///     (<c>… self-assign -- так задумано</c>);
///   - <c>-disable-line</c> действует на строку самого комментария (trailing),
///     <c>-disable-next-line</c> — на следующую строку, <c>-disable</c> — от
///     строки комментария до парного <c>-enable</c> (или до конца файла);
///     <c>-enable</c> включает правило со следующей строки;
///   - подавляются только lint-правила (диагностики с кодом из
///     <see cref="LintRuleCodes"/>): ошибки типизации и синтаксиса — нет;
///   - неизвестный код правила — Warning (с позицией комментария), само
///     правило не подавляется;
///   - комментарии служебные: в BSL-вывод не переносятся (их отбрасывает
///     <see cref="Passes.CommentCapturePass"/>).
///
/// Применение — <see cref="Apply"/> в <see cref="Passes.SemanticAnalyzePass"/>
/// (нужен <see cref="PassContext.SourceText"/>; без исходника — no-op).
/// </summary>
public sealed class LintSuppressions
{
    private const string Prefix = "// typedbsl-lint-";

    private readonly record struct Suppression(string Rule, int FromLine, int ToLine);

    private enum Kind { DisableNextLine, DisableLine, Disable, Enable }

    private readonly List<Suppression> _suppressions;
    private readonly List<Diagnostic> _commentDiagnostics;

    private LintSuppressions(List<Suppression> suppressions, List<Diagnostic> commentDiagnostics)
    {
        _suppressions = suppressions;
        _commentDiagnostics = commentDiagnostics;
    }

    /// <summary>Предупреждения разбора комментариев (неизвестные коды правил).</summary>
    public IReadOnlyList<Diagnostic> CommentDiagnostics => _commentDiagnostics;

    /// <summary>Подавлена ли на строке <paramref name="line"/> диагностика правила
    /// <paramref name="code"/>.</summary>
    public bool IsSuppressed(int line, string? code)
    {
        if (line <= 0 || code is null) return false;
        var canonical = LintRuleCodes.Canonical(code);
        if (canonical is null) return false;

        foreach (var s in _suppressions)
            if (s.FromLine <= line && line <= s.ToLine && s.Rule == canonical)
                return true;
        return false;
    }

    /// <summary>Разобрать управляющие комментарии исходника (строки — 1-based).</summary>
    public static LintSuppressions Parse(string sourceText)
    {
        var suppressions = new List<Suppression>();
        var commentDiagnostics = new List<Diagnostic>();
        // Активные `-disable`: правило → строка, с которой оно выключено.
        var active = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);

        foreach (var c in SourceComments.Read(sourceText))
        {
            if (!c.Text.StartsWith("//", StringComparison.Ordinal)) continue;
            if (!TryParseDirective(c.Text, out var kind, out var args)) continue;

            var line = c.Line;
            var rules = ResolveRules(args, line, c.Column, commentDiagnostics);

            switch (kind)
            {
                case Kind.DisableNextLine:
                    foreach (var rule in rules)
                        suppressions.Add(new Suppression(rule, line + 1, line + 1));
                    break;

                case Kind.DisableLine:
                    foreach (var rule in rules)
                        suppressions.Add(new Suppression(rule, line, line));
                    break;

                case Kind.Disable:
                    foreach (var rule in rules)
                        active.TryAdd(rule, line);
                    break;

                case Kind.Enable:
                    foreach (var rule in rules)
                    {
                        if (!active.Remove(rule, out var from)) continue;
                        if (from <= line - 1)
                            suppressions.Add(new Suppression(rule, from, line - 1));
                    }
                    break;
            }
        }

        foreach (var (rule, from) in active)
            suppressions.Add(new Suppression(rule, from, int.MaxValue));

        return new LintSuppressions(suppressions, commentDiagnostics);
    }

    /// <summary>
    /// Отфильтровать подавленные lint-диагностики и добавить предупреждения о
    /// некорректных управляющих комментариях. Без исходника — возвращает
    /// диагностики как есть.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Apply(
        IReadOnlyList<Diagnostic> diagnostics, string? sourceText)
    {
        if (string.IsNullOrEmpty(sourceText)) return diagnostics;

        var suppress = Parse(sourceText);
        var result = new List<Diagnostic>(diagnostics.Count + suppress._commentDiagnostics.Count);
        AppendUnsuppressed(diagnostics, suppress, result);
        result.AddRange(suppress._commentDiagnostics);
        return result;
    }

    /// <summary>
    /// Отфильтровать подавленные lint-диагностики, НЕ добавляя предупреждений о
    /// некорректных управляющих комментариях: их выдаёт <see cref="Apply"/> — один
    /// раз на модуль (<c>SemanticAnalyzePass</c>). Нужен проходам, которые
    /// добавляют свои lint-диагностики (<c>BsldocLintPass</c>), иначе предупреждения
    /// о комментариях дублировались бы. Без исходника — возвращает диагностики как есть.
    /// </summary>
    public static IReadOnlyList<Diagnostic> Filter(
        IReadOnlyList<Diagnostic> diagnostics, string? sourceText)
    {
        if (string.IsNullOrEmpty(sourceText)) return diagnostics;

        var suppress = Parse(sourceText);
        var result = new List<Diagnostic>(diagnostics.Count);
        AppendUnsuppressed(diagnostics, suppress, result);
        return result;
    }

    private static void AppendUnsuppressed(
        IReadOnlyList<Diagnostic> diagnostics, LintSuppressions suppress, List<Diagnostic> result)
    {
        foreach (var d in diagnostics)
        {
            if (LintRuleCodes.IsKnown(d.Code) && suppress.IsSuppressed(d.Span.Line, d.Code))
                continue;
            result.Add(d);
        }
    }

    // ───────────── разбор ─────────────

    /// <summary>Выделить ключевое слово директивы и остаток строки (аргументы).</summary>
    private static bool TryParseDirective(string commentText, out Kind kind, out string args)
    {
        kind = default;
        args = "";

        var text = commentText.TrimEnd();
        if (!text.StartsWith(Prefix, StringComparison.Ordinal)) return false;

        var body = text[Prefix.Length..].TrimStart();
        var sp = body.IndexOfAny(new[] { ' ', '\t' });
        var keyword = sp < 0 ? body : body[..sp];
        args = sp < 0 ? "" : body[(sp + 1)..].Trim();

        switch (keyword.ToLowerInvariant())
        {
            case "disable-next-line": kind = Kind.DisableNextLine; return true;
            case "disable-line": kind = Kind.DisableLine; return true;
            case "disable": kind = Kind.Disable; return true;
            case "enable": kind = Kind.Enable; return true;
            default: return false;
        }
    }

    /// <summary>Список правил из аргументов; пусто/<c>*</c> — все правила.</summary>
    private static List<string> ResolveRules(
        string args, int line, int column, List<Diagnostic> diagnostics)
    {
        // Пояснение после `--` (как в ESLint) — не имена правил.
        var dd = args.IndexOf("--", StringComparison.Ordinal);
        if (dd >= 0) args = args[..dd];

        var names = args.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
        if (names.Length == 0 || (names.Length == 1 && names[0] == "*"))
            return new List<string>(LintRuleCodes.All);

        var result = new List<string>(names.Length);
        foreach (var name in names)
        {
            var canonical = LintRuleCodes.Canonical(name);
            if (canonical is null)
            {
                diagnostics.Add(new Diagnostic(
                    new SourceSpan(line, column, line, column + 1),
                    $"Неизвестное правило линтера '{name}' в управляющем комментарии " +
                    $"(строка {line}). Коды правил — docs/lint-rules.md.",
                    DiagnosticSeverity.Warning, DiagnosticCodes.UnknownLintRule));
                continue;
            }
            if (!result.Contains(canonical)) result.Add(canonical);
        }
        return result;
    }
}
