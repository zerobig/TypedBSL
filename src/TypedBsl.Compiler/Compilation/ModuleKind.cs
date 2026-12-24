using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation;

/// <summary>
/// Тип модуля, влияющий на контекст по умолчанию, эмит директив и правила
/// валидации контекстов.
///
/// <see cref="Server"/> и <see cref="Client"/> — legacy-режимы с эмитом директив,
/// сохраняют обратную совместимость (существующие тесты и пользовательские
/// сборки не заметят нового поведения).
///
/// <see cref="ServerCommon"/> и <see cref="ClientCommon"/> — реальные общие
/// модули: директивы не эмитятся (платформа их не принимает), валидируется
/// единственный разрешённый контекст.
///
/// <see cref="ObjectModule"/> (P-1) — модуль объекта обработки
/// (<c>DataProcessors/&lt;Имя&gt;/Ext/ObjectModule.bsl</c>): директивы не
/// эмитятся, разрешён только серверный контекст, доступна неявная переменная
/// <c>ЭтотОбъект</c> типа <c>ОбработкаОбъект.&lt;Имя&gt;</c>.
/// </summary>
public enum ModuleKind
{
    /// <summary>Модуль формы (или серверный с эмитом директив — legacy). Все контексты разрешены.</summary>
    Server,

    /// <summary>Клиентский модуль с эмитом директив (legacy). Все контексты разрешены.</summary>
    Client,

    /// <summary>Серверный общий модуль. Директивы не эмитятся, разрешён только Server.</summary>
    ServerCommon,

    /// <summary>Клиентский общий модуль. Директивы не эмитятся, разрешён только Client.</summary>
    ClientCommon,

    /// <summary>
    /// Модуль объекта обработки (P-1). Директивы не эмитятся, разрешён только
    /// Server; доступна неявная переменная <c>ЭтотОбъект</c>.
    /// </summary>
    ObjectModule,
}

public static class ModuleKindExtensions
{
    /// <summary>Принимаемые значения kind (CLI / manifest / control comment).</summary>
    public const string ValidKindNames = "server|client|server-common|client-common|object-module|form";

    /// <summary>
    /// Парсит значение kind из CLI-флага, манифеста или control comment.
    /// Единственная точка разбора — раньше логика была продублирована в
    /// <c>ArgumentParser</c>, <c>LoadProjectPass</c> и <c>ControlCommentParser</c>.
    /// </summary>
    public static bool TryParse(string value, out ModuleKind kind)
    {
        kind = value.ToLowerInvariant() switch
        {
            "server" or "form" => ModuleKind.Server,
            "client" => ModuleKind.Client,
            "server-common" => ModuleKind.ServerCommon,
            "client-common" => ModuleKind.ClientCommon,
            "object-module" => ModuleKind.ObjectModule,
            _ => (ModuleKind)(-1),
        };
        return kind is not (ModuleKind)(-1);
    }

    /// <summary>
    /// Каноническое имя kind для манифеста (обратное к <see cref="TryParse"/>).
    /// <c>form</c> неотличим от <c>server</c> после разбора — вернётся <c>server</c>.
    /// </summary>
    public static string ToKindName(this ModuleKind kind) => kind switch
    {
        ModuleKind.Client => "client",
        ModuleKind.ServerCommon => "server-common",
        ModuleKind.ClientCommon => "client-common",
        ModuleKind.ObjectModule => "object-module",
        _ => "server",
    };

    public static MethodContext DefaultContext(this ModuleKind kind) => kind switch
    {
        ModuleKind.Client or ModuleKind.ClientCommon => MethodContext.Client,
        _ => MethodContext.Server,
    };

    /// <summary>Эмитить ли директивы (&amp;НаСервере/&amp;НаКлиенте).</summary>
    public static bool EmitsDirectives(this ModuleKind kind) => kind switch
    {
        ModuleKind.ServerCommon or ModuleKind.ClientCommon => false,
        ModuleKind.ObjectModule => false,
        _ => true,
    };

    /// <summary>
    /// Проверка, разрешён ли контекст в этом типе модуля. Server/Client (legacy) —
    /// все разрешены. Общие модули — только свой единственный, модуль объекта
    /// обработки — только Server (контекст формы в нём отсутствует).
    /// </summary>
    public static bool IsContextAllowed(this ModuleKind kind, MethodContext ctx) => kind switch
    {
        ModuleKind.ServerCommon => ctx == MethodContext.Server,
        ModuleKind.ClientCommon => ctx == MethodContext.Client,
        ModuleKind.ObjectModule => ctx == MethodContext.Server,
        _ => true,
    };
}
