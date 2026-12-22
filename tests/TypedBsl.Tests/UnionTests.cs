using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class UnionTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Syntax / AST ─────────────

    [Fact]
    public void Union_In_Parameter_Parses()
    {
        var diags = Analyze("""
        Функция F(X: Число | Строка): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_In_Variable_Annotation_Parses()
    {
        var diags = Analyze("""
        Функция F()
            Перем X: Число | Строка;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_Three_Alternatives_Parses()
    {
        var diags = Analyze("""
        Функция F(X: Число | Строка | Булево): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Nested_Union_Flattens()
    {
        var diags = Analyze("""
        Функция F(X: (Число | Строка) | Булево): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_Inside_Generic_Args()
    {
        var diags = Analyze("""
        Функция F(A: Массив<Число | Строка>): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_Inside_Struct_Field()
    {
        var diags = Analyze("""
        Функция F(X: {Value: Число | Строка}): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Function types with unions ─────────────

    [Fact]
    public void Function_With_Union_Parameter()
    {
        var diags = Analyze("""
        Функция F(G: (Число | Строка) => Число): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Function_With_Union_Return()
    {
        var diags = Analyze("""
        Функция F(G: (Число) => Число | Строка): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_Of_Function_Types()
    {
        var diags = Analyze("""
        Функция F(G: ((Число) => Число) | Строка): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Compatibility — target position ─────────────

    [Fact]
    public void Union_Param_Accepts_Either_Alternative()
    {
        var diags = Analyze("""
        Функция F(X: Число | Строка): Число
            Возврат 0;
        КонецФункции

        F(5);
        F("hi");
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_Param_Rejects_Third_Type()
    {
        var diags = Analyze("""
        Функция F(X: Число | Строка): Число
            Возврат 0;
        КонецФункции

        F(Истина);
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Compatibility — value position ─────────────

    [Fact]
    public void Union_Return_From_One_Alternative_Is_Valid()
    {
        // Возврат Number в Union([Number, String]) валиден:
        // значение относится к одному из альтернативов.
        var diags = Analyze("""
        Функция F(): Число | Строка
            Возврат 5;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_Return_All_Branches_Covered()
    {
        var diags = Analyze("""
        Функция F(X: Булево): Число | Строка
            Если X Тогда
                Возврат 5;
            Иначе
                Возврат "hi";
            КонецЕсли;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_Return_From_Uncovered_Branch_Is_Error()
    {
        var diags = Analyze("""
        Функция F(X: Булево): Число | Строка
            Если X Тогда
                Возврат 5;
            Иначе
                Возврат Истина;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Member access on union — soundness ─────────────

    [Fact]
    public void Member_Access_On_Union_Is_Error()
    {
        var diags = Analyze("""
        Функция F(X: Число | Строка)
            Y: Булево = X.Поле;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    [Fact]
    public void Index_Access_On_Union_Is_Error()
    {
        var diags = Analyze("""
        Функция F(X: Массив | Строка)
            Y: Число = X[0];
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    [Fact]
    public void Method_Call_On_Union_Is_Error()
    {
        var diags = Analyze("""
        Функция F(X: Запрос | Массив)
            X.Выполнить();
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    // ───────────── Records in unions ─────────────

    [Fact]
    public void Union_Of_Records_In_Parameter()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт

        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_Of_Records_In_Record_Field()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт

        Record Circle(R: Число) Экспорт

        Record Container(Shape: Point | Circle) Экспорт
        """);
        Assert.Empty(diags);
    }

    // ───────────── Generics — union inference ─────────────

    [Fact]
    public void Generic_Union_Multi_TypeVar_Is_Error()
    {
        var diags = Analyze("""
        Функция G<T, U>(X: T | U): T
            Возврат X;
        КонецФункции

        G(5);
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("несколько обобщённых параметров"));
    }

    [Fact]
    public void Generic_Union_Multi_TypeVar_Resolved_By_Other_Arg()
    {
        var diags = Analyze("""
        Функция H<T, U>(X: T | U, Y: T): T
            Возврат Y;
        КонецФункции

        R: Строка = H(5, "hi");
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Union_Return()
    {
        var diags = Analyze("""
        Функция Find<T>(A: Массив<T>, P: (T) => Булево): T | Неопределено
            Для Каждого X Из A Цикл
                Если P(X) Тогда
                    Возврат X;
                КонецЕсли;
            КонецЦикла;
            Возврат Неопределено;
        КонецФункции

        R: Число | Неопределено = Find([1, 2, 3], x => x > 2);
        """);
        Assert.Empty(diags);
    }

    // ───────────── Non-strict mode ─────────────

    [Fact]
    public void Union_Mismatch_In_NonStrict_Warns()
    {
        var diags = Analyze("""
        Функция F(X: Число | Строка): Число
            Возврат 0;
        КонецФункции

        F(Истина);
        """, strict: false);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Warning);
    }

    // ───────────── Lexer: union vs multiline ─────────────

    [Fact]
    public void Union_SingleLine_BarIsBar()
    {
        var diags = Analyze("""
    Функция F(X: Число | Строка): Число
        Возврат 0;
    КонецФункции
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_MultilineWithIndent_Works()
    {
        var diags = Analyze("""
    Функция F(X: Число
        | Строка): Число
        Возврат 0;
    КонецФункции
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_MultilineInColumnZero_Works()
    {
        // stateful lexer: | вне строки = BAR, даже в колонке 0
        var diags = Analyze("""
    Функция F(X: Число
    | Строка): Число
        Возврат 0;
    КонецФункции
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void MultilineString_WithBarInColumnZero_Works()
    {
        var diags = Analyze("""
    Функция F(): Строка
        Возврат "Первая
    |Вторая";
    КонецФункции
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void MultilineString_WithMultipleParts_Works()
    {
        var diags = Analyze("""
    Функция F(): Строка
        Возврат "Первая
    |Вторая
    |Третья";
    КонецФункции
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void SingleLine_String_NotAffected()
    {
        var diags = Analyze("""
    Функция F(): Строка
        Возврат "abc";
    КонецФункции
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_And_MultilineString_In_SameFunction()
    {
        var diags = Analyze("""
    Функция F(X: Число | Строка): Строка
        Возврат "a
    |b";
    КонецФункции
    """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_With_Undefined()
    {
        var diags = Analyze("""
        Функция F(X: Число | Неопределено): Число
            Возврат 0;
        КонецФункции

        F(5);
        F(Неопределено);
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_Return_With_Undefined_Alternative()
    {
        var diags = Analyze("""
        Функция F(X: Булево): Число | Неопределено
            Если X Тогда
                Возврат 5;
            Иначе
                Возврат Неопределено;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Undefined_As_Type_Annotation()
    {
        var diags = Analyze("""
        Функция F(X: Неопределено): Неопределено
            Возврат X;
        КонецФункции

        F(Неопределено);
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Null_As_Type_Annotation()
    {
        var diags = Analyze("""
        Функция F(X: Null): Null
            Возврат X;
        КонецФункции

        F(Null);
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Union_With_Null()
    {
        var diags = Analyze("""
        Функция F(X: Число | Null): Число
            Возврат 0;
        КонецФункции

        F(5);
        F(Null);
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Union_Return_With_Undefined()
    {
        var diags = Analyze("""
        Функция Find<T>(A: Массив<T>, P: (T) => Булево): T | Неопределено
            Для Каждого X Из A Цикл
                Если P(X) Тогда
                    Возврат X;
                КонецЕсли;
            КонецЦикла;
            Возврат Неопределено;
        КонецФункции

        R: Число | Неопределено = Find([1, 2, 3], x => x > 2);
        """);
        Assert.Empty(diags);
    }

    // ───────────── Qualified undefined / null — invalid ─────────────

    [Fact]
    public void Qualified_Undefined_Fails_Strict()
    {
        var diags = Analyze("""
        Функция F(X: Неопределено.Foo): Число
            Возврат 0;
        КонецФункции
        """);
        var err = Assert.Single(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Неопределено"));
        Assert.NotNull(err);
    }

    [Fact]
    public void Qualified_Null_Fails_Strict()
    {
        var diags = Analyze("""
        Функция F(X: Null.Foo): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Single(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Null"));
    }

    [Fact]
    public void Qualified_Undefined_NonStrict_Warns()
    {
        var diags = Analyze("""
        Функция F(X: Неопределено.Foo): Число
            Возврат 0;
        КонецФункции
        """, strict: false);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("Неопределено"));
    }

    [Fact]
    public void Qualified_Undefined_In_Union_Is_Error()
    {
        var diags = Analyze("""
        Функция F(X: Неопределено.Foo | Число): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Single(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Неопределено"));
    }

    [Fact]
    public void Qualified_Undefined_In_Return_Is_Error()
    {
        var diags = Analyze("""
        Функция F(): Неопределено.Foo
            Возврат Неопределено;
        КонецФункции
        """);
        Assert.Single(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Неопределено"));
    }

    // ───────────── P3-14: `T?` — сахар `T | Неопределено` ─────────────

    [Fact]
    public void Optional_Type_Sugar_Works_In_Parameter_And_Return()
    {
        // `T?` разворачивается в AstBuilder в `T | Неопределено` — дальше
        // работает обычный union.
        var diags = Analyze("""
        Функция F(X: Число?): Число?
            Если X = Неопределено Тогда
                Возврат Неопределено;
            КонецЕсли;
            Возврат X;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Optional_Type_Sugar_On_Generic_And_Wrong_Return_Is_Error()
    {
        // `Массив<Число>?` — `?` висит на всём typeExprSimple, а не на имени.
        var diags = Analyze("""
        Функция F(X: Массив<Число>?): Число?
            Возврат "строка";
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("несовместим"));
    }

    // ───────────── P3-13: тернарник с ветками разных типов → union ─────────────

    [Fact]
    public void Ternary_With_Different_Branches_Returns_Union()
    {
        // Раньше `TypeOfTernary` возвращал `Unknown` для несовместимых веток,
        // и ошибка «несовместим с объявленным» не ловилась.
        var diags = Analyze("""
        Функция F(У: Булево): Число
            Возврат ?(У, 5, "строка");
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Number | String"));
    }

    [Fact]
    public void Ternary_With_Same_Branches_Is_Not_Union()
    {
        var diags = Analyze("""
        Функция F(У: Булево): Число
            Возврат ?(У, 5, 6);
        КонецФункции
        """);
        Assert.Empty(diags);
    }
}
