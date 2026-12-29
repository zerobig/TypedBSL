namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// URI в том виде, в каком его присылает VS Code: <c>file:///c%3A/…</c> —
/// диск в нижнем регистре, двоеточие экранировано. Из такой строки
/// <c>new Uri(…).LocalPath</c> на Windows делает <c>/c:/…</c> (путь, которого
/// нет), поэтому кастомные запросы (<c>typedbsl/compile</c>,
/// <c>typedbsl/project/export</c>) разбирают её через <c>DocumentUri</c> — как
/// <c>textDocument</c>-запросы. Тесты на обычный <c>new Uri(path).AbsoluteUri</c>
/// эту форму не видели.
/// </summary>
internal static class TestUri
{
    /// <summary>URI файла «как от VS Code»; на Linux/macOS — обычный AbsoluteUri.</summary>
    public static string VscodeStyle(string path)
    {
        var absolute = new Uri(path).AbsoluteUri;
        const string prefix = "file:///";
        if (!absolute.StartsWith(prefix, StringComparison.Ordinal)) return absolute;
        var rest = absolute[prefix.Length..];
        // Диск Windows: `C:/…` → `c%3A/…`; на Linux/macOS `rest[1]` — не ':'.
        if (rest.Length < 2 || rest[1] != ':') return absolute;
        return prefix + char.ToLowerInvariant(rest[0]) + "%3A" + rest[2..].Replace(":", "%3A");
    }
}
