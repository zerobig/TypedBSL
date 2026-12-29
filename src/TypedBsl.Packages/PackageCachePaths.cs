namespace TypedBsl.Packages;

/// <summary>
/// Общие кэши машины: каталог пакетов и скачанные архивы. Живут в
/// <c>%LOCALAPPDATA%/TypedBSL/</c>, а не в проекте: один и тот же архив не
/// качается заново в каждом проекте-потребителе
/// (docs/design/packages.md §2.3–2.4).
/// </summary>
internal static class PackageCachePaths
{
    public static string Root => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TypedBSL");

    /// <summary>Кэш файлов каталога (<c>index.json</c>, <c>packages/*.json</c>).</summary>
    public static string Registry => Path.Combine(Root, "registry");

    /// <summary>Кэш скачанных архивов: <c>&lt;owner&gt;/&lt;repo&gt;@&lt;commit&gt;.zip</c>.</summary>
    public static string Archives => Path.Combine(Root, "archives");
}
