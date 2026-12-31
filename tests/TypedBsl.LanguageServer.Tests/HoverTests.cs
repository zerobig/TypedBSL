using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.LanguageServer.Tests;

public class HoverTests
{
    // LSP: 0-based line, 0-based column. Наш Span: 1-based line, 0-based col.
    // В LSP-параметрах передаём 0-based line (т.е. line - 1 от Span).

    [Fact]
    public async Task Hover_On_Literal_Shows_Primitive()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            X = 5;
        КонецФункции
        """);
        // "5" на line 2, col 8 (1-based line → LSP line 1)
        var hover = await h.HoverAtAsync(1, 8);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("Число", text);
    }

    [Fact]
    public async Task Hover_On_Record_Declaration_Name_Shows_Header()
    {
        // Имя в объявлении Record'а — не выражение (в таблице типов его нет);
        // подсказка здесь — заголовок объявления (`Рекорд Точка`), как quick
        // info TS/C# на `interface Point`. Поля не разворачиваются: схема
        // видна в completion после точки.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число, Y: Число) КонецРекорда

        Функция F(): Число
            Возврат 0;
        КонецФункции
        """);
        // «Точка» в `Рекорд Точка(...)` (LSP 0, col 9).
        Assert.Equal("```typedbsl\nРекорд Точка\n```",
            (await h.HoverAtAsync(0, 9)).Markdown());
    }

    [Fact]
    public async Task Hover_On_Alias_Declaration_Name_Shows_Alias_Header()
    {
        // Псевдоним — прозрачное имя, в таблице типов его нет: раньше hover на
        // имени в объявлении был пустым. Теперь — `Псевдоним Имя = <тело>`,
        // как quick info TS/C# на `type Result = …`.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число) КонецРекорда

        Псевдоним Состояние = Точка | Неопределено;

        Процедура Тест()
        КонецПроцедуры
        """);
        // «Состояние» в `Псевдоним Состояние = ...` (LSP 2, col 12).
        Assert.Equal("```typedbsl\nПсевдоним Состояние = Точка | Неопределено\n```",
            (await h.HoverAtAsync(2, 12)).Markdown());
    }

    [Fact]
    public async Task Hover_On_Named_Derived_Record_Declaration_Shows_Source()
    {
        // `Рекорд X = <тип>` — именованный производный Record: в заголовке
        // видно, из какой схемы он получен, как в исходнике.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Point(А: Число) КонецРекорда

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>;

        Процедура Тест()
        КонецПроцедуры
        """);
        // «Полный» в объявлении (LSP 2, col 9).
        Assert.Equal("```typedbsl\nРекорд Полный = Расширить<Point, {Цвет: Строка}>\n```",
            (await h.HoverAtAsync(2, 9)).Markdown());
    }

    [Fact]
    public async Task Hover_On_Record_Type_Reference_Shows_Header()
    {
        // Имя типа в аннотации (`С: Точка`, `П: Пара<Число>`, `Ф: Полный`) —
        // quick info как в TS на `interface Точка` в позиции типа: заголовок
        // объявления, а не само имя типа (оно — тавтология).
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число) КонецРекорда
        Рекорд Пара<T>(Первый: T, Второй: T) КонецРекорда
        Рекорд Полный = Расширить<Точка, {Цвет: Строка}>

        Функция F(С: Точка, П: Пара<Число>, Ф: Полный): Число
            Возврат С.X;
        КонецФункции
        """);
        // Строка 4: `Функция F(С: Точка, П: Пара<Число>, Ф: Полный): Число`.
        Assert.Equal("```typedbsl\nРекорд Точка\n```",
            (await h.HoverAtAsync(4, 15)).Markdown());
        Assert.Equal("```typedbsl\nРекорд Пара<T>\n```",
            (await h.HoverAtAsync(4, 26)).Markdown());
        Assert.Equal("```typedbsl\nРекорд Полный = Расширить<Точка, {Цвет: Строка}>\n```",
            (await h.HoverAtAsync(4, 41)).Markdown());
    }

    [Fact]
    public async Task Hover_On_Alias_Type_Reference_Shows_Alias_Header()
    {
        // Псевдоним прозрачен, поэтому раньше hover на имени типа в аннотации
        // показывал только тело (`Точка | Неопределено`), а в типе возврата —
        // ничего. Теперь — объявление целиком, как `type X = …` в TS.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число) КонецРекорда

        Псевдоним Состояние = Точка | Неопределено;

        Функция F(С: Состояние): Состояние
            Возврат С;
        КонецФункции
        """);
        // Строка 4: `Функция F(С: Состояние): Состояние` — параметр и возврат.
        const string alias = "```typedbsl\nПсевдоним Состояние = Точка | Неопределено\n```";
        Assert.Equal(alias, (await h.HoverAtAsync(4, 15)).Markdown());
        Assert.Equal(alias, (await h.HoverAtAsync(4, 27)).Markdown());
    }

    [Fact]
    public async Task Hover_On_Parameter_Name_Shows_Type_Not_Declaration()
    {
        // Имя параметра (`С`), в отличие от имени типа в аннотации, — значение:
        // подсказка остаётся типом (как `(parameter) С: …` в TS).
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число) КонецРекорда

        Псевдоним Состояние = Точка | Неопределено;

        Функция F(С: Состояние): Число
            Возврат 0;
        КонецФункции
        """);
        // Строка 4: `Функция F(С: Состояние): Число` — имя параметра `С`.
        Assert.Equal("```typedbsl\nТочка | Неопределено\n```",
            (await h.HoverAtAsync(4, 10)).Markdown());
    }

    [Fact]
    public async Task Hover_On_Function_Declaration_Name_Shows_Signature()
    {
        // Имя в объявлении функции/процедуры (`FuncDeclAst` — структурный
        // контейнер, NodeAtPosition его имени не возвращает).
        var h = new LspTestHarness();
        h.Open("""
        Функция Сложить(А: Число, Б: Число): Число
            Возврат А + Б;
        КонецФункции
        """);
        // «Сложить» в объявлении (LSP 0, col 10).
        Assert.Equal("```typedbsl\nСложить(А: Число, Б: Число): Число\n```",
            (await h.HoverAtAsync(0, 10)).Markdown());
    }

    [Fact]
    public async Task Hover_On_Assigned_Record_Field_Shows_Field_Type()
    {
        // Цель присваивания (`Т.X = 2;`) не проходит через TypeOf (проверяется
        // CheckFieldAssignment) — раньше hover на `X` был пустым.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число) КонецРекорда

        Процедура Тест()
            Т = Новый Точка(1);
            Т.X = 2;
        КонецПроцедуры
        """);
        // «X» в `Т.X = 2;` (LSP 4, col 6).
        Assert.Equal("```typedbsl\nЧисло\n```", (await h.HoverAtAsync(4, 6)).Markdown());
    }

    [Fact]
    public async Task Hover_Shows_Local_Record_Without_Module_Prefix()
    {
        // Модуль назван (как в VS Code, где имя модуля приходит из manifest'а):
        // Record'ы своего модуля — без префикса модуля, как их пишут в исходнике.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Точка(X: Число) КонецРекорда

        Функция F(): Число
            Т = Новый Точка(1);
            Возврат Т.X;
        КонецФункции
        """, moduleName: "Модуль");
        // «Т» в `Т = Новый Точка(1);` (LSP 3, col 4).
        var text = (await h.HoverAtAsync(3, 4)).Markdown();
        Assert.NotNull(text);
        Assert.Equal("```typedbsl\nТочка\n```", text);
        Assert.DoesNotContain("Модуль.", text);
    }

    [Fact]
    public async Task Hover_On_Parameter_Shows_Type()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(X: Число): Число
            Возврат X;
        КонецФункции
        """);
        // "X" в "Возврат X" на line 2, col 12
        var hover = await h.HoverAtAsync(1, 12);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("Число", text);
    }

    [Fact]
    public async Task Hover_On_Record_Parameter_Shows_RecordType()
    {
        var h = new LspTestHarness();
        h.Open("""
        Record Point(X: Число) Экспорт

        Функция F(P: Point): Число
            Возврат P.X;
        КонецФункции
        """);
        // "P" в "Возврат P.X" (line 4, col 12 → LSP 3, 12)
        var hover = await h.HoverAtAsync(3, 12);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("Point", text);
    }

    [Fact]
    public async Task Hover_On_RecordSchema_Table_Parameter_Shows_Schema()
    {
        // P2-15a: схема видна в подсказке — «ТаблицаЗначений<Данные>».
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Данные>)
            ТЗ.Добавить();
        КонецПроцедуры
        """);
        // "ТЗ" в "ТЗ.Добавить()" (LSP 3, 4).
        var hover = await h.HoverAtAsync(3, 5);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("ТаблицаЗначений<Данные>", text);
    }

    [Fact]
    public async Task Hover_On_Derived_Record_Table_Parameter_Shows_Derived_Name()
    {
        // P2-15g: производный Record в схеме — каноническое имя в подсказке
        // (`БезПолей<Point, "А">`).
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Point(А: Число, Б: Строка) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, "А">>)
            ТЗ.Добавить();
        КонецПроцедуры
        """);
        // "ТЗ" в "ТЗ.Добавить()" (LSP 3, 5).
        var hover = await h.HoverAtAsync(3, 5);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("ТаблицаЗначений<БезПолей<Point, \"А\">>", text);
    }
    [Fact]
    public async Task Hover_On_RecordSchema_QuerySelection_Parameter_Shows_Schema()
    {
        // P2-15b: схема выборки видна в подсказке — «ВыборкаИзРезультатаЗапроса<Данные>».
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<Данные>)
            Выборка.Следующий();
        КонецПроцедуры
        """);
        // "Выборка" в "Выборка.Следующий()" (LSP 3, 6).
        var hover = await h.HoverAtAsync(3, 6);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("ВыборкаИзРезультатаЗапроса<Данные>", text);
    }

    [Fact]
    public async Task Hover_On_Derived_Record_QuerySelection_Parameter_Shows_Derived_Name()
    {
        // P2-15g + P2-15b: производный Record в схеме выборки — каноническое имя.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Point(А: Число, Б: Строка) КонецРекорда

        Процедура Тест(Выборка: ВыборкаИзРезультатаЗапроса<БезПолей<Point, "А">>)
            Выборка.Следующий();
        КонецПроцедуры
        """);
        // "Выборка" в "Выборка.Следующий()" (LSP 3, 6).
        var hover = await h.HoverAtAsync(3, 6);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("ВыборкаИзРезультатаЗапроса<БезПолей<Point, \"А\">>", text);
    }

    [Fact]
    public async Task Hover_On_RecordSchema_QueryResult_Parameter_Shows_Schema()
    {
        // P2-15i: схема результата запроса видна в подсказке — «РезультатЗапроса<Данные>».
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест(Результат: РезультатЗапроса<Данные>)
            Результат.Пустой();
        КонецПроцедуры
        """);
        // "Результат" в "Результат.Пустой()" (LSP 3, 6).
        var hover = await h.HoverAtAsync(3, 6);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("РезультатЗапроса<Данные>", text);
    }

    [Fact]
    public async Task Hover_On_RecordSchema_Tree_Parameter_Shows_Schema()
    {
        // P2-15i: дерево по группировкам — «ДеревоЗначений<Данные>».
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Дерево.Строки.Количество();
        КонецПроцедуры
        """);
        // "Дерево" в "Дерево.Строки.Количество()" (LSP 3, 6).
        var hover = await h.HoverAtAsync(3, 6);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("ДеревоЗначений<Данные>", text);
    }

    [Fact]
    public async Task Hover_On_RecordSchema_TreeRow_Shows_Row_Schema()
    {
        // P2-15i: строка дерева печатается как «СтрокаДереваЗначений<Данные>».
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест(Дерево: ДеревоЗначений<Данные>)
            Стр = Дерево.Строки[0];
            Стр.X = 1;
        КонецПроцедуры
        """);
        // "Стр" в "Стр.X = 1;" (LSP 4, 6).
        var hover = await h.HoverAtAsync(4, 6);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("СтрокаДереваЗначений<Данные>", text);
    }



    [Fact]
    public async Task Hover_On_Derived_Record_Union_Shows_Name_Once_Without_Fields_Expansion()
    {
        // P2-15g: схема производного Record'а уже целиком в каноническом имени
        // (`Расширить<Point, {Цвет: Строка}>`) — список полей рядом с ним не
        // дублируется, а примитивы печатаются по-русски (`Неопределено`).
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Point(А: Число) КонецРекорда

        Функция Расширенный(): Расширить<Point, {Цвет: Строка}> | Неопределено
            Возврат Неопределено;
        КонецФункции

        Процедура Тест()
            Данные = Расширенный();
        КонецПроцедуры
        """);
        // "Данные" в `Данные = Расширенный();` — line 8 (LSP 7), col 4.
        var hover = await h.HoverAtAsync(7, 4);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("Расширить<Point, {Цвет: Строка}> | Неопределено", text);
        Assert.DoesNotContain("А: Число", text);   // поля базы не дублируются
    }

    [Fact]
    public async Task Hover_On_Named_Derived_Record_Shows_Its_Name()
    {
        // P2-15h: именованный производный Record (`Рекорд Полный = Расширить<...>`)
        // — отдельный тип со своим коротким именем: в подсказке имя, а не
        // портянка `Расширить<Point, {...}>`.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Point(А: Число) КонецРекорда

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>;

        Функция Данные(): Полный | Неопределено
            Возврат Неопределено;
        КонецФункции

        Процедура Тест()
            Д = Данные();
        КонецПроцедуры
        """);
        // "Д" в `Д = Данные();` — line 10 (LSP 9), col 4.
        var hover = await h.HoverAtAsync(9, 4);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("Полный | Неопределено", text);
        Assert.DoesNotContain("Расширить<", text);
        Assert.DoesNotContain("Цвет: Строка", text);   // поля не разворачиваются
    }

    [Fact]
    public async Task Hover_On_Long_Union_Folds_Alternatives()
    {
        // Длинный union в подсказке сворачивается: первые 4 альтернативы и
        // «… (+K)» — как в IDE C#/TS, чтобы подсказка не превращалась в портянку.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд А(X: Число) КонецРекорда
        Рекорд Б(X: Число) КонецРекорда
        Рекорд В(X: Число) КонецРекорда
        Рекорд Г(X: Число) КонецРекорда
        Рекорд Д(X: Число) КонецРекорда

        Функция Данные(): А | Б | В | Г | Д
            Возврат Новый А(1);
        КонецФункции

        Процедура Тест()
            Х = Данные();
        КонецПроцедуры
        """);
        // «Х» в `Х = Данные();` — line 12 (LSP 11), col 4.
        var text = (await h.HoverAtAsync(11, 4)).Markdown();
        Assert.NotNull(text);
        Assert.Contains("А | Б | В | Г | … (+1)", text);
        Assert.DoesNotContain("| Д", text);
    }

    [Fact]
    public async Task Hover_On_Call_Shows_Signature()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(): Число
            Возврат СтрДлина("abc");
        КонецФункции
        """);
        // Cursor на "СтрДлина" (line 2, col 12 → LSP 1, 12)
        var hover = await h.HoverAtAsync(1, 12);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("СтрДлина", text);
        Assert.Contains("Строка", text);   // параметр
        Assert.Contains("Число", text);    // return
    }

    [Fact]
    public async Task Hover_In_Comment_Returns_Null()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            // какой-то комментарий
            X = 5;
        КонецФункции
        """);
        // Cursor внутри комментария (line 2 → LSP 1, col 10)
        var hover = await h.HoverAtAsync(1, 10);
        Assert.Null(hover);
    }

    [Fact]
    public async Task Hover_In_String_Returns_Null()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F()
            X = "abc";
        КонецФункции
        """);
        // Cursor внутри строки (line 2, col 10 → LSP 1, 10)
        var hover = await h.HoverAtAsync(1, 10);
        Assert.Null(hover);
    }

    [Fact]
    public async Task Hover_On_Lambda_Parameter_Shows_Type()
    {
        var h = new LspTestHarness();
        h.Open("""
        Record Employee(Age: Число) Экспорт
            Функция IsAdult(): Булево
                Возврат this.Age >= 18;
            КонецФункции
        КонецРекорда

        Функция F(People: Массив<Employee>): Массив<Employee>
            Возврат People.Фильтр(e => e.IsAdult());
        КонецФункции
        """);
        // "e" в теле лямбды (line 8, col 31 → LSP 7, 31)
        var hover = await h.HoverAtAsync(7, 31);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("Employee", text);
    }

    [Fact]
    public async Task Hover_On_Variable_From_Forward_Referenced_Function_Shows_Inferred_Type()
    {
        // P4-24b: служебная функция объявлена НИЖЕ вызывающей (стиль 1С) — тип её
        // возврата выводится fixpoint'ом до проверки вызывающей функции.
        var h = new LspTestHarness();
        h.Open("""
        Функция Экспортная(): Число
            Данные = Помощник();
            Возврат Данные;
        КонецФункции

        Функция Помощник()
            Возврат 42;
        КонецФункции
        """);
        // "Данные" в `Данные = Помощник();` — line 2 (LSP 1), col 4.
        var hover = await h.HoverAtAsync(1, 4);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("Число", text);
    }

    [Fact]
    public async Task Hover_On_Platform_Constructor_Shows_Signature()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            Описание = Новый ОписаниеТипов("Число");
        КонецПроцедуры
        """);
        // "ОписаниеТипов" на line 2 (LSP line 1), col 24 → курсор внутри NewExpr.
        var hover = await h.HoverAtAsync(1, 24);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("ОписаниеТипов(", text);
        Assert.Contains("Типы", text);
    }

    [Fact]
    public async Task Hover_After_Assignment_Shows_Narrowed_Type()
    {
        // P2-1i: присваивание сужает переменную для последующих операторов.
        var h = new LspTestHarness();
        h.Open("""
        Процедура F(X: Число | Массив) Экспорт
            X = Новый Массив;
            X.Количество();
        КонецПроцедуры
        """);
        // "X" в `X.Количество();` — line 3 (LSP 2), col 4.
        var hover = await h.HoverAtAsync(2, 4);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("Массив", text);
    }

    [Fact]
    public async Task Hover_Before_Assignment_Shows_Declared_Union()
    {
        // Сужение не течёт назад: в позиции ДО присваивания — объявленный union.
        var h = new LspTestHarness();
        h.Open("""
        Процедура F(X: Число | Массив) Экспорт
            X.Количество();
            X = Новый Массив;
            X.Количество();
        КонецПроцедуры
        """);
        // "X" в первой строке — line 2 (LSP 1), col 4.
        var hover = await h.HoverAtAsync(1, 4);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("Число | Массив", text);
    }

    [Fact]
    public async Task Hover_On_PictureLib_Member_Shows_Picture_Type()
    {
        // `БиблиотекаКартинок` — библиотека значений, а не системное перечисление:
        // значение имеет тип `Картинка`, а не `БиблиотекаКартинок`.
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест()
            К = БиблиотекаКартинок.АктивироватьЗадачу;
        КонецПроцедуры
        """);
        // `    К = БиблиотекаКартинок.АктивироватьЗадачу;` — имя члена с col 27.
        var hover = await h.HoverAtAsync(1, 30);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("Картинка", text);
    }

    [Fact]
    public async Task Hover_On_MetadataObject_Kind_Parameter_Shows_Kind_Type()
    {
        var h = new LspTestHarness();
        h.Open("""
        Процедура Тест(М: ОбъектМетаданных.Справочник)
            М.Имя;
        КонецПроцедуры
        """);
        // `    М.Имя;` — `М` на col 4.
        var hover = await h.HoverAtAsync(1, 4);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("ОбъектМетаданных.Справочник", text);
    }

    [Fact]
    public async Task Hover_On_Table_Created_By_Generic_New_Shows_Schema()
    {
        // P3-16: схема строки берётся из `Новый ТаблицаЗначений<Данные>()` —
        // аннотация не нужна.
        var h = new LspTestHarness();
        h.Open("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений<Данные>();
            ТЗ.Добавить();
        КонецПроцедуры
        """);
        // "ТЗ" в "ТЗ.Добавить()" (LSP 4, 4).
        var hover = await h.HoverAtAsync(4, 5);
        var text = hover.Markdown();
        Assert.NotNull(text);
        Assert.Contains("ТаблицаЗначений<Данные>", text);
    }

    [Fact]
    public async Task Hover_On_Call_Shows_Bsldoc_Documentation()
    {
        // bsldoc (std453) над объявлением — второй раздел подсказки, как
        // документация к методу в C#/TS; блок кода с сигнатурой остаётся первым.
        var h = new LspTestHarness();
        h.Open("""
        // Сумма двух чисел.
        //
        // Параметры:
        //   * А - Число - первое слагаемое
        //
        // Возвращаемое значение:
        //   Число - сумма
        Функция Сумма(А: Число): Число
            Возврат А;
        КонецФункции

        Функция Тест(): Число
            Возврат Сумма(1);
        КонецФункции
        """);
        // «Сумма» в объявлении `Функция Сумма(А: Число): Число` (LSP 7, col 9).
        var text = (await h.HoverAtAsync(7, 9)).Markdown();

        Assert.NotNull(text);
        Assert.StartsWith("```typedbsl\nСумма(А: Число): Число\n```", text);
        Assert.Contains("---", text);
        Assert.Contains("Сумма двух чисел.", text);
        Assert.Contains("**Параметры:**", text);
        Assert.Contains("`А` (`Число`) — первое слагаемое", text);
        Assert.Contains("**Возвращает:** Число - сумма", text);
    }

    [Fact]
    public async Task Hover_On_Cross_Module_Call_Shows_Bsldoc_From_Other_Module()
    {
        // bsldoc лежит в файле другого модуля проекта: комментарий берётся
        // оттуда (ModuleInfo.SourceText), а не из текущего файла.
        var dir = Path.Combine(Path.GetTempPath(), "ls_bsldoc_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 1, "modules": [
                { "file": "Core.tbsl", "name": "Core", "kind": "server-common" },
                { "file": "Main.tbsl", "name": "Main", "kind": "server" }
            ] }
            """);
            var corePath = Path.GetFullPath(Path.Combine(dir, "Core.tbsl"));
            var mainPath = Path.GetFullPath(Path.Combine(dir, "Main.tbsl"));
            File.WriteAllText(corePath, """
            // Сумма двух чисел.
            //
            // Параметры:
            //   * А - Число - первое слагаемое
            //
            // Возвращаемое значение:
            //   Число - сумма
            Функция Плюс(А: Число, Б: Число): Число Экспорт
                Возврат А + Б;
            КонецФункции
            """);
            const string mainSource = """
            Функция Тест(): Число
                Возврат Core.Плюс(1, 2);
            КонецФункции
            """;
            File.WriteAllText(mainPath, mainSource);

            var h = new LspTestHarness(uri: new Uri(mainPath));
            h.Open(mainSource);

            // «Плюс» в `Возврат Core.Плюс(1, 2);` (LSP line 1, col 17).
            var text = (await h.HoverAtAsync(1, 17)).Markdown();

            Assert.NotNull(text);
            Assert.Contains("Сумма двух чисел.", text);
            Assert.Contains("**Параметры:**", text);
            Assert.Contains("**Возвращает:** Число - сумма", text);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public async Task Hover_Without_Bsldoc_Has_No_Documentation_Section()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция Сумма(А: Число): Число
            Возврат А;
        КонецФункции

        Функция Тест(): Число
            Возврат Сумма(1);
        КонецФункции
        """);
        // «Сумма» в объявлении (LSP 0, col 9).
        var text = (await h.HoverAtAsync(0, 9)).Markdown();

        Assert.Equal("```typedbsl\nСумма(А: Число): Число\n```", text);
    }

    // ───────────── P2-7h: перегруженные платформенные сигнатуры ─────────────

    // P2-7h: у `Дата` две подписи — hover показывает ту, по которой компилятор
    // проверяет вызов: со строкой — «По строке», с числами — «По составляющим».
    [Fact]
    public async Task Hover_On_Overloaded_Function_Shows_String_Variant()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(): Дата
            Возврат Дата("20240101");
        КонецФункции
        """);
        // «Дата» вызова: `    Возврат Дата(` — col 12.
        var text = (await h.HoverAtAsync(1, 13)).Markdown();

        Assert.NotNull(text);
        Assert.Contains("Дата(Значение: Строка): Дата", text);
        Assert.DoesNotContain("Год: Число", text);
    }

    [Fact]
    public async Task Hover_On_Overloaded_Function_Shows_Parts_Variant()
    {
        var h = new LspTestHarness();
        h.Open("""
        Функция F(): Дата
            Возврат Дата(2024, 1, 1);
        КонецФункции
        """);
        // «Дата» вызова: `    Возврат Дата(` — col 12.
        var text = (await h.HoverAtAsync(1, 13)).Markdown();

        Assert.NotNull(text);
        Assert.Contains("Дата(Год: Число, Месяц: Число, День: Число", text);
    }

    [Fact]
    public async Task Hover_On_Coalesce_Shows_Narrowed_Type()
    {
        // P3-21: `А ?? 0` — тип Число (сужение `Число | Неопределено` плюс
        // правый операнд); hover на самом операторе берёт тип выражения.
        var h = new LspTestHarness();
        h.Open("""
        Функция F(А: Число | Неопределено): Число
            Возврат А ?? 0;
        КонецФункции
        """);
        // `??` — line 2 (LSP 1), col 14.
        var text = (await h.HoverAtAsync(1, 14)).Markdown();

        Assert.NotNull(text);
        Assert.Contains("Число", text);
        Assert.DoesNotContain("Неопределено", text);
    }

    [Fact]
    public async Task Hover_On_Safe_Chain_Shows_Union_With_Undefined()
    {
        // P3-21: `З?.Клиент?.Наименование` — тип `Строка | Неопределено`.
        var h = new LspTestHarness();
        h.Open("""
        Record Клиент(Наименование: Строка)
        КонецРекорда

        Record Заказ(Клиент: Клиент | Неопределено)
        КонецРекорда

        Функция F(З: Заказ | Неопределено): Строка | Неопределено
            Возврат З?.Клиент?.Наименование;
        КонецФункции
        """);
        // `Наименование` в цепочке — line 8 (LSP 7), col 25.
        var text = (await h.HoverAtAsync(7, 25)).Markdown();

        Assert.NotNull(text);
        Assert.Contains("Строка", text);
        Assert.Contains("Неопределено", text);
    }

    [Fact]
    public async Task Hover_On_Interpolated_Expression_Shows_Type()
    {
        // P3-22: выражение внутри `{…}` — обычный узел AST с настоящей позицией.
        var h = new LspTestHarness();
        h.Open("""
        Функция F(Сумма: Число): Строка
            Возврат f"Итог: {Сумма}";
        КонецФункции
        """);
        // `Сумма` внутри `{…}` — line 2 (LSP 1), col 22.
        var text = (await h.HoverAtAsync(1, 22)).Markdown();

        Assert.NotNull(text);
        Assert.Contains("Число", text);
    }
}

