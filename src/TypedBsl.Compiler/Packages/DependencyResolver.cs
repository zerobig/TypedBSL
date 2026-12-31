using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;

namespace TypedBsl.Compiler.Packages;

/// <summary>
/// Резолв зависимостей проекта <b>без сети</b>: <c>dependencies</c> манифеста +
/// <c>typedbsl.lock.json</c> + каталог <c>.typedbsl/packages/&lt;имя&gt;/&lt;версия&gt;</c>.
/// Скачиванием занимается <c>typedbsl package install</c> (проект
/// <c>TypedBsl.Packages</c>), а компилятор и LSP только читают то, что лежит на
/// диске: сборка не должна зависеть от доступности GitHub.
///
/// Правила:
///   - запись в <c>dependencies</c> без записи в lock — ошибка (что именно
///     поставить, знает только <c>install</c>);
///   - зафиксированная версия вне запрошенного диапазона — ошибка: lock
///     разошёлся с манифестом, и собрать «что попало» хуже, чем не собрать;
///   - каталога пакета нет — ошибка с готовой командой;
///   - <c>path</c>-зависимость читается прямо из каталога: ни каталог пакетов,
///     ни lock ей не нужны;
///   - транзитивные зависимости не поддерживаются (docs/design/packages.md):
///     о них честно предупреждаем, а не молчим.
/// </summary>
public static class DependencyResolver
{
    public static DependencyResolution Resolve(ProjectManifest manifest, string manifestDirectory)
    {
        var dependencies = manifest.Dependencies;
        if (dependencies is null || dependencies.Count == 0)
            return new DependencyResolution();

        var diagnostics = new List<Diagnostic>();
        var packages = new List<ResolvedPackage>();

        var layout = new PackageLayout(manifestDirectory);
        LockFile? lockFile = null;
        var lockPending = true;

        foreach (var (name, dependency) in dependencies)
        {
            if (!PackageLayout.IsValidPackageName(name))
            {
                diagnostics.Add(Error(
                    $"Недопустимое имя пакета '{name}' в dependencies: имя становится " +
                    "каталогом в .typedbsl/packages (годятся буквы, цифры, '-', '_', '.').",
                    DiagnosticCodes.DependencyInvalid));
                continue;
            }

            if (dependency.IsPath)
            {
                AddByPath(name, dependency.Path!, manifestDirectory, packages, diagnostics);
                continue;
            }

            // Lock читаем лениво: проекту без зависимостей он не нужен вовсе.
            if (lockPending)
            {
                lockPending = false;
                lockFile = TryReadLock(layout, diagnostics, out var lockBroken);
                if (lockBroken) break;   // про испорченный lock уже сказали
            }

            AddLocked(name, dependency.Version!, lockFile, layout, packages, diagnostics);
        }

        return new DependencyResolution { Packages = packages, Diagnostics = diagnostics };
    }

    private static LockFile? TryReadLock(
        PackageLayout layout, List<Diagnostic> diagnostics, out bool broken)
    {
        broken = false;
        if (!File.Exists(layout.LockFilePath)) return null;

        try
        {
            return LockFile.Load(layout.LockFilePath);
        }
        catch (Exception ex)
        {
            broken = true;
            diagnostics.Add(Error(
                $"Не удалось загрузить typedbsl.lock.json: {ex.Message}",
                DiagnosticCodes.ManifestInvalid));
            return null;
        }
    }

