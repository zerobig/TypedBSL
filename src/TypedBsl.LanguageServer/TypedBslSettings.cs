using Newtonsoft.Json.Linq;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Настройки сервера, приходящие от клиента: <c>initialize</c> →
/// <c>initializationOptions</c> (старт) и <c>workspace/didChangeConfiguration</c>
/// (живое изменение). Ожидаемый JSON — с секцией <c>typedbsl</c> или без неё:
/// <code>{ "inlayHints": { "variableTypes": false }, "strict": true }</code>
/// Неизвестные/отсутствующие поля не меняют текущие значения.
/// </summary>
public sealed class TypedBslSettings
{
    private volatile bool _inlayHintsVariableTypes;
    private volatile bool _strict = true;
    private volatile bool _lint = true;
    private volatile string? _oscriptPath;

    /// <summary>
    /// Inlay hint с выведенным типом неявной переменной (<c>X = 5</c> →
    /// <c>X: Число</c>). По умолчанию <c>false</c>: длинные generic-типы
    /// (<c>ТаблицаЗначений&lt;УправлениеКонтактнойИнформацией…&gt;</c>)
    /// дублируют код и перекрывают его — тип и так виден в hover.
    /// </summary>
    public bool InlayHintsVariableTypes
    {
        get => _inlayHintsVariableTypes;
        set => _inlayHintsVariableTypes = value;
    }

    /// <summary>
    /// Строгий режим проверок типов (<c>typedbsl.strict</c>): несовместимость
    /// типов — Error (красное подчёркивание), а не Warning. По умолчанию
    /// <c>true</c> — в редакторе автор пишет типизированный код, и ошибка типа
    /// должна быть ошибкой (как в C#/TypeScript). CLI остаётся мягким
    /// (предупреждение), пока не передан <c>--strict</c>.
    /// </summary>
    public bool Strict
    {
        get => _strict;
        set => _strict = value;
    }

    /// <summary>
    /// Lint-проверки корректности (<c>typedbsl.lint</c>, как <c>--lint</c> в CLI):
    /// правила 1–33. По умолчанию <c>true</c> — в редакторе линтер работает как
    /// ESLint: считается вторым заходом в фоне, чтобы не задерживать основные
    /// диагностики (синтаксис и типы).
    /// </summary>
    public bool Lint
    {
        get => _lint;
        set
        {
            if (_lint == value) return;
            _lint = value;
            LintChanged?.Invoke();
        }
    }

    /// <summary>
    /// Путь к <c>oscript</c> (<c>typedbsl.oscriptPath</c>) для прогона тестов из
    /// Test Explorer. <c>null</c> — искать в <c>PATH</c> (как <c>typedbsl test</c>).
    /// </summary>
    public string? OscriptPath
    {
        get => _oscriptPath;
        set => _oscriptPath = string.IsNullOrWhiteSpace(value) ? null : value;
    }

    /// <summary>
    /// Изменилось значение <see cref="Lint"/>: lint-кэш устарел, diagnostics
    /// нужно переопубликовать (подписан <c>DiagnosticsHandler</c>).
    /// </summary>
    public event Action? LintChanged;

    /// <summary>Применить настройки из <c>initializationOptions</c> (объект,
    /// пришедший из JSON-RPC, — обычно <see cref="JToken"/>).</summary>
    public void Apply(object? options)
    {
        switch (options)
        {
            case null:
                return;
            case JToken token:
                Apply(token);
                return;
            default:
                try
                {
                    Apply(JToken.FromObject(options));
                }
                catch (Exception)
                {
                    // Не JSON-объект — настройки не применяем (остаются значения по умолчанию).
                }
                return;
        }
    }

    /// <summary>Применить настройки из <c>workspace/didChangeConfiguration</c>.</summary>
    public void Apply(JToken? token)
    {
        if (token is not JObject obj) return;

        var section = obj["typedbsl"] as JObject ?? obj;
        var value = (section["inlayHints"] as JObject)?["variableTypes"];
        if (value is not null && value.Type == JTokenType.Boolean)
            _inlayHintsVariableTypes = value.Value<bool>();
        var strict = section["strict"];
        if (strict is not null && strict.Type == JTokenType.Boolean)
            _strict = strict.Value<bool>();
        var lint = section["lint"];
        if (lint is not null && lint.Type == JTokenType.Boolean)
            Lint = lint.Value<bool>();
        var oscriptPath = section["oscriptPath"];
        if (oscriptPath is not null && oscriptPath.Type == JTokenType.String)
            OscriptPath = oscriptPath.Value<string>();
    }
}
