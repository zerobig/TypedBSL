using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// P3-21: опциональная цепочка <c>Х?.Член</c> и <c>Х?.Метод()</c>.
///
/// Тип: «тип члена | Неопределено», если Х может быть Неопределено (иначе просто
/// тип члена). Lowering: <c>?(Х &lt;&gt; Неопределено, Х.Член, Неопределено)</c>;
/// сложная левая часть — один раз через temp-переменную, цепочка — снизу вверх.
/// </summary>
public class SafeAccessTests
{
    private const string Model = """
    Record Клиент(Наименование: Строка)
    КонецРекорда

    Record Заказ(Клиент: Клиент | Неопределено, Номер: Число)
    КонецРекорда
    """;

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
    public void Safe_Chain_Type_Is_Union_With_Undefined()
    {
        var diags = Analyze(Model + """

        Функция Имя(З: Заказ | Неопределено): Строка | Неопределено
            Возврат З?.Клиент?.Наименование;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Safe_Chain_Result_Is_Not_Narrowed_Without_Check()
    {
        // Результат `З?.Клиент?.Наименование` — Строка | Неопределено: в
        // функцию с типом Строка без проверки не годится.
        var diags = Analyze(Model + """

        Функция Имя(З: Заказ | Неопределено): Строка
            Возврат З?.Клиент?.Наименование;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Safe_Access_On_Non_Nullable_Keeps_Plain_Type()
    {
        // `З` — не Неопределено: результат `З?.Номер` — просто Число.
        var diags = Analyze(Model + """

        Функция Номер(З: Заказ): Число
            Возврат З?.Номер;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── кодогенерация ─────────────

    [Fact]
    public void Safe_Access_Codegen_Uses_Ternary()
    {
        var code = Compile(Model + """

        Функция Номер(З: Заказ | Неопределено): Число | Неопределено
            Возврат З?.Номер;
        КонецФункции
        """);
        Assert.Contains("?( З <> Неопределено, З.Номер, Неопределено )", code);
    }

    [Fact]
    public void Safe_Chain_Uses_Temp_For_Intermediate()
    {
        // Цепочка снизу вверх: внутренний тернарник считается один раз в temp.
        var code = Compile(Model + """

        Функция Имя(З: Заказ | Неопределено): Строка | Неопределено
            Возврат З?.Клиент?.Наименование;
        КонецФункции
        """);
        Assert.Contains("__typedbsl_safe_0 = ?( З <> Неопределено, З.Клиент, Неопределено );", code);
        Assert.Contains(
            "?( __typedbsl_safe_0 <> Неопределено, __typedbsl_safe_0.Наименование, Неопределено )",
            code);
    }

    [Fact]
    public void Safe_Method_Call_Uses_Ternary()
    {
        var code = Compile("""
        Функция Ф(С: Структура | Неопределено): Булево | Неопределено
            Возврат С?.Вставить("а", 1);
        КонецФункции
        """);
        Assert.Contains("?( С <> Неопределено, С.Вставить(\"а\", 1), Неопределено )", code);
    }

    [Fact]
    public void Assign_Through_Safe_Access_Is_Syntax_Error()
    {
        var parse = new BslParserService().Parse(Model + """

        Процедура П(З: Заказ | Неопределено)
            З?.Номер = 5;
        КонецПроцедуры
        """);
        Assert.False(parse.Success);
    }

    [Fact]
    public void Safe_Access_With_Call_In_Condition_Is_Error()
    {
        var diags = Analyze(Model + """

        Функция Взять(): Заказ | Неопределено
            Возврат Неопределено;
        КонецФункции

        Процедура П()
            Если Взять()?.Номер > 0 Тогда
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
    public void Redundant_Safe_Access_Is_Warning_With_Lint()
    {
        var diags = Analyze(Model + """

        Функция Номер(З: Заказ): Число
            Возврат З?.Номер;
        КонецФункции
        """, lint: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Code == LintRuleCodes.RedundantSafeAccess);
    }

    [Fact]
    public void Safe_Access_On_Nullable_Is_Not_Redundant()
    {
        var diags = Analyze(Model + """

        Функция Номер(З: Заказ | Неопределено): Число | Неопределено
            Возврат З?.Номер;
        КонецФункции
        """, lint: true);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.RedundantSafeAccess);
    }
}
