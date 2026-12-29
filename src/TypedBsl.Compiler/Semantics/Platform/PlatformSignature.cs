using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics.Platform;

/// <summary>
/// Вариант платформенной сигнатуры из справки 1С (<c>signatures</c> в
/// <c>platform-types.json</c> / <c>platform-functions.json</c>, P2-7h): у части
/// методов и функций справка даёт несколько подписей с разным числом и типами
/// параметров — <c>Дата(Значение: Строка)</c> и
/// <c>Дата(Год: Число, Месяц: Число, День: Число, …)</c>.
/// <see cref="Name"/> — название варианта из справки («По строке», «По
/// составляющим»); в подсказках не показывается, нужен только для отладки.
/// </summary>
public sealed record PlatformSignature(
    string? Name,
    IReadOnlyList<PlatformParameter> Params,
    string Signature);

/// <summary>
/// Подбор варианта перегруженной платформенной сигнатуры по фактическим типам
/// аргументов (P2-7h).
///
/// Политика та же, что у конструкторов (<c>CheckConstructorArgs</c>),
/// поэтому правила совместимости здесь не свои: вариант принимается, если
/// аргументы укладываются в его параметры (обязательные получены, лишних нет,
/// типы совместимы), — берётся первый такой. Если не подошёл ни один, берётся
/// ближайший по совпавшему ведущему префиксу аргументов, а при равенстве —
/// более длинный вариант (в нём ошибка окажется на своём месте: `Дата(2024,
/// "январь")` покажет «Месяц: Число», а не «Значение: Строка»).
/// </summary>
public static class PlatformOverloads
{
    /// <summary>Вариант, подходящий под аргументы (или ближайший к ним).</summary>
    public static PlatformSignature Pick(
        IReadOnlyList<PlatformSignature> signatures, IReadOnlyList<Type?> argTypes)
    {
        foreach (var sig in signatures)
            if (Accepts(sig, argTypes)) return sig;
        return BestCandidate(signatures, argTypes);
    }

    /// <summary>
    /// Принимает ли вариант эти аргументы: число аргументов в границах
    /// (обязательные переданы, лишних нет), типы совместимы. Необязательные
    /// параметры считаются по соглашению 1С хвостовыми; последний параметр с
    /// <c>variadic</c> принимает любое число аргументов.
    /// </summary>
    public static bool Accepts(PlatformSignature sig, IReadOnlyList<Type?> argTypes)
    {
        var ps = sig.Params;
        var variadic = ps.Count > 0 && ps[^1].IsVariadic;
        var required = ps.Count(p => !p.IsOptional && !p.IsVariadic);
        if (argTypes.Count < required) return false;

        for (var i = 0; i < argTypes.Count; i++)
        {
            var actual = argTypes[i];
            if (i >= ps.Count)
            {
                // Лишний аргумент: допустим только у variadic-варианта.
                if (!variadic || actual is null) return false;
                if (!Compatible(ps[^1], actual)) return false;
                continue;
            }
            if (actual is null)
            {
                // Пропущенный аргумент (`Ф(а, , в)`): только необязательный параметр.
                if (!ps[i].IsOptional) return false;
                continue;
            }
            if (!Compatible(ps[i], actual)) return false;
        }
        return true;
    }

    /// <summary>
    /// Ближайший вариант, когда ни один не подошёл: максимум совпавших ведущих
    /// аргументов, при равенстве — вариант с большим числом параметров.
    /// </summary>
    private static PlatformSignature BestCandidate(
        IReadOnlyList<PlatformSignature> signatures, IReadOnlyList<Type?> argTypes)
    {
        var best = signatures[0];
        var bestPrefix = -1;
        foreach (var sig in signatures)
        {
            var ps = sig.Params;
            var prefix = 0;
            for (var i = 0; i < argTypes.Count && i < ps.Count; i++)
            {
                var actual = argTypes[i];
                if (actual is not null && !Compatible(ps[i], actual)) break;
                prefix++;
            }

            if (prefix > bestPrefix
                || (prefix == bestPrefix && ps.Count > best.Params.Count))
            {
                best = sig;
                bestPrefix = prefix;
            }
        }
        return best;
    }

    /// <summary>
    /// Совместим ли аргумент с параметром: T-11 — «Неопределено» в необязательном
    /// параметре платформы допустимо; остальное — обычное правило <see cref="TypeCompat"/>.
    /// </summary>
    private static bool Compatible(PlatformParameter parameter, Type actual)
        => actual == Type.Undefined && parameter.IsOptional
            || TypeCompat.IsCompatible(parameter.Type, actual);
}
