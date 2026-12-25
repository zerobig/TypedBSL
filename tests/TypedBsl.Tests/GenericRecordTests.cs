using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// P2-10: generic-Record'ы — <c>Рекорд Pair&lt;T&gt;(First: T, Second: T)</c>.
/// Поля схемы типизируются параметром <c>T</c>; при <c>Новый Pair&lt;Число&gt;(1, 2)</c>
/// и в аннотации <c>P: Pair&lt;Число&gt;</c> схема инстанцируется (подстановка
/// <c>T → Число</c>), а <c>Pair&lt;Число&gt;</c> и <c>Pair&lt;Строка&gt;</c> —
/// разные номинальные типы.
/// </summary>
public class GenericRecordTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    private static string Compile(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true, sourceText: source);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        return new BslCodeGenerator()
            .Generate(result.FinalModule, comments: result.Comments)
            .Code.Replace("\r\n", "\n");
    }

    private static IReadOnlyList<Diagnostic> Errors(string source)
        => Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

    // ───────────── Парсинг и объявление ─────────────

    [Fact]
    public void Generic_Record_Parses_And_Fields_Are_TypeVars()
    {
        var diags = Analyze("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда

        Процедура Тест()
            P = Новый Pair<Число>(1, 2);
            A: Число = P.First;
            B: Число = P.Second;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Record_Instantiation_Inside_Generic_Function_Works()
    {
        // `Новый Схема<T>(...)` в теле generic-функции: аргумент типа — параметр
        // T, а не «Неизвестный тип 'T'».
        var diags = Analyze("""
        Рекорд Схема<T>(Метка: Строка) КонецРекорда

        Функция Обернуть<T>(Х: T): Схема<T>
            Возврат Новый Схема<T>("метка");
        КонецФункции

        Функция Тест(): Число
            С = Обернуть(5);
            Возврат 1;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_New_Array_With_Type_Var_Inside_Generic_Function_Works()
    {
        var diags = Analyze("""
        Функция Список<T>(Х: T): Массив<T>
            Р: Массив<T> = Новый Массив<T>();
            Р.Добавить(Х);
            Возврат Р;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Record_Parameter_Unifies_Type_Argument()
    {
        // `Читать<T>(С: Схема<T>)` при вызове с `Схема<Число>` → T = Число;
        // возврат типизируется как Число (а не T).
        var diags = Analyze("""
        Рекорд Схема<T>(Значение: T) КонецРекорда

        Функция Читать<T>(С: Схема<T>): T
            Возврат С.Значение;
        КонецФункции

        Функция Тест(): Число
            С = Новый Схема<Число>(5);
            Возврат Читать(С);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Record_Self_Instantiation_With_Union_Works()
    {
        // `Схема<T | Неопределено>` — самоссылающийся generic-Record: безопасный
        // паттерн для «обёртка над T, допускающая отсутствие значения».
        var diags = Analyze("""
        Рекорд Схема<T>(Метка: Строка) КонецРекорда

        Функция Необязательная<T>(С: Схема<T>): Схема<T | Неопределено>
            Возврат Новый Схема<T | Неопределено>(С.Метка);
        КонецФункции

        Функция Тест(): Число
            С = Новый Схема<Число>("ч");
            С2 = Необязательная(С);
            Возврат 1;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Record_Field_Type_Is_Substituted()
    {
        // Поле T подставлено конкретным типом: `P.First = "строка"` — ошибка.
        var errors = Errors("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда

        Процедура Тест()
            P = Новый Pair<Число>(1, 2);
            P.First = "строка";
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        // R7: значение — литерал `"строка"`, он и печатается в диагностике.
        Assert.Contains("Нельзя присвоить '\"строка\"' в поле 'First'", diag.Message);
        Assert.Contains("'Number'", diag.Message);
    }

    [Fact]
    public void Generic_Record_Ctor_Arguments_Are_Checked_Against_Substituted_Field()
    {
        var errors = Errors("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда

        Процедура Тест()
            P = Новый Pair<Число>(1, "два");
        КонецПроцедуры
        """);
        Assert.Single(errors);
        Assert.Contains("Аргумент 2", errors[0].Message);
    }

    // ───────────── Аннотации и совместимость ─────────────

    [Fact]
    public void Annotation_Instantiates_Generic_Record()
    {
        Assert.Empty(Analyze("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда

        Процедура Тест()
            S: Pair<Строка> = Новый Pair<Строка>("а", "б");
            A: Строка = S.First;
        КонецПроцедуры
        """));
    }

    [Fact]
    public void Different_TypeArgs_Are_Incompatible()
    {
        // Pair<Число> ≠ Pair<Строка> — nominal по имени + аргументам.
        var errors = Errors("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда

        Процедура Тест()
            P: Pair<Строка> = Новый Pair<Число>(1, 2);
        КонецПроцедуры
        """);
        Assert.Single(errors);
        Assert.Contains("Pair<Строка>", errors[0].Message);
        Assert.Contains("Pair<Число>", errors[0].Message);
    }

    // ───────────── Диагностика параметров типа ─────────────

    [Fact]
    public void New_Generic_Record_Without_TypeArgs_Is_Error()
    {
        var errors = Errors("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда

        Процедура Тест()
            P = Новый Pair(1, 2);
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Record 'Pair' ожидает параметров типа: 1, передано: 0", diag.Message);
    }

    [Fact]
    public void Wrong_TypeArgs_Count_Is_Error()
    {
        var errors = Errors("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда

        Процедура Тест()
            P = Новый Pair<Число, Строка>(1, "два");
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Record 'Pair' ожидает параметров типа: 1, передано: 2", diag.Message);
    }

    [Fact]
    public void Bound_Is_Checked_On_Instantiation()
    {
        var errors = Errors("""
        Рекорд NumPair<T: Число>(A: T, B: T) КонецРекорда

        Процедура Тест()
            P = Новый NumPair<Строка>("а", "б");
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("не удовлетворяет ограничению 'Number'", diag.Message);
    }

    [Fact]
    public void Bound_Satisfied_Is_Ok()
    {
        Assert.Empty(Analyze("""
        Рекорд NumPair<T: Число>(A: T, B: T) КонецРекорда

        Процедура Тест()
            P = Новый NumPair<Число>(1, 2);
            S: Число = P.A;
        КонецПроцедуры
        """));
    }

    // ───────────── Методы generic-Record'а ─────────────

    [Fact]
    public void Generic_Record_Method_Is_Typed_Through_Record_Type_Param()
    {
        // Метод видит параметр типа Record'а: `Функция Get(): T` и
        // `Процедура Set(NewValue: T)`; helper становится обобщённой функцией
        // от параметров типа Record'а и метода.
        var diags = Analyze("""
        Рекорд Box<T>(Value: T)
            Функция Get(): T
                Возврат this.Value;
            КонецФункции

            Процедура Set(NewValue: T)
                this.Value = NewValue;
            КонецПроцедуры
        КонецРекорда

        Процедура Тест()
            B = Новый Box<Число>(5);
            B.Set(7);
            Ч: Число = B.Get();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Record_Method_Argument_Is_Checked_Against_Substituted_Type()
    {
        var errors = Errors("""
        Рекорд Box<T>(Value: T)
            Процедура Set(NewValue: T)
                this.Value = NewValue;
            КонецПроцедуры
        КонецРекорда

        Процедура Тест()
            B = Новый Box<Число>(5);
            B.Set("строка");
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Аргумент", diag.Message);
    }

    [Fact]
    public void Generic_Record_Method_Return_Type_Is_Inferred_From_Instance()
    {
        // Вывод типа-параметра идёт из `__this` (`Box<Число>` → `T = Число`):
        // иначе `B.Get()` возвращал бы несвязанный `T` и `Ч: Число` не сошлось бы.
        var errors = Errors("""
        Рекорд Box<T>(Value: T)
            Функция Get(): T
                Возврат this.Value;
            КонецФункции
        КонецРекорда

        Процедура Тест()
            B = Новый Box<Число>(5);
            С: Строка = B.Get();
        КонецПроцедуры
        """);
        Assert.Single(errors);
    }

    [Fact]
    public void Generic_Record_Method_With_Own_Type_Param_Works()
    {
        // Метод generic-Record'а может иметь собственные параметры типа:
        // helper получает и параметры Record'а, и параметры метода.
        var diags = Analyze("""
        Рекорд Box<T>(Value: T)
            Функция Преобразовать<R>(Ф: (T) => R): R
                Возврат Ф(this.Value);
            КонецФункции
        КонецРекорда

        Функция Тест(): Число
            B = Новый Box<Число>(5);
            Возврат B.Преобразовать((Х: Число) => Х + 1);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Record_Method_Type_Param_Collision_Is_Error()
    {
        // Одноимённые параметры типа Record'а и метода в helper'е неразличимы —
        // компилятор сообщает об этом явно.
        var errors = Errors("""
        Рекорд Box<T>(Value: T)
            Функция Преобразовать<T>(Ф: (T) => T): T
                Возврат Ф(this.Value);
            КонецФункции
        КонецРекорда
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("T", diag.Message);
    }

    [Fact]
    public void Generic_Record_Methods_Use_Self_Type()
    {
        // `ЭтотТип` в generic-Record'е — инстанс схемы с параметром типа:
        // `Новый ЭтотТип(...)` в `Box<T>` — это `Новый Box<T>(...)`.
        var diags = Analyze("""
        Рекорд Box<T>(Value: T)
            Функция Заменить(NewValue: T): ЭтотТип
                Возврат Новый ЭтотТип(NewValue);
            КонецФункции
        КонецРекорда

        Процедура Тест()
            B = Новый Box<Число>(5);
            С = B.Заменить(9);
            Ч: Число = С.Value;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Record_Narrowing_Preserves_Instance_Type()
    {
        // `ЭтоТипЗнч(З, Box)` и `Когда Box =>` называют «сырую» схему:
        // проверка номинальная, а сужение сохраняет инстанс (`Box<Число>`),
        // поэтому `З.Value` остаётся `Число`. Без сохранения инстанса
        // селектор сузился бы до схемы `Box` и поле дало бы несвязанный `T`.
        var diags = Analyze("""
        Рекорд Box<T>(Value: T)
            Функция Get(): T
                Возврат this.Value;
            КонецФункции
        КонецРекорда

        Функция Прочитать(З: Box<Число> | Неопределено): Число
            Если ЭтоТипЗнч(З, Box) Тогда
                Возврат З.Value + З.Get();
            КонецЕсли;
            Возврат 0;
        КонецФункции

        Функция Прочитать2(З: Box<Число> | Неопределено): Число
            Возврат Выбор З
                Когда Box => З.Value
                Иначе    => 0
            КонецВыбора;
        КонецФункции

        Процедура Тест()
            Б = Новый Box<Число>(5);
            Н: Число = Прочитать(Б);
            М: Число = Прочитать2(Б);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Кодогенерация ─────────────

    [Fact]
    public void Generic_TypeArgs_Are_Not_Emitted_To_Bsl()
    {
        var code = Compile("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда

        Процедура Тест()
            P = Новый Pair<Число>(1, 2);
            A: Число = P.First;
        КонецПроцедуры
        """);
        Assert.Contains("__typedbsl_record_Pair(1, 2)", code);
        Assert.Contains("Функция __typedbsl_record_Pair(First, Second)", code);
        Assert.DoesNotContain("Pair<", code);
        Assert.DoesNotContain("<Число>", code);
    }

    [Fact]
    public void Generic_Record_Method_Helpers_Are_Emitted_And_Are_Not_Generic_In_Bsl()
    {
        // Helper метода generic-Record'а — обычная функция модуля: параметры
        // типа Record'а/метода в BSL не выводятся, а `__this` — первый параметр.
        // `Новый ЭтотТип(...)` внутри метода — конструктор того же Record'а.
        var code = Compile("""
        Рекорд Box<T>(Value: T)
            Функция Заменить(NewValue: T): ЭтотТип
                Возврат Новый ЭтотТип(NewValue);
            КонецФункции

            Функция Get(): T
                Возврат this.Value;
            КонецФункции
        КонецРекорда

        Процедура Тест()
            B = Новый Box<Число>(5);
            С = B.Заменить(9);
            Ч: Число = B.Get();
        КонецПроцедуры
        """);
        Assert.Contains("Функция __typedbsl_record_Box_Заменить(__this, NewValue)", code);
        Assert.Contains("Возврат __typedbsl_record_Box(NewValue);", code);
        Assert.Contains("Функция __typedbsl_record_Box_Get(__this)", code);
        Assert.Contains("Возврат __this.Value;", code);
        Assert.Contains("С = __typedbsl_record_Box_Заменить(B, 9);", code);
        Assert.Contains("Ч = __typedbsl_record_Box_Get(B);", code);
        Assert.DoesNotContain("Box<", code);
    }

    [Fact]
    public void Generic_Record_Method_Chains_Into_Another_Generic_Record()
    {
        // Метод `Map<R>` возвращает `Box<R>` — инстанцируется и `R` (из
        // лямбды), и `T` (из получателя), поэтому продолжение цепочки
        // (`….Get()`) снова типизировано.
        var diags = Analyze("""
        Рекорд Box<T>(Value: T)
            Функция Get(): T
                Возврат this.Value;
            КонецФункции

            Функция Map<R>(F: (T) => R): Box<R>
                Возврат Новый Box<R>(F(this.Value));
            КонецФункции
        КонецРекорда

        Функция Тест(): Число
            B: Box<Число> = Новый Box<Число>(5);
            Возврат B.Map(x => x * 2).Get();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Record_Method_Result_Is_Instantiated_From_Schema()
    {
        // `Box<R>` из сигнатуры `Map<R>` — инстанс с «чужим» параметром `R`.
        // После вывода `R = Число` его поля/методы строятся заново от схемы
        // (`T → Число`), а не подстановкой в готовый инстанс: иначе `Value`
        // остался бы `R`, а `Get()` возвращал бы `R` вместо `Число`.
        var errors = Errors("""
        Рекорд Box<T>(Value: T)
            Функция Get(): T
                Возврат this.Value;
            КонецФункции

            Функция Map<R>(F: (T) => R): Box<R>
                Возврат Новый Box<R>(F(this.Value));
            КонецФункции
        КонецРекорда

        Процедура Тест()
            B: Box<Число> = Новый Box<Число>(5);
            M = B.Map(x => x * 2);
            Ч: Число = M.Value + M.Get();
            С: Строка = M.Value;
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Number", diag.Message);
        Assert.DoesNotContain("'R'", diag.Message);
    }

    [Fact]
    public void Generic_Record_Method_Chain_Keeps_Type_Argument()
    {
        // `B.Map(x => x * 2)` — `Box<Число>`, поэтому строка в `Box<Строка>`
        // не принимается (аргумент типа не стёрся при выводе из получателя).
        var diags = Analyze("""
        Рекорд Box<T>(Value: T)
            Функция Map<R>(F: (T) => R): Box<R>
                Возврат Новый Box<R>(F(this.Value));
            КонецФункции
        КонецРекорда

        Процедура Тест()
            B: Box<Число> = Новый Box<Число>(5);
            С: Box<Строка> = B.Map(x => x * 2);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("Box<Строка>") || d.Message.Contains("несовместим") ||
            d.Message.Contains("Нельзя присвоить"));
    }
}
