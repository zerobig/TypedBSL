using TypedBsl.Compiler;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Extern;
using Xunit;

/// <summary>
/// bsldoc-типы в сгенерированном BSL: аннотации TypedBSL переезжают в
/// комментарий над экспортной функцией (<c>// Параметры:</c> /
/// <c>// Возвращаемое значение:</c>). Их читает программист обычного BSL, EDT и
/// BSL Language Server, и их же разбирает <c>--gen-extern</c>.
/// </summary>
public class BsldocTypesCodegenTests
{
    private static string Compile(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict, sourceText: source);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        return new BslCodeGenerator()
            .Generate(result.FinalModule, comments: result.Comments)
            .Code.Replace("\r\n", "\n");
    }

    [Fact]
    public void Exported_Function_Gets_Bsldoc_Types()
    {
        var code = Compile("""
        Функция Разбить(Текст: Строка): Массив<Строка> Экспорт
            Возврат [Текст];
        КонецФункции
        """);

        Assert.Contains("// Параметры:\n//   Текст - Строка", code);
        Assert.Contains("// Возвращаемое значение:\n//   Массив из Строка", code);
    }

    [Fact]
    public void NonExported_Function_No_Bsldoc_Types()
    {
        var code = Compile("""
        Функция Разбить(Текст: Строка): Массив<Строка>
            Возврат [Текст];
        КонецФункции
        """);

        Assert.DoesNotContain("// Параметры:", code);
        Assert.DoesNotContain("// Возвращаемое значение:", code);
    }

    [Fact]
    public void Untyped_Function_No_Bsldoc_Types()
    {
        var code = Compile("""
        Функция Тест(Значение) Экспорт
            Возврат Значение;
        КонецФункции
        """);

        Assert.DoesNotContain("// Параметры:", code);
        Assert.DoesNotContain("// Возвращаемое значение:", code);
    }

    [Fact]
    public void Procedure_Has_No_Return_Section()
    {
        var code = Compile("""
        Процедура Сделать(Значение: Число) Экспорт
        КонецПроцедуры
        """);

        Assert.Contains("// Параметры:\n//   Значение - Число", code);
        Assert.DoesNotContain("// Возвращаемое значение:", code);
    }

    [Fact]
    public void Author_Bsldoc_Sections_Are_Not_Duplicated()
    {
        var code = Compile("""
        // Складывает числа.
        // Параметры:
        //   А - Число - первое слагаемое
        //   Б - Число - второе слагаемое
        // Возвращаемое значение:
        //   Число - сумма
        Функция Сумма(А: Число, Б: Число): Число Экспорт
            Возврат А + Б;
        КонецФункции
        """);

        Assert.Contains("// Складывает числа.", code);
        // Секции автора остались как есть, сгенерированных дублей нет.
        Assert.Equal(1, code.Split("// Параметры:").Length - 1);
        Assert.Equal(1, code.Split("// Возвращаемое значение:").Length - 1);
    }

    [Fact]
    public void Generated_Bsldoc_Is_Read_Back_By_Extern_Generator()
    {
        // Круг TypedBSL → BSL (bsldoc-комментарий) → .d.tbsl: скомпилированную
        // библиотеку можно описать декларацией для TypedBSL-потребителя.
        var code = Compile("""
        Функция Разбить(Текст: Строка): Массив<Строка> Экспорт
            Возврат [Текст];
        КонецФункции
        """);

        var declaration = new ExternDeclarationGenerator().Generate(code, "М").Declaration;

        Assert.Contains("Функция Разбить(Текст: Строка): Массив<Строка> Экспорт", declaration);
    }
}
