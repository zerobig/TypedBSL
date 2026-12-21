using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class UnknownTypesTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    [Fact]
    public void Unknown_Type_In_Param_Is_Error()
    {
        var diags = Analyze("""
        Функция F(X: Абракадабра): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Неизвестный тип") && d.Message.Contains("Абракадабра"));
    }

    [Fact]
    public void Unknown_Type_In_Return_Is_Error()
    {
        var diags = Analyze("""
        Функция F(): Абракадабра
            Возврат Неопределено;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Unknown_Type_In_Var_Is_Error()
    {
        var diags = Analyze("""
        Функция F()
            Перем X: Абракадабра;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Unknown_Type_In_Let_Is_Error()
    {
        var diags = Analyze("""
        Функция F()
            X: Абракадабра = 5;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Unknown_Type_In_Generic_Bound_Is_Error()
    {
        var diags = Analyze("""
        Функция F<T: Абракадабра>(X: T): T
            Возврат X;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Unknown_Type_In_Union_Is_Error()
    {
        var diags = Analyze("""
        Функция F(X: Число | Абракадабра): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Неизвестный тип") && d.Message.Contains("Абракадабра"));
    }

    [Fact]
    public void Unknown_Type_Reported_Once_Per_Span()
    {
        // Дедуп: params резолвятся дважды (CollectModuleDeclarations + CheckFunction).
        var diags = Analyze("""
        Функция F(X: Абракадабра): Число
            Возврат 0;
        КонецФункции
        """);
        var errors = diags
            .Where(d => d.Severity == DiagnosticSeverity.Error
                     && d.Message.Contains("Абракадабра"))
            .ToList();
        Assert.Single(errors);
    }

    // ───────────── Не должно ругаться ─────────────

    [Fact]
    public void Primitive_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(X: Число, Y: Строка, Z: Булево): Дата
            Возврат '20240101';
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Platform_Type_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(X: Запрос): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Platform_Array_Without_Args_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(X: Массив): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Platform_Struct_Without_Args_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(X: Структура): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Platform_Ref_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(X: СправочникСсылка.Номенклатура): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void User_Record_Is_Ok()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт

        Функция F(P: Point): Число
            Возврат P.X;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Generic_Param_Is_Ok()
    {
        var diags = Analyze("""
        Функция F<T>(X: T): T
            Возврат X;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Array_With_Args_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(X: Массив<Число>): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Map_With_Args_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(X: Соответствие<Строка, Число>): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Tip_Type_Is_Ok()
    {
        var diags = Analyze("""
    Перем T: Тип;
    T = ТипЗнч(5);
    """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }

    [Fact]
    public void Type_Returning_From_TipZnch_Compatible_With_Tip()
    {
        // Проверка type checker: T: Тип, ТипЗнч возвращает Тип — совместимо.
        var diags = Analyze("""
    Функция F(X: Любое): Тип
        Возврат ТипЗнч(X);
    КонецФункции
    """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Неизвестный тип"));
    }
}
