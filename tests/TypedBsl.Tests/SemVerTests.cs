using TypedBsl.Compiler.Packages;
using Xunit;

/// <summary>
/// Версии пакетов: разбор SemVer, сравнение (включая pre-release) и диапазоны
/// из <c>dependencies</c> — точная версия, <c>^</c> и <c>~</c>.
/// </summary>
public class SemVerTests
{
    [Theory]
    [InlineData("0.5.0", 0, 5, 0, null)]
    [InlineData("1.2.3", 1, 2, 3, null)]
    [InlineData("12.34.56", 12, 34, 56, null)]
    [InlineData("1.2.3-beta", 1, 2, 3, "beta")]
    [InlineData(" 1.2.3-beta.1 ", 1, 2, 3, "beta.1")]
    [InlineData("1.2.3+build.7", 1, 2, 3, null)]
    [InlineData("1.2.3-rc.1+sha.abc", 1, 2, 3, "rc.1")]
    public void Parses_Version(string text, int major, int minor, int patch, string? pre)
    {
        Assert.True(SemVer.TryParse(text, out var version));

        Assert.Equal(major, version.Major);
        Assert.Equal(minor, version.Minor);
        Assert.Equal(patch, version.Patch);
        Assert.Equal(pre, version.PreRelease);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("1")]
    [InlineData("1.2")]
    [InlineData("1.2.3.4")]
    [InlineData("v1.2.3")]
    [InlineData("1.2.x")]
    [InlineData("1.2.3-")]
    [InlineData("-1.2.3")]
    [InlineData("1.2.-3")]
    public void Rejects_Bad_Version(string? text) => Assert.False(SemVer.TryParse(text, out _));

    [Theory]
    [InlineData("0.5.0", "0.5.0", 0)]
    [InlineData("0.5.0", "0.6.0", -1)]
    [InlineData("1.0.0", "0.9.9", 1)]
    [InlineData("0.5.0", "0.5.0-beta", 1)]
    [InlineData("0.5.0-beta", "0.5.0-alpha", 1)]
    [InlineData("0.5.0-beta.2", "0.5.0-beta.10", -1)]
    [InlineData("0.5.0-beta", "0.5.0-beta.1", -1)]
    [InlineData("0.5.0-1", "0.5.0-alpha", -1)]
    [InlineData("0.5.0-alpha.1", "0.5.0-alpha.beta", -1)]
    public void Compares_Versions(string left, string right, int expected)
        => Assert.Equal(expected, Math.Sign(SemVer.Parse(left).CompareTo(SemVer.Parse(right))));

    [Fact]
    public void Sorts_Versions_Ascending()
    {
        var sorted = new[] { "1.0.0", "0.5.0", "0.5.0-beta", "0.10.0", "0.2.0" }
            .Select(SemVer.Parse)
            .OrderBy(v => v)
            .Select(v => v.ToString())
            .ToArray();

        Assert.Equal(new[] { "0.2.0", "0.5.0-beta", "0.5.0", "0.10.0", "1.0.0" }, sorted);
    }

    [Theory]
    [InlineData("^0.5.0", "0.5.0", true)]
    [InlineData("^0.5.0", "0.5.9", true)]
    [InlineData("^0.5.0", "0.6.0", false)]      // нулевой мажор: ^ — до следующего минора
    [InlineData("^0.5.0", "0.4.9", false)]
    [InlineData("^1.2.3", "1.9.0", true)]
    [InlineData("^1.2.3", "2.0.0", false)]
    [InlineData("^1.2.3", "1.2.2", false)]
    [InlineData("^0.0.3", "0.0.3", true)]
    [InlineData("^0.0.3", "0.0.4", false)]
    [InlineData("~0.5.0", "0.5.9", true)]
    [InlineData("~0.5.0", "0.6.0", false)]
    [InlineData("~1.2.3", "1.2.9", true)]
    [InlineData("~1.2.3", "1.3.0", false)]
    [InlineData("0.5.0", "0.5.0", true)]
    [InlineData("0.5.0", "0.5.1", false)]
    [InlineData("^0.5.0", "0.6.0-beta", false)]      // pre-release диапазон не берёт
    [InlineData("^0.5.0", "0.5.0-beta", false)]      // pre-release младше базы
    [InlineData("^0.5.0-beta", "0.5.0-beta.1", true)] // явный pre-release в диапазоне
    [InlineData("^0.5.0-beta", "0.5.0", true)]
    public void Range_Matches_Version(string range, string version, bool expected)
        => Assert.Equal(expected, VersionRange.Parse(range).IsMatch(SemVer.Parse(version)));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("*")]
    [InlineData(">=1.0.0")]
    [InlineData("^")]
    [InlineData("^1.2")]
    [InlineData("1.2.3 || 2.0.0")]
    [InlineData("latest")]
    public void Rejects_Bad_Range(string? text) => Assert.False(VersionRange.TryParse(text, out _));

    [Theory]
    [InlineData("path:../lib")]
    [InlineData("path:lib/zod-1c")]
    [InlineData("../lib")]
    [InlineData("lib\\zod-1c")]
    public void Path_Like_Range_Error_Hints_Object_Form(string text)
    {
        var error = Assert.Throws<FormatException>(() => VersionRange.Parse(text));

        Assert.Contains("Некорректный диапазон версии", error.Message);
        Assert.Contains("{ \"path\": \"…\" }", error.Message);
        Assert.Contains("--path", error.Message);
    }

    [Theory]
    [InlineData("latest")]
    [InlineData("~oops")]
    [InlineData(">=1.0.0")]
    public void Non_Path_Range_Error_Has_No_Path_Hint(string text)
    {
        var error = Assert.Throws<FormatException>(() => VersionRange.Parse(text));

        Assert.DoesNotContain("--path", error.Message);
    }

    [Fact]
    public void Range_ToString_Roundtrips()
    {
        foreach (var text in new[] { "0.5.0", "^0.5.0", "~0.5.0", "^0.5.0-beta.1" })
            Assert.Equal(text, VersionRange.Parse(text).ToString());

        Assert.Equal("0.5.0-beta.1", SemVer.Parse("0.5.0-beta.1").ToString());
    }
}
