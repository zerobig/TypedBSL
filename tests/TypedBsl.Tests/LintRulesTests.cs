using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

public class LintRulesTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = false)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateWithLint().Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Правило 1: неиспользуемый generic-параметр ─────────────

    [Fact]
    public void Unused_Generic_Param_Is_Warning()
    {
        var diags = Analyze("""
        Функция А1<Б>()
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("<Б>"));
    }

    [Fact]
    public void Used_Generic_Param_No_Warning()
    {
        var diags = Analyze("""
        Функция А<Б>(В: Б): Б
            Возврат В;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Обобщённый параметр"));
    }

    // ───────────── Правило 2: функция без типа возврата ─────────────

    [Fact]
    public void Function_Without_Return_Annotation_Is_Warning()
    {
        var diags = Analyze("""
        Функция А2(В: Число)
            Возврат В;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("типа возвращаемого значения"));
    }

    [Fact]
    public void Function_Without_Return_Annotation_Is_Warning_Even_In_Strict()
    {
        // Пока Warning всегда (эскалация в Error — отдельная задача).
        var diags = Analyze("""
        Функция А2(В: Число)
            Возврат В;
        КонецФункции
        """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("типа возвращаемого значения"));
    }

    [Fact]
    public void Procedure_Without_Return_Annotation_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(В: Число)
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("типа возвращаемого значения"));
    }

    // ───────────── Правило 3: объявлен тип возврата, но нет Возврат ─────────────

    [Fact]
    public void Declared_Return_Type_But_No_Return_Is_Error()
    {
        var diags = Analyze("""
        Функция А3(В: Число): Число
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("нет 'Возврат'"));
    }

    [Fact]
    public void Nullable_Return_Type_No_Return_Is_Ok()
    {
        var diags = Analyze("""
        Функция А(В: Число): Число | Неопределено
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("нет 'Возврат'"));
    }

    [Fact]
    public void With_Return_Statement_No_Error()
    {
        var diags = Analyze("""
        Функция А(В: Число): Число
            Возврат В;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Правило 6: Функция без 'Возврат X' ─────────────

    [Fact]
    public void Function_Without_Return_Value_Is_Warning()
    {
        var diags = Analyze("""
        Функция А(В: Число)
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("не возвращает значение"));
    }

    [Fact]
    public void Function_With_Bare_Return_Is_Warning()
    {
        var diags = Analyze("""
        Функция А(В: Число)
            Возврат;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("не возвращает значение"));
    }

    [Fact]
    public void Function_With_Return_Value_No_Missing_Return_Value_Warning()
    {
        var diags = Analyze("""
        Функция А(В: Число)
            Возврат В;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("не возвращает значение"));
    }

    [Fact]
    public void Procedure_Without_Return_Value_No_Warning()
    {
        var diags = Analyze("""
        Процедура П(В: Число)
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("не возвращает значение"));
    }

    // ───────────── Правило 4: Прервать/Продолжить вне цикла ─────────────

    [Fact]
    public void Break_Outside_Loop_Is_Error()
    {
        var diags = Analyze("""
        Функция F(): Число
            Прервать;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'Прервать' вне цикла"));
    }

    [Fact]
    public void Continue_Outside_Loop_Is_Error()
    {
        var diags = Analyze("""
        Функция F(): Число
            Продолжить;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'Продолжить' вне цикла"));
    }

    [Fact]
    public void Break_Inside_Loop_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(): Число
            Для X = 1 По 10 Цикл
                Прервать;
            КонецЦикла;
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("'Прервать' вне цикла"));
    }

    // ───────────── Правило 5: недостижимый код ─────────────

    [Fact]
    public void Unreachable_Code_After_Return_Is_Warning()
    {
        var diags = Analyze("""
        Функция F(): Число
            Возврат 1;
            Возврат 2;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("Недостижимый код"));
    }

    [Fact]
    public void Code_After_Return_Inside_If_Branch_Is_Not_Unreachable_Outside()
    {
        var diags = Analyze("""
        Функция F(X: Булево): Число
            Если X Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Недостижимый код"));
    }
}
