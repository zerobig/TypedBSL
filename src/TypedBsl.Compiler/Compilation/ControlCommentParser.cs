using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation;

/// <summary>Результат разбора control comment.</summary>
public sealed record ControlCommentResult(
    ModuleKind? ModuleKind,
    string? ModuleName,
    IReadOnlyList<string> Warnings);

/// <summary>
/// Разбор управляющего комментария модуля:
///   // typedbsl --module-type=server-common --module-name=Коллекции
///
/// Правила:
///   - префикс `// typedbsl` (с пробелом после `//`);
///   - всё после — токены `--key=value`, разделённые пробелами;
///   - может быть несколько строк подряд — склеиваются;
///   - комментарий должен стоять до первого code-элемента (декларация,
///     statement, `#Область` считается code-элементом);
///     иначе — warning, содержимое игнорируется;
///   - `--module-type` и `--module-name` — известные ключи;
///   - неизвестные ключи — warning, не ошибка (forward-compat).
/// </summary>
public static class ControlCommentParser
{
    private const string Prefix = "// typedbsl";

    /// <summary>P4-14d: <c>// typedbsl-lint-…</c> — управляющие комментарии линтера
    /// (разбирает <see cref="LintSuppressions"/>), не control comment модуля.</summary>
    private const string LintPrefix = "// typedbsl-lint-";

    public static ControlCommentResult Parse(string sourceText)
    {
        var lines = sourceText.Split('\n');
        var warnings = new List<string>();
        ModuleKind? kind = null;
        string? name = null;
        bool consumed = false;

        for (int i = 0; i < lines.Length; i++)
        {
            var line = lines[i].TrimEnd('\r').TrimStart();

            // Пустая строка или обычный комментарий — пропускаем, продолжаем искать
            if (line.Length == 0) continue;
            // `// typedbsl-lint-…` (подавление правил линтера) — не наш; идти
            // дальше по файлу, не считая строку элементом кода.
            if (line.StartsWith(LintPrefix, StringComparison.Ordinal)) continue;
            if (line.StartsWith("//") && !line.StartsWith(Prefix, StringComparison.Ordinal))
            {
                // обычный комментарий до первого code-элемента
                continue;
            }
            if (line.StartsWith("#"))
            {
                // #Область — code-элемент, стоп
                consumed = true;
                continue;
            }

            if (!line.StartsWith(Prefix, StringComparison.Ordinal))
            {
                // не комментарий и не пусто — первый code-элемент, стоп
                consumed = true;
                continue;
            }

            if (consumed)
            {
                warnings.Add(
                    $"Управляющий комментарий '{Prefix} ...' в строке {i + 1} " +
                    "идёт после первого элемента кода и игнорируется. " +
                    "Перенесите его в начало файла (до любых объявлений).");
                continue;
            }

            var body = line[Prefix.Length..].Trim();
            foreach (var token in body.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                if (!token.StartsWith("--"))
                {
                    warnings.Add($"Токен управляющего комментария '{token}' — ожидается '--key=value'.");
                    continue;
                }
                var eq = token.IndexOf('=');
                if (eq < 0)
                {
                    warnings.Add($"Токен управляющего комментария '{token}' — нет '=value'.");
                    continue;
                }
                var key = token[2..eq];
                var value = token[(eq + 1)..];

                switch (key)
                {
                    case "module-type":
                        if (kind is not null)
                            warnings.Add("Повторный --module-type в управляющем комментарии.");
                        else
                            kind = ParseKind(value, warnings);
                        break;
                    case "module-name":
                        if (name is not null)
                            warnings.Add("Повторный --module-name в управляющем комментарии.");
                        else
                            name = value;
                        break;
                    default:
                        warnings.Add(
                            $"Неизвестный ключ управляющего комментария '--{key}', игнорируется.");
                        break;
                }
            }
        }

        return new ControlCommentResult(kind, name, warnings);
    }

    private static ModuleKind? ParseKind(string value, List<string> warnings)
    {
        if (ModuleKindExtensions.TryParse(value, out var kind))
            return kind;

        warnings.Add($"Неизвестный --module-type '{value}'.");
        return null;
    }
}
