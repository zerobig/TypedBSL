namespace TypedBsl.Compiler.Packages;

/// <summary>
/// Ссылка на пакет, из которого пришёл модуль: имя, версия (у <c>path</c>-зависимости
/// её нет — она не прибита к коммиту) и каталог исходников пакета. Живёт в
/// <c>ModuleInfo.Package</c>, чтобы диагностики, панель «Проект» LSP и <c>--tree</c>
/// показывали источник модуля, а пути пакета не приходилось восстанавливать из
/// <c>.typedbsl/packages/…</c>.
/// </summary>
public sealed record PackageRef(string Name, string? Version, string Directory)
{
    /// <summary>Подпись для сообщений: <c>zod-1c 0.5.0</c> или <c>моя-библиотека</c>.</summary>
    public string DisplayName => Version is null ? Name : $"{Name} {Version}";

    public override string ToString() => DisplayName;
}
