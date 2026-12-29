using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// P3-22: интерполированная строка <c>f"…{Выражение}…"</c> — сахар над
/// <c>СтрШаблон</c> (<c>"…%1…"</c> + аргументы).
/// </summary>
public class InterpolationTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool lint = false)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = lint ? CompilationPipeline.CreateWithLint() : CompilationPipeline.CreateDefault();
        return pipeline.Run(module, isStrict: true, sourceText: source).Diagnostics;
    }

    private static string Compile(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true, sourceText: source);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        return new BslCodeGenerator()
            .Generate(result.FinalModule, comments: result.Comments)
            .Code.Replace("\r\n", "\n");
    }

    [Fact]
    public void Simple_Interpolation_Becomes_StrTemplate()
    {
        var code = Compile("""
        Функция Ф(Имя: Строка): Строка
            Возврат f"Привет, {Имя}!";
        КонецФункции
        """);
        Assert.Contains("Возврат СтрШаблон(\"Привет, %1!\", Имя);", code);
    }

    [Fact]
    public void Several_Parts_Are_Numbered_In_Order()
    {
        var code = Compile("""
        Функция Ф(А: Число, Б: Число): Строка
            Возврат f"{А} + {Б} = {А + Б}";
        КонецФункции
        """);
        Assert.Contains("СтрШаблон(\"%1 + %2 = %3\", А, Б, А + Б)", code);
    }

    [Fact]
    public void Any_Type_Can_Be_Interpolated()
    {
        // Подстановка не проверяет тип — как у СтрШаблон: число, булево, дата.
        var diags = Analyze("""
        Функция Ф(Сумма: Число, Флаг: Булево): Строка
            Возврат f"Итог: {Сумма}, готово: {Флаг}";
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Braces_And_Quotes_Are_Unescaped()
    {
        var code = Compile("""
        Функция Ф(Х: Число): Строка
            Возврат f"{{скобки}} и ""кавычки"" {Х}";
        КонецФункции
        """);
        Assert.Contains("СтрШаблон(\"{скобки} и \"\"кавычки\"\" %1\", Х)", code);
    }

    [Fact]
    public void Percent_Is_Escaped_For_StrTemplate()
    {
        // `%` в тексте — не плейсхолдер: в шаблоне он удваивается.
        var code = Compile("""
        Функция Ф(Х: Число): Строка
            Возврат f"100% от {Х}";
        КонецФункции
        """);
        Assert.Contains("СтрШаблон(\"100%% от %1\", Х)", code);
    }

    [Fact]
    public void String_Without_Parts_Is_Just_StrTemplate()
    {
        var code = Compile("""
        Функция Ф(): Строка
            Возврат f"просто строка";
        КонецФункции
        """);
        Assert.Contains("СтрШаблон(\"просто строка\")", code);
    }

    [Fact]
    public void String_Literal_Inside_Expression_Is_Supported()
    {
        // Кавычки внутри `{…}` — обычная строка BSL, а не конец интерполяции.
        var code = Compile("""
        Функция Ф(): Строка
            Возврат f"длина: {СтрДлина("abc")}";
        КонецФункции
        """);
        Assert.Contains("СтрШаблон(\"длина: %1\", СтрДлина(\"abc\"))", code);
    }

    [Fact]
    public void Struct_Literal_Inside_Expression_Is_Supported()
    {
        // `{А: 1}` внутри выражения — структурный литерал, а не конец подстановки.
        var code = Compile("""
        Функция Ф(Флаг: Булево): Строка
            Возврат f"{?(Флаг, {А: 1}, {А: 2})}";
        КонецФункции
        """);
        Assert.Contains("СтрШаблон(\"%1\"", code);
    }

    [Fact]
    public void F_As_Identifier_Still_Works()
    {
        var code = Compile("""
        Функция Ф(): Число
            f = 1;
            Возврат f;
        КонецФункции
        """);
        Assert.Contains("f = 1;", code);
    }

    [Fact]
    public void Unpaired_Closing_Brace_In_Text_Is_Error()
    {
        var parse = new BslParserService().Parse("""
        Функция Ф(): Строка
            Возврат f"a}b";
        КонецФункции
        """);
        Assert.False(parse.Success);
    }

    [Fact]
    public void More_Than_Ten_Parts_Is_Error()
    {
        // У СтрШаблон плейсхолдеры %1…%10 — 11 подстановок не подставятся.
        var diags = Analyze("""
        Функция Ф(А: Число): Строка
            Возврат f"{А}{А}{А}{А}{А}{А}{А}{А}{А}{А}{А}";
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Interpolation_Does_Not_Trigger_StrTemplate_Args_Lint()
    {
        // Плейсхолдеры и аргументы расставлены компилятором — правило 17 молчит.
        var diags = Analyze("""
        Функция Ф(А: Число): Строка
            Возврат f"{А} и {А}";
        КонецФункции
        """, lint: true);
        Assert.DoesNotContain(diags, d => d.Code == "str-template-args");
    }
}
