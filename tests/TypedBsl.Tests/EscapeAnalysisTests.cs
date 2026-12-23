using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Lowering;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class EscapeAnalysisTests
{
    private static LambdaClassification Classify(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var context = new PassContext();
        var result = new EscapeAnalysisPass().Run(module, context);
        Assert.Empty(result.Diagnostics);
        return context.Get<LambdaClassification>()!;
    }

    private static LambdaMode ModeOfFirst(string source)
        => Classify(source).Modes.Values.Single();

    // ───────────── INLINE ─────────────

    [Fact]
    public void Lambda_In_Map_Arg_Is_Inline()
        => Assert.Equal(LambdaMode.Inline, ModeOfFirst("Р = Преобразовать(А, x => x * 2);"));

    [Fact]
    public void Lambda_In_Filter_Arg_Is_Inline()
        => Assert.Equal(LambdaMode.Inline, ModeOfFirst("Р = Фильтр(А, x => x > 0);"));

    [Fact]
    public void Lambda_In_Reduce_Arg_Is_Inline()
        => Assert.Equal(LambdaMode.Inline, ModeOfFirst("Р = Свернуть(А, (acc, x) => acc + x, 0);"));

    [Fact]
    public void Lambda_In_User_HoF_Arg_Is_Inline()
    {
        var mode = ModeOfFirst("""
        Функция Применить(Ф: (Число) => Число, X: Число): Число
            Возврат Ф(X);
        КонецФункции
        Р = Применить(x => x * 2, 5);
        """);
        Assert.Equal(LambdaMode.Inline, mode);
    }

    [Fact]
    public void Lambdas_Passed_To_HoF_Closing_Over_Params_Are_Escape()
    {
        var c = Classify("""
        Функция Compose(F: (Число) => Число, G: (Число) => Число): (Число) => Число
            Возврат x => F(G(x));
        КонецФункции
        Р = Compose(x => x + 1, x => x * 2);
        """);
        // R1: тело Compose захватывает функциональные параметры F и G в лямбду,
        // то есть значения экранируются. Инлайнить их нельзя — все 3 лямбды escape
        // (2 аргумента Compose + 1 в возврате).
        Assert.Equal(3, c.Modes.Count);
        Assert.Equal(0, c.Modes.Values.Count(m => m == LambdaMode.Inline));
        Assert.Equal(3, c.Modes.Values.Count(m => m == LambdaMode.Escape));
    }

    // ───────────── ESCAPE ─────────────

    [Fact]
    public void Lambda_In_Assignment_Is_Escape()
        => Assert.Equal(LambdaMode.Escape, ModeOfFirst("Перем Ф: (Число) => Число; Ф = x => x * 2;"));

    [Fact]
    public void Lambda_In_Return_Is_Escape()
    {
        var mode = ModeOfFirst("""
        Функция СделатьУдвоитель(): (Число) => Число
            Возврат x => x * 2;
        КонецФункции
        """);
        Assert.Equal(LambdaMode.Escape, mode);
    }

    [Fact]
    public void Lambda_In_New_Args_Is_Escape()
        => Assert.Equal(LambdaMode.Escape, ModeOfFirst("С = Новый Структура(\"f\", x => x * 2);"));

    [Fact]
    public void Lambda_In_NonHoF_Arg_Is_Escape()
    {
        var mode = ModeOfFirst("""
        Функция Обычная(X: Число): Число
            Возврат X;
        КонецФункции
        Р = Обычная(x => x * 2);
        """);
        Assert.Equal(LambdaMode.Escape, mode);
    }

    [Fact]
    public void Lambda_As_Arg_To_Unknown_Callee_Is_Escape()
        => Assert.Equal(LambdaMode.Escape, ModeOfFirst("Р = Ф(x => x * 2);"));

    [Fact]
    public void Lambda_As_Binary_Operand_Is_Escape()
        => Assert.Equal(LambdaMode.Escape, ModeOfFirst("Р = (x => x * 2) = Ф;"));

    // ───────────── вложенность ─────────────

    [Fact]
    public void Nested_Inner_Lambda_In_Inline_Outer_Is_Inline_Too()
    {
        var c = Classify("Р = Преобразовать(А, x => Преобразовать(x, y => y + 1));");
        Assert.Equal(2, c.Modes.Count);
        Assert.All(c.Modes.Values, m => Assert.Equal(LambdaMode.Inline, m));
    }

    [Fact]
    public void Inner_Lambda_Inside_Escape_Outer_Classified_By_Own_Parent()
    {
        var c = Classify("""
    Перем Ф: (Число) => Число;
    Ф = x => Преобразовать(А, y => y + x);
    """);
        var modes = ModesInSourceOrder(c);
        Assert.Equal(2, modes.Count);
        Assert.Equal(LambdaMode.Escape, modes[0]);
        Assert.Equal(LambdaMode.Inline, modes[1]);
    }

    [Fact]
    public void Walker_Descends_Into_Ternary_Branches()
    {
        // Главное, что мы здесь проверяем: обходчик заходит во все три ветви
        // тернарного оператора. Лямбды в HoF-аргументах внутри ветвей должны
        // классифицироваться как Inline — как если бы тернарника не было.
        //
        // Форма гарантированно парсится: каждая ветвь — обычный вызов HoF,
        // лямбда в тернарнике напрямую не участвует.
        var c = Classify(
            "Р = ?(Истина, Преобразовать(А, x => x + 1), Преобразовать(Б, y => y - 1));");

        Assert.Equal(2, c.Modes.Count);
        Assert.All(c.Modes.Values, m => Assert.Equal(LambdaMode.Inline, m));
    }

    [Fact]
    public void Lambdas_As_Ternary_Branches_Are_Escape()
    {
        // Лямбды-ветви тернарного оператора — не аргументы HoF → Escape.
        // Синтаксис: ?(cond, then, else), а не C-style ? : .
        //
        // NB: если парсер не принимает лямбду в позиции ветви тернарника —
        // этот тест надо отключить. Вопрос «должен ли `?(..., лямбда, лямбда)`
        // парситься» — отдельный от escape-анализа; если ответ «нет»,
        // это ограничение синтаксиса, а не анализa. Тогда здесь оставляем
        // только Walker_Descends_Into_Ternary_Branches — его достаточно,
        // чтобы гарантировать, что анализ не «теряет» тернарники.
        var c = Classify("Р = ?(Истина, x => x + 1, x => x - 1);");

        Assert.Equal(2, c.Modes.Count);
        Assert.All(c.Modes.Values, m => Assert.Equal(LambdaMode.Escape, m));
    }

    private static IReadOnlyList<LambdaMode> ModesInSourceOrder(LambdaClassification c)
    => c.Modes
        .OrderBy(kv => kv.Key.Line)
        .ThenBy(kv => kv.Key.Column)
        .Select(kv => kv.Value)
        .ToList();
}
