using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Packages;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Описание одного модуля проекта: имя (config), путь, тип, AST. Строится
/// <see cref="LoadProjectPass"/>. Все модули манифеста видны друг другу без
/// импортов — директива <c>#Использовать</c> в языке не используется.
///
/// <c>Lint</c> — проверять ли тела модуля правилами <c>--lint</c>: у модулей,
/// переданных текстом (<see cref="SourceModule"/>), линтер не спрашивает bsldoc
/// и прочее — это не код пользователя. У модулей пакетов (<see cref="Package"/>)
/// линтер тоже выключен: автора линтует его собственный репозиторий.
/// </summary>
public sealed record ModuleInfo(
    string Name,
    string FilePath,
    ModuleKind Kind,
    ModuleAst Ast,
    string? ConfigPath = null,
    string? SourceText = null,
    bool External = false,
    string? Target = null,
    bool Lint = true,
    PackageRef? Package = null)
{
    /// <summary>Модуль пришёл из пакета-зависимости (см. <see cref="Package"/>).</summary>
    public bool FromPackage => Package is not null;

    /// <summary>
    /// P-1: имя объекта 1С для <see cref="ModuleKind.ObjectModule"/> — из
    /// <c>config-path</c>/<c>target</c> (<c>DataProcessor.Зод</c>,
    /// <c>Обработка.Зод</c> → <c>Зод</c>), иначе имя модуля.
    ///
    /// Им задаются тип неявной переменной <c>ЭтотОбъект</c>
    /// (<c>ОбработкаОбъект.&lt;Имя&gt;</c>) и маршрут вывода
    /// <c>DataProcessors/&lt;Имя&gt;/Ext/ObjectModule.bsl</c>.
    /// </summary>
    public string ObjectName => ObjectNameOf(ConfigPath)
        ?? ObjectNameOf(Target)
        ?? Name;

    /// <summary>Последний сегмент пути конфигурации (<c>DataProcessor.Зод</c> → <c>Зод</c>).</summary>
    private static string? ObjectNameOf(string? configPath)
    {
        if (string.IsNullOrWhiteSpace(configPath)) return null;
        var trimmed = configPath.Trim();
        var dot = trimmed.LastIndexOf('.');
        var name = dot >= 0 ? trimmed[(dot + 1)..] : trimmed;
        return name.Length > 0 ? name : null;
    }
}
