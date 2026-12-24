using TypedBsl.Compiler;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// BSL-совместимость экспортного API: функция-значение в сигнатуре экспортной
/// функции из обычного BSL не вызывается — предупреждаем автора библиотеки
/// (правило <c>bsl-api-function-value</c>, идёт и без <c>--lint</c>).
/// </summary>
public class BslApiLintTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict, sourceText: source).Diagnostics;
    }

    private static int ApiWarnings(IReadOnlyList<Diagnostic> diags)
        => diags.Count(d => d.Code == LintRuleCodes.BslApiFunctionValue
            && d.Severity == DiagnosticSeverity.Warning);

    [Fact]
    public void Exported_Function_With_Function_Param_Is_Warning()
    {
        var diags = Analyze("""
        Функция Применить(Ф: (Число) => Число, Значение: Число): Число Экспорт
            Возврат Ф(Значение);
        КонецФункции
        """);

        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.BslApiFunctionValue
            && d.Severity == DiagnosticSeverity.Warning
            && d.Message.Contains("'Применить' принимает функциональное значение (параметр 'Ф')"));
    }

    [Fact]
    public void Exported_Function_With_Function_In_Array_Is_Warning()
    {
        var diags = Analyze("""
        Функция Правила(Набор: Массив<(Число) => Число>): Число Экспорт
            Возврат Набор.Количество();
        КонецФункции
        """);

        Assert.Equal(1, ApiWarnings(diags));
    }

    [Fact]
    public void Exported_Function_Returning_Function_Is_Warning()
    {
        var diags = Analyze("""
        Функция СделатьУдвоитель(): (Число) => Число Экспорт
            Возврат (Х) => Х * 2;
        КонецФункции
        """);

        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.BslApiFunctionValue
            && d.Message.Contains("'СделатьУдвоитель' возвращает функциональное значение"));
    }

    [Fact]
    public void NonExported_Function_No_Warning()
    {
        var diags = Analyze("""
        Функция Применить(Ф: (Число) => Число, Значение: Число): Число
            Возврат Ф(Значение);
        КонецФункции
        """);

        Assert.Equal(0, ApiWarnings(diags));
    }

    [Fact]
    public void Exported_Function_Without_Function_Types_No_Warning()
    {
        var diags = Analyze("""
        Функция Удвоить(Значение: Число): Число Экспорт
            Возврат Значение * 2;
        КонецФункции
        """);

        Assert.Equal(0, ApiWarnings(diags));
    }

    [Fact]
    public void Warning_Can_Be_Suppressed_By_Control_Comment()
    {
        var diags = Analyze("""
        // typedbsl-lint-disable-next-line bsl-api-function-value
        Функция Применить(Ф: (Число) => Число, Значение: Число): Число Экспорт
            Возврат Ф(Значение);
        КонецФункции
        """);

        Assert.Equal(0, ApiWarnings(diags));
    }

    [Fact]
    public void Alias_With_Function_Type_Param_Is_Warning()
    {
        // Z8: `Ф: Правило` при `Псевдоним Правило = (Любое) => Любое` — тот же
        // функциональный тип, что и явная запись `(Любое) => Любое`.
        var diags = Analyze("""
        Псевдоним Правило = (Любое) => Любое Экспорт;

        Функция Принять(Ф: Правило, Значение: Любое): Любое Экспорт
            Возврат Ф(Значение);
        КонецФункции
        """);

        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.BslApiFunctionValue
            && d.Severity == DiagnosticSeverity.Warning
            && d.Message.Contains("'Принять' принимает функциональное значение (параметр 'Ф')"));
    }

    [Fact]
    public void Alias_With_Function_Type_Return_Is_Warning()
    {
        var diags = Analyze("""
        Псевдоним Правило = (Любое) => Любое Экспорт;

        Функция Взять(): Правило Экспорт
            Возврат (Х) => Х;
        КонецФункции
        """);

        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.BslApiFunctionValue
            && d.Message.Contains("'Взять' возвращает функциональное значение"));
    }

    [Fact]
    public void Alias_Chain_And_Generic_Alias_Are_Expanded()
    {
        // Алиас через алиас (`НаборПравил` → `Массив<Правило>`) и generic-алиас
        // (`Обёртка<Правило>`); одноимённый параметр типа не считается алиасом.
        var diags = Analyze("""
        Псевдоним Правило = (Любое) => Любое Экспорт;
        Псевдоним НаборПравил = Массив<Правило> Экспорт;
        Псевдоним Обёртка<Т> = {Осно: Т} Экспорт;

        Функция Принять(Ф: НаборПравил): Число Экспорт
            Возврат Ф.Количество();
        КонецФункции

        Функция ПринятьОбёртку(Ф: Обёртка<Правило>): Число Экспорт
            Возврат Ф.Количество();
        КонецФункции
        """);

        Assert.Equal(2, ApiWarnings(diags));
    }

    [Fact]
    public void Alias_Without_Function_Type_No_Warning()
    {
        var diags = Analyze("""
        Псевдоним Пусто = Неопределено Экспорт;
        Псевдоним Имя = Строка Экспорт;
        Псевдоним Пара = {Имя: Имя, Пусто: Пусто} Экспорт;

        Функция Принять(П: Пара): Число Экспорт
            Возврат 0;
        КонецФункции
        """);

        Assert.Equal(0, ApiWarnings(diags));
    }

    [Fact]
    public void Cyclic_Alias_Does_Not_Hang()
    {
        // Прямой цикл в алиасах — уже ошибка семантики; линтер не должен
        // зацикливаться (своё предупреждение он выдаёт вместе с ней).
        var diags = Analyze("""
        Псевдоним А = Б Экспорт;
        Псевдоним Б = А Экспорт;

        Функция Принять(Ф: А): Число Экспорт
            Возврат 0;
        КонецФункции
        """);

        Assert.Equal(0, ApiWarnings(diags));
    }
}
