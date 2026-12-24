namespace TypedBsl.Testing;

/// <summary>Сценарий тестов, готовый к копированию в рабочий каталог прогона.</summary>
/// <param name="SourcePath">Абсолютный путь к исходному <c>.os</c>-сценарию.</param>
/// <param name="FileName">Имя файла в рабочем каталоге (плоско, рядом с <c>lib</c>).</param>
public sealed record TestScript(string SourcePath, string FileName);

/// <summary>
/// Раскладка прогона <c>typedbsl test</c> в рабочем каталоге OneScript:
/// сгенерированные модули лежат в <c>lib/&lt;Модуль&gt;.os</c>, сценарии — плоско
/// в корне каталога. Плоско — потому что <c>#Использовать "./lib"</c> OneScript
/// разрешает относительно файла сценария, а не рабочего каталога процесса:
/// сценарий из подкаталога искал бы <c>lib</c> рядом с собой.
/// </summary>
public static class OneScriptTestLayout
{
    /// <summary>Имя каталога библиотеки OneScript в рабочем каталоге прогона.</summary>
    public const string LibraryDirectoryName = "lib";

    /// <summary>
    /// Имя файла модуля в каталоге <c>lib</c>: <c>&lt;Модуль&gt;.os</c>. Берётся
    /// имя модуля (а не путь исходника): сгенерированный BSL обращается к соседним
    /// модулям по имени (<c>Модели.__typedbsl_record_…</c>), и OneScript ищет
    /// модули каталога тоже по имени файла.
    /// </summary>
    public static string ModuleFileName(string moduleName) => moduleName + ".os";

    /// <summary>
    /// Разбирает поле <c>tests</c> манифеста: сценарии должны существовать, быть
    /// <c>.os</c> и иметь разные имена файлов (в рабочем каталоге они лежат плоско
    /// и одинаковые имена затёрли бы друг друга). Ошибки возвращаются текстом —
    /// их печатает CLI.
    /// </summary>
    public static (IReadOnlyList<TestScript> Scripts, IReadOnlyList<string> Errors) PlanScripts(
        IReadOnlyList<string>? entries, string manifestDirectory)
    {
        var scripts = new List<TestScript>();
        var errors = new List<string>();
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        foreach (var entry in entries ?? Array.Empty<string>())
        {
            if (string.IsNullOrWhiteSpace(entry))
            {
                errors.Add(
                    "Пустая запись в поле 'tests' манифеста: нужен путь к сценарию OneScript (.os).");
                continue;
            }

            var full = Path.GetFullPath(Path.Combine(manifestDirectory, entry));
            if (!File.Exists(full))
            {
                errors.Add($"Не найден сценарий тестов: {entry} (ожидается {full}).");
                continue;
            }

            if (!string.Equals(Path.GetExtension(full), ".os", StringComparison.OrdinalIgnoreCase))
            {
                errors.Add(
                    $"Сценарий тестов '{entry}' должен быть скриптом OneScript (.os): " +
                    "typedbsl test запускает сценарии через oscript.");
                continue;
            }

            var name = Path.GetFileName(full);
            if (seen.TryGetValue(name, out var previous))
            {
                errors.Add(
                    $"Два сценария тестов с одинаковым именем файла '{name}': '{previous}' и '{entry}'. " +
                    "В рабочем каталоге сценарии лежат плоско, поэтому имена файлов должны различаться.");
                continue;
            }

            seen[name] = entry;
            scripts.Add(new TestScript(full, name));
        }

        return (scripts, errors);
    }
}
