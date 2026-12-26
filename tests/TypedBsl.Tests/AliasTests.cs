using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Query;
using Xunit;

/// <summary>
/// P-2 (zod): union-алиасы типов — <c>Псевдоним Схема = Zod_Объект | Zod_Массив;</c>.
///
/// «Псевдоним» — мягкое ключевое слово: в лексере это обычный идентификатор,
/// поэтому отдельный блок тестов проверяет, что имена <c>Псевдоним</c>/<c>Alias</c>
/// в обычных позициях (переменная, поле, параметр, метод) работают как раньше.
/// </summary>
public class AliasTests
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
    public void Union_Alias_Is_Transparent_Union_Of_Records()
    {
        var diags = Analyze("""
        Рекорд Zod_Объект(Поля: Соответствие<Строка, Любое>) КонецРекорда
        Рекорд Zod_Массив(Элемент: Любое) КонецРекорда
        Псевдоним Схема = Zod_Объект | Zod_Массив;

        Процедура Тест()
            С: Схема = Новый Zod_Массив(Неопределено);
            О: Схема = Новый Zod_Объект(Новый Соответствие);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Alias_Declared_After_Record_Is_Visible_In_Its_Fields()
    {
        // zod-форма: алиас объявлен НИЖЕ Record'ов, а они ссылаются на него полем.
        // Заглушка Unknown на первой итерации fixpoint'а не даёт
        // «Неизвестный тип 'Схема'».
        var diags = Analyze("""
        Рекорд Zod_Объект(Поля: Соответствие<Строка, Схема>) КонецРекорда
        Рекорд Zod_Массив(Элемент: Схема) КонецРекорда
        Псевдоним Схема = Zod_Объект | Zod_Массив;

        Функция Разобрать(С: Схема): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Alias_Of_Primitives_Works()
    {
        var diags = Analyze("""
        Псевдоним Значение = Число | Строка;

        Процедура Тест()
            А: Значение = 5;
            Б: Значение = "текст";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Alias_Alternative_May_Be_Generic_Record_Instance()
    {
        var diags = Analyze("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда
        Псевдоним Значение = Pair<Число> | Строка;

        Процедура Тест()
            З: Значение = Новый Pair<Число>(1, 2);
            Т: Значение = "текст";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Nested_Schema_From_Object_Fields_Is_Typed()
    {
        // Основной zod-паттерн: поле `Поля: Соответствие<Строка, Схема>` (Схема —
        // рекурсивный алиас) читается как `Схема`, а не как `Любое`.
        var diags = Analyze("""
        Рекорд Zod_Объект(Поля: Соответствие<Строка, Схема>) КонецРекорда
        Рекорд Zod_Массив(Элемент: Схема) КонецРекорда
        Псевдоним Схема = Zod_Объект | Zod_Массив;

        Функция Вложенная(О: Zod_Объект): Схема
            Возврат О.Поля.Получить("x");
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Alias_Accepts_Alternative_Member_And_Rejects_Stranger()
    {
        var errors = Errors("""
        Рекорд A(X: Число) КонецРекорда
        Рекорд B(Y: Число) КонецРекорда
        Рекорд C(Z: Число) КонецРекорда
        Псевдоним Схема = A | B;

        Процедура Тест()
            С: Схема = Новый C(1);
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("C{Z: Число}", diag.Message);
    }

    [Fact]
    public void Narrowing_From_Alias_Union_Works()
    {
        var diags = Analyze("""
        Рекорд Zod_Объект(Поля: Соответствие<Строка, Любое>) КонецРекорда
        Рекорд Zod_Массив(Элемент: Любое) КонецРекорда
        Псевдоним Схема = Zod_Объект | Zod_Массив;

        Функция Проверить(С: Схема): Число
            Если ЭтоТипЗнч(С, Zod_Объект) Тогда
                Возврат С.Поля.Количество();
            КонецЕсли;
            Возврат 1;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Диагностики ─────────────

    [Fact]
    public void Cyclic_Alias_Is_Error()
    {
        var errors = Errors("""
        Псевдоним A = B;
        Псевдоним B = A;
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Циклический алиас типа", diag.Message);
    }

    [Fact]
    public void Alias_Same_Name_As_Record_Is_Error()
    {
        var errors = Errors("""
        Рекорд Точка(X: Число) КонецРекорда
        Псевдоним Точка = Число | Строка;
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("уже занято Record'ом", diag.Message);
    }

    [Fact]
    public void Duplicate_Alias_Is_Error()
    {
        var errors = Errors("""
        Псевдоним X = Число | Строка;
        Псевдоним X = Число | Булево;
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Дублирующийся тип 'X'", diag.Message);
    }

    // ───────────── P3-12: generic-алиасы ─────────────

    [Fact]
    public void Generic_Alias_Substitutes_Argument()
    {
        Assert.Empty(Analyze("""
        Псевдоним X<T> = T | Неопределено;

        Процедура Тест()
            А: X<Число> = 5;
            Б: X<Число> = Неопределено;
            В: X<Строка> = "текст";
        КонецПроцедуры
        """));
    }

    [Fact]
    public void Generic_Alias_Rejects_Argument_Outside_Body()
    {
        var errors = Errors("""
        Псевдоним X<T> = T | Неопределено;

        Процедура Тест()
            А: X<Число> = "текст";
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        // Диагностика говорит именем алиаса: `X<Число>`, а не `Число | Неопределено`.
        Assert.Contains("'X<Число>'", diag.Message);
        Assert.DoesNotContain("Неопределено", diag.Message);
    }

    [Fact]
    public void Generic_Alias_Body_May_Be_Generic_Record()
    {
        Assert.Empty(Analyze("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда
        Псевдоним Пара<T> = Pair<T>;

        Процедура Тест()
            П: Пара<Число> = Новый Pair<Число>(1, 2);
        КонецПроцедуры
        """));
    }

    [Fact]
    public void Nested_Generic_Alias_Works()
    {
        Assert.Empty(Analyze("""
        Псевдоним X<T> = T | Неопределено;
        Псевдоним Y = X<Число>;

        Процедура Тест()
            А: Y = 5;
        КонецПроцедуры
        """));
    }

    [Fact]
    public void Generic_Alias_Is_Usable_In_Record_Field()
    {
        Assert.Empty(Analyze("""
        Псевдоним X<T> = T | Неопределено;
        Рекорд Обёртка(Значение: X<Число>) КонецРекорда

        Функция Ф(О: Обёртка): Число | Неопределено
            Возврат О.Значение;
        КонецФункции
        """));
    }

    [Fact]
    public void Generic_Alias_Bound_Is_Checked()
    {
        var errors = Errors("""
        Псевдоним X<T: Число> = T | Неопределено;

        Процедура Тест()
            А: X<Строка> = "текст";
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("не удовлетворяет ограничению 'Число'", diag.Message);
        Assert.Contains("параметра 'T'", diag.Message);
    }

    [Fact]
    public void Generic_Alias_Bound_Satisfied_Is_Ok()
    {
        Assert.Empty(Analyze("""
        Псевдоним X<T: Число> = T | Неопределено;

        Процедура Тест()
            А: X<Число> = 5;
        КонецПроцедуры
        """));
    }

    [Fact]
    public void Generic_Alias_Wrong_Args_Count_Is_Error()
    {
        var errors = Errors("""
        Псевдоним X<T> = T | Неопределено;

        Процедура Тест()
            А: X<Число, Строка> = 5;
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Алиас типа 'X' ожидает параметров типа: 1, передано: 2", diag.Message);
    }

    [Fact]
    public void Generic_Alias_Without_TypeArgs_Is_Error()
    {
        var errors = Errors("""
        Псевдоним X<T> = T | Неопределено;

        Процедура Тест()
            А: X = 5;
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Алиас типа 'X' ожидает параметров типа: 1, передано: 0", diag.Message);
    }

    [Fact]
    public void Cyclic_Generic_Alias_Is_Error()
    {
        var errors = Errors("""
        Псевдоним X<T> = X<T>;
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Циклический алиас типа 'X'", diag.Message);
    }

    [Fact]
    public void Non_Alias_Keyword_Is_Error()
    {
        var errors = Errors("""
        Слово X = Число | Строка;
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Ожидается ключевое слово 'Псевдоним'", diag.Message);
    }

    [Fact]
    public void New_By_Alias_Is_Error()
    {
        var errors = Errors("""
        Рекорд A(X: Число) КонецРекорда
        Рекорд B(Y: Число) КонецРекорда
        Псевдоним Схема = A | B;

        Процедура Тест()
            С: Схема = Новый Схема(1);
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("union-алиас типа", diag.Message);
    }

    [Fact]
    public void EtoTipZnch_By_Alias_Is_Error()
    {
        var errors = Errors("""
        Рекорд A(X: Число) КонецРекорда
        Рекорд B(Y: Число) КонецРекорда
        Псевдоним Схема = A | B;

        Функция Тест(З: Любое): Число
            Если ЭтоТипЗнч(З, Схема) Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("алиас типа, а не Record", diag.Message);
    }

    [Fact]
    public void Alias_Name_Is_Shown_In_Union_Diagnostics()
    {
        // Доступ к полю на несуженном union'е печатает имя алиаса (`Схема`),
        // а не развёрнутый список альтернатив: код написан через алиас, и
        // диагностика должна говорить на его языке. Идентичность union'а при
        // этом не меняется (сравниваются альтернативы).
        var errors = Errors("""
        Рекорд A(X: Число) КонецРекорда
        Рекорд B(Y: Число) КонецРекорда
        Псевдоним Схема = A | B;

        Функция Тест(С: Схема): Число
            Возврат С.X;
        КонецФункции
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("на union-типе 'Схема'", diag.Message);
        Assert.DoesNotContain("A{X: Число}", diag.Message);
    }

    [Fact]
    public void Generic_Alias_Name_Is_Shown_With_Type_Args()
    {
        var errors = Errors("""
        Псевдоним X<T> = T | Неопределено;

        Функция Тест(З: X<Число>): Число
            Возврат З.НетТакогоПоля;
        КонецФункции
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("X<Число>", diag.Message);
    }

    [Fact]
    public void EtoTipZnch_By_PlatformType_Is_Error_With_Hint()
    {
        // Второй аргумент — платформенный тип (`Массив`), а не Record: маркера
        // `__typedbsl_type` у него нет. В диагностике — рабочая форма проверки.
        var errors = Errors("""
        Функция Тест(З: Любое): Число
            Если ЭтоТипЗнч(З, Массив) Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("'Массив' — платформенный тип, а не Record", diag.Message);
        Assert.Contains("ТипЗнч(X) = Тип(\"Массив\")", diag.Message);
    }

    [Fact]
    public void EtoTipZnch_With_Type_Object_Is_Error_With_Hint()
    {
        // `ЭтоТипЗнч(З, Тип("Массив"))` — во втором аргументе объект Тип,
        // а не имя Record'а. Диагностика подсказывает `ТипЗнч(З) = Тип(...)`.
        var errors = Errors("""
        Функция Тест(З: Любое): Число
            Если ЭтоТипЗнч(З, Тип("Массив")) Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Аргумент 2", diag.Message);
        Assert.Contains("ТипЗнч(X) = Тип(\"Массив\")", diag.Message);
    }

    [Fact]
    public void Alias_With_TypeArgs_Is_Error()
    {
        var errors = Errors("""
        Псевдоним Значение = Число | Строка;

        Процедура Тест()
            А: Значение<Число> = 5;
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Алиас типа 'Значение' не имеет параметров типа", diag.Message);
    }

    [Fact]
    public void Match_By_Alias_Alternatives_Works()
    {
        // Диспетчер по union-алиасу: ветки — конкретные Record'ы (их маркеры
        // `__typedbsl_type` и проверяет `Выбор`).
        var diags = Analyze("""
        Рекорд Zod_Объект(Поля: Соответствие<Строка, Любое>) КонецРекорда
        Рекорд Zod_Массив(Элемент: Любое) КонецРекорда
        Псевдоним Схема = Zod_Объект | Zod_Массив;

        Функция Вид(С: Схема): Строка
            Возврат Выбор С
                Когда Zod_Объект => "объект"
                Когда Zod_Массив => "массив"
            КонецВыбора;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Match_Pattern_By_Alias_Is_Error()
    {
        var errors = Errors("""
        Рекорд A(X: Число) КонецРекорда
        Рекорд B(Y: Число) КонецРекорда
        Псевдоним Схема = A | B;

        Функция Ф(З: Схема): Число
            Возврат Выбор З
                Когда Схема => 1
                Иначе => 2
            КонецВыбора;
        КонецФункции
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("алиас типа, а не Record", diag.Message);
    }

    // ───────────── Кодогенерация ─────────────

    [Fact]
    public void Alias_Produces_No_Bsl_Helpers()
    {
        var code = Compile("""
        Рекорд A(X: Число) КонецРекорда
        Рекорд B(Y: Число) КонецРекорда
        Псевдоним Схема = A | B;

        Процедура Тест()
            С: Схема = Новый A(1);
        КонецПроцедуры
        """);
        Assert.DoesNotContain("Схема", code);
        Assert.DoesNotContain("Псевдоним", code);
        Assert.Contains("__typedbsl_record_A(1)", code);
    }

    [Fact]
    public void Generic_Alias_With_Two_Params()
    {
        Assert.Empty(Analyze("""
        Псевдоним X<T, U> = T | U;

        Процедура Тест()
            А: X<Число, Строка> = "текст";
            Б: X<Число, Строка> = 5;
        КонецПроцедуры
        """));
    }

    [Fact]
    public void Generic_Alias_May_Recurse_Via_Container()
    {
        Assert.Empty(Analyze("""
        Псевдоним JSON<T> = T | Массив<JSON<T>>;

        Процедура Тест()
            А: JSON<Число> = 5;
            Б: JSON<Число> = [5];
        КонецПроцедуры
        """));
    }

    [Fact]
    public void New_By_Generic_Alias_Is_An_Error()
    {
        // Алиас — прозрачное имя: конструктора `Новый Пара<…>` не существует даже
        // когда в теле generic-Record; диагностика та же, что и у обычного алиаса.
        var errors = Errors("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда
        Псевдоним Пара<T> = Pair<T>;

        Процедура Тест()
            П: Пара<Число> = Новый Пара<Число>(1, 2);
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("'Пара' — алиас типа, а не Record", diag.Message);
        Assert.Contains("'Pair'", diag.Message);
    }

    [Fact]
    public void EtoTipZnch_By_Record_Alias_Is_Error()
    {
        // Алиас на единственный Record — не Record: маркер `__typedbsl_type`
        // в рантайме равен имени самого Record'а.
        var errors = Errors("""
        Рекорд Pair<T>(First: T, Second: T) КонецРекорда
        Псевдоним Пара<T> = Pair<T>;

        Функция Ф(З: Любое): Число
            Если ЭтоТипЗнч(З, Пара) Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("алиас типа, а не Record", diag.Message);
    }

    [Fact]
    public void Match_Pattern_By_Record_Alias_Is_Error()
    {
        var errors = Errors("""
        Рекорд Point(X: Число) КонецРекорда
        Псевдоним Точка = Point;

        Функция Ф(З: Точка): Число
            Возврат Выбор З
                Когда Точка => 1
                Иначе => 2
            КонецВыбора;
        КонецФункции
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("алиас типа, а не Record", diag.Message);
    }

    [Fact]
    public void Generic_Alias_Produces_No_Bsl_Helpers()
    {
        var code = Compile("""
        Псевдоним X<T> = T | Неопределено;

        Процедура Тест()
            А: X<Число> = 5;
        КонецПроцедуры
        """);
        Assert.DoesNotContain("X<", code);
        Assert.DoesNotContain("Псевдоним", code);
    }

    // ───────────── Мягкое ключевое слово ─────────────

    [Fact]
    public void Alias_Word_Stays_Plain_Identifier()
    {
        // «Псевдоним» — реальное имя поля в платформенных данных и обычное имя
        // переменной: после появления объявления алиасов оно не должно стать
        // зарезервированным.
        var diags = Analyze("""
        Перем Псевдоним;

        Рекорд Пользователь(Псевдоним: Строка) КонецРекорда

        Функция Ф(Псевдоним: Строка): Строка
            Возврат Псевдоним;
        КонецФункции

        Процедура Тест()
            Перем Псевдоним;
            Псевдоним = 2;
            У: Пользователь = Новый Пользователь("ник");
            Н = У.Псевдоним;
            В = Ф("х");
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Кросс-модульно ─────────────

    [Fact]
    public void Exported_Alias_Is_Usable_From_Another_Module()
    {
        // `Схема` объявлена в A и используется в B как `A.Схема`
        // (импортов в языке нет: аннотация — квалифицированным именем).
        var root = Path.Combine(Path.GetTempPath(), "typedbsl-alias-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "typedbsl.json"), """
            { "version": 1, "name": "aliasproj", "modules": [
                { "file": "A.tbsl", "name": "A", "kind": "server-common" },
                { "file": "B.tbsl", "name": "B", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(root, "A.tbsl"), """
            Рекорд Zod_Объект(Поля: Соответствие<Строка, Любое>) Экспорт
            Рекорд Zod_Массив(Элемент: Любое) Экспорт
            Псевдоним Схема = Zod_Объект | Zod_Массив Экспорт;

            Функция ОбъектСхема(): Схема Экспорт
                Возврат Новый Zod_Объект(Новый Соответствие);
            КонецФункции
            """);
            File.WriteAllText(Path.Combine(root, "B.tbsl"), """
            Функция Проверить(С: A.Схема): Число Экспорт
                Если ЭтоТипЗнч(С, A.Zod_Объект) Тогда
                    Возврат С.Поля.Количество();
                КонецЕсли;
                Возврат 0;
            КонецФункции
            """);

            var result = new ProjectPipeline().Run(Path.Combine(root, "typedbsl.json"));
            Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Exported_Generic_Alias_Is_Usable_From_Another_Module()
    {
        // `Псевдоним X<T> = T | Неопределено Экспорт;` из A читается в B как
        // `A.X<Число>` — аргумент подставляется в тело шаблона.
        var root = Path.Combine(Path.GetTempPath(), "typedbsl-gal-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "typedbsl.json"), """
            { "version": 1, "name": "genaliasproj", "modules": [
                { "file": "A.tbsl", "name": "A", "kind": "server-common" },
                { "file": "B.tbsl", "name": "B", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(root, "A.tbsl"), """
            Псевдоним X<T> = T | Неопределено Экспорт;
            """);
            File.WriteAllText(Path.Combine(root, "B.tbsl"), """
            Процедура Принять(З: A.X<Число>) Экспорт
                А: Число | Неопределено = З;
            КонецПроцедуры
            """);

            var result = new ProjectPipeline().Run(Path.Combine(root, "typedbsl.json"));
            Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // ───────────── Навигация и структура файла ─────────────

    private const string NavSource = """
        Рекорд Zod_Объект(X: Число) КонецРекорда
        Рекорд Zod_Массив(Y: Число) КонецРекорда
        Псевдоним Схема = Zod_Объект | Zod_Массив;

        Функция Ф(С: Схема): Число
            Возврат 1;
        КонецФункции
        """;

    [Fact]
    public void Definition_Of_Alias_Usage_Leads_To_Declaration()
    {
        var parse = new BslParserService().Parse(NavSource);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var provider = new TypeInfoProvider(module);

        // `Схема` в аннотации параметра: строка 5 (1-based), колонка 14 (0-based).
        var def = provider.GetDefinitionAtPosition(module, 5, 14);
        Assert.NotNull(def);
        Assert.Equal(NavigationKind.Alias, def!.Kind);
        Assert.Equal("Схема", def.Name);
    }

    [Fact]
    public void Definition_Of_Record_Inside_Alias_Rhs_Leads_To_Record()
    {
        var parse = new BslParserService().Parse(NavSource);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var provider = new TypeInfoProvider(module);

        // `Zod_Массив` в правой части алиаса: строка 3, колонка 32 (0-based).
        var def = provider.GetDefinitionAtPosition(module, 3, 32);
        Assert.NotNull(def);
        Assert.Equal(NavigationKind.Record, def!.Kind);
        Assert.Equal("Zod_Массив", def.Name);
    }

    [Fact]
    public void Alias_Appears_In_Document_Symbols()
    {
        var parse = new BslParserService().Parse(NavSource);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);

        var symbols = DocumentSymbols.Compute(module);
        var alias = Assert.Single(symbols, s => s.Kind == DocumentSymbolKind.Alias);
        Assert.Equal("Схема", alias.Name);
        Assert.Equal("Zod_Объект | Zod_Массив", alias.Detail);
    }
}
