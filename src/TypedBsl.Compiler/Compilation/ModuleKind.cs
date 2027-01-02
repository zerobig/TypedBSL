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
/// <see cref="ObjectModule"/> (P-1) — модуль объекта 1С
/// (<c>DataProcessors/&lt;Имя&gt;/Ext/ObjectModule.bsl</c>): директивы не
/// эмитятся, разрешён только серверный контекст, доступна неявная переменная
/// <c>ЭтотОбъект</c> типа <c>&lt;Вид&gt;Объект.&lt;Имя&gt;</c>. Вид объекта —
/// из <c>config-path</c> (<c>Document.Заказ</c> → <c>ДокументОбъект.Заказ</c>),
/// без него — обработка (обратная совместимость с v0.8.0-beta).
///
/// <see cref="ManagerModule"/> (P-16) — модуль менеджера 1С
/// (<c>Catalogs/&lt;Имя&gt;/Ext/ManagerModule.bsl</c>): те же правила контекста,
/// но неявной переменной <c>ЭтотОбъект</c> нет (в 1С модуль менеджера её не
/// объявляет — у типа <c>&lt;Вид&gt;Менеджер.&lt;Имя&gt;</c> такого свойства нет).
///
/// <see cref="HttpServiceModule"/> — модуль HTTP-сервиса 1С
/// (<c>HTTPServices/&lt;Имя&gt;/Ext/Module.bsl</c>): директивы не эмитятся,
/// разрешён только серверный контекст, неявного <c>ЭтотОбъект</c> нет (в 1С
/// модуль HTTP-сервиса его не объявляет — платформа вызывает экспортные
/// функции-обработчики по URL, см. <c>Handler</c> методов шаблона URL).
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
    /// Модуль объекта 1С (P-1/P-15). Директивы не эмитятся, разрешён только
    /// Server; доступна неявная переменная <c>ЭтотОбъект</c>.
    /// </summary>
    ObjectModule,

    /// <summary>
    /// Модуль менеджера 1С (P-16). Директивы не эмитятся, разрешён только Server;
    /// неявного <c>ЭтотОбъект</c> нет, а <c>Экспорт</c>-методы вливаются в тип
    /// <c>&lt;Вид&gt;Менеджер.&lt;Имя&gt;</c> (как методы модуля объекта — в
    /// <c>&lt;Вид&gt;Объект.&lt;Имя&gt;</c>).
    /// </summary>
    ManagerModule,

    /// <summary>
    /// Модуль HTTP-сервиса 1С (<c>HTTPServices/&lt;Имя&gt;/Ext/Module.bsl</c>).
    /// Директивы не эмитятся, разрешён только Server; неявного <c>ЭтотОбъект</c>
    /// нет — платформа вызывает экспортные функции-обработчики по URL. Типов
    /// языка вид не даёт (коллекции <c>HTTPСервисы</c> в BSL нет), поэтому
    /// модуль нужен ради выгрузки в раскладку конфигурации и подсказок, а не
    /// ради новых типов.
    /// </summary>
    HttpServiceModule,
}

public static class ModuleKindExtensions
{
    /// <summary>Принимаемые значения kind (CLI / manifest / control comment).</summary>
    public const string ValidKindNames =
        "server|client|server-common|client-common|object-module|manager-module|http-service-module|form";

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
            "manager-module" => ModuleKind.ManagerModule,
            "http-service-module" => ModuleKind.HttpServiceModule,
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
        ModuleKind.ManagerModule => "manager-module",
        ModuleKind.HttpServiceModule => "http-service-module",
        _ => "server",
    };

    /// <summary>
    /// Модуль объекта метаданных 1С (<c>object-module</c>, <c>manager-module</c>,
    /// <c>http-service-module</c>): вид объекта и его имя берутся из
    /// <c>config-path</c> манифеста, а сам модуль ложится в раскладку выгрузки
    /// конфигурации.
    /// </summary>
    public static bool IsMetadataObjectModule(this ModuleKind kind)
        => kind is ModuleKind.ObjectModule or ModuleKind.ManagerModule
            or ModuleKind.HttpServiceModule;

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
        ModuleKind.ManagerModule => false,
        ModuleKind.HttpServiceModule => false,
        _ => true,
    };

    /// <summary>
    /// Проверка, разрешён ли контекст в этом типе модуля. Server/Client (legacy) —
    /// все разрешены. Общие модули — только свой единственный, модули объекта и
    /// менеджера — только Server (контекст формы в них отсутствует).
    /// </summary>
    public static bool IsContextAllowed(this ModuleKind kind, MethodContext ctx) => kind switch
    {
        ModuleKind.ServerCommon => ctx == MethodContext.Server,
        ModuleKind.ClientCommon => ctx == MethodContext.Client,
        ModuleKind.ObjectModule => ctx == MethodContext.Server,
        ModuleKind.ManagerModule => ctx == MethodContext.Server,
        ModuleKind.HttpServiceModule => ctx == MethodContext.Server,
        _ => true,
    };
}
