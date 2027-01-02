using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Packages;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Metadata;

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
    /// P-1: имя объекта 1С для <see cref="ModuleKind.ObjectModule"/> и
    /// <see cref="ModuleKind.ManagerModule"/> — из <c>config-path</c>/<c>target</c>
    /// (<c>DataProcessor.Зод</c>, <c>Обработка.Зод</c>, <c>Document.Заказ</c> →
    /// <c>Зод</c>, <c>Заказ</c>), иначе имя модуля.
    ///
    /// Им задаются тип неявной переменной <c>ЭтотОбъект</c>
    /// (<c>ОбработкаОбъект.&lt;Имя&gt;</c>) и маршрут вывода
    /// <c>DataProcessors/&lt;Имя&gt;/Ext/ObjectModule.bsl</c>.
    /// </summary>
    public string ObjectName => ObjectNameOf(ConfigPath)
        ?? ObjectNameOf(Target)
        ?? Name;

    /// <summary>
    /// P-15/P-16: вид объекта метаданных 1С для модуля объекта
    /// (<see cref="ModuleKind.ObjectModule"/>) или менеджера
    /// (<see cref="ModuleKind.ManagerModule"/>) — из первого сегмента
    /// <c>config-path</c>/<c>target</c> (<c>Document.Заказ</c> и
    /// <c>Документ.Заказ</c> → Document, <c>Обработка.Зод</c> → DataProcessor).
    ///
    /// Если вида в пути нет (путь не задан или состоит из одного сегмента), модуль
    /// объекта по-прежнему считается модулем объекта обработки — как в
    /// v0.8.0-beta. У модуля менеджера вида тогда нет: тип менеджера неизвестен.
    /// </summary>
    public MetadataKind? MetadataObjectKind => MetadataObjectKindOf(Kind, ConfigPath, Target);

    /// <summary>
    /// P-15/P-16: вид объекта метаданных для модуля объекта/менеджера по пути
    /// конфигурации. Отдельный статический вход — для валидации манифеста
    /// (<see cref="LoadProjectPass"/>), где <see cref="ModuleInfo"/> ещё не создан.
    /// </summary>
    public static MetadataKind? MetadataObjectKindOf(
        ModuleKind moduleKind, string? configPath, string? target) => moduleKind switch
    {
        ModuleKind.ObjectModule => ObjectKindOf(configPath) ?? ObjectKindOf(target)
            ?? MetadataKind.ByKind("DataProcessor"),
        ModuleKind.ManagerModule => ObjectKindOf(configPath) ?? ObjectKindOf(target),
        // Модуль HTTP-сервиса есть только у одного вида — путь вида нужен лишь
        // ради имени объекта (<c>HTTPService.ЗдAPI</c> → <c>ЗдAPI</c>, папка
        // <c>HTTPServices</c>).
        ModuleKind.HttpServiceModule => MetadataKind.ByKind("HTTPService"),
        _ => null,
    };

    /// <summary>
    /// P-15/P-16: платформенный тип, которому принадлежит модуль:
    /// <c>ДокументОбъект.Заказ</c> у <c>kind: object-module</c>,
    /// <c>СправочникМенеджер.Товары</c> у <c>kind: manager-module</c>.
    /// <c>null</c> — модуль не объектный, вид не распознан или у вида нет такого
    /// семейства типов (модуль объекта у перечисления).
    /// </summary>
    public string? ObjectTypeName
    {
        get
        {
            if (MetadataObjectKind is not { } kind) return null;
            var prefix = Kind == ModuleKind.ObjectModule
                ? kind.ObjectTypePrefix
                : kind.ManagerTypePrefix;
            return prefix is null ? null : $"{prefix}.{ObjectName}";
        }
    }

    /// <summary>
    /// Имя объекта из пути конфигурации: сегмент сразу после вида
    /// (<c>Document.Заказ.Форма</c> → <c>Заказ</c>), а если вид не распознан —
    /// последний сегмент (<c>DataProcessor.Зод</c>, <c>Зод</c> → <c>Зод</c>).
    /// </summary>
    private static string? ObjectNameOf(string? configPath)
    {
        var segments = SegmentsOf(configPath);
        if (segments.Length == 0) return null;
        return segments.Length > 1 && MetadataKind.ByConfigPathSegment(segments[0]) is not null
            ? segments[1]
            : segments[^1];
    }

    /// <summary>Вид объекта из первого сегмента пути (<c>Document.Заказ</c> → Document).</summary>
    private static MetadataKind? ObjectKindOf(string? configPath)
    {
        var segments = SegmentsOf(configPath);
        return segments.Length > 1 ? MetadataKind.ByConfigPathSegment(segments[0]) : null;
    }

    private static string[] SegmentsOf(string? configPath)
        => string.IsNullOrWhiteSpace(configPath)
            ? Array.Empty<string>()
            : configPath.Trim().Split('.',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
}
