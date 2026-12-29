using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// P3-21: <c>А ?? Б</c> — значение по умолчанию.
///
/// Тип: сужение левой части (без <c>Неопределено</c>) плюс правый операнд.
/// Lowering: <c>?(А &lt;&gt; Неопределено, А, Б)</c>; сложная левая часть
/// (вызов) считается один раз — во временную переменную прологом.
/// </summary>
public class CoalesceTests
{
    private static IReadOnlyList<Diagnostic> Analyze(
        string source, bool strict = true, bool lint = false)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = lint ? CompilationPipeline.CreateWithLint() : CompilationPipeline.CreateDefault();
        return pipeline.Run(module, isStrict: strict, sourceText: source).Diagnostics;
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

    // ───────────── типы ─────────────

    [Fact]
    public void Coalesce_Narrows_Left_Type()
    {
        // `А: Число | Неопределено` → `А ?? 0` имеет тип Число: возврат из
        // функции с типом Число не спорит с типизацией.
        var diags = Analyze("""
        Функция Ф(А: Число | Неопределено): Число
            Возврат А ?? 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Undefined_Coalesce_Takes_Right_Type()
    {
        var diags = Analyze("""
        Функция Ф(): Строка
            Возврат Неопределено ?? "—";
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Coalesce_Result_Is_Union_Of_Left_And_Right()
    {
        // `А ?? "нет"` — тип Число | Строка: в функцию с типом Число не годится.
        var diags = Analyze("""
        Функция Ф(А: Число | Неопределено): Число
            Возврат А ?? "нет";
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── кодогенерация ─────────────

    [Fact]
    public void Coalesce_Codegen_Uses_Ternary()
    {
        var code = Compile("""
        Функция Ф(А: Число | Неопределено): Число
            Возврат А ?? 0;
        КонецФункции
        """);
        Assert.Contains("?( А <> Неопределено, А, 0 )", code);
    }

    [Fact]
    public void Coalesce_With_Call_Uses_Temp_Variable()
    {
        // Левая часть — вызов: считается один раз, во временную переменную.
        var code = Compile("""
        Функция Исх(): Число | Неопределено
            Возврат 1;
        КонецФункции

        Функция Ф(): Число
            Возврат Исх() ?? 0;
        КонецФункции
        """);
        Assert.Contains("__typedbsl_coalesce_0 = Исх();", code);
        Assert.Contains("?( __typedbsl_coalesce_0 <> Неопределено, __typedbsl_coalesce_0, 0 )", code);
    }

    [Fact]
    public void Coalesce_Without_Spaces_Parses()
    {
        var code = Compile("""
        Функция Ф(А: Число | Неопределено, Б: Число): Число
            Возврат А??Б;
        КонецФункции
        """);
        Assert.Contains("?( А <> Неопределено, А, Б )", code);
    }

    [Fact]
    public void Coalesce_Binds_Lower_Than_Or()
    {
        // `А ИЛИ Б ?? Истина` = `(А ИЛИ Б) ?? Истина`: в temp идёт `А ИЛИ Б`,
        // а не `Б` (приоритет `??` — ниже `ИЛИ`, как в C#).
        var code = Compile("""
        Функция Ф(А: Булево | Неопределено, Б: Булево): Булево
            Возврат А ИЛИ Б ?? Истина;
        КонецФункции
        """);
        Assert.Contains("__typedbsl_coalesce_0 = А ИЛИ Б;", code);
    }

    [Fact]
    public void Chained_Coalesce_Is_Left_Associative()
    {
        // `А ?? Б ?? 0` — левая ассоциативность: (А ?? Б) ?? 0; внутренний
        // тернарник считается один раз в temp.
        var code = Compile("""
        Функция Ф(А: Число | Неопределено, Б: Число | Неопределено): Число
            Возврат А ?? Б ?? 0;
        КонецФункции
        """);
        Assert.Contains("__typedbsl_coalesce_0 = ?( А <> Неопределено, А, Б );", code);
    }

    [Fact]
    public void Coalesce_With_Call_In_Condition_Is_Error()
    {
        // Пролог в условие цикла/ветвления не вставить — просим вынести в
        // переменную заранее (как inline-массив со spread).
        var diags = Analyze("""
        Функция Исх(): Булево | Неопределено
            Возврат Истина;
        КонецФункции

        Процедура П()
            Если Исх() ?? Истина Тогда
                Сообщить("да");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("вынесите левую часть в переменную"));
    }

    // ───────────── lint ─────────────

    [Fact]
    public void Redundant_Coalesce_Is_Warning_With_Lint()
    {
        // Слева Число — «Неопределено» невозможно, правый операнд не вычислится.
        var diags = Analyze("""
        Функция Ф(А: Число): Число
            Возврат А ?? 0;
        КонецФункции
        """, lint: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.RedundantCoalesce);
    }

    [Fact]
    public void Coalesce_On_Union_With_Undefined_Is_Not_Redundant()
    {
        var diags = Analyze("""
        Функция Ф(А: Число | Неопределено): Число
            Возврат А ?? 0;
        КонецФункции
        """, lint: true);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.RedundantCoalesce);
    }
}
