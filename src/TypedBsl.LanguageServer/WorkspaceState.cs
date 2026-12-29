using Newtonsoft.Json.Linq;
using TypedBsl.Compiler.Packages;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Проекты рабочей области (<c>typedbsl.json</c>), о которых знает сервер.
/// Один LSP-сервер обслуживает окно целиком, а проектов в окне может быть
/// несколько: набор проектов нужен для <c>workspace/symbol</c> (Ctrl+T по всем
/// проектам окна) и <c>typedbsl/tests/list</c> (дерево тестов по всем проектам).
///
/// Источники: клиент присылает список манифестов в
/// <c>initializationOptions.projects</c> (расширение ищет их
/// <c>findFiles('**/typedbsl.json')</c>), а также didOpen документа (walk-up до
/// ближайшего манифеста — на случай, если файл открыт в папке вне списка) и
/// <c>workspace/didChangeWatchedFiles</c> (манифест создан/удалён — проект
/// появляется/исчезает). Каталоги без манифеста пропускаем: иначе Ctrl+T
/// пришлось бы сканировать всё дерево.
/// </summary>
public sealed class WorkspaceState
{
    /// <summary>Каталоги проектов (где лежит <c>typedbsl.json</c>).</summary>
    private readonly HashSet<string> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    /// <summary>Запомнить корень проекта документа (если в нём есть манифест).</summary>
    public void NoteDocument(Uri uri, ProjectLoader loader)
    {
        try
        {
            var root = loader.GetProjectRoot(uri);
            if (string.IsNullOrEmpty(root)) return;
            AddProjectCore(Path.Combine(root, "typedbsl.json"), requireExists: true);
        }
        catch
        {
            // Корень не определился — для workspace/symbol ничего не меняется.
        }
    }

    /// <summary>Добавить проект по пути к его манифесту.</summary>
    public void AddProject(string manifestPath)
    {
        AddProjectCore(manifestPath, requireExists: true);
    }

    /// <summary>Убрать проект (манифест удалён или папка ушла из окна).</summary>
    public void RemoveProject(string manifestPath)
    {
        var dir = ManifestDirectory(manifestPath);
        if (dir is null) return;
        lock (_lock) _roots.Remove(dir);
    }

    /// <summary>
    /// Применить проекты из <c>initializationOptions</c> (объект из JSON-RPC,
    /// обычно <see cref="JToken"/>): <c>{ "projects": ["C:\\p\\typedbsl.json", ...] }</c>.
    /// Список пополняет уже известные проекты (didOpen мог успеть раньше).
    /// </summary>
    public void Apply(object? options)
    {
        if (options is null) return;
        JToken? token;
        if (options is JToken t) token = t;
        else
        {
            try { token = JToken.FromObject(options); }
            catch { return; }
        }

        if (token is not JObject obj) return;
        var section = obj["typedbsl"] as JObject ?? obj;
        if (section["projects"] is not JArray array) return;
        foreach (var item in array)
        {
            if (item.Type != JTokenType.String) continue;
            var path = item.Value<string>();
            if (!string.IsNullOrWhiteSpace(path)) AddProjectCore(path, requireExists: true);
        }
    }

    private void AddProjectCore(string manifestPath, bool requireExists)
    {
        var dir = ManifestDirectory(manifestPath);
        if (dir is null) return;
        // `.typedbsl/…` — кэш пакетов: свой typedbsl.json у распакованного пакета
        // не делает его проектом окна (Ctrl+T, дерево тестов, панель «Проект»).
        if (PackageLayout.IsInsideCache(dir)) return;
        if (requireExists && !File.Exists(Path.Combine(dir, "typedbsl.json"))) return;
        lock (_lock) _roots.Add(dir);
    }

    private static string? ManifestDirectory(string manifestPath)
    {
        if (string.IsNullOrWhiteSpace(manifestPath)) return null;
        try
        {
            var dir = Path.GetDirectoryName(Path.GetFullPath(manifestPath));
            return string.IsNullOrEmpty(dir) ? null : dir;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Каталоги проектов (порядок — ординальный по пути, детерминирован).</summary>
    public IReadOnlyList<string> Roots
    {
        get
        {
            lock (_lock)
            {
                var list = _roots.ToList();
                list.Sort(StringComparer.OrdinalIgnoreCase);
                return list;
            }
        }
    }

    /// <summary>Манифесты проектов (<c>typedbsl.json</c>), которые есть на диске.</summary>
    public IReadOnlyList<string> Manifests
        => Roots
            .Select(root => Path.Combine(root, "typedbsl.json"))
            .Where(File.Exists)
            .ToList();
}

