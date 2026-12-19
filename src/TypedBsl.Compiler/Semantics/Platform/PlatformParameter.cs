using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Platform;

/// <summary>
/// Параметр платформенного метода/функции из JSON.
/// <see cref="TypeName"/> — оригинальная строка из JSON (<c>"Строка"</c>,
/// <c>"СправочникСсылка.X | Неопределено"</c>) для hover/signature help.
/// <see cref="Type"/> — распарсенный <see cref="Semantics.Type"/> для checker.
/// </summary>
public sealed record PlatformParameter(
    string Name,
    string TypeName,
    Type Type,
    bool IsOptional,
    string? Default,
    bool IsVariadic);

/// <summary>
/// Хелперы над параметрами платформенных сигнатур (<c>platform-types.json</c>,
/// <c>platform-functions.json</c>, <c>platform-overrides.json</c>).
/// </summary>
public static class PlatformParameters
{
    /// <summary>
    /// Число хвостовых optional-параметров — для <see cref="FunctionType.OptionalCount"/>
    /// (как <c>CountOptionalParams</c> у пользовательских функций). Без него
    /// <c>CheckFunctionCallArgs</c> считает любой пропущенный аргумент
    /// (<c>ТЗ.Колонки.Добавить("Цена", , "Цена", 10)</c>) ошибкой «нет значения
    /// по умолчанию»: у платформенных сигнатур <c>OptionalCount</c> был 0.
    /// </summary>
    public static int CountTrailingOptional(IReadOnlyList<PlatformParameter> ps)
    {
        var count = 0;
        for (var i = ps.Count - 1; i >= 0; i--)
        {
            if (!ps[i].IsOptional) break;
            count++;
        }
        return count;
    }
}
