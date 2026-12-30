using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;
using Type = TypedBsl.Compiler.Semantics.Types.Type;

public class MapTypeTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    /// <summary>
    /// Тип значения первого присваивания в первой функции модуля — так тест
    /// проверяет сам вывод типа, а не только отсутствие диагностик.
    /// </summary>
    private static (Type? ValueType, IReadOnlyList<Diagnostic> Diags) AnalyzeWithType(
        string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var analyzer = new SemanticAnalyzer(strict: strict);
        var diags = analyzer.Analyze(module);

        var func = module.Declarations[0];
        var value = func.Body.Statements[0] switch
        {
            AssignmentStmtAst assign => assign.Value,
            LetStmtAst let => let.Initializer,
            var other => throw new InvalidOperationException($"Неожиданный узел: {other.GetType().Name}"),
        };
        return (analyzer.TryGetType(value.Span), diags);
    }

    private static (string Code, IReadOnlyList<Diagnostic> Diags) RunCode(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault().Run(module, isStrict: strict);
        var cg = new BslCodeGenerator().Generate(pipeline.FinalModule);
        return (cg.Code.Replace("\r\n", "\n"),
            pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    // ───────────── Парсинг / базовые формы ─────────────

    [Fact]
    public void Map_In_Parameter_Parses()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_In_Return_Parses()
    {
        var diags = Analyze("""
        Функция F(): Соответствие<Строка, Число>
            Возврат Новый Соответствие;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_In_Variable_Annotation_Parses()
    {
        var diags = Analyze("""
        Функция F()
            M: Соответствие<Строка, Число> = Новый Соответствие;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_With_Record_As_Value()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт

        Функция F(M: Соответствие<Строка, Point>): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_With_Record_As_Key()
    {
        // Ключ — не только строка (в отличие от Структуры).
        var diags = Analyze("""
        Record Point(X: Число) Экспорт

        Функция F(M: Соответствие<Point, Строка>): Число
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Совместимость ─────────────

    [Fact]
    public void Map_Compatible_With_Same_Types()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Возврат M.Количество();
        КонецФункции

        Функция G(): Число
            N: Соответствие<Строка, Число> = Новый Соответствие;
            Возврат F(N);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Incompatible_With_Different_Key()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Возврат 0;
        КонецФункции

        Функция G(): Число
            N: Соответствие<Число, Число> = Новый Соответствие;
            Возврат F(N);
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Map_Incompatible_With_Different_Value()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Возврат 0;
        КонецФункции

        Функция G(): Число
            N: Соответствие<Строка, Строка> = Новый Соответствие;
            Возврат F(N);
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Named_Soответствие_Compatible_With_Map()
    {
        // Аналог Массив ↔ ArrayType: аннотация без параметров
        // принимает параметризованный.
        var diags = Analyze("""
        Функция F(M: Соответствие): Число
            Возврат M.Количество();
        КонецФункции

        Функция G(): Число
            N: Соответствие<Строка, Число> = Новый Соответствие;
            Возврат F(N);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Compatible_With_Named_Soответствие()
    {
        // Новый Соответствие → NamedType("Соответствие") —
        // присваивается в MapType-аннотацию.
        var diags = Analyze("""
        Функция F(): Число
            M: Соответствие<Строка, Число> = Новый Соответствие;
            Возврат M.Количество();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Ковариантность ─────────────

    [Fact]
    public void Map_Covariant_Key()
    {
        // MapType<Число, Строка> ⊑ MapType<Число | Строка, Строка>
        var diags = Analyze("""
        Функция F(M: Соответствие<Число | Строка, Булево>): Булево
            Возврат Истина;
        КонецФункции

        Функция G(): Булево
            N: Соответствие<Число, Булево> = Новый Соответствие;
            Возврат F(N);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Covariant_Value()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число | Строка>): Булево
            Возврат Истина;
        КонецФункции

        Функция G(): Булево
            N: Соответствие<Строка, Число> = Новый Соответствие;
            Возврат F(N);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Not_Contravariant()
    {
        // MapType<Число|Строка, V> НЕ совместим с MapType<Число, V>
        var diags = Analyze("""
        Функция F(M: Соответствие<Число, Булево>): Булево
            Возврат Истина;
        КонецФункции

        Функция G(): Булево
            N: Соответствие<Число | Строка, Булево> = Новый Соответствие;
            Возврат F(N);
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Для Каждого по Map ─────────────

    [Fact]
    public void ForEach_Over_Map_KeyValue_Struct()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Сумма: Число = 0;
            Для Каждого Пара Из M Цикл
                Сумма = Сумма + Пара.Значение;
            КонецЦикла;
            Возврат Сумма;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ForEach_Over_Map_Key_Is_Typed()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Строка
            Результат: Строка = "";
            Для Каждого Пара Из M Цикл
                Результат = Результат + Пара.Ключ;
            КонецЦикла;
            Возврат Результат;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ForEach_Over_Map_Wrong_Key_Usage_Is_Error()
    {
        // Пара.Ключ: Строка, Пара.Ключ * 2 — String * Number → Error
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Для Каждого Пара Из M Цикл
                Возврат Пара.Ключ * 2;
            КонецЦикла;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Платформенные методы ─────────────

    [Fact]
    public void Map_Count_Returns_Number()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Возврат M.Количество();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Insert_Checks_Key_And_Value_Types()
    {
        // P2-7: Вставить(K, V) — K и V берутся из Соответствие<K, V>.
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>)
            M.Вставить("ключ", 42);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Insert_Wrong_Key_Type_Is_Error()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>)
            M.Вставить(42, 42);
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Map_Get_Returns_Value_Type()
    {
        // P2-7: M.Получить(k) → V (значение Соответствие<K, V>).
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Возврат M.Получить("x");
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Get_Returns_Value_Type_Mismatch_Is_Error()
    {
        // P2-7: Число не присваивается в Строку (раньше было permissive Unknown).
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Строка
            Возврат M.Получить("x");
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Generics ─────────────

    [Fact]
    public void Generic_Map_Type_Inference()
    {
        var diags = Analyze("""
        Функция Get<K, V>(M: Соответствие<K, V>, K1: K): V
            Возврат M.Получить(K1);
        КонецФункции

        Функция F(): Число
            N: Соответствие<Строка, Число> = Новый Соответствие;
            Возврат Get(N, "key");
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Inside_Generic_Args()
    {
        var diags = Analyze("""
        Функция F(M: Массив<Соответствие<Строка, Число>>): Число
            Возврат M.Количество();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Union с MapType ─────────────

    [Fact]
    public void Map_In_Union_Parses()
    {
        var diags = Analyze("""
        Функция F(X: Соответствие<Строка, Число> | Неопределено): Число
            Если X <> Неопределено Тогда
                Возврат X.Количество();
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Несовместимость с Массив ─────────────

    [Fact]
    public void Map_Not_Compatible_With_Array()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Возврат 0;
        КонецФункции

        Функция G(): Число
            N: Массив<Число> = [1, 2, 3];
            Возврат F(N);
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Конвейер по карте (P2-3b) ─────────────
    //
    // Элемент `Соответствие<K, V>` при обходе — `КлючИЗначение{K, V}`, поэтому
    // интринсики `Преобразовать`/`Фильтр`/`Свернуть`/`ДляКаждого` типизируют
    // лямбду тем же типом, что и `Для Каждого` по карте.
    // Результат `Преобразовать`/`Фильтр` — всегда `Массив`: и inline-, и
    // runtime-хелперы кодогенератора собирают `Новый Массив` (типов в
    // кодогенераторе нет by design), поэтому `Фильтр(М, …)` даёт
    // `Массив<КлючИЗначение{K, V}>`, а не новую карту.

    [Fact]
    public void Map_Transform_Value_Result_Is_Array_Of_Value()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Массив<Число>
            Возврат Преобразовать(M, П => П.Значение);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Transform_Key_Result_Is_Array_Of_Key()
    {
        // UFCS-форма `.Преобразовать(…)` разворачивается в тот же интринсик.
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Массив<Строка>
            Возврат M.Преобразовать(П => П.Ключ);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Transform_Lambda_Param_Is_KeyAndValue()
    {
        // Дискриминатор: параметр лямбды — КлючИЗначение{Строка, Число},
        // а не «Любое» — иначе `П.Ключ * 2` не дало бы ошибки.
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Массив<Число>
            Возврат Преобразовать(M, П => П.Ключ * 2);
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Map_Filter_Predicate_Sees_KeyAndValue()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Позитивные = M.Фильтр(П => П.Значение > 0);
            Возврат Позитивные.Количество();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Filter_Predicate_Must_Return_Boolean()
    {
        // П.Значение — Число, а не «Любое»: предикат обязан быть Булево.
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>)
            Отобранные = Фильтр(M, П => П.Значение);
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("Предикат Фильтр должен возвращать Булево"));
    }

    [Fact]
    public void Map_Filter_Result_Is_Array_Of_KeyAndValue()
    {
        // Функциональная форма: `AnalyzeWithType` зовёт семантику напрямую,
        // без UFCS-прохода, который разворачивает `M.Фильтр(…)`.
        var (type, diags) = AnalyzeWithType("""
        Функция F(M: Соответствие<Строка, Число>)
            Отобранные = Фильтр(M, П => П.Значение > 0);
        КонецФункции
        """);
        Assert.Empty(diags);
        Assert.Equal(Type.Array(new KeyAndValueType(Type.String, Type.Number)), type);
    }

    [Fact]
    public void Map_Filter_Codegen_Uses_Array_Helper()
    {
        // Рантайм-хелпер `Фильтр` один для всех коллекций: обход `Для Каждого`
        // по `Соответствие` даёт `КлючИЗначение`, а результат — `Массив`.
        var (code, diags) = RunCode("""
        Функция F(M: Соответствие<Строка, Число>)
            Отобранные = M.Фильтр(П => П.Значение > 0);
            Возврат Отобранные.Количество();
        КонецФункции
        """);
        Assert.Empty(diags);
        Assert.Contains("Отобранные = __typedbsl_filter_0(M);", code);
        Assert.Contains("Функция __typedbsl_filter_0(__arr)", code);
        Assert.Contains("Если __el.Значение > 0 Тогда", code);
        Assert.Contains("__res = Новый Массив;", code);
    }

    [Fact]
    public void Map_Reduce_Folds_Values()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Возврат Свернуть(M, (Акк, П) => Акк + П.Значение, 0);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Reduce_Return_Type_Mismatch_Is_Error()
    {
        // Аккумулятор — Число, а лямбда возвращает П.Ключ (Строка).
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Возврат Свернуть(M, (Акк, П) => П.Ключ, 0);
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("Свернуть должна возвращать 'Число'"));
    }

    [Fact]
    public void Map_ForEach_Intrinsic_Param_Is_KeyAndValue()
    {
        var diags = Analyze("""
        Процедура F(M: Соответствие<Строка, Число>)
            Ключи: Массив<Строка> = Новый Массив;
            ДляКаждого(M, П => Ключи.Добавить(П.Ключ));
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_ForEach_Intrinsic_Rejects_Value_Returning_Lambda()
    {
        // Дискриминатор типизации: П.Значение — Число, а `ДляКаждого` ждёт
        // лямбду без возврата значения.
        var diags = Analyze("""
        Процедура F(M: Соответствие<Строка, Число>)
            ДляКаждого(M, П => П.Значение);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("ДляКаждого ожидает лямбду без возврата значения"));
    }
}
