namespace TypedBsl.Compiler.Semantics.Platform;

/// <summary>
/// Сведения о платформенной сигнатуре для проверки аргументов вызова
/// (<c>SemanticAnalyzer.CheckFunctionCallArgs</c>): имена и необязательность
/// параметров плюс готовая строка сигнатуры из справки 1С.
///
/// Нужны два правила (T-7, T-11):
/// <list type="bullet">
/// <item>подсказка с сигнатурой в ошибке типа аргумента — «Аргумент 3: ожидается
/// 'НаправлениеПоиска', получено 'Число'. Сигнатура: СтрНайти(…, НачальнаяПозиция:
/// Число = Неопределено, …): Число» — иначе не видно, что начальная позиция это
/// 4-й параметр;</item>
/// <item><c>Неопределено</c> в необязательном параметре платформы — норма
/// (в 1С так передают «не задано»: <c>ЗаписьЖурналаРегистрации(…, Неопределено, …)</c>).</item>
/// </list>
/// </summary>
public sealed record PlatformCallInfo(IReadOnlyList<PlatformParameter> Params, string Signature)
{
    /// <summary>Сигнатура платформенной функции (<c>СтрНайти(...)</c>).</summary>
    public static PlatformCallInfo From(PlatformFunction fn) => new(fn.Params, fn.Signature);

    /// <summary>Сигнатура метода платформенного типа (<c>Массив.Добавить(...)</c>).</summary>
    public static PlatformCallInfo From(PlatformMethod method) => new(method.Params, method.Signature);

    /// <summary>Сигнатура конструктора платформенного типа (<c>Новый ОписаниеТипов(...)</c>).</summary>
    public static PlatformCallInfo From(PlatformConstructor ctor) => new(ctor.Params, ctor.Signature);
}
