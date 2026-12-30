namespace TypedBsl.Compiler.Packages;

/// <summary>Вид диапазона версий в <c>dependencies</c>.</summary>
public enum VersionRangeKind
{
    /// <summary>Точная версия: <c>0.5.0</c>.</summary>
    Exact,

    /// <summary>Совместимая: <c>^0.5.0</c> — до следующего мажора; у <c>0.x</c> — до следующего минора (как в npm).</summary>
    Caret,

    /// <summary>Патч-обновления: <c>~0.5.0</c> — от <c>0.5.0</c> до <c>0.6.0</c>.</summary>
    Tilde,
}

/// <summary>
/// Диапазон версий из <c>dependencies</c> манифеста: точная (<c>0.5.0</c>),
/// совместимая (<c>^0.5.0</c>) или патч-обновления (<c>~0.5.0</c>).
/// Сложные диапазоны (<c>&gt;=</c>, <c>*</c>, пересечения) сознательно не
/// поддерживаются: предсказуемость важнее, а нужды в них у библиотеки
/// исходников нет (см. docs/design/packages.md, «вне объёма»).
/// </summary>
public readonly record struct VersionRange(VersionRangeKind Kind, SemVer Version)
{
    public static VersionRange Parse(string text)
        => TryParse(text, out var range)
            ? range
            : throw new FormatException(
                $"Некорректный диапазон версии: '{text}' (ожидается 0.5.0, ^0.5.0 или ~0.5.0)." +
                PathHint(text));

    /// <summary>
    /// Подсказка к ошибке разбора диапазона: если в спецификации написан путь
    /// (<c>path:../lib</c>, <c>../lib</c>), напоминаем, что локальная
    /// зависимость в манифесте — объект <c>{ "path": "…" }</c>, а флаг
    /// <c>--path</c> есть только у команды <c>add</c>.
    /// </summary>
    public static string PathHint(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        var looksLikePath = text.StartsWith("path:", StringComparison.OrdinalIgnoreCase)
            || text.Contains('/') || text.Contains('\\');
        return looksLikePath
            ? " Локальная зависимость задаётся объектом: { \"path\": \"…\" } " +
              "или командой typedbsl package add <имя> --path <каталог>."
            : "";
    }

    public static bool TryParse(string? text, out VersionRange range)
    {
        range = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var s = text.Trim();
        var kind = VersionRangeKind.Exact;
        if (s.StartsWith('^'))
        {
            kind = VersionRangeKind.Caret;
            s = s[1..];
        }
        else if (s.StartsWith('~'))
        {
            kind = VersionRangeKind.Tilde;
            s = s[1..];
        }

        if (!SemVer.TryParse(s, out var version)) return false;
        range = new VersionRange(kind, version);
        return true;
    }

    /// <summary>Верхняя граница диапазона, не включительно.</summary>
    public SemVer UpperBound => Kind switch
    {
        VersionRangeKind.Exact => Version,
        VersionRangeKind.Tilde => new SemVer(Version.Major, Version.Minor + 1, 0),
        // ^0.2.3 → < 0.3.0, ^0.0.3 → < 0.0.4: нулевой мажор в SemVer —
        // «всё может меняться», поэтому планка та же, что у ~.
        _ => Version.Major > 0
            ? new SemVer(Version.Major + 1, 0, 0)
            : Version.Minor > 0
                ? new SemVer(0, Version.Minor + 1, 0)
                : new SemVer(0, 0, Version.Patch + 1),
    };

    /// <summary>
    /// Подходит ли версия под диапазон. Pre-release версии диапазон не берёт,
    /// если сам диапазон не указывает pre-release с теми же числами: иначе
    /// <c>^0.5.0</c> подхватил бы <c>0.6.0-beta</c> — не то, чего ждёт автор.
    /// </summary>
    public bool IsMatch(SemVer version)
    {
        if (version.IsPreRelease && !SameNumbers(version, Version)) return false;
        if (version < Version) return false;

        return Kind == VersionRangeKind.Exact
            ? version == Version
            : version < UpperBound;
    }

    private static bool SameNumbers(SemVer left, SemVer right)
        => left.Major == right.Major && left.Minor == right.Minor && left.Patch == right.Patch;

    public override string ToString() => Kind switch
    {
        VersionRangeKind.Caret => "^" + Version,
        VersionRangeKind.Tilde => "~" + Version,
        _ => Version.ToString(),
    };
}
