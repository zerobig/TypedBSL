using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler;

/// <summary>
/// Единый источник имён, которые компилятор генерирует в выходном BSL-коде.
///
/// Раньше эти строковые литералы были размазаны по кодогенератору, lowering-проходам
/// и семантике; смена префикса требовала синхронной правки десятка файлов и легко
/// приводила к рассинхрону (например, runtime-диспетчер искал лямбды по одному
/// префиксу, а materializer генерировал их по другому). Теперь «магические» имена
/// живут здесь, а остальной код ссылается на константы и фабричные методы.
///
/// Префикс <c>__typedbsl_</c> — reserved-пространство компилятора: имена BSL не
/// могут начинаться с двух подчёркиваний, поэтому коллизия с пользовательским
/// кодом исключена.
/// </summary>
public static class GeneratedNames
{
    /// <summary>Общий префикс всех генерируемых имён компилятора.</summary>
    public const string Prefix = "__typedbsl_";

    // ── runtime-модули-диспетчеры ──────────────────────────────────────────

    /// <summary>Префикс имён runtime-модулей: <c>__typedbsl_runtime_server</c> и т.д.</summary>
    public const string RuntimeModulePrefix = "__typedbsl_runtime_";

    /// <summary>Имя серверного runtime-модуля-диспетчера (базовое, без суффикса проекта).</summary>
    public const string ServerRuntimeModuleName = "__typedbsl_runtime_server";

    /// <summary>Имя клиентского runtime-модуля-диспетчера (базовое, без суффикса проекта).</summary>
    public const string ClientRuntimeModuleName = "__typedbsl_runtime_client";

    /// <summary>
    /// Серверный runtime-модуль проекта: <c>__typedbsl_runtime_server_&lt;суффикс&gt;</c>
    /// (<paramref name="projectSuffix"/> — см. <see cref="ProjectSuffix"/>).
    /// Без суффикса — базовое имя.
    ///
    /// Суффикс нужен для слияния: проекты, скомпилированные отдельно (библиотека
    /// и её потребитель), попадают в одну конфигурацию 1С, где имя общего модуля
    /// одно на всех. С суффиксом у каждого проекта свой диспетчер, и файлы не
    /// перезаписывают друг друга. Лямбда из чужого проекта адресату не видна —
    /// это осознанная граница (см. правило <c>bsl-api-function-value</c>).
    /// </summary>
    public static string ServerRuntimeModule(string? projectSuffix)
        => WithSuffix(ServerRuntimeModuleName, projectSuffix);

    /// <summary>Клиентский runtime-модуль проекта (<c>__typedbsl_runtime_client_&lt;суффикс&gt;</c>).</summary>
    public static string ClientRuntimeModule(string? projectSuffix)
        => WithSuffix(ClientRuntimeModuleName, projectSuffix);

    private static string WithSuffix(string baseName, string? projectSuffix)
        => string.IsNullOrEmpty(projectSuffix) ? baseName : $"{baseName}_{projectSuffix}";