    private static void AddLocked(
        string name,
        string requested,
        LockFile? lockFile,
        PackageLayout layout,
        List<ResolvedPackage> packages,
        List<Diagnostic> diagnostics)
    {
        if (!VersionRange.TryParse(requested, out var range))
        {
            diagnostics.Add(Error(
                $"Зависимость '{name}': некорректный диапазон версии '{requested}' " +
                "(ожидается 0.5.0, ^0.5.0 или ~0.5.0)." + VersionRange.PathHint(requested),
                DiagnosticCodes.DependencyInvalid));
            return;
        }

        if (lockFile is null || !lockFile.Packages.TryGetValue(name, out var locked))
        {
            diagnostics.Add(Error(
                $"Зависимость '{name}' ({requested}) не зафиксирована в typedbsl.lock.json. " +
                "Выполните: typedbsl package install",
                DiagnosticCodes.DependencyNotLocked));
            return;
        }

        if (!SemVer.TryParse(locked.Version, out var lockedVersion))
        {
            diagnostics.Add(Error(
                $"Пакет '{name}': в typedbsl.lock.json некорректная версия '{locked.Version}'. " +
                "Выполните: typedbsl package install",
                DiagnosticCodes.DependencyNotLocked));
            return;
        }

        if (!range.IsMatch(lockedVersion))
        {
            diagnostics.Add(Error(
                $"Пакет '{name}': в typedbsl.lock.json зафиксирована версия {lockedVersion}, " +
                $"а в typedbsl.json запрошен диапазон {requested}. " +
                "Выполните: typedbsl package install",
                DiagnosticCodes.DependencyNotLocked));
            return;
        }

        var directory = layout.PackageDirectory(name, locked.Version);
        var manifestPath = layout.PackageManifestPath(name, locked.Version);
        if (!File.Exists(manifestPath))
        {
            diagnostics.Add(Error(
                $"Пакет '{name}' {locked.Version} не установлен. Выполните: typedbsl package install",
                DiagnosticCodes.DependencyNotInstalled));
            return;
        }

        if (!TryLoadManifest(manifestPath, $"Пакет '{name}' {locked.Version}", diagnostics, out var packageManifest))
            return;

        Add(packages, diagnostics, new ResolvedPackage(
            name, locked.Version, directory, requested, packageManifest, IsPath: false));
    }

    private static void AddByPath(
        string name,
        string path,
        string manifestDirectory,
        List<ResolvedPackage> packages,
        List<Diagnostic> diagnostics)
    {
        var directory = Path.GetFullPath(Path.Combine(manifestDirectory, path));
        if (!Directory.Exists(directory))
        {
            diagnostics.Add(Error(
                $"Каталог пакета '{name}' не найден: {path}",
                DiagnosticCodes.DependencyNotInstalled));
            return;
        }

        var manifestPath = Path.Combine(directory, PackageLayout.ManifestFileName);
        if (!File.Exists(manifestPath))
        {
            diagnostics.Add(Error(
                $"В каталоге пакета '{name}' ({path}) нет typedbsl.json.",
                DiagnosticCodes.ManifestInvalid));
            return;
        }

        if (!TryLoadManifest(manifestPath, $"Пакет '{name}' ({path})", diagnostics, out var packageManifest))
            return;

        Add(packages, diagnostics, new ResolvedPackage(
            name, Version: null, directory, "path:" + path.Replace('\\', '/'), packageManifest, IsPath: true));
    }

    private static bool TryLoadManifest(
        string path, string what, List<Diagnostic> diagnostics, out ProjectManifest manifest)
    {
        try
        {
            manifest = ProjectManifest.Load(path);
            return true;
        }
        catch (Exception ex)
        {
            manifest = null!;
            diagnostics.Add(Error(
                $"{what}: не удалось загрузить typedbsl.json: {ex.Message}",
                DiagnosticCodes.ManifestInvalid));
            return false;
        }
    }

    /// <summary>
    /// Пакет принят в проект. Заодно предупреждаем про его собственные
    /// зависимости: транзитивно они не разрешаются, и молчать об этом — значит
    /// оставить потребителя с «Переменная '…' не определена».
    /// </summary>
    private static void Add(
        List<ResolvedPackage> packages, List<Diagnostic> diagnostics, ResolvedPackage package)
    {
        packages.Add(package);

        if (package.Manifest.Dependencies is { Count: > 0 } own)
        {
            diagnostics.Add(new Diagnostic(
                SourceSpan.None,
                $"Пакет {package.DisplayName} объявляет свои зависимости ({string.Join(", ", own.Keys)}), " +
                "но транзитивные зависимости не поддерживаются: добавьте нужные пакеты " +
                "в dependencies своего typedbsl.json.",
                DiagnosticSeverity.Warning, DiagnosticCodes.DependencyTransitive));
        }
    }

    private static Diagnostic Error(string message, string code)
        => new(SourceSpan.None, message, DiagnosticSeverity.Error, code);
}
