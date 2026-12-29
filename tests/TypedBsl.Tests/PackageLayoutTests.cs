using TypedBsl.Compiler.Packages;
using Xunit;

/// <summary>
/// Раскладка пакетов в проекте-потребителе: <c>.typedbsl/packages/&lt;имя&gt;/&lt;версия&gt;</c> —
/// кэш пакетов. Путь внутри него — не отдельный проект: свой <c>typedbsl.json</c>
/// у распакованного пакета проектом (ни вложенным, ни проектом окна LSP) не
/// делает его (PKG-6).
/// </summary>
public class PackageLayoutTests
{
    [Theory]
    [InlineData(@"C:\work\app\.typedbsl\packages\zod-1c\0.5.0\src\Zod.tbsl")]
    [InlineData(@"C:\work\app\.typedbsl\packages\zod-1c\0.5.0")]
    [InlineData("c:/work/app/.typedbsl/packages/zod-1c/0.5.0/typedbsl.json")]
    [InlineData(@"C:\work\app\.TYPEDBSL\packages\zod-1c\0.5.0")]
    public void IsInsideCache_True_For_Package_Cache_Paths(string path)
        => Assert.True(PackageLayout.IsInsideCache(path));

    [Theory]
    [InlineData(@"C:\work\app\src\Zod.tbsl")]
    [InlineData(@"C:\work\typedbsl-it\src\Zod.tbsl")]
    [InlineData(@"C:\work\app\.typedbsl.json")]
    [InlineData(null)]
    [InlineData("")]
    public void IsInsideCache_False_For_Regular_Paths(string? path)
        => Assert.False(PackageLayout.IsInsideCache(path));
}