    /// <summary>
    /// Суффикс проекта для имён runtime-модулей: имя проекта (поле <c>name</c>
    /// манифеста, а без него — имя каталога проекта) приводится к виду
    /// идентификатора 1С. Буквы и цифры (включая кириллицу) и <c>_</c>
    /// сохраняются, остальные символы схлопываются в одно <c>_</c>, по краям
    /// подчёркивания срезаются. Пустая строка — пригодных символов нет.
    /// </summary>
    public static string ProjectSuffix(string? projectName)
    {
        if (string.IsNullOrWhiteSpace(projectName)) return "";
        var sb = new System.Text.StringBuilder(projectName.Length);
        foreach (var ch in projectName.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                sb.Append(ch);
            }
            else if (sb.Length > 0 && sb[^1] != '_')
            {
                sb.Append('_');
            }
        }
        while (sb.Length > 0 && sb[^1] == '_') sb.Length--;
        return sb.ToString();
    }

    // ── диспетчер лямбд ────────────────────────────────────────────────────

    /// <summary>
    /// Базовое имя функции-диспетчера лямбд (без номера арности и контекстного
    /// суффикса). Префикс: по нему узнаются все диспетчеры
    /// (<see cref="InvokeName"/>).
    /// </summary>
    public const string Invoke = "__typedbsl_invoke";

    /// <summary>
    /// Имя диспетчера лямбд для вызова с <paramref name="argCount"/> аргументами:
    /// <c>__typedbsl_invoke_1</c>, <c>__typedbsl_invoke_7</c>, … Диспетчер
    /// специализирован по арности — слотов ровно столько, сколько аргументов у
    /// вызова, поэтому потолка в 5 параметров нет.
    /// </summary>
    public static string InvokeName(int argCount) => $"{Invoke}_{argCount}";

    /// <summary>
    /// Разбирает арность из имени диспетчера: <c>__typedbsl_invoke_3</c> →
    /// 3, <c>__typedbsl_invoke_3_client</c> → 3. <c>false</c> — это не
    /// диспетчер (или имя без номера арности).
    /// </summary>
    public static bool TryParseInvokeArity(string name, out int argCount)
    {
        argCount = 0;
        if (!name.StartsWith(Invoke + "_", StringComparison.OrdinalIgnoreCase))
            return false;
        var rest = name.AsSpan(Invoke.Length + 1);
        var digits = 0;
        while (digits < rest.Length && char.IsAsciiDigit(rest[digits])) digits++;
        if (digits == 0) return false;
        if (digits < rest.Length && rest[digits] != '_') return false;
        return int.TryParse(rest[..digits], out argCount);
    }

    // ── лямбды ─────────────────────────────────────────────────────────────

    public const string LambdaPrefix = "__typedbsl_lambda_";
    public const string MakeLambdaPrefix = "__typedbsl_make_lambda_";

    /// <summary>
    /// Метка модуля в именах лямбд runtime-режима: <c>Модуль__</c> (без общего
    /// префикса — его добавляют <see cref="LambdaName"/> и
    /// <see cref="MakeLambdaName"/>). <c>null</c> (у модуля нет имени) даёт
    /// «<c>__</c>» — как и прежняя конкатенация.
    /// </summary>
    public static string LambdaModuleTag(string? moduleName)
        => $"{moduleName}__";

    /// <summary>
    /// Имя body-функции лямбды: <c>__typedbsl_lambda_7</c> (локальный режим,
    /// пустая метка) или <c>__typedbsl_lambda_Модуль__7</c> (runtime-режим,
    /// метка из <see cref="LambdaModuleTag"/>).
    /// </summary>
    public static string LambdaName(int id, string moduleTag = "")
        => $"{LambdaPrefix}{moduleTag}{id}";

    /// <summary>Имя фабрики значения-функции (<c>__typedbsl_make_lambda_…</c>), парная к <see cref="LambdaName"/>.</summary>
    public static string MakeLambdaName(int id, string moduleTag = "")
        => $"{MakeLambdaPrefix}{moduleTag}{id}";

    // ── records ────────────────────────────────────────────────────────────

    public const string RecordPrefix = "__typedbsl_record_";

    /// <summary>Ключ структуры record'а, хранящий qualified-имя типа.</summary>
    public const string TypeMarker = "__typedbsl_type";

    // ── специализации дефункционализатора ──────────────────────────────────

    public const string SpecPrefix = "__typedbsl_spec_";

    // ── inline-коллекции ───────────────────────────────────────────────────

    public const string ArrayPrefix = "__typedbsl_array_";
    public const string Append = "__typedbsl_append";
    public const string StructSet = "__typedbsl_struct_set";

    // ── helpers ЭтоТипЗнч / ИмяТипа ────────────────────────────────────────

    public const string EtoTipZnch = "__typedbsl_eto_tip_znch";
    public const string ImyaTipa = "__typedbsl_imya_tipa";

    /// <summary><c>__typedbsl_eto_tip_znch</c> (+ контекстный суффикс).</summary>
    public static string EtoTipZnchName(string contextSuffix = "")
        => WithContextSuffix(EtoTipZnch, contextSuffix);

    /// <summary><c>__typedbsl_imya_tipa</c> (+ контекстный суффикс).</summary>
    public static string ImyaTipaName(string contextSuffix = "")
        => WithContextSuffix(ImyaTipa, contextSuffix);

    // ── ABI лямбд (контракт между materializer'ом и runtime-диспетчером) ──

    /// <summary>Префикс параметров-захватов: <c>__cap_0</c>, ...</summary>
    public const string CaptureParamPrefix = "__cap_";

    /// <summary>Префикс параметров-аргументов: <c>__a_0</c>, ...</summary>
    public const string ArgParamPrefix = "__a_";

    /// <summary>Имя локальной переменной лямбды в диспетчере.</summary>
    public const string LambdaVariable = "__lambda";

    // ── поля структуры-значения функции (её собирает LambdaMaterializer) ──

    /// <summary>Поле «модуль-владелец лямбды» (<c>Module</c>).</summary>
    public const string LambdaModuleField = "Module";

    /// <summary>Поле «имя body-функции лямбды» (<c>Name</c>).</summary>
    public const string LambdaNameField = "Name";

    /// <summary>
    /// Поле «runtime-модуль-диспетчер проекта, создавшего значение»
    /// (<c>Dispatcher</c> — <see cref="ServerRuntimeModule"/>/<see cref="ClientRuntimeModule"/>
    /// без суффикса, с суффиксом проекта). Нужно для кросс-проектного вызова:
    /// диспетчер чужого проекта по нему находит, кому передать вызов.
    /// В single-file / модулях форм (локальный диспетчер) поля нет.
    /// </summary>
    public const string LambdaDispatcherField = "Dispatcher";

    /// <summary>Поле-захват: <c>Cap0</c>, <c>Cap1</c>, ...</summary>
    public static string LambdaCaptureField(int index) => $"Cap{index}";

    // ── фабрики составных имён ─────────────────────────────────────────────

    /// <summary>
    /// Контекстный вариант имени helper'а: <c>__typedbsl_record_Point</c> +
    /// <c>_client</c> → <c>__typedbsl_record_Point_client</c>. Суффикс даёт
    /// <see cref="Ast.MethodContextExtensions.Suffix"/>; пустой суффикс —
    /// серверный вариант, имя не меняется. Собирать «константа + суффикс»
    /// руками в кодогенераторе/lowering'е не нужно — только через эту фабрику
    /// (или через <see cref="RecordHelperName"/> и подобные ей).
    /// </summary>
    public static string WithContextSuffix(string helperName, string contextSuffix)
        => helperName + contextSuffix;

    /// <summary><c>__typedbsl_map_0</c>, <c>__typedbsl_filter_1</c>, ...</summary>
    public static string HoFHelperName(string intrinsicKind, int counter)
        => $"{Prefix}{intrinsicKind}_{counter}";

    /// <summary><c>__typedbsl_map_rt_0</c>, ...</summary>
    public static string RuntimeHoFHelperName(string intrinsicKind, int counter)
        => $"{Prefix}{intrinsicKind}_rt_{counter}";

    /// <summary><c>__typedbsl_record_Point</c> (+ контекстный суффикс).</summary>
    public static string RecordHelperName(string recordName, string contextSuffix)
        => WithContextSuffix($"{RecordPrefix}{recordName}", contextSuffix);

    /// <summary>
    /// <c>__typedbsl_record_Point_Sum</c> — helper метода record'а.
    /// <paramref name="contextSuffix"/> — контекстный вариант
    /// (<c>_client</c>), как у helper'ов конструктора
    /// (<see cref="RecordHelperName"/>).
    /// </summary>
    public static string RecordMethodHelperName(
        string recordName, string methodName, string contextSuffix = "")
        => WithContextSuffix($"{RecordPrefix}{recordName}_{methodName}", contextSuffix);

    /// <summary>Префикс body-функций лямбд одного модуля в runtime-режиме.</summary>
    public static string LambdaModulePrefix(string moduleName)
        => $"{LambdaPrefix}{LambdaModuleTag(moduleName)}";

    /// <summary>
    /// Временная переменная для <c>А ?? Б</c> (P3-21): <c>__typedbsl_coalesce_0</c> —
    /// в неё один раз вычисляется левая часть, если она не «простая».
    /// </summary>
    public static string CoalesceTemp(int counter)
        => $"{Prefix}coalesce_{counter}";

    /// <summary>
    /// Временная переменная для опциональной цепочки <c>Х?.Член</c> (P3-21):
    /// <c>__typedbsl_safe_0</c> — в неё один раз вычисляется левая часть.
    /// </summary>
    public static string SafeAccessTemp(int counter)
        => $"{Prefix}safe_{counter}";
}
