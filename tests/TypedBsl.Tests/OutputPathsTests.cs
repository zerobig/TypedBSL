using TypedBsl.Cli;
using Xunit;

/// <summary>
/// P4-29: путь записи модуля в <c>--out-dir</c>. Относительный путь приходит из
/// проекта, и всё, что выводит за пределы каталога вывода (<c>..</c>, абсолютный
/// путь), разворачивается в имя файла в корне вывода.
/// </summary>
public class OutputPathsTests
{
    private static readonly string Out =
        Path.Combine(Path.GetTempPath(), "typedbsl-outdir-tests");

    [Fact]
    public void Nested_Relative_Path_Stays_Inside_Output()
    {
        var path = OutputPaths.Resolve(
            Out, "DataProcessors/Зод/Ext/ObjectModule.bsl");
        Assert.Equal(
            Path.Combine(Path.GetFullPath(Out), "DataProcessors", "Зод", "Ext", "ObjectModule.bsl"),
            path);
    }

    [Fact]
    public void Simple_Relative_Path_Stays_Inside_Output()
    {
        Assert.Equal(Path.Combine(Path.GetFullPath(Out), "Модуль.bsl"),
            OutputPaths.Resolve(Out, "Модуль.bsl"));
    }

    [Fact]
    public void Path_Escaping_Output_Is_Folded_To_File_Name()
    {
        // `../src/Модуль.bsl` — путь из манифеста, указывающий за каталог проекта:
        // файл лёг бы в дерево исходников, а не в вывод.
        var path = OutputPaths.Resolve(Out, "../src/Модуль.bsl");
        Assert.Equal(Path.Combine(Path.GetFullPath(Out), "Модуль.bsl"), path);
        Assert.StartsWith(Path.GetFullPath(Out) + Path.DirectorySeparatorChar, path);
    }

    [Fact]
    public void Absolute_Relative_Path_Is_Folded_To_File_Name()
    {
        // Абсолютный путь в RelativePath тоже не выводит файл из --out-dir.
        var absolute = Path.Combine(Path.GetTempPath(), "elsewhere", "Модуль.bsl");
        var path = OutputPaths.Resolve(Out, absolute);
        Assert.Equal(Path.Combine(Path.GetFullPath(Out), "Модуль.bsl"), path);
    }

    [Fact]
    public void Output_Dir_Itself_Is_Normalized()
    {
        // `--out-dir` с `..`/относительным путём: кандидат всё равно внутри него.
        var path = OutputPaths.Resolve(Path.Combine(Out, "sub", "..", "out"), "A.bsl");
        Assert.Equal(Path.Combine(Path.GetFullPath(Out), "out", "A.bsl"), path);
    }
}
