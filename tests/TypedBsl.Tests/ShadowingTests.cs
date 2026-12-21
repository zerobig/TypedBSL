using TypedBsl.Compiler;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// P4-25: переменная с именем функции модуля. В 1С позиция имени различает
/// сущности: <c>Р = …</c> — присваивание переменной, <c>Р(…)</c> — вызов метода,
/// поэтому <c>Р = Р(…)</c> (переменная + одноимённая функция) — легальный приём.
/// До фикса вывод типа возврата (P4-24b) делал из него «Нельзя присвоить
/// 'Соответствие' to '(?, ?, ?) => Соответствие'».
/// </summary>
public class ShadowingTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault().Run(module, isStrict: strict);
        return pipeline.Diagnostics;
    }

    // ───────────── Переменная затеняет функцию модуля ─────────────

    [Fact]
    public void Implicit_Var_With_Function_Name_Is_Ok()
    {
        // Реальный стиль 1С (БСП): служебная функция объявлена НИЖЕ вызывающей,
        // имя переменной совпадает с именем функции.
        var diags = Analyze("""
        Функция ДвоичныеДанныеФайлов(Знач ЕстьРеквизитТекущаяВерсия, Знач ПолноеИмя, Знач ПрисоединенныеФайлы) Экспорт

            РеквизитыРазрешенныхПрисоединенныхФайлов = РеквизитыРазрешенныхПрисоединенныхФайлов(ЕстьРеквизитТекущаяВерсия, ПолноеИмя, ПрисоединенныеФайлы);
            Возврат РеквизитыРазрешенныхПрисоединенныхФайлов.Количество();

        КонецФункции

        Функция РеквизитыРазрешенныхПрисоединенныхФайлов(ЕстьРеквизитТекущаяВерсия, ПолноеИмя, ПрисоединенныеФайлы)

                Возврат Новый Соответствие;

        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Implicit_Var_With_Function_Name_Twice_Is_Ok()
    {
        // Повторное присваивание: слева уже переменная, справа всё ещё функция.
        var diags = Analyze("""
        Функция Тест() Экспорт
            Р = Р();
            Р = Р();
            Ч: Число = Р.Количество();
        КонецФункции

        Функция Р()
            Возврат Новый Соответствие;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Implicit_Var_Keeps_Variable_Type_Not_Function_Type()
    {
        // После `Р = Р()` имя `Р` — переменная типа Соответствие, а не функция.
        var diags = Analyze("""
        Функция Тест() Экспорт
            Р = Р();
            Н: Число = Р;
        КонецФункции

        Функция Р()
            Возврат Новый Соответствие;
        КонецФункции
        """);
        var d = Assert.Single(diags);
        Assert.Contains("Нельзя присвоить", d.Message);
        Assert.Contains("Number", d.Message);
    }

    [Fact]
    public void Let_Form_Shadowing_Function_Is_Ok()
    {
        // let-форма объявления переменной с именем функции модуля.
        var diags = Analyze("""
        Функция Тест() Экспорт
            Р: Соответствие = Р();
            Ч: Число = Р.Количество();
        КонецФункции

        Функция Р() Экспорт
            Возврат Новый Соответствие;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Explicit_Var_Declaration_Shadowing_Function_Is_Ok()
    {
        var diags = Analyze("""
        Функция Тест() Экспорт
            Перем Р;
            Р = Р();
            Ч: Число = Р.Количество();
        КонецФункции

        Функция Р()
            Возврат Новый Соответствие;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Вызов `Р(...)` остаётся вызовом функции ─────────────

    [Fact]
    public void Call_After_Shadowing_Resolves_To_Function_Signature()
    {
        // Ошибка аргумента возможна, только если вызов разрешился в функцию
        // модуля (у переменной-числа сигнатуры нет).
        var diags = Analyze("""
        Функция Тест() Экспорт
            Р = 5;
            Ч = Р("строка");
        КонецФункции

        Функция Р(Х: Число): Число
            Возврат Х;
        КонецФункции
        """);
        var d = Assert.Single(diags);
        Assert.Contains("Аргумент 1", d.Message);
        Assert.Contains("Number", d.Message);
    }

    [Fact]
    public void Call_After_Shadowing_Keeps_Return_Type()
    {
        var diags = Analyze("""
        Функция Тест(): Число Экспорт
            Р = 5;
            Возврат Р();
        КонецФункции

        Функция Р(): Строка
            Возврат "x";
        КонецФункции
        """);
        var d = Assert.Single(diags);
        Assert.Contains("Тип возвращаемого значения", d.Message);
        Assert.Contains("String", d.Message);
    }

    [Fact]
    public void Parameter_Shadowing_Function_Call_Resolves_To_Function()
    {
        var diags = Analyze("""
        Функция Тест(Р: Число) Экспорт
            Ч = Р("строка");
        КонецФункции

        Функция Р(Х: Число): Число
            Возврат Х;
        КонецФункции
        """);
        var d = Assert.Single(diags);
        Assert.Contains("Аргумент 1", d.Message);
    }

    [Fact]
    public void Lambda_Variable_Shadowing_Function_Is_Called()
    {
        // Переменная с типом-функцией вызов ПЕРЕХВАТЫВАЕТ (в отличие от
        // переменной-значения): зовётся лямбда, а не одноимённая функция.
        var diags = Analyze("""
        Функция Тест(): Число Экспорт
            Ф: (Число) => Число = (x: Число) => x + 1;
            Возврат Ф(5);
        КонецФункции

        Функция Ф(): Строка
            Возврат "x";
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Верхний уровень модуля ─────────────

    [Fact]
    public void Module_Level_Var_With_Function_Name_Is_Error()
    {
        // В модуле переменная и метод делят одно пространство имён — затенять нечем.
        var diags = Analyze("""
        Р = Р();

        Функция Р()
            Возврат Новый Соответствие;
        КонецФункции
        """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("совпадает с именем функции модуля", d.Message);
    }

    [Fact]
    public void Module_Level_Let_With_Function_Name_Is_Error()
    {
        // `Р: Соответствие = Р();` на верхнем уровне разворачивается в переменную
        // модуля — коллизия с функцией сообщается про переменную и функцию.
        var diags = Analyze("""
        Р: Соответствие = Р();

        Функция Р()
            Возврат Новый Соответствие;
        КонецФункции
        """);
        var d = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, d.Severity);
        Assert.Contains("совпадает с именем переменной модуля", d.Message);
    }
}
