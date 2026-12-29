namespace TypedBsl.Compiler.Packages;

/// <summary>
/// Раскладка пакетов в проекте-потребителе:
/// <code>
/// &lt;проект&gt;/typedbsl.json                    ← в git
/// &lt;проект&gt;/typedbsl.lock.json              ← в git
/// &lt;проект&gt;/.typedbsl/packages/&lt;имя&gt;/&lt;версия&gt;/…  ← распакованный пакет, в .gitignore
/// </code>
/// Каталог <c>.typedbsl/</c> дописывает в <c>.gitignore</c> команда
/// <c>typedbsl --init</c>; компилятор читает из него пакеты как есть и в сеть
/// не ходит (интернет — забота <c>typedbsl package install</c>).
/// </summary>
public sealed class PackageLayout
{
    /// <summary>Каталог установленных пакетов (в <c>.gitignore</c>).</summary>
    public const string CacheDirectoryName = ".typedbsl";

    public const string PackagesDirectoryName = "packages";
    public const string ManifestFileName = "typedbsl.json";
    public const string LockFileName = "typedbsl.lock.json";

    /// <summary>Каталог проекта (там, где лежит <c>typedbsl.json</c>).</summary>
    public string ProjectDirectory { get; }

    public PackageLayout(string projectDirectory)
        => ProjectDirectory = projectDirectory;

    public string CacheDirectory => Path.Combine(ProjectDirectory, CacheDirectoryName);

    public string PackagesDirectory => Path.Combine(CacheDirectory, PackagesDirectoryName);

    public string LockFilePath => Path.Combine(ProjectDirectory, LockFileName);

    /// <summary>Каталог установленного пакета конкретной версии.</summary>
    public string PackageDirectory(string name, string version)
        => Path.Combine(PackagesDirectory, name, version);

    /// <summary>Манифест установленного пакета — точка входа в его модули.</summary>
    public string PackageManifestPath(string name, string version)
        => Path.Combine(PackageDirectory(name, version), ManifestFileName);

    /// <summary>
    /// Путь лежит внутри кэша пакетов (<c>…/.typedbsl/…</c>): это распакованный
    /// пакет, а не каталог проекта. Свой <c>typedbsl.json</c> внутри пакета не
    /// делает его отдельным проектом: файлы пакета принадлежат проекту-потребителю
    /// (так же, как в <c>LoadProjectPass</c> для вложенных проектов).
    /// </summary>
    public static bool IsInsideCache(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return false;

        string full;
        try
        {
            full = Path.GetFullPath(path);
        }
        catch
        {
            // Недопустимые символы в пути — судить не о чем.
            return false;
        }

        foreach (var segment in full.Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar))
        {
            if (segment.Equals(CacheDirectoryName, StringComparison.OrdinalIgnoreCase)) return true;
        }
        return false;
    }

    /// <summary>
    /// Годится ли имя пакета как сегмент пути: имя приходит из каталога и
    /// чужого манифеста, а становится именем каталога — <c>../</c> или
    /// разделитель увели бы запись за пределы <c>.typedbsl/packages</c>.
    /// Кириллица разрешена: имена пакетов — имена библиотек, а не только
    /// латиница.
    /// </summary>
    public static bool IsValidPackageName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return false;
        if (name.Length > 100) return false;
        if (name.StartsWith('.') || name.EndsWith('.')) return false;

        foreach (var ch in name)
        {
            if (char.IsLetterOrDigit(ch) || ch == '-' || ch == '_' || ch == '.') continue;
            return false;
        }
        return true;
    }
}
