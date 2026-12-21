using TypedBsl.Compiler;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class TypeInferenceTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);

        // Через пайплайн: UfcsDesugar → SemanticAnalyze. Иначе
        // `arr.Преобразовать(f)` не превратится в `Преобразовать(arr, f)`,
        // и TypeOfIntrinsicCall не сработает.
        var pipeline = CompilationPipeline.CreateDefault().Run(module, isStrict: strict);
        return pipeline.Diagnostics;
    }

    [Fact]
    public void Implicit_Var_Infers_Type_From_First_Assignment()
    {
        var diags = Analyze("X = 5; Р = X + 1;");
        Assert.Empty(diags);
    }

    [Fact]
    public void Strict_Mutation_To_Different_Type_Is_Error()
    {
        var diags = Analyze("""
        X = 5;
        X = "hello";
        """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void NonStrict_Mutation_To_Different_Type_Is_Warning()
    {
        var diags = Analyze("""
    X = 5;
    X = "hello";
    """, strict: false);
        var d = diags.First(x => x.Message.Contains("Нельзя присвоить"));
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
    }

    [Fact]
    public void Declared_Var_With_Same_Type_Mutation_Ok()
    {
        var diags = Analyze("""
        Перем X: Число;
        X = 5;
        X = 10;
        """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Declared_Var_Without_Type_Accepts_Anything()
    {
        var diags = Analyze("""
        Перем X;
        X = 5;
        X = "hello";
        """, strict: true);
        Assert.Empty(diags);
    }

    // ───────────── ArrayType ─────────────

    [Fact]
    public void Array_Literal_With_Numbers_Is_Compatible_With_Massiv_Param()
    {
        var diags = Analyze("""
    Функция F(A: Массив)
    КонецФункции
    F([1, 2, 3]);
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Array_Literal_Assigned_To_Declared_Massiv_Is_Ok()
    {
        var diags = Analyze("""
    Перем X: Массив;
    X = [1, 2, 3];
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Array_Literal_Assigned_To_Number_Is_Error()
    {
        var diags = Analyze("""
    Перем X: Число;
    X = [1, 2, 3];
    """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void Empty_Array_Literal_Is_Compatible_With_Massiv_Param()
    {
        var diags = Analyze("""
    Функция F(A: Массив)
    КонецФункции
    F([]);
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Array_Literal_With_Mixed_Elements_Is_Error_In_Strict()
    {
        var diags = Analyze("X = [1, \"a\"];", strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("несовместимых типов"));
    }

    [Fact]
    public void Array_Literal_With_Mixed_Elements_Is_Warning_In_NonStrict()
    {
        var diags = Analyze("X = [1, \"a\"];", strict: false);
        var d = diags.First(x => x.Message.Contains("несовместимых типов"));
        Assert.Equal(DiagnosticSeverity.Warning, d.Severity);
    }

    [Fact]
    public void Nested_Array_Literal_Infers_Deep_Type()
    {
        // [[1, 2], [3, 4]] → Массив<Массив<Число>>
        var diags = Analyze("""
    Перем X: Массив;
    X = [[1, 2], [3, 4]];
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Indexing_Array_Literal_Yields_Element_Type()
    {
        // [1, 2, 3][0] → Number, Number + Number → Number
        var diags = Analyze("""
    Перем X: Число;
    X = [1, 2, 3][0] + 1;
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Indexing_String_Array_Gives_String_Not_Number()
    {
        var diags = Analyze("""
    Перем X: Число;
    X = ["a", "b"][0] + 1;
    """, strict: true);
        // ["a", "b"][0] → Строка, Строка + Число → Строка (1С конкатенация),
        // Строка несовместима с Число → Error
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Нельзя присвоить"));
    }

    // ───────────── Intrinsics + ArrayType ─────────────

    [Fact]
    public void Map_Lambda_Param_Gets_Element_Type()
    {
        // x: Number, x * 2: Number, результат ArrayType(Number)
        var diags = Analyze("""
    Перем Y: Массив;
    Y = [1, 2, 3].Преобразовать(x => x * 2);
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Filter_Predicate_Gets_Element_Type()
    {
        // x: Number, x > 0: Boolean — валидный предикат
        var diags = Analyze("""
    Перем Y: Массив;
    Y = [1, 2, 3].Фильтр(x => x > 0);
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Reduce_Accumulator_And_Element_Types_Inferred()
    {
        // acc: Number (из init=0), x: Number, результат Number
        var diags = Analyze("""
    Перем S: Число;
    S = [1, 2, 3].Свернуть((acc, x) => acc + x, 0);
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Result_Assigned_To_Number_Is_Error()
    {
        // ArrayType(Number) несовместим с Число
        var diags = Analyze("""
    Перем X: Число;
    X = [1, 2, 3].Преобразовать(x => x * 2);
    """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void Filter_Predicate_Returning_Number_Is_Error()
    {
        // x: Number, но предикат возвращает Number, а не Boolean
        var diags = Analyze("""
    Перем Y: Массив;
    Y = [1, 2, 3].Фильтр(x => x);
    """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Предикат"));
    }

    [Fact]
    public void Map_Explicit_Lambda_Param_Incompatible_With_Element_Is_Error()
    {
        // Явная аннотация (x: Строка), но элемент массива Number
        var diags = Analyze("""
    Перем Y: Массив;
    Y = [1, 2, 3].Преобразовать((x: Строка) => x);
    """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Параметр лямбды"));
    }

    [Fact]
    public void Map_On_String_Array_Infers_String_Element()
    {
        // x: String, x + "!": String, результат ArrayType(String)
        var diags = Analyze("""
    Перем Y: Массив;
    Y = ["a", "b"].Преобразовать(x => x + "!");
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Reduce_Init_Number_Predicate_Returns_String_Is_Error()
    {
        // init=0 (Number), но лямбда возвращает String
        var diags = Analyze("""
    Перем S: Число;
    S = [1, 2, 3].Свернуть((acc, x) => "oops", 0);
    """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Свернуть"));
    }

    [Fact]
    public void Chained_Intrinsics_Preserve_Element_Type()
    {
        // Преобразовать → ArrayType(Number), Фильтр на нём → x: Number, Boolean
        var diags = Analyze("""
    Перем Y: Массив;
    Y = [1, 2, 3].Преобразовать(x => x * 2).Фильтр(x => x > 0);
    """, strict: true);
        Assert.Empty(diags);
    }

    [Fact]
    public void Chained_Intrinsics_With_Type_Change_Propagate()
    {
        // Преобразовать → ArrayType(String), Фильтр на нём → x: String
        // String > 0 — синтаксически ок (1С), но семантически странно.
        // Мы не проверяем сравнения по типам — только то, что предикат Boolean.
        var diags = Analyze("""
    Перем Y: Массив;
    Y = [1, 2, 3].Преобразовать(x => "v" + x).Фильтр(s => СтрДлина(s) > 0);
    """, strict: true);
        // СтрДлина(s) → Unknown (платформенная), Unknown > 0 → Boolean — ок
        Assert.Empty(diags);
    }

    [Fact]
    public void Return_Type_Inferred_From_Returned_Variable()
    {
        // Функция без явной аннотации: тип возврата выводится из `Возврат в`.
        var diags = Analyze("""
        Функция А()
            в = 1;
            Возврат в;
        КонецФункции

        Б: Строка = А();
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Return_Type_Inferred_Union()
    {
        var diags = Analyze("""
        Функция А(Флаг: Булево)
            Если Флаг Тогда
                Возврат 1;
            Иначе
                Возврат "s";
            КонецЕсли;
        КонецФункции

        Б: Булево = А(Истина);
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Return_Type_Inferred_Matches_Number()
    {
        var diags = Analyze("""
        Функция А()
            в = 1;
            Возврат в;
        КонецФункции

        Б: Число = А();
        """);
        Assert.Empty(diags);
    }

    // ───────────── P4-24b: forward reference (служебные — ниже экспортных) ─────────────

    [Fact]
    public void Return_Type_Inferred_Forward_Reference_Helper_Below()
    {
        // В 1С служебные функции лежат ПОД экспортными: вызов идёт «вверх» по
        // тексту модуля. Тип возврата Помощник выводится до проверки Основной.
        var diags = Analyze("""
        Функция Основная()
            Возврат Помощник();
        КонецФункции

        Функция Помощник()
            Возврат 42;
        КонецФункции

        Б: Строка = Основная();
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void Return_Type_Inferred_Forward_Reference_Matches_Number()
    {
        var diags = Analyze("""
        Функция Основная()
            Возврат Помощник();
        КонецФункции

        Функция Помощник()
            Возврат 42;
        КонецФункции

        Б: Число = Основная();
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Return_Type_Inferred_Forward_Reference_Chain()
    {
        // Цепочка вызовов «вверх»: Основная → Средняя → Помощник, все без аннотаций.
        var diags = Analyze("""
        Функция Основная()
            Возврат Средняя();
        КонецФункции

        Функция Средняя()
            Возврат Помощник();
        КонецФункции

        Функция Помощник()
            Возврат "s";
        КонецФункции

        Б: Число = Основная();
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void Return_Type_Inferred_Forward_Reference_Keeps_Optional_Params()
    {
        // Служебная функция без аннотации возврата объявлена НИЖЕ; вызов выше
        // пропускает optional-параметр — счётчик optional не должен потеряться
        // при подстановке выведенного типа возврата в сигнатуру.
        var diags = Analyze("""
        Функция Вызывающая(): Число
            Возврат Помощник(1, );
        КонецФункции

        Функция Помощник(А: Число, Б: Число = 2)
            Возврат А + Б;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Return_Type_Inferred_Mutual_Recursion_Terminates()
    {
        // Взаимная рекурсия без аннотаций: fixpoint обязан сойтись (не зациклиться),
        // типы выводятся по «Возврат 0».
        var diags = Analyze("""
        Функция А(Н: Число)
            Если Н > 0 Тогда
                Возврат Б(Н - 1);
            КонецЕсли;
            Возврат 0;
        КонецФункции

        Функция Б(Н: Число)
            Если Н > 0 Тогда
                Возврат А(Н - 1);
            КонецЕсли;
            Возврат 0;
        КонецФункции

        В: Строка = А(1);
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void Return_Type_Inferred_Silent_Pass_Does_Not_Duplicate_Diagnostics()
    {
        // Тихий проход вывода типов не должен добавлять диагностик: каждая
        // ошибка тела функции репортируется ровно один раз (основным проходом).
        var diags = Analyze("""
        Функция Основная()
            Возврат Помощник();
        КонецФункции

        Функция Помощник()
            Х: Число = "s";
            Возврат 1;
        КонецФункции
        """);
        Assert.Equal(1, diags.Count(d => d.Message.Contains("Нельзя присвоить")));
    }


    // ───────────── Тип параметра из значения по умолчанию ─────────────

    [Fact]
    public void Param_DefaultValue_Infers_Number()
    {
        var diags = Analyze("""
        Функция А(Знач В = 1): Число
            Возврат В;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Param_DefaultValue_TypeMismatch_Is_Error()
    {
        // В = 1 → Число; Возврат Число в Строка → ошибка.
        var diags = Analyze("""
        Функция А(Знач В = 1): Строка
            Возврат В;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Param_DefaultValue_Infers_Boolean()
    {
        var diags = Analyze("""
        Функция А(Знач Флаг = Истина): Булево
            Возврат Флаг;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Param_DefaultValue_Incompatible_Is_Error()
    {
        // Значение по умолчанию 1 (Число) несовместимо с аннотацией Строка.
        var diags = Analyze("""
        Функция А(Знач В: Строка = 1): Строка
            Возврат В;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("несовместимо с типом параметра"));
    }

    [Fact]
    public void Param_DefaultValue_Compatible_NoError()
    {
        var diags = Analyze("""
        Функция А(Знач В: Число = 1): Число
            Возврат В;
        КонецФункции
        """);
        Assert.Empty(diags);
    }


    // ───────────── Пропуск параметра (trailing comma) ─────────────

    [Fact]
    public void Param_Skipped_NonOptional_Is_Error()
    {
        var diags = Analyze("""
        Функция А(В: Число, С: Число = 2): Число
            Возврат В + С;
        КонецФункции

        Функция F(): Число
            Возврат А(, 1);
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не может быть пропущен"));
    }

    [Fact]
    public void Param_Skipped_Optional_NoError()
    {
        var diags = Analyze("""
        Функция А(В: Число, С: Число = 2): Число
            Возврат В + С;
        КонецФункции

        Функция F(): Число
            Возврат А(1, );
        КонецФункции
        """);
        Assert.Empty(diags);
    }

}
