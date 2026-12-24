namespace TypedBsl.Testing;

/// <summary>
/// Поиск <c>oscript</c> (OneScript 2.x) в <c>PATH</c>: на Windows — с расширениями
/// из <c>PATHEXT</c>. Нужен и CLI (<c>typedbsl test</c>), и LSP-серверу (прогон из
/// Test Explorer в VS Code): без OneScript сгенерированный BSL не выполнить.
/// </summary>
public static class OscriptLocator
{
    /// <summary>Полный путь к <c>oscript</c> или <c>null</c>, если в <c>PATH</c> его нет.</summary>
    public static string? Find()
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        var extensions = OperatingSystem.IsWindows()
            ? (Environment.GetEnvironmentVariable("PATHEXT") ?? ".EXE")
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
            : new[] { "" };

        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = dir.Trim().Trim('"');
            if (trimmed.Length == 0) continue;
            foreach (var ext in extensions)
            {
                string candidate;
                try { candidate = Path.Combine(trimmed, "oscript" + ext); }
                catch (ArgumentException) { continue; }
                if (File.Exists(candidate)) return Path.GetFullPath(candidate);
            }
        }
        return null;
    }
}
