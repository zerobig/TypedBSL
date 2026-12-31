using TypedBsl.Cli;
using TypedBsl.Compiler.Compilation;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ArgumentParserTests
{
    [Fact]
    public void Space_Separated_Value_Works()
    {
        var r = ArgumentParser.Parse(new[] { "--module-type", "server-common", "f.tbsl" });
        Assert.Null(r.Error);
        Assert.Equal(ModuleKind.ServerCommon, r.ModuleKind);
        Assert.Equal("f.tbsl", r.SourcePath);
    }

    [Fact]
    public void Equals_Separated_Value_Works()
    {
        var r = ArgumentParser.Parse(new[] { "--module-type=server-common", "f.tbsl" });
        Assert.Null(r.Error);
        Assert.Equal(ModuleKind.ServerCommon, r.ModuleKind);
        Assert.Equal("f.tbsl", r.SourcePath);
    }

    [Fact]
    public void Equals_Form_For_Out_Works()
    {
        var r = ArgumentParser.Parse(new[] { "f.tbsl", "--out=out.bsl" });
        Assert.Null(r.Error);
        Assert.Equal("out.bsl", r.OutputPath);
    }

    [Fact]
    public void Multiple_Positional_Is_Error()
    {
        // ровно тот баг: `module-type=form` без `--` попадало в positional
        var r = ArgumentParser.Parse(new[] { "module-type=form", "f.tbsl" });
        Assert.NotNull(r.Error);
        Assert.Contains("Несколько позиционных", r.Error);
    }

    [Fact]
    public void Positional_With_Equals_Gives_Hint()
    {
        var r = ArgumentParser.Parse(new[] { "module-type=form" });
        Assert.Null(r.Error);
        Assert.Equal("module-type=form", r.SourcePath);
        Assert.Contains(r.Warnings, w => w.Contains("Возможно, вы имели в виду флаг"));
    }

    [Fact]
    public void No_Directives_Parsed()
    {
        var r = ArgumentParser.Parse(new[] { "--no-directives", "f.tbsl" });
        Assert.Null(r.Error);
        Assert.True(r.NoDirectives);
    }

    [Fact]
    public void No_SourceMap_Parsed()
    {
        // P5-2: карта строк пишется по умолчанию, флаг её выключает.
        var r = ArgumentParser.Parse(new[] { "--no-sourcemap", "f.tbsl" });
        Assert.Null(r.Error);
        Assert.True(r.NoSourceMap);

        var byDefault = ArgumentParser.Parse(new[] { "f.tbsl" });
        Assert.False(byDefault.NoSourceMap);
    }

    [Fact]
    public void Timings_Flag_Parsed()
    {
        // P3-19: замеры по этапам.
        var r = ArgumentParser.Parse(new[] { "--timings", "f.tbsl" });
        Assert.Null(r.Error);
        Assert.True(r.ShowTimings);
        Assert.Equal("f.tbsl", r.SourcePath);
    }

    [Fact]
    public void Timings_Is_Off_ByDefault()
    {
        var r = ArgumentParser.Parse(new[] { "f.tbsl" });
        Assert.Null(r.Error);
        Assert.False(r.ShowTimings);
    }

    [Fact]
    public void Version_Flag()
    {
        var r = ArgumentParser.Parse(new[] { "--version" });
        Assert.True(r.ShowVersion);
    }

    [Fact]
    public void Unknown_Flag_Is_Error()
    {
        var r = ArgumentParser.Parse(new[] { "--unknown" });
        Assert.NotNull(r.Error);
        Assert.Contains("Неизвестный флаг", r.Error);
    }

    [Fact]
    public void Init_Flag_Parsed()
    {
        var r = ArgumentParser.Parse(new[] { "--init" });
        Assert.Null(r.Error);
        Assert.True(r.Init);
        Assert.Null(r.ProjectPath);
    }

    [Fact]
    public void Init_With_Project_Target()
    {
        var r = ArgumentParser.Parse(new[] { "--init", "--project", "src/typedbsl.json" });
        Assert.Null(r.Error);
        Assert.True(r.Init);
        Assert.Equal("src/typedbsl.json", r.ProjectPath);
    }

    [Fact]
    public void Init_Inline_Value_Warns_But_Parses()
    {
        var r = ArgumentParser.Parse(new[] { "--init=1" });
        Assert.Null(r.Error);
        Assert.True(r.Init);
        Assert.Contains(r.Warnings, w => w.Contains("--init"));
    }

    [Fact]
    public void Test_Subcommand_Is_Parsed()
    {
        var r = ArgumentParser.Parse(new[] { "test" });
        Assert.Null(r.Error);
        Assert.True(r.Test);
        Assert.Null(r.SourcePath);
        Assert.False(r.Keep);
    }

    [Fact]
    public void Test_Subcommand_Takes_Project_And_Keep()
    {
        var r = ArgumentParser.Parse(new[] { "test", "--project", "typedbsl.json", "--keep" });
        Assert.Null(r.Error);
        Assert.True(r.Test);
        Assert.True(r.Keep);
        Assert.Equal("typedbsl.json", r.ProjectPath);
    }

    [Fact]
    public void Test_Subcommand_Takes_Filter_And_Timeout()
    {
        var r = ArgumentParser.Parse(new[]
        {
            "test", "--filter", "Арифметика/Сложение", "--timeout", "15",
        });
        Assert.Null(r.Error);
        Assert.Equal("Арифметика/Сложение", r.TestFilter);
        Assert.Equal(15, r.TimeoutSeconds);
    }

    [Fact]
    public void Test_Timeout_Rejects_Non_Positive_Value()
    {
        var r = ArgumentParser.Parse(new[] { "test", "--timeout", "0" });
        Assert.NotNull(r.Error);
        Assert.Contains("--timeout", r.Error);
    }

    [Fact]
    public void Test_Subcommand_Is_Case_Insensitive()
    {
        var r = ArgumentParser.Parse(new[] { "TEST" });
        Assert.Null(r.Error);
        Assert.True(r.Test);
    }

    [Fact]
    public void File_Named_Test_Is_Source_Not_Subcommand()
    {
        // Подкоманда — только первый аргумент, ровно "test": файл test.tbsl
        // остаётся исходником, а `--test` не флаг вовсе.
        var r = ArgumentParser.Parse(new[] { "test.tbsl" });
        Assert.Null(r.Error);
        Assert.False(r.Test);
        Assert.Equal("test.tbsl", r.SourcePath);
    }

    [Fact]
    public void Test_Is_False_By_Default()
    {
        var r = ArgumentParser.Parse(new[] { "f.tbsl" });
        Assert.False(r.Test);
        Assert.False(r.Keep);
    }

    [Fact]
    public void Init_Is_False_By_Default()
    {
        var r = ArgumentParser.Parse(new[] { "f.tbsl" });
        Assert.False(r.Init);
    }
}
