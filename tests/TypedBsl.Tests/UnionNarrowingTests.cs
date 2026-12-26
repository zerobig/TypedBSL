using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class UnionNarrowingTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Базовый Then / Else ─────────────

    [Fact]
    public void Then_Narrows_To_Guard_Type()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Если ЭтоТипЗнч(S, Point) Тогда
                Возврат S.X;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Else_Narrows_To_Complement()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Если ЭтоТипЗнч(S, Point) Тогда
                Возврат S.X;
            Иначе
                Возврат S.R;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── P2-1f: narrowing платформенных типов ─────────────

    [Fact]
    public void TypeOf_Guard_Narrows_Platform_Type()
    {
        var diags = Analyze("""
        Функция F(X: Запрос | Массив): Число
            Если ТипЗнч(X) = Тип("Запрос") Тогда
                R = X.Выполнить();
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void TypeOf_Neq_Guard_Removes_Type_From_Union()
    {
        var diags = Analyze("""
        Функция F(X: Запрос | Массив): Число
            Если ТипЗнч(X) <> Тип("Запрос") Тогда
                Возврат X.Количество();
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ElseIf_Chain_Narrows_Sequentially()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт
        Record C(Z: Число) Экспорт

        Функция F(S: A | B | C): Число
            Если ЭтоТипЗнч(S, A) Тогда
                Возврат S.X;
            ИначеЕсли ЭтоТипЗнч(S, B) Тогда
                Возврат S.Y;
            Иначе
                Возврат S.Z;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Negated_Guard_Swaps_Then_Else()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Если НЕ ЭтоТипЗнч(S, Point) Тогда
                Возврат S.R;
            Иначе
                Возврат S.X;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── While ─────────────

    [Fact]
    public void While_Narrows_Body()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Пока ЭтоТипЗнч(S, Point) Цикл
                Возврат S.X;
            КонецЦикла;
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Вложенность ─────────────

    [Fact]
    public void Nested_Guard_Narrows_Further()
    {
        var diags = Analyze("""
        Record A(X: Число) Экспорт
        Record B(Y: Число) Экспорт
        Record C(Z: Число) Экспорт

        Функция F(S: A | B | C): Число
            Если ЭтоТипЗнч(S, A) Тогда
                Возврат S.X;
            Иначе
                Если ЭтоТипЗнч(S, B) Тогда
                    Возврат S.Y;
                Иначе
                    Возврат S.Z;
                КонецЕсли;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Record-поля ─────────────

    [Fact]
    public void Narrowed_Record_Fields_Accessible()
    {
        var diags = Analyze("""
        Record Ok(Value: Число, Message: Строка) Экспорт
        Record Err(Message: Строка, Code: Число) Экспорт

        Функция F(R: Ok | Err): Число
            Если ЭтоТипЗнч(R, Ok) Тогда
                Возврат R.Value;
            Иначе
                Возврат R.Code;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Trust guard на не-Union ─────────────

    [Fact]
    public void Guard_On_Non_Union_Trusts_Guard()
    {
        // S: Point, guard ЭтоТипЗнч(S, Circle) — теоретически противоречие,
        // но trust guard: в then S = Circle.
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point): Число
            Если ЭтоТипЗнч(S, Circle) Тогда
                Возврат S.R;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Guard_On_Non_Union_Else_Not_Narrowed()
    {
        // S: Point, guard ЭтоТипЗнч(S, Point) — не Union, else не сужается.
        // S.X в else — работает (S всё ещё Point).
        var diags = Analyze("""
        Record Point(X: Число) Экспорт

        Функция F(S: Point): Число
            Если ЭтоТипЗнч(S, Point) Тогда
                Возврат S.X;
            Иначе
                Возврат S.X;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Function-scoped объявления ─────────────

    [Fact]
    public void New_Var_In_Narrowed_Branch_Is_Function_Scoped()
    {
        // NarrowScope.TryDeclare идёт в parent — Y объявляется в function-scope.
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Если ЭтоТипЗнч(S, Point) Тогда
                Y = S.X;
            КонецЕсли;
            Возврат Y;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Негативные ─────────────

    [Fact]
    public void Member_Access_Without_Narrowing_Is_Error()
    {
        // Регрессия C: без guard union-тип не сужается.
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Возврат S.X;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    [Fact]
    public void Wrong_Alternative_Field_Is_Error()
    {
        // S сужен до Point, поле R — у Circle, не у Point.
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Если ЭтоТипЗнч(S, Point) Тогда
                Возврат S.R;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Guard_With_Literal_String_Does_Not_Narrow()
    {
        // ЭтоТипЗнч(X, "Point") — строковый литерал, не identifier Record'а.
        // MatchTypeGuard требует IdentifierExprAst — не сработает.
        // Member access на union — ошибка.
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Если ЭтоТипЗнч(S, "Point") Тогда
                Возврат S.X;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    // ───────────── Регрессия: narrowing не мешает базовым правилам ─────────────

    [Fact]
    public void No_Narrowing_Without_Guard()
    {
        // Обычный код без ЭтоТипЗнч — narrowing не активируется.
        var diags = Analyze("""
        Функция F(X: Число | Строка): Число
            Возврат 0;
        КонецФункции

        F(5);
        F("hi");
        """);
        Assert.Empty(diags);
    }

    // ───────────── Ternary narrowing ─────────────

    [Fact]
    public void Ternary_Then_Narrows()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Возврат ?(ЭтоТипЗнч(S, Point), S.X, 0);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Ternary_Else_Narrows_To_Complement()
    {
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Возврат ?(ЭтоТипЗнч(S, Point), S.X, S.R);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Ternary_Without_Guard_No_Narrowing()
    {
        // Без guard — narrowing не активируется.
        var diags = Analyze("""
        Функция F(X: Число): Число
            Возврат ?(X > 0, X, 0);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Ternary_Then_Narrowing_Does_Not_Leak_To_Outer_Scope()
    {
        // Narrowing в thenScope не влияет на elseScope и внешний scope.
        // S после ternary — всё ещё union.
        var diags = Analyze("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            N = ?(ЭтоТипЗнч(S, Point), S.X, 0);
            Возврат S.X;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    // ───────────── X <> Неопределено narrowing ─────────────

    [Fact]
    public void Neq_Undefined_Narrows_Union()
    {
        var diags = Analyze("""
        Record Ok(Value: Число) Экспорт

        Функция F(R: Ok | Неопределено): Число
            Если R <> Неопределено Тогда
                Возврат R.Value;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Eq_Undefined_Narrows_Else()
    {
        var diags = Analyze("""
        Record Ok(Value: Число) Экспорт

        Функция F(R: Ok | Неопределено): Число
            Если R = Неопределено Тогда
                Возврат 0;
            Иначе
                Возврат R.Value;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Not_Eq_Undefined_Is_Neq()
    {
        // Скобки обязательны: НЕ R = Неопределено ≡ (НЕ R) = Неопределено
        // (как в C#/TS/Rust). Для negation of comparison — НЕ (R = ...).
        var diags = Analyze("""
        Record Ok(Value: Число) Экспорт

        Функция F(R: Ok | Неопределено): Число
            Если НЕ (R = Неопределено) Тогда
                Возврат R.Value;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Neq_Null_Narrows_Union()
    {
        var diags = Analyze("""
        Record Ok(Value: Число) Экспорт

        Функция F(R: Ok | Null): Число
            Если R <> Null Тогда
                Возврат R.Value;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Compound condition (`И`) ─────────────

    [Fact]
    public void And_Condition_Narrows_Right_Side()
    {
        // `П <> Неопределено` в левой части `И` сужает `П` в правой части.
        var diags = Analyze("""
        Record Параметры(Файл: Булево) Экспорт

        Функция F(П: Параметры | Неопределено): Булево
            Если П <> Неопределено И П.Файл Тогда
                Возврат Истина;
            КонецЕсли;
            Возврат Ложь;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void And_Condition_Narrows_Inside_Then_Body()
    {
        // Внутри then-ветки `П` сужен к non-Undefined по `<> Неопределено`
        // из левой части compound `И`.
        var diags = Analyze("""
        Record Параметры(Файл: Булево) Экспорт

        Функция F(П: Параметры | Неопределено): Булево
            Если П <> Неопределено И П.Файл Тогда
                Возврат П.Файл;
            КонецЕсли;
            Возврат Ложь;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Or_Condition_Narrows_Right_Side_To_Complement()
    {
        // `П = Неопределено` в левой части `ИЛИ` → правая часть видит П
        // суженным к non-Undefined (правая выполняется, когда левая FALSE).
        var diags = Analyze("""
        Record Параметры(Файл: Булево) Экспорт

        Функция F(П: Параметры | Неопределено): Булево
            Если П = Неопределено ИЛИ П.Файл Тогда
                Возврат Истина;
            КонецЕсли;
            Возврат Ложь;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Field_Narrowing_Inside_Then_Body()
    {
        // `Д.ПараметрыПолученияФайла <> Неопределено` сужает поле — внутри
        // then-ветки доступ к членам рекорда без union-ошибки.
        var diags = Analyze("""
        Record ПараметрыПолученияФайла(ИдентификаторФормы: УникальныйИдентификатор | Неопределено) Экспорт
        Record ПараметрыДанныхФайла(ПараметрыПолученияФайла: ПараметрыПолученияФайла | Неопределено) Экспорт

        Функция F(Д: ПараметрыДанныхФайла | Неопределено): УникальныйИдентификатор | Неопределено
            Если Д <> Неопределено И Д.ПараметрыПолученияФайла <> Неопределено Тогда
                Возврат Д.ПараметрыПолученияФайла.ИдентификаторФормы;
            КонецЕсли;
            Возврат Неопределено;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Narrowing поля: ЭтоТипЗнч(X.Поле, T) ─────────────

    [Fact]
    public void Field_Narrowing_By_EtoTipZnch()
    {
        // Поле-union сужается guard'ом `ЭтоТипЗнч(Д.Статус, СтатусНовый)` —
        // внутри ветки доступ к полям конкретной альтернативы.
        var diags = Analyze("""
        Record СтатусНовый(Номер: Строка) Экспорт
        Record СтатусВРаботе(Ответственный: Строка) Экспорт
        Record Документ(Статус: СтатусНовый | СтатусВРаботе) Экспорт

        Функция F(Д: Документ): Строка
            Если ЭтоТипЗнч(Д.Статус, СтатусНовый) Тогда
                Возврат Д.Статус.Номер;
            КонецЕсли;
            Возврат "";
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Field_Narrowing_By_EtoTipZnch_Else_Complement()
    {
        var diags = Analyze("""
        Record СтатусНовый(Номер: Строка) Экспорт
        Record СтатусВРаботе(Ответственный: Строка) Экспорт
        Record Документ(Статус: СтатусНовый | СтатусВРаботе) Экспорт

        Функция F(Д: Документ): Строка
            Если ЭтоТипЗнч(Д.Статус, СтатусНовый) Тогда
                Возврат Д.Статус.Номер;
            Иначе
                Возврат Д.Статус.Ответственный;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Field_Narrowing_By_TipZnch_Platform_Type()
    {
        var diags = Analyze("""
        Record Документ(Данные: Запрос | Массив) Экспорт

        Функция F(Д: Документ): Число
            Если ТипЗнч(Д.Данные) = Тип("Запрос") Тогда
                Д.Данные.Выполнить();
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Field_Narrowing_Wrong_Alternative_Is_Error()
    {
        // Д.Статус сужен до СтатусНовый: поля Ответственный у него нет.
        var diags = Analyze("""
        Record СтатусНовый(Номер: Строка) Экспорт
        Record СтатусВРаботе(Ответственный: Строка) Экспорт
        Record Документ(Статус: СтатусНовый | СтатусВРаботе) Экспорт

        Функция F(Д: Документ): Строка
            Если ЭтоТипЗнч(Д.Статус, СтатусНовый) Тогда
                Возврат Д.Статус.Ответственный;
            КонецЕсли;
            Возврат "";
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Field_Narrowing_Does_Not_Apply_After_Root_Reassignment()
    {
        // Корень пути переприсваивается в ветке — сужение поля устаревает:
        // Д.Статус снова union, доступ к члену альтернативы — ошибка.
        var diags = Analyze("""
        Record СтатусНовый(Номер: Строка) Экспорт
        Record СтатусВРаботе(Ответственный: Строка) Экспорт
        Record Документ(Статус: СтатусНовый | СтатусВРаботе) Экспорт

        Функция F(Д: Документ, Другой: Документ): Строка
            Если ЭтоТипЗнч(Д.Статус, СтатусНовый) Тогда
                Д = Другой;
                Возврат Д.Статус.Номер;
            КонецЕсли;
            Возврат "";
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    [Fact]
    public void Field_Narrowing_Does_Not_Leak_Outside_Branch()
    {
        // Вне ветки сужение поля не действует.
        var diags = Analyze("""
        Record СтатусНовый(Номер: Строка) Экспорт
        Record Документ(Статус: СтатусНовый | Неопределено) Экспорт

        Функция F(Д: Документ): Строка
            Если ЭтоТипЗнч(Д.Статус, СтатусНовый) Тогда
                Сообщить(Д.Статус.Номер);
            КонецЕсли;
            Возврат Д.Статус.Номер;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    // ───────────── P2-1i: narrowing после «Если» и присваиванием ─────────────

    [Fact]
    public void Early_Return_Narrows_Rest_Of_Block()
    {
        var diags = Analyze("""
        Record Ok(Value: Число) Экспорт

        Функция F(R: Ok | Неопределено): Число
            Если R = Неопределено Тогда
                Возврат 0;
            КонецЕсли;
            Возврат R.Value;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Early_Return_In_ElseIf_Chain_Narrows_Rest()
    {
        var diags = Analyze("""
        Функция F(X: Массив | Число | Неопределено): Число
            Если X = Неопределено Тогда
                Возврат 0;
            ИначеЕсли ТипЗнч(X) = Тип("Число") Тогда
                Возврат X;
            КонецЕсли;
            X.Добавить(1);
            Возврат X.Количество();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void If_Without_Else_Joins_Branches_To_Union()
    {
        // Then-ветка сужает, но неявное «Иначе» оставляет исходный тип —
        // join даёт union, вызов метода на union — ошибка.
        var diags = Analyze("""
        Функция F(X: Массив | Число): Число
            Если ТипЗнч(X) = Тип("Массив") Тогда
                X.Добавить(1);
            КонецЕсли;
            Возврат X.Количество();
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    [Fact]
    public void Branches_Join_To_Union_After_If_Else()
    {
        var diags = Analyze("""
        Процедура F(Флаг: Булево, X: Массив | Число) Экспорт
            Если Флаг Тогда
                X = 1;
            Иначе
                X = Новый Массив;
            КонецЕсли;
            X.Количество();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    [Fact]
    public void Assign_Narrows_Variable_For_Following_Statements()
    {
        var diags = Analyze("""
        Процедура F() Экспорт
            X: Число | Массив = 1;
            X = Новый Массив;
            X.Добавить(1);
            X.Количество();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Assign_Outside_Declared_Type_Is_Error()
    {
        // Проверка совместимости идёт по объявленному типу: 'Строка' в него не входит.
        var diags = Analyze("""
        Процедура F() Экспорт
            X: Число | Массив = 1;
            X = "abc";
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void Assign_Inside_Narrowed_Branch_Allowed_And_Narrows_Further()
    {
        // Объявленный тип — union: внутри ветки с guard'ом X сужен до Массив,
        // присваивание Числа допустимо (как `x = 5` в `if (typeof x === "string")`
        // в TS), после присваивания X снова Массив.
        var diags = Analyze("""
        Процедура F(Флаг: Булево, X: Массив | Число) Экспорт
            Если ТипЗнч(X) = Тип("Массив") Тогда
                X = Новый Массив;
                X.Добавить(1);
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Narrowing_After_If_Merges_Branches_And_Early_Returns()
    {
        // Исходный сценарий (P2-1i): параметр-union, ранний выход по Неопределено,
        // ТипЗнч-ветка с переприсваиванием, дальше — только Массив.
        var diags = Analyze("""
        Процедура ПриСозданииНаСервере(
                ДобавляемыеЭлементы: Структура | Массив | Неопределено = Неопределено) Экспорт

            Если ДобавляемыеЭлементы = Неопределено Тогда
                Возврат;
            КонецЕсли;

            Если ТипЗнч(ДобавляемыеЭлементы) = Тип("Структура") Тогда
                ПараметрыЭлемента = ДобавляемыеЭлементы;
                ДобавляемыеЭлементы = Новый Массив;
                ДобавляемыеЭлементы.Добавить(ПараметрыЭлемента);
            КонецЕсли;

            Если ДобавляемыеЭлементы.Количество() = 0 Тогда
                Возврат;
            КонецЕсли;

        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Assign_In_Loop_Body_Does_Not_Leak_After_Loop()
    {
        var diags = Analyze("""
        Процедура F(Флаг: Булево, X: Число | Массив) Экспорт
            Пока Флаг Цикл
                X = Новый Массив;
                X.Добавить(1);
                Прервать;
            КонецЦикла;
            X.Количество();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }

    [Fact]
    public void Early_Return_Inside_Try_Does_Not_Narrow_After_Try()
    {
        // Исключение могло возникнуть до Возврата — после Попытки сужать нельзя.
        var diags = Analyze("""
        Процедура F(X: Массив | Неопределено) Экспорт
            Попытка
                Если X = Неопределено Тогда
                    Возврат;
                КонецЕсли;
            Исключение
            КонецПопытки;
            X.Количество();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("union"));
    }
}
