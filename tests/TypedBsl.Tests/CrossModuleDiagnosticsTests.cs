using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class CrossModuleDiagnosticsTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = false)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    [Fact]
    public void Lambda_In_Unknown_Object_Method_Is_Warning()
    {
        // `Отдел.МаксимальныйПоТ(...)` — Отдел: ArrayType из cross-module вызова.
        // UFCS не развернул, лямбда в аргументе → warning.
        var diags = Analyze("""
        Функция СамыйМолодой(Dept: Строка): Структура
            Отдел: Массив = ВОтделе(Dept);
            Возврат Отдел.МаксимальныйПоТ(s => -s.Age);
        КонецФункции
        """);
        var d = diags.Single(x => x.Message.Contains("Межмодульная функция высшего порядка"));
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
    }

    [Fact]
    public void Lambda_In_Unknown_Object_Method_Is_Error_In_Strict()
    {
        var diags = Analyze("""
        Функция СамыйМолодой(Dept: Строка): Структура
            Отдел: Массив = ВОтделе(Dept);
            Возврат Отдел.МаксимальныйПоТ(s => -s.Age);
        КонецФункции
        """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Межмодульная функция высшего порядка"));
    }

    [Fact]
    public void Platform_Method_Without_Lambda_Has_No_Warning()
    {
        // arr.Добавить(1) — платформенный, без лямбды. Не тревожимся.
        var diags = Analyze("""
        Процедура Тест()
            Arr: Массив = Новый Массив;
            Arr.Добавить(1);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Intrinsic_Via_Ufcs_Has_No_Warning()
    {
        // arr.Преобразовать(f) — UFCS разворачивает в интринсик, никакой cross-module
        var diags = Analyze("""
        Функция Тест(): Массив
            Arr: Массив = [1, 2, 3];
            Возврат Arr.Преобразовать(x => x * 2);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Method_On_Typed_Struct_Without_Field_Is_Error()
    {
        // {Name: "x"}.Метод() — нет поля, не HasUnknownFields, не лямбда → ошибка
        var diags = Analyze("""
        Процедура Тест()
            P = {Name: "x"};
            P.Метод();
        КонецПроцедуры
        """, strict: true);
        Assert.Contains(diags, d =>
            d.Message.Contains("не имеет метода 'Метод'"));
    }

    [Fact]
    public void Method_On_Dynamic_Struct_Has_No_Warning()
    {
        // Перем X: Структура; X.ЛюбойМетод() — динамика, не проверяем
        var diags = Analyze("""
        Процедура Тест()
            Перем P: Структура;
            P.ЛюбойМетод();
        КонецПроцедуры
        """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Lambda_In_Typed_Struct_Method_Is_Error()
    {
        var diags = Analyze("""
    Процедура Тест()
        P = {Name: "x"};
        P.Метод(x => x);
    КонецПроцедуры
    """);
        Assert.Contains(diags, d => d.Message.Contains("Межмодульная функция высшего порядка"));
    }

    [Fact]
    public void Struct_Platform_Method_Has_No_Warning()
    {
        // {Name: "x"}.Получить("Name") — Получить это платформенный метод Структуры
        var diags = Analyze("""
    Процедура Тест()
        P = {Name: "x"};
        V = P.Получить("Name");
    КонецПроцедуры
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Struct_Platform_Method_With_Lambda_Has_No_CrossModule_Warning()
    {
        // Платформенный метод + лямбда в аргументе — не наша проблема, пропускаем
        var diags = Analyze("""
    Процедура Тест()
        P = {Name: "x"};
        P.Свойство("Name", x => x);
    КонецПроцедуры
    """, strict: true);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Межмодульная функция высшего порядка"));
    }

    [Fact]
    public void Non_Platform_Method_On_Struct_Without_Field_Is_Error()
    {
        var diags = Analyze("""
    Процедура Тест()
        P = {Name: "x"};
        P.ПроизвольныйМетод();
    КонецПроцедуры
    """, strict: true);
        Assert.Contains(diags, d => d.Message.Contains("не имеет метода 'ПроизвольныйМетод'"));
    }
}
