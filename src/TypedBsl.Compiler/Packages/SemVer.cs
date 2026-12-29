using System.Globalization;

namespace TypedBsl.Compiler.Packages;

/// <summary>
/// Версия пакета по SemVer 2.0: <c>MAJOR.MINOR.PATCH[-PRE]</c>.
/// Build-метаданные (<c>1.0.0+build</c>) разбираются и отбрасываются: на
/// совместимость они не влияют (как в npm и Cargo).
///
/// Сравнение: major → minor → patch → pre-release; версия без pre-release
/// старше версии с pre-release при равных числах (<c>0.5.0 &gt; 0.5.0-beta.1</c>).
/// Идентификаторы pre-release сравниваются по точкам: числовые как числа,
/// остальные лексикографически (ordinal), числовой меньше нечислового.
/// </summary>
public readonly struct SemVer : IComparable<SemVer>, IEquatable<SemVer>
{
    public int Major { get; }
    public int Minor { get; }
    public int Patch { get; }

    /// <summary>Суффикс pre-release без ведущего дефиса (<c>beta.1</c>); <c>null</c> — стабильная версия.</summary>
    public string? PreRelease { get; }

    public SemVer(int major, int minor, int patch, string? preRelease = null)
    {
        if (major < 0 || minor < 0 || patch < 0)
            throw new ArgumentOutOfRangeException(nameof(major), "Номера версии не бывают отрицательными.");
        Major = major;
        Minor = minor;
        Patch = patch;
        PreRelease = string.IsNullOrWhiteSpace(preRelease) ? null : preRelease.Trim();
    }

    public bool IsPreRelease => PreRelease is not null;

    public static bool TryParse(string? text, out SemVer version)
    {
        version = default;
        if (string.IsNullOrWhiteSpace(text)) return false;

        var s = text.Trim();

        // Build-метаданные отбрасываем: `1.2.3+sha.abc` == `1.2.3`.
        var plus = s.IndexOf('+');
        if (plus >= 0) s = s[..plus];

        string? pre = null;
        var dash = s.IndexOf('-');
        if (dash >= 0)
        {
            pre = s[(dash + 1)..];
            s = s[..dash];
            if (pre.Length == 0) return false;
        }

        var parts = s.Split('.');
        if (parts.Length != 3) return false;

        if (!TryNumber(parts[0], out var major) ||
            !TryNumber(parts[1], out var minor) ||
            !TryNumber(parts[2], out var patch))
            return false;

        version = new SemVer(major, minor, patch, pre);
        return true;

        // NumberStyles.None: без знаков и пробелов (иначе « 1» и «+1» прошли бы).
        static bool TryNumber(string part, out int value)
            => int.TryParse(part, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }

    public static SemVer Parse(string text)
        => TryParse(text, out var version)
            ? version
            : throw new FormatException($"Некорректная версия пакета: '{text}' (ожидается MAJOR.MINOR.PATCH).");

    public int CompareTo(SemVer other)
    {
        var result = Major.CompareTo(other.Major);
        if (result != 0) return result;
        result = Minor.CompareTo(other.Minor);
        if (result != 0) return result;
        result = Patch.CompareTo(other.Patch);
        if (result != 0) return result;

        if (PreRelease is null && other.PreRelease is null) return 0;
        if (PreRelease is null) return 1;   // 0.5.0 > 0.5.0-beta
        if (other.PreRelease is null) return -1;
        return ComparePreRelease(PreRelease, other.PreRelease);
    }

    private static int ComparePreRelease(string left, string right)
    {
        var a = left.Split('.');
        var b = right.Split('.');
        var shared = Math.Min(a.Length, b.Length);
        for (var i = 0; i < shared; i++)
        {
            var result = CompareIdentifier(a[i], b[i]);
            if (result != 0) return result;
        }
        return a.Length.CompareTo(b.Length);
    }

    private static int CompareIdentifier(string left, string right)
    {
        var leftIsNumber = long.TryParse(left, NumberStyles.None, CultureInfo.InvariantCulture, out var leftNumber);
        var rightIsNumber = long.TryParse(right, NumberStyles.None, CultureInfo.InvariantCulture, out var rightNumber);

        if (leftIsNumber && rightIsNumber) return leftNumber.CompareTo(rightNumber);
        if (leftIsNumber) return -1;   // числовой идентификатор меньше нечислового
        if (rightIsNumber) return 1;
        return string.CompareOrdinal(left, right);
    }

    public bool Equals(SemVer other) => CompareTo(other) == 0;

    public override bool Equals(object? obj) => obj is SemVer other && Equals(other);

    public override int GetHashCode() => HashCode.Combine(Major, Minor, Patch, PreRelease);

    public static bool operator <(SemVer left, SemVer right) => left.CompareTo(right) < 0;
    public static bool operator >(SemVer left, SemVer right) => left.CompareTo(right) > 0;
    public static bool operator <=(SemVer left, SemVer right) => left.CompareTo(right) <= 0;
    public static bool operator >=(SemVer left, SemVer right) => left.CompareTo(right) >= 0;
    public static bool operator ==(SemVer left, SemVer right) => left.CompareTo(right) == 0;
    public static bool operator !=(SemVer left, SemVer right) => left.CompareTo(right) != 0;

    public override string ToString()
        => PreRelease is null
            ? $"{Major}.{Minor}.{Patch}"
            : $"{Major}.{Minor}.{Patch}-{PreRelease}";
}
