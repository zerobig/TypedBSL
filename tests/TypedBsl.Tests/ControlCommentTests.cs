using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ControlCommentTests
{
    private static IReadOnlyList<Diagnostic> Run(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault().Run(
            module, isStrict: false, sourceText: source);
        return result.Diagnostics;
    }

    private static (ModuleAst, ModuleKind) RunAndInspect(string source, ModuleKind cliKind = ModuleKind.Server)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault().Run(
            module, isStrict: false, moduleKind: cliKind, sourceText: source);
        return (result.FinalModule, result.ModuleKind);
    }

    [Fact]
    public void ModuleType_Parsed()
    {
        var (_, kind) = RunAndInspect("""
        // typedbsl --module-type=client-common

        Функция Тест() КонецФункции
        """);
        Assert.Equal(ModuleKind.ClientCommon, kind);
    }

    [Fact]
    public void ModuleName_Parsed_Into_Ast()
    {
        var (m, _) = RunAndInspect("""
        // typedbsl --module-name=Коллекции

        Функция Тест() КонецФункции
        """);
        Assert.Equal("Коллекции", m.ModuleName);
    }

    [Fact]
    public void ControlComment_Overrides_Client()
    {
        var (_, kind) = RunAndInspect("""
        // typedbsl --module-type=server-common

        Функция Тест() КонецФункции
        """, cliKind: ModuleKind.Client);
        Assert.Equal(ModuleKind.ServerCommon, kind);
    }

    [Fact]
    public void Comment_After_Code_Is_Warning()
    {
        var diags = Run("""
        Функция Тест() КонецФункции

        // typedbsl --module-type=server-common
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("после первого элемента кода"));
    }

    [Fact]
    public void Unknown_Key_Is_Warning()
    {
        var diags = Run("""
        // typedbsl --unknown-key=value

        Функция Тест() КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("Неизвестный ключ управляющего комментария"));
    }

    [Fact]
    public void Duplicate_ModuleType_Is_Warning()
    {
        var diags = Run("""
        // typedbsl --module-type=server-common
        // typedbsl --module-type=client-common

        Функция Тест() КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("Повторный --module-type"));
    }

    [Fact]
    public void Multiple_Tokens_On_One_Line()
    {
        var (m, kind) = RunAndInspect("""
        // typedbsl --module-type=server-common --module-name=Коллекции

        Функция Тест() КонецФункции
        """);
        Assert.Equal(ModuleKind.ServerCommon, kind);
        Assert.Equal("Коллекции", m.ModuleName);
    }
}
