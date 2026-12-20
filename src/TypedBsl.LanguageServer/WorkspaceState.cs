namespace TypedBsl.LanguageServer;

/// <summary>
/// Состояние рабочей области для <c>workspace/symbol</c>: сервер узнаёт о
/// проектах только по открытым документам (папки workspace из initialize не
/// используем) — при didOpen запоминаем корень, в котором лежит
/// <c>typedbsl.json</c>. Корни без манифеста пропускаем: иначе Ctrl+T пришлось
/// бы сканировать всё дерево.
/// </summary>
public sealed class WorkspaceState
{
    private readonly HashSet<string> _roots = new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    /// <summary>Запомнить корень проекта документа (если в нём есть манифест).</summary>
    public void NoteDocument(Uri uri, ProjectLoader loader)
    {
        try
        {
            var root = loader.GetProjectRoot(uri);
            if (string.IsNullOrEmpty(root)) return;
            if (!File.Exists(Path.Combine(root, "typedbsl.json"))) return;
            lock (_lock) _roots.Add(root);
        }
        catch
        {
            // Корень не определился — для workspace/symbol ничего не меняется.
        }
    }

    public IReadOnlyList<string> Roots
    {
        get
        {
            lock (_lock) return _roots.ToList();
        }
    }
}
