using TypedBsl.Compiler;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using Xunit;

/// <summary>
/// P3-17: блочные (многострочные) комментарии <c>/* … */</c>. В BSL блочных
/// комментариев нет, поэтому компилятор разворачивает блок в <c>//</c>-строки:
/// одна строка блока — одна строка <c>//</c> (ведущие <c>*</c> снимаются).
/// </summary>
public class BlockCommentTests
{
    private static string Compile(string source, bool strict = false)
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

    private static IReadOnlyList<ParseError> ParseErrors(string source)
        => new BslParserService().Parse(source).Errors;

    [Fact]
    public void SingleLineBlockComment_BeforeFunction_Preserved()
    {
        var code = Compile("""
        /* Возвращает число 42. */
        Функция F(): Число
            Возврат 42;
        КонецФункции
        """);
        Assert.Contains("// Возвращает число 42.", code);
        Assert.DoesNotContain("/*", code);
        Assert.DoesNotContain("*/", code);
    }

    [Fact]
    public void MultilineBlockComment_BeforeFunction_OneLinePerLine()
    {
        var code = Compile("""
        /*
         * Вычисляет сумму.
         * Возвращает число.
         */
        Функция F(): Число
            Возврат 42;
        КонецФункции
        """);
        var idx1 = code.IndexOf("// Вычисляет сумму.", StringComparison.Ordinal);
        var idx2 = code.IndexOf("// Возвращает число.", StringComparison.Ordinal);
        Assert.True(idx1 >= 0 && idx2 > idx1, code);
        Assert.DoesNotContain("* Вычисляет", code);
    }

    [Fact]
    public void MultilineBlockComment_WithoutAsterisks_Preserved()
    {
        var code = Compile("""
        /* Первая строка
           Вторая строка */
        Функция F(): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains("// Первая строка", code);
        Assert.Contains("// Вторая строка", code);
    }

    [Fact]
    public void BlockComment_Header_WithBlankLine_Preserved()
    {
        var code = Compile("""
        /*
         * Шапка модуля.
         * SPDX-License-Identifier: MIT
         */

        Функция F(): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains("// Шапка модуля.", code);
        Assert.Contains("// SPDX-License-Identifier: MIT", code);
    }

    [Fact]
    public void BlockComment_LeadingStatement_InBody_Preserved()
    {
        var code = Compile("""
        Процедура Тест()
            /* Инициализация */
            X: Число = 5;
        КонецПроцедуры
        """);
        Assert.Contains("    // Инициализация\n    X = 5;", code);
    }

    [Fact]
    public void BlockComment_Trailing_OnStatement_Preserved()
    {
        var code = Compile("""
        Процедура Тест()
            X: Число = 5;   /* счётчик */
        КонецПроцедуры
        """);
        Assert.Contains("// счётчик", code);
    }

    [Fact]
    public void BlockComment_InsideExpression_AttachedToStatement()
    {
        // Комментарий посреди выражения не теряется: привязывается к объемлющему
        // оператору как ведущий.
        var code = Compile("""
        Функция F(): Число
            Возврат 1 + /* прибавка */ 2;
        КонецФункции
        """);
        Assert.Contains("// прибавка", code);
        Assert.Contains("Возврат 1 + 2;", code);
    }

    [Fact]
    public void BlockComment_InsideLambdaBody_Preserved()
    {
        var code = Compile("""
        Процедура Тест()
            Items = [1, 2, 3];
            Items.ДляКаждого(x => {
                /* Логируем каждое значение */
                Сообщить(x);
            });
        КонецПроцедуры
        """);
        Assert.Contains("// Логируем каждое значение", code);
    }

    [Fact]
    public void BlockComment_DoesNotNest_LikeCSharp()
    {
        // Вложенность не поддерживается: блок закрывается первым `*/`
        // (как в C#/TypeScript), остаток строки — уже код.
        var code = Compile("""
        /* Внешний /* внутренний */
        Функция F(): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains("// Внешний /* внутренний", code);
    }

    [Fact]
    public void UnterminatedBlockComment_ReportedAsSingleParseError()
    {
        var errors = ParseErrors("""
        Функция F(): Число
            Возврат 1;
        /* не закрыт
        КонецФункции
        """);
        var error = Assert.Single(errors);
        Assert.Contains("Незакрытый блочный комментарий", error.Message);
        Assert.Equal(3, error.Line);
    }
}
