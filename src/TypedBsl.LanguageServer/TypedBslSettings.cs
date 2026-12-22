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
    }
}
