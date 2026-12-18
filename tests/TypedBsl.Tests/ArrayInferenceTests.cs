using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// Тесты flow-analysis вывода типа элемента массива: `Новый Массив` +
/// `Добавить(X)` → `Массив&lt;X&gt;` (P4-9).
/// </summary>
public class ArrayInferenceTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault().Run(module, isStrict: strict).Diagnostics;
    }

    [Fact]
    public void New_Array_Add_Infers_Element_Type()
    {
        // До P4-9: Arr.Получить(0) возвращал $Element (TypeVar) — несовместим с Число.
        var diags = Analyze("""
        Процедура Тест()
            Arr = Новый Массив;
            Arr.Добавить(5);
            N: Число = Arr.Получить(0);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void New_Array_Accumulate_In_Loop_Infers_Element()
    {
        var diags = Analyze("""
        Функция Собрать(Items: Массив<Число>): Массив<Число>
            Result = Новый Массив;
            Для Каждого X Из Items Цикл
                Result.Добавить(X);
            КонецЦикла;
            Возврат Result;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void New_Array_Mixed_Add_Infers_Union_Element()
    {
        // Тип элемента — union по всем Добавить (Число | Строка).
        var diags = Analyze("""
        Процедура Тест()
            Arr = Новый Массив;
            Arr.Добавить(5);
            Arr.Добавить("abc");
            V: Число | Строка = Arr.Получить(0);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void New_Array_Inference_Does_Not_Leak_Between_Functions()
    {
        // Одна и та же переменная «Arr» в двух функциях — вывод не должен протекать.
        var diags = Analyze("""
        Функция Первая(): Массив<Число>
            Arr = Новый Массив;
            Arr.Добавить(5);
            Возврат Arr;
        КонецФункции

        Функция Вторая(): Массив<Строка>
            Arr = Новый Массив;
            Arr.Добавить("abc");
            Возврат Arr;
        КонецФункции
        """);
        Assert.Empty(diags);
    }
}
