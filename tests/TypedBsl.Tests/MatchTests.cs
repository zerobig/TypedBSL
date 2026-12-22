using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class MatchTests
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

    // ───────────── Парсинг / базовые формы ─────────────

    [Fact]
    public void Simple_Literal_Case_Compiles()
    {
        var diags = Analyze("""
        Функция F(X: Число): Строка
            Возврат Выбор X
                Когда 0    => "ноль"
                Когда 1    => "один"
                Иначе      => "много"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Case_Assignment_Compiles()
    {
        var diags = Analyze("""
        Функция F(X: Число): Строка
            R = Выбор X
                Когда 0    => "ноль"
                Иначе      => "не ноль"
            КонецВыбора;
            Возврат R;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Case_Body_Can_Be_Call()
    {
        var diags = Analyze("""
        Функция Спец(): Строка
            Возврат "спец";
        КонецФункции

        Функция F(X: Число): Строка
            Возврат Выбор X
                Когда 10 => Спец()
                Иначе    => "обычно"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Type patterns + narrowing ─────────────

    [Fact]
    public void Type_Pattern_With_Narrowing()
    {
        var diags = Analyze("""
        Record Ok(Value: Число) Экспорт
        Record Err(Message: Строка) Экспорт

        Функция F(R: Ok | Err): Число
            Возврат Выбор R
                Когда Ok  => R.Value
                Когда Err => 0
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Type_Pattern_Else_Narrows_To_Complement()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт
        Record C(Z: Число) Экспорт

        Функция F(S: A | B | C): Число
            Возврат Выбор S
                Когда A => S.X
                Когда B => S.Y
                Иначе    => S.Z
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Смешанные patterns ─────────────

    [Fact]
    public void Mixed_Literal_And_Type_Patterns()
    {
        var diags = Analyze("""
        Record Ok(Value: Число) Экспорт

        Функция F(X: Число | Ok | Неопределено): Строка
            Возврат Выбор X
                Когда 0          => "ноль"
                Когда Ok         => "ок: " + X.Value
                Когда Неопределено => "—"
                Иначе            => "другое"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Exhaustive ─────────────

    [Fact]
    public void Exhaustive_Without_Else_Ok()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт

        Функция F(S: A | B): Число
            Возврат Выбор S
                Когда A => S.X
                Когда B => S.Y
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void NonExhaustive_Without_Else_Is_Error()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт

        Функция F(S: A | B): Число
            Возврат Выбор S
                Когда A => S.X
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не покрыты"));
    }

    [Fact]
    public void NonUnion_Without_Else_And_Literals_Is_Error()
    {
        var diags = Analyze("""
        Функция F(X: Число): Строка
            Возврат Выбор X
                Когда 0 => "ноль"
                Когда 1 => "один"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Иначе"));
    }

    [Fact]
    public void NonUnion_With_Type_Pattern_Covers_Exhaustive()
    {
        var diags = Analyze("""
        Функция F(X: Число): Строка
            Возврат Выбор X
                Когда Число => "число"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Unreachable ─────────────

    [Fact]
    public void Duplicate_Type_Pattern_Is_Unreachable()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт

        Функция F(S: A | B): Число
            Возврат Выбор S
                Когда A => S.X
                Когда A => 0
                Когда B => S.Y
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Недостижимый"));
    }

    // ───────────── Несовместимый pattern ─────────────

    [Fact]
    public void Incompatible_Type_Pattern_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point): Число
            Возврат Выбор S
                Когда Circle => S.R
                Иначе        => 0
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("несовместим"));
    }

    // ───────────── Nested ─────────────

    [Fact]
    public void Nested_Case_Works()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт
        Record C(Z: Число) Экспорт

        Функция F(S: A | B | C): Число
            Возврат Выбор S
                Когда A => S.X
                Иначе    => Выбор S
                    Когда B => S.Y
                    Когда C => S.Z
                КонецВыбора
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Неподдерживаемые позиции ─────────────

    [Fact]
    public void Case_In_Call_Argument_Is_Error()
    {
        var diags = Analyze("""
        Функция Спец(X: Число): Число
            Возврат X;
        КонецФункции

        Функция F(X: Число): Число
            Возврат Спец(Выбор X
                Когда 0 => 1
                Иначе   => 2
            КонецВыбора);
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Присвойте результат"));
    }

    [Fact]
    public void Case_In_If_Condition_Is_Error()
    {
        // Иначе обязателен: literal patterns не покрывают exhaustive для Number.
        // Ошибка «Присвойте результат» — от MatchDesugarPass (nested case в условии).
        var diags = Analyze("""
        Функция F(X: Число): Число
            Если Выбор X
                Когда 0 => Истина
                Иначе   => Ложь
            КонецВыбора Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Присвойте результат"));
    }

    // ───────────── Codegen ─────────────

    [Fact]
    public void Codegen_Return_Case_Produces_If_Chain()
    {
        var code = RunCode("""
        Record Ok(Value: Число) Экспорт
        Record Err(Message: Строка) Экспорт

        Функция F(R: Ok | Err): Число
            Возврат Выбор R
                Когда Ok  => R.Value
                Когда Err => 0
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains("__match_", code);
        // BslCodeGenerator конвертирует `ЭтоТипЗнч(...)` в helper-вызов
        // (см. EmitEtoTipZnch). В BSL-output литерала "ЭтоТипЗнч" нет.
        Assert.Contains("__typedbsl_eto_tip_znch", code);
        Assert.Contains("ИначеЕсли", code);
        Assert.Contains("Возврат __match_", code);
        Assert.DoesNotContain("Выбор", code);
    }

    [Fact]
    public void Codegen_Assignment_Case_Produces_If_Chain()
    {
        var code = RunCode("""
        Функция F(X: Число): Строка
            R = Выбор X
                Когда 0 => "ноль"
                Иначе   => "не ноль"
            КонецВыбора;
            Возврат R;
        КонецФункции
        """);
        Assert.Contains("__match_", code);
        Assert.Contains("= 0", code);
        Assert.Contains("R = __match_", code);
    }

    // ───────────── Non-strict ─────────────

    [Fact]
    public void NonExhaustive_NonStrict_Still_Error()
    {
        // Exhaustiveness — soundness, не «мягкая» проверка.
        // TypeErrorOrWarn не используется для неё; это Error всегда.
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт

        Функция F(S: A | B): Число
            Возврат Выбор S
                Когда A => S.X
            КонецВыбора;
        КонецФункции
        """, strict: false);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Duplicate_Literal_Pattern_Is_Unreachable()
    {
        var diags = Analyze("""
        Функция F(X: Число): Строка
            Возврат Выбор X
                Когда 0 => "ноль"
                Когда 0 => "тоже ноль"
                Иначе   => "другое"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Недостижимый"));
    }

    [Fact]
    public void Duplicate_String_Literal_Is_Unreachable()
    {
        var diags = Analyze("""
        Функция F(X: Строка): Число
            Возврат Выбор X
                Когда "a" => 1
                Когда "a" => 2
                Иначе      => 0
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Недостижимый"));
    }

    // ───────────── P2-2y: платформенные типы в pattern'ах ─────────────

    [Fact]
    public void Platform_Type_Patterns_Compile_To_TypeOf_Comparison()
    {
        // Раньше pattern допускал только Record/primitive: `Когда Запрос => …`
        // давало «Pattern 'Запрос' должен быть Record или primitive-типом».
        var code = RunCode("""
        Функция Ф(X: Запрос | Массив): Число
            Возврат Выбор X
                Когда Запрос => 1
                Когда Массив => 2
            КонецВыбора;
        КонецФункции
        """);
        Assert.Contains("ТипЗнч(X) = Тип(\"Запрос\")", code);
        Assert.Contains("ТипЗнч(X) = Тип(\"Массив\")", code);
    }

    [Fact]
    public void Platform_Reference_Type_Pattern_Is_Ok()
    {
        // Платформенный тип с точкой (`СправочникСсылка.X`) — тот же путь.
        var diags = Analyze("""
        Функция Ф(X: СправочникСсылка.Номенклатура | Число): Число
            Возврат Выбор X
                Когда СправочникСсылка.Номенклатура => 1
                Когда Число => 2
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }
}
