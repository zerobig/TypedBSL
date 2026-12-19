using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Загружает ProjectContext по walk-up от файла до `typedbsl.json`
/// (как `tsconfig.json` в TS / `package.json` в Node).
///
/// Кэш по полному пути manifest'а. `Rebuild(uri)` инвалидирует кэш —
/// вызывается на didSave. На didChange — не пересчитываем (local-only
/// diagnostics работают и на unsaved).
///
/// Ограничение (MVP): свежий unsaved модуль даёт локальные типы в hover,
/// но его экспорты и `#Использовать` не видны из других модулей до didSave.
/// </summary>
public sealed class ProjectLoader
{
    private readonly Dictionary<string, ProjectContext> _cache =
        new(StringComparer.OrdinalIgnoreCase);
    private readonly object _lock = new();

    /// <summary>ProjectContext для URI или null, если manifest не найден
    /// (single-file режим).</summary>
    public ProjectContext? GetProject(Uri uri)
    {
        var manifestPath = FindManifest(uri.LocalPath);
        if (manifestPath is not null)
        {
            lock (_lock)
            {
                if (_cache.TryGetValue(manifestPath, out var cached))
                    return cached;
            }

            var loaded = Load(manifestPath);
            lock (_lock)
            {
                _cache[manifestPath] = loaded;
            }
            return loaded;
        }

        // Single-file (без typedbsl.json): грузим только метаданные из
        // Configuration.xml (walk-up), чтобы определяемые типы (P2-14) резолвились
        // и без project-манифеста. Modules пуст — cross-module резолв недоступен,
        // но локальная типизация (и DefinedType) работает.
        var configDir = FindConfigDir(uri.LocalPath);
        if (configDir is null) return null;

        var key = "config:" + configDir;
        lock (_lock)
        {
            if (_cache.TryGetValue(key, out var cached))
                return cached;
        }

        var ctx = new ProjectContext(isStrict: false, configDir);
        new LoadMetadataPass().Run(ctx);
        lock (_lock)
        {
            _cache[key] = ctx;
        }
        return ctx;
    }

    private static string? FindConfigDir(string filePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Configuration.xml"))) return dir;
            var parent = Path.GetDirectoryName(dir);
            if (parent == dir) break;
            dir = parent;
        }
        return null;
    }

    /// <summary>Имя модуля для URI: из manifest (по FilePath) либо
    /// fallback — имя файла без `.tbsl`.</summary>
    public string? GetModuleName(Uri uri)
    {
        var path = uri.LocalPath;
        var ctx = GetProject(uri);
        if (ctx is not null)
        {
            var fullPath = Path.GetFullPath(path);
            foreach (var m in ctx.Modules)
            {
                if (string.Equals(Path.GetFullPath(m.FilePath), fullPath,
                    StringComparison.OrdinalIgnoreCase))
                    return m.Name;
            }
        }
        // Fallback: filename without .tbsl
        var name = Path.GetFileNameWithoutExtension(path);
        return string.IsNullOrEmpty(name) ? null : name;
    }

    /// <summary>Сбросить кэш для проекта, содержащего URI. Вызывается на didSave.</summary>
    public void Rebuild(Uri uri)
    {
        var manifestPath = FindManifest(uri.LocalPath);
        if (manifestPath is null) return;
        lock (_lock)
        {
            _cache.Remove(manifestPath);
        }
    }

    /// <summary>
    /// Корень проекта для файла: walk-up до первого маркера
    /// (<c>typedbsl.json</c>, <c>Configuration.xml</c>, <c>.sln</c>, <c>.git</c>).
    /// Fallback — директория файла (single-file).
    /// </summary>
    public string GetProjectRoot(Uri uri)
    {
        var manifestPath = FindManifest(uri.LocalPath);
        if (manifestPath is not null)
            return Path.GetDirectoryName(manifestPath)!;

        var fileDir = Path.GetDirectoryName(uri.LocalPath);
        if (fileDir is null) return Path.GetTempPath();

        var dir = Path.GetFullPath(fileDir);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir, "Configuration.xml"))
                || File.Exists(Path.Combine(dir, "Configuration.mdo"))
                || Directory.Exists(Path.Combine(dir, ".git"))
                || Directory.EnumerateFiles(dir, "*.sln").Any())
            {
                return dir;
            }
            var parent = Path.GetDirectoryName(dir);
            if (parent == dir) break;
            dir = parent;
        }
        return fileDir;
    }

    // ───────────── internals ─────────────

    private static string? FindManifest(string filePath)
    {
        var dir = Path.GetDirectoryName(Path.GetFullPath(filePath));
        while (dir is not null)
        {
            var candidate = Path.Combine(dir, "typedbsl.json");
            if (File.Exists(candidate)) return candidate;
            var parent = Path.GetDirectoryName(dir);
            if (parent == dir) break;  // root
            dir = parent;
        }
        return null;
    }

    private static ProjectContext Load(string manifestPath)
    {
        var manifestDir = Path.GetDirectoryName(manifestPath)!;
        var ctx = new ProjectContext(isStrict: false, manifestDir);
        new LoadProjectPass().Run(ctx);
        new LoadMetadataPass().Run(ctx);
        new BuildProjectSymbolsPass().Run(ctx);
        return ctx;
    }
}
