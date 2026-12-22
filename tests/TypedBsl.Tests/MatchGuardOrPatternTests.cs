using TypedBsl.Compiler;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// P2-2b (guards: <c>Когда Ok Если X.Value > 0 => …</c>) и
/// P2-2c (or-patterns: <c>Когда A | B => …</c>) в выражении <c>Выбор</c>.
/// </summary>
public class MatchGuardOrPatternTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    private static string RunCode(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault().Run(module, isStrict: true);
        Assert.DoesNotContain(result.Diagnostics,
            d => d.Severity == DiagnosticSeverity.Error);
        return new BslCodeGenerator().Generate(
            result.FinalModule, emitDirectives: false).Code;
    }

    // ───────────── P2-2c: or-patterns ─────────────

    [Fact]
    public void Or_Pattern_Literals_Compiles()
    {
        var diags = Analyze("""
        Функция F(X: Число): Строка
            Возврат Выбор X
                Когда 0 | 1 => "мало"
                Иначе       => "много"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Or_Pattern_Types_Cover_Exhaustive_Without_Else()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт

        Функция F(S: A | B): Число
            Возврат Выбор S
                Когда A | B => 0
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Or_Pattern_One_Branch_Covers_Several_Alternatives()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт
        Record C(Z: Число) Экспорт

        Функция F(S: A | B | C): Число
            Возврат Выбор S
                Когда A | B => 1
                Когда C     => S.Z
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Or_Pattern_Uncovered_Alternative_Is_Error()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт
        Record C(Z: Число) Экспорт

        Функция F(S: A | B | C): Число
            Возврат Выбор S
                Когда A | B => 1
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не покрыты") &&
            d.Message.Contains("C"));
    }

    [Fact]
    public void Or_Pattern_Alternative_Already_Covered_Is_Unreachable()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт

        Функция F(S: A | B): Число
            Возврат Выбор S
                Когда A     => 1
                Когда A | B => 2
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Недостижимый"));
    }

    [Fact]
    public void Or_Pattern_Duplicate_Inside_Branch_Is_Unreachable()
    {
        var diags = Analyze("""
        Функция F(X: Число): Строка
            Возврат Выбор X
                Когда 0 | 0 => "ноль"
                Иначе       => "другое"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Недостижимый"));
    }

    [Fact]
    public void Or_Pattern_Incompatible_Alternative_Is_Error()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт

        Функция F(S: A): Число
            Возврат Выбор S
                Когда A | B => 1
                Иначе       => 0
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("несовместим"));
    }

    [Fact]
    public void Or_Pattern_Mixed_Type_And_Literal_Does_Not_Narrow()
    {
        // `Когда Ok | 0` — значение может быть числом, сужать до Ok нельзя:
        // в теле R остаётся исходный union, доступ к полю — ошибка про union.
        var diags = Analyze("""
        Record Ok(Value: Число) Экспорт

        Функция F(R: Число | Ok): Число
            Возврат Выбор R
                Когда Ok | 0 => R.Value
                Иначе        => 0
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    [Fact]
    public void Or_Pattern_Codegen_Uses_Or()
    {
        var code = RunCode("""
        Функция F(X: Число): Строка
            Возврат Выбор X
                Когда 0 | 1 => "мало"
                Иначе       => "много"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains("X = 0 ИЛИ X = 1", code);
    }

    // ───────────── P2-2b: guards ─────────────

    [Fact]
    public void Guard_With_Record_Pattern_Compiles()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт

        Функция F(S: Point): Число
            Возврат Выбор S
                Когда Point Если S.X > 0 => S.X
                Иначе                    => 0
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Guard_Sees_Narrowed_Selector()
    {
        var diags = Analyze("""
        Record Ok(Value: Число) Экспорт
        Record Err(Message: Строка) Экспорт

        Функция F(R: Ok | Err): Число
            Возврат Выбор R
                Когда Ok Если R.Value > 0 => R.Value
                Когда Ok                  => 0
                Когда Err                 => 0
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Guarded_Branch_Does_Not_Cover_Exhaustive()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт

        Функция F(S: A | B): Число
            Возврат Выбор S
                Когда A Если S.X > 0 => 1
                Когда B              => 2
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не покрыты") &&
            d.Message.Contains("A"));
    }

    [Fact]
    public void Guarded_Branch_Plus_Unconditional_Branch_Is_Exhaustive()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт

        Функция F(S: A | B): Число
            Возврат Выбор S
                Когда A Если S.X > 0 => 1
                Когда A              => 0
                Когда B              => 2
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Guard_After_Unconditional_Pattern_Is_Unreachable()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт

        Функция F(S: A | B): Число
            Возврат Выбор S
                Когда A              => 1
                Когда A Если S.X > 0 => 2
                Когда B              => 3
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Недостижимый"));
    }

    [Fact]
    public void Guard_With_Literal_Pattern_Compiles()
    {
        var diags = Analyze("""
        Функция F(X: Число, Y: Число): Строка
            Возврат Выбор X
                Когда 0 Если Y > 0 => "ноль+"
                Когда 0            => "ноль"
                Иначе              => "другое"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Guard_With_Or_Pattern_Combines()
    {
        var diags = Analyze("""
        Функция F(X: Число, Y: Число): Строка
            Возврат Выбор X
                Когда 0 | 1 Если Y > 0 => "мало+"
                Иначе                  => "прочее"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Guard_Codegen_Uses_And()
    {
        var code = RunCode("""
        Record Point(X: Число) Экспорт

        Функция F(S: Point): Число
            Возврат Выбор S
                Когда Point Если S.X > 0 => S.X
                Иначе                    => 0
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(" И S.X > 0", code);
    }

    [Fact]
    public void Guard_Codegen_With_Or_Pattern_Combines()
    {
        var code = RunCode("""
        Функция F(X: Число, Y: Число): Строка
            Возврат Выбор X
                Когда 0 | 1 Если Y > 0 => "мало+"
                Иначе                  => "прочее"
            КонецВыбора;
        КонецФункции
        """);
        // Or-часть ниже по приоритету, чем And → кодогенератор ставит скобки.
        Assert.Contains("(X = 0 ИЛИ X = 1) И Y > 0", code);
    }
}
