using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;

namespace TypedBsl.Compiler.Packages;

/// <summary>
/// Пакет, подключённый к проекту-потребителю: имя, версия (у <c>path</c>-зависимости
/// её нет — она не прибита к коммиту), каталог с исходниками и манифест пакета.
/// </summary>
public sealed record ResolvedPackage(
    string Name,
    string? Version,
    string Directory,
    string Requested,
    ProjectManifest Manifest,
    bool IsPath)
{
    /// <summary>Подпись для сообщений: <c>zod-1c 0.5.0</c> или <c>моя-библиотека (path:../lib)</c>.</summary>
    public string DisplayName => Version is null ? $"{Name} ({Requested})" : $"{Name} {Version}";

    /// <summary>Ссылка на пакет для <see cref="ModuleInfo.Package"/> (модули пакета).</summary>
    public PackageRef Ref => new(Name, Version, Directory);
}

/// <summary>Результат резолва зависимостей: найденные пакеты и все претензии к ним.</summary>
public sealed class DependencyResolution
{
    public IReadOnlyList<ResolvedPackage> Packages { get; init; } = Array.Empty<ResolvedPackage>();

    public IReadOnlyList<Diagnostic> Diagnostics { get; init; } = Array.Empty<Diagnostic>();
}
