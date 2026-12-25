using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class PlatformTypeSemanticTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Позитив ─────────────

    [Fact]
    public void Query_Execute_Returns_ResultQuery()
    {
        var diags = Analyze("""
        Процедура Тест()
            Запрос = Новый Запрос("ВЫБРАТЬ 1");
            Результат: РезультатЗапроса = Запрос.Выполнить();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Query_Chain_Returns_Boolean()
    {
        var diags = Analyze("""
        Процедура Тест()
            Запрос = Новый Запрос("ВЫБРАТЬ 1");
            Выборка = Запрос.Выполнить().Выбрать();
            Если Выборка.Следующий() Тогда
                Сообщить("есть");
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Array_Count_Returns_Number()
    {
        var diags = Analyze("""
        Процедура Тест()
            Массив = Новый Массив;
            N: Число = Массив.Количество();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Struct_Literal_Count_Returns_Number()
    {
        // {X: 1} → StructType → нормализуется в "Структура" → реестр
        var diags = Analyze("""
        Процедура Тест()
            S = {X: 1};
            N: Число = S.Количество();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Query_Text_Property_Returns_String()
    {
        var diags = Analyze("""
        Процедура Тест()
            Запрос = Новый Запрос("ВЫБРАТЬ 1");
            S: Строка = Запрос.Текст;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ResultQuery_Empty_Property_Returns_Boolean()
    {
        var diags = Analyze("""
        Процедура Тест()
            Запрос = Новый Запрос("ВЫБРАТЬ 1");
            Результат = Запрос.Выполнить();
            B: Булево = Результат.Пустой;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Add_Returns_Row()
    {
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            Стр: СтрокаТаблицыЗначений = ТЗ.Добавить();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Columns_Property_Returns_ColumnCollection()
    {
        // Свойство платформенного типа (platform-types.json → `properties`):
        // ТЗ.Колонки → КоллекцияКолонокТаблицыЗначений. Раньше было Unknown
        // (свойства искались только у PlatformType/ref-типов, а не у NamedType).
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            Колонки: КоллекцияКолонокТаблицыЗначений = ТЗ.Колонки;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Columns_Chain_Add_Returns_Column()
    {
        // Цепочка свойство → метод → свойство: ТЗ.Колонки.Добавить("Цена").Имя
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            Колонка: КолонкаТаблицыЗначений = ТЗ.Колонки.Добавить("Цена");
            Имя: Строка = Колонка.Имя;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Columns_Add_With_Skipped_Optional_Arg_Is_Ok()
    {
        // Пропуск optional-параметра через запятую (`Добавить("Цена", , "Цена", 10)`)
        // раньше давал ложную ошибку «Параметр 2 не может быть пропущен»:
        // у платформенных методов FunctionType.OptionalCount был 0.
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Цена", , "Цена", 10);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Platform_Function_With_Skipped_Optional_Arg_Is_Ok()
    {
        // Формат(Значение, ФорматнаяСтрока = ...) — пропуск ФорматнойСтроки.
        var diags = Analyze("""
        Процедура Тест()
            С = Формат(5, , "ЧГ=0");
            Сообщить(С);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Негатив ─────────────

    [Fact]
    public void Platform_Method_Skipped_Required_Arg_Is_Still_Error()
    {
        // УстановитьПараметр(Имя: Строка, Значение: Любое) — оба обязательны.
        var diags = Analyze("""
        Процедура Тест()
            Запрос = Новый Запрос;
            Запрос.УстановитьПараметр(, 1);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не может быть пропущен"));
    }


    [Fact]
    public void Table_Columns_Property_Type_Mismatch_Is_Error()
    {
        // Свойство резолвится в реальный тип (а не Unknown) — несовместимое
        // присваивание должно ловиться.
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            N: Число = ТЗ.Колонки;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("КоллекцияКолонокТаблицыЗначений"));
    }

    [Fact]
    public void Array_Insert_Wrong_Arg_Type_Is_Error()
    {
        // Массив.Вставить(Число, T) — передаём Строку первым аргументом.
        var diags = Analyze("""
        Процедура Тест()
            Массив = Новый Массив;
            Массив.Вставить("x", 5);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Аргумент 1"));
    }

    [Fact]
    public void Array_Get_Returns_Element_Type()
    {
        // P2-7: A.Получить(i) → T (элемент Массив<T>).
        var diags = Analyze("""
        Функция F(A: Массив<Число>): Число
            Возврат A.Получить(0);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Array_Add_Wrong_Element_Type_Is_Error()
    {
        // P2-7: A.Добавить(x) — x должен быть T (элемент Массив<T>).
        var diags = Analyze("""
        Процедура Тест()
            A: Массив<Число> = Новый Массив;
            A.Добавить("строка");
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Array_Count_Assigned_To_String_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            Массив = Новый Массив;
            S: Строка = Массив.Количество();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Регрессия: StructType без реестра ─────────────

    [Fact]
    public void Struct_Unknown_Field_Still_Errors()
    {
        // {X: 1}.Y — Y нет в реестре, нет в полях, HasUnknownFields = false → Error
        var diags = Analyze("""
        Процедура Тест()
            S = {X: 1};
            N = S.Y;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("не имеет поля 'Y'"));
    }

    // ───────────── Конструкторы платформенных типов (Новый X(...)) ─────────────

    [Fact]
    public void OpisanieTipov_Ctor_With_Qualifiers_No_Diagnostics()
    {
        // Регрессия: `Новый ОписаниеТипов(...)` + вложенный `Новый КвалификаторыЧисла(...)`
        // + `ДопустимыйЗнак.Неотрицательный`. Сигнатуры конструкторов —
        // platform-overrides.json → types.<Имя>.constructors.
        var diags = Analyze("""
        Процедура Тест()
            Описание = Новый ОписаниеТипов("Число", Новый КвалификаторыЧисла(10, 0, ДопустимыйЗнак.Неотрицательный));
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void OpisanieTipov_Ctor_Wrong_Arg_Type_Is_Error()
    {
        // У «ОписаниеТипов» в справке два конструктора: копирующий
        // (`ИсходноеОписаниеТипов: ОписаниеТипов?`) и от списка типов
        // (`Типы: Массив | Строка`). Диагностика идёт по первому — по нему
        // и ожидание типа. Раньше в оверрайде была одна подпись с `Типы: Строка`
        // и сообщение гласило «ожидается 'String'».
        var diags = Analyze("""
        Процедура Тест()
            Описание = Новый ОписаниеТипов(5);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Аргумент 1") &&
            d.Message.Contains("ожидается 'ОписаниеТипов'"));
    }

    [Fact]
    public void KvalifikatoryChisla_Ctor_Wrong_Arg_Type_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            К = Новый КвалификаторыЧисла("десять");
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Аргумент 1"));
    }

    [Fact]
    public void TableOfValues_Ctor_Without_Args_Ok()
    {
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Системные перечисления ─────────────

    [Fact]
    public void Enum_Member_Has_Enum_Type()
    {
        var diags = Analyze("""
        Процедура Тест()
            З: ДопустимыйЗнак = ДопустимыйЗнак.Неотрицательный;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Enum_Member_Assigned_To_Number_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            З: Число = ДопустимыйЗнак.Неотрицательный;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Enum_Unknown_Value_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            З = ДопустимыйЗнак.Ерунда;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("не имеет значения 'Ерунда'"));
    }


    // ───────────── Библиотеки значений (БиблиотекаКартинок, WebЦвета, ...) ─────────────

    [Fact]
    public void PictureLib_Member_Has_Picture_Type()
    {
        // `БиблиотекаКартинок` — не системное перечисление: значение имеет тип
        // `Картинка`, а не сам объект библиотеки.
        var diags = Analyze("""
        Процедура Тест()
            К: Картинка = БиблиотекаКартинок.АктивироватьЗадачу;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void PictureLib_Member_Assigned_To_Number_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            К: Число = БиблиотекаКартинок.АктивироватьЗадачу;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void PictureLib_Unknown_Name_Is_Not_An_Error()
    {
        // Набор имён открыт: предопределённые картинки платформы + общие картинки
        // конфигурации (`<CommonPicture>`), поэтому незнакомое имя — не ошибка,
        // а значение того же типа `Картинка`.
        var diags = Analyze("""
        Процедура Тест()
            К: Картинка = БиблиотекаКартинок.ОбщаяКартинкаКонфигурации;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void PictureLib_Member_Chained_Methods_Work()
    {
        // `Высота()` в данных bsl-context — `Число | Неопределено` (картинка может
        // не иметь размера), поэтому берём метод с однозначным возвратом.
        var diags = Analyze("""
        Процедура Тест()
            В: Число = БиблиотекаКартинок.АктивироватьЗадачу.КоличествоКадров();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void PictureLib_Object_As_Value_Is_Known()
    {
        // Имя библиотеки — не переменная: голое `БиблиотекаКартинок` — объект
        // своего типа, «переменная не определена» не выдаётся.
        var diags = Analyze("""
        Процедура Тест()
            Картинки: БиблиотекаКартинок = БиблиотекаКартинок;
            К: Картинка = Картинки.АктивироватьЗадачу;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void PictureLib_Is_Not_System_Enum_In_Diagnostics()
    {
        // Раньше `БиблиотекаКартинок` считалась перечислением и на любое имя вне
        // списка hbk писала «Системное перечисление ... не имеет значения».
        var diags = Analyze("""
        Процедура Тест()
            К = БиблиотекаКартинок.AppStore;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Системное перечисление"));
    }

    [Fact]
    public void WebColors_Member_Has_Color_Type()
    {
        var diags = Analyze("""
        Процедура Тест()
            Ц: Цвет = WebЦвета.Белый;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void WebColors_Unknown_Name_Is_Error()
    {
        // Закрытая платформой библиотека (без метаданных) — полный список имён
        // известен, неизвестное имя диагностируется.
        var diags = Analyze("""
        Процедура Тест()
            Ц = WebЦвета.НетТакогоЦвета;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("не имеет значения 'НетТакогоЦвета'"));
    }

    [Fact]
    public void StyleColors_Member_Has_Color_Type()
    {
        // `ЦветаСтиля` — библиотека значений (предопределённые + элементы стиля
        // конфигурации), значения типа `Цвет`.
        var diags = Analyze("""
        Процедура Тест()
            Ц: Цвет = ЦветаСтиля.ЦветАкцента;
            Ш: Шрифт = ШрифтыСтиля.ЗаголовокПервогоУровня;
            Р: Рамка = РамкиСтиля.РамкаЭлементаУправления;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Symbols_Member_Has_String_Type()
    {
        var diags = Analyze("""
        Процедура Тест()
            С: Строка = Символы.Таб;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }


    // ───────────── P2-8: колонки ТаблицаЗначений ─────────────

    [Fact]
    public void Table_Column_Type_From_DescriptionOfTypes_Tracked()
    {
        // `Колонки.Добавить("Сумма", Описание)` + `Стр = ТЗ.Добавить()` →
        // `Стр.Сумма: Число`, присваивание строки — ошибка.
        var diags = Analyze("""
        Процедура Тест()
            Описание = Новый ОписаниеТипов("Число", Новый КвалификаторыЧисла(10, 0, ДопустимыйЗнак.Неотрицательный));
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Описание);
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Сумма = "";
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("колонку 'Сумма'"));
    }

    [Fact]
    public void Table_Column_Type_From_Inline_Description_Known_For_Read()
    {
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            НоваяСтрока = ТЗ.Добавить();
            Сумма: Число = НоваяСтрока.Сумма;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Column_Read_Assigned_To_String_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            НоваяСтрока = ТЗ.Добавить();
            Сумма: Строка = НоваяСтрока.Сумма;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Table_Column_Correct_Value_No_Diagnostics()
    {
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Сумма = 10;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Column_Without_Description_Is_Permissive()
    {
        // Описание типа не передано → колонка не типизируется: присваивание
        // любого значения не даёт ошибок (динамика).
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Данные");
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Данные = "";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Unknown_Column_Assignment_Is_Error()
    {
        // Колонки таблицы известны полностью (`Новый ТаблицаЗначений` +
        // литеральные имена), а `Другое` среди них нет: в 1С — ошибка времени
        // выполнения «Поле объекта не обнаружено».
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Другое = "";
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("не имеет колонки 'Другое'", diag.Message);
    }

    [Fact]
    public void Table_Unknown_Column_Assignment_Is_Warning_In_NonStrict()
    {
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Другое = "";
        КонецПроцедуры
        """, strict: false);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("не имеет колонки 'Другое'"));
    }

    [Fact]
    public void Table_Column_Added_With_Dynamic_Name_Disables_Unknown_Column_Check()
    {
        // Имя колонки — не литерал (`Добавить(Имя)`): состав колонок неизвестен,
        // «не имеет колонки» не выдаём.
        var diags = Analyze("""
        Процедура Тест(Имя: Строка)
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            ТЗ.Колонки.Добавить(Имя, Новый ОписаниеТипов("Число"));
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Другое = "";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Passed_To_Call_Disables_Unknown_Column_Check()
    {
        // Таблица передана в процедуру — та могла добавить колонки.
        var diags = Analyze("""
        Процедура ДобавитьКолонки(Т: ТаблицаЗначений)
            Т.Колонки.Добавить("Другое", Новый ОписаниеТипов("Число"));
        КонецПроцедуры

        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            ДобавитьКолонки(ТЗ);
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Другое = "";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Column_Removal_Disables_Unknown_Column_Check()
    {
        // `Колонки.Удалить(0)` — по индексу: какую колонку убрали, неизвестно,
        // поэтому полноту набора снимаем (ложных «не имеет колонки» нет).
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            ТЗ.Колонки.Удалить(0);
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Другое = "";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Columns_Clear_Leaves_No_Columns()
    {
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            ТЗ.Колонки.Очистить();
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Сумма = 1;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("не имеет колонки 'Сумма'", diag.Message);
    }

    [Fact]
    public void Table_Column_From_Parameter_Table_Is_Permissive()
    {
        // Таблица пришла параметром: её колонки неизвестны — молчим.
        var diags = Analyze("""
        Процедура Тест(ТЗ: ТаблицаЗначений)
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Другое = "";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_ForEach_Row_Column_Type_And_Unknown_Column_Are_Checked()
    {
        // Переменная цикла `Для Каждого Стр Из ТЗ` — строка этой таблицы.
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            Для Каждого Стр Из ТЗ Цикл
                Стр.Сумма = 10;
                Стр.Другое = "";
            КонецЦикла;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Contains("не имеет колонки 'Другое'", diag.Message);
    }

    [Fact]
    public void Table_Column_Added_With_Unknown_Type_Is_NotEmpty()
    {
        // Колонка без распознанного типа: тип не проверяем, но колонка есть —
        // «не имеет колонки» не выдаём.
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Данные", Новый ОписаниеТипов("НеизвестныйТип"));
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Данные = "";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Copy_Keeps_Columns_For_Unknown_Column_Check()
    {
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            Копия = ТЗ.Скопировать();
            НоваяСтрока = Копия.Добавить();
            НоваяСтрока.Сумма = "";
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Contains("колонку 'Сумма'", diag.Message);
    }

    [Fact]
    public void Table_Alias_Assignment_Disables_Unknown_Column_Check()
    {
        // `ТЗ2 = ТЗ` — алиас: колонки известны, но полноту набора гарантировать
        // нельзя (колонку могут добавить через любую из ссылок).
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Сумма", Новый ОписаниеТипов("Число"));
            ТЗ2 = ТЗ;
            НоваяСтрока = ТЗ2.Добавить();
            НоваяСтрока.Другое = "";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Table_Column_Type_From_Multiple_Types_Description()
    {
        // "Число, Строка" → union; число и строка совместимы, булево — нет.
        var diags = Analyze("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            ТЗ.Колонки.Добавить("Значение", Новый ОписаниеТипов("Число(15, 2), Строка(100)"));
            НоваяСтрока = ТЗ.Добавить();
            НоваяСтрока.Значение = "текст";
            НоваяСтрока.Значение = 5;
            НоваяСтрока.Значение = Истина;
        КонецПроцедуры
        """);
        Assert.Single(diags);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }


    // ───────────── P2-13: неопределённые имена ─────────────

    [Fact]
    public void Undefined_Variable_In_Call_Argument_Is_Error()
    {
        // Регрессия: `НеОписаниеТипов` (опечатка) раньше молча давала Unknown.
        var diags = Analyze("""
        Процедура Тест()
            ТаблицаЗначений = Новый ТаблицаЗначений;
            ТаблицаЗначений.Колонки.Добавить("Сумма", НеОписаниеТипов);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'НеОписаниеТипов' не определена"));
    }

    [Fact]
    public void Undefined_Variable_Is_Warning_In_NonStrict()
    {
        var diags = Analyze("""
        Процедура Тест()
            X = НеизвестнаяПеременная;
        КонецПроцедуры
        """, strict: false);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("'НеизвестнаяПеременная' не определена"));
    }

    [Fact]
    public void Undefined_Function_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест()
            НесуществующаяПроцедура(1);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'НесуществующаяПроцедура' не найдена"));
    }

    [Fact]
    public void Platform_Global_Names_Are_Not_Undefined()
    {
        // Метаданные и т.п. — свойства глобального контекста (globals в
        // platform-overrides.json), а не переменные: «не определена» не выдаём.
        var diags = Analyze("""
        Процедура Тест()
            М = Метаданные;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── ОбъектМетаданных (виды объектов метаданных) ─────────────

    [Fact]
    public void MetadataObject_Kind_Property_Is_Typed()
    {
        // В hbk вид записан как «ОбъектМетаданных: Справочник»; в исходнике —
        // через точку (двоеточие в грамматике недопустимо). Имя: Строка.
        var diags = Analyze("""
        Функция F(М: ОбъектМетаданных.Справочник): Строка
            Возврат М.Имя;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void MetadataObject_Kind_Method_Is_Typed()
    {
        var diags = Analyze("""
        Функция F(М: ОбъектМетаданных.Документ): Строка
            Возврат М.ПолноеИмя();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void MetadataObject_Kind_Wrong_Member_Type_Is_Error()
    {
        var diags = Analyze("""
        Функция F(М: ОбъектМетаданных.Справочник): Число
            Возврат М.Имя;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void MetadataObject_Kind_Specific_Member_Is_Typed()
    {
        // Реквизиты есть только у вида Справочник; значение — коллекция объектов метаданных.
        var diags = Analyze("""
        Процедура Тест(М: ОбъектМетаданных.Справочник)
            Коллекция: КоллекцияОбъектовМетаданных = М.Реквизиты;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void MetadataObject_Collection_Element_Is_Metadata_Object()
    {
        // КоллекцияОбъектовМетаданных.Получить() в данных платформы отдаёт union
        // из 70 видов («ОбъектМетаданных.X | ... | ОбъектМетаданных.Y») — по нему
        // нельзя прочитать ни один общий член. Оверрайд сужает возврат до базового
        // «ОбъектМетаданных» (у него общие члены: Имя, Синоним, ...).
        var diags = Analyze("""
        Функция F(М: ОбъектМетаданных.Справочник): Строка
            Возврат М.Реквизиты.Получить(0).Имя;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void MetadataObject_Kind_Is_Assignable_To_Base()
    {
        // Вид совместим с общим типом (ОбъектМетаданных.Справочник ⊑ ОбъектМетаданных).
        var diags = Analyze("""
        Процедура Тест(М: ОбъектМетаданных.Справочник)
            База: ОбъектМетаданных = М;
            Имя: Строка = База.Имя;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void MetadataObject_Base_Is_Not_Assignable_To_Kind()
    {
        // Обратное сужение неявно запрещено (как в C#/TS) — нужен ТипЗнч-guard.
        var diags = Analyze("""
        Процедура Тест(Б: ОбъектМетаданных)
            М: ОбъектМетаданных.Справочник = Б;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void MetadataObject_Base_Type_Has_Common_Members()
    {
        // Статьи «ОбъектМетаданных» в hbk нет: реестр синтезирует её из членов,
        // общих для подавляющего большинства видов.
        var diags = Analyze("""
        Функция F(Б: ОбъектМетаданных): Строка
            Возврат Б.ПолноеИмя();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void MetadataObject_TypeOf_Guard_Narrows_Kind()
    {
        // ТипЗнч-guard по виду сужает общий тип до вида.
        var diags = Analyze("""
        Функция F(М: ОбъектМетаданных | Неопределено): Строка
            Если ТипЗнч(М) = Тип("ОбъектМетаданных.Справочник") Тогда
                Возврат М.Имя;
            КонецЕсли;
            Возврат "";
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void MetadataObject_Unknown_Kind_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест(М: ОбъектМетаданных.НесуществующийВид)
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── A1: неизвестный член вида метаданных ─────────────

    [Fact]
    public void MetadataObject_Kind_Unknown_Property_Is_Error()
    {
        // A1: состав членов вида закрыт (справка 1С) — опечатка ловится.
        var diags = Analyze("""
        Процедура Тест(М: ОбъектМетаданных.Справочник)
            Х = М.НетТакого;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не имеет члена 'НетТакого'"));
    }

    [Fact]
    public void MetadataObject_Kind_Unknown_Method_Is_Error()
    {
        var diags = Analyze("""
        Процедура Тест(М: ОбъектМетаданных.Справочник)
            М.НетТакогоМетода();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не имеет члена 'НетТакогоМетода'"));
    }

    [Fact]
    public void MetadataObject_Base_Unknown_Member_Hints_At_Kind_Narrowing()
    {
        var diags = Analyze("""
        Процедура Тест(Б: ОбъектМетаданных)
            Х = Б.Реквизиты;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не имеет члена 'Реквизиты'") &&
            d.Message.Contains("ОбъектМетаданных.Справочник"));
    }

    [Fact]
    public void MetadataObject_Unknown_Member_Is_Warning_When_Not_Strict()
    {
        var diags = Analyze("""
        Процедура Тест(М: ОбъектМетаданных.Справочник)
            Х = М.НетТакого;
        КонецПроцедуры
        """, strict: false);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("не имеет члена 'НетТакого'"));
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }
}
