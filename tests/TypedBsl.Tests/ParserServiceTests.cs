using TypedBsl.Compiler;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ParserServiceTests
{
    [Fact]
    public void Parses_Valid_Procedure()
    {
        var source = "Процедура Тест() КонецПроцедуры";
        var result = new BslParserService().Parse(source);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.NotNull(result.Tree);
    }

    [Fact]
    public void Reports_Error_For_Garbage_Input()
    {
        var source = "Процедура (((";
        var result = new BslParserService().Parse(source);

        Assert.False(result.Success);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void Parses_Lambda_With_Typed_Params()
    {
        var source = "Ф = (x: Число, y: Число) => x + y;";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Parses_Lambda_With_No_Params()
    {
        var source = "Ф = () => Истина;";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Parses_Single_Param_Lambda_Without_Parens()
    {
        var source = "Ф = x => x * 2;";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Parses_Function_Return_Type()
    {
        var source = "Функция F(A: Число): Число Возврат A; КонецФункции";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Parses_Var_With_Type()
    {
        var source = "Перем X: Число;";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    [Fact]
    public void Parses_Function_Type_As_Var_Type()
    {
        var source = "Перем F: (Число, Число) => Число;";
        var result = new BslParserService().Parse(source);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    // ───────────── Строгая `;`-семантика (разделитель, а не терминатор) ─────────────

    [Fact]
    public void Semicolon_After_Function_Header_Is_Error()
    {
        var result = new BslParserService().Parse("""
        Функция Г();
            А = 1;
        КонецФункции
        """);
        Assert.False(result.Success);
    }

    [Fact]
    public void Missing_Semicolon_Between_Statements_Is_Error()
    {
        var result = new BslParserService().Parse("""
        Функция Г()
            А = 1
            Б = 2;
        КонецФункции
        """);
        Assert.False(result.Success);
    }

    [Fact]
    public void Semicolon_After_EndFunction_Is_Error()
    {
        var result = new BslParserService().Parse("""
        Функция Г()
            А = 1;
        КонецФункции;
        """);
        Assert.False(result.Success);
    }

    [Fact]
    public void Last_Statement_Without_Semicolon_Is_Ok()
    {
        var result = new BslParserService().Parse("""
        Функция Г()
            А = 1;
            Б = 2
        КонецФункции
        """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    // ───────────── `#Использовать` удалена из языка ─────────────

    [Fact]
    public void Legacy_Use_Directive_Reports_Hint()
    {
        // Директивы больше нет: модули манифеста видны друг другу. Вместо
        // generic syntax error — понятное сообщение, что делать.
        var result = new BslParserService().Parse("""
        #Использовать "A"
        Функция Тест() КонецФункции
        """);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 1 && e.Message.Contains("#Использовать больше не поддерживается"));
    }

    [Fact]
    public void Legacy_Use_Directive_English_Reports_Hint()
    {
        var result = new BslParserService().Parse("""
        #Use "A"
        Функция Тест() КонецФункции
        """);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 1 && e.Message.Contains("#Использовать больше не поддерживается"));
    }

    [Fact]
    public void Region_Directive_Is_Not_Treated_As_Legacy_Use()
    {
        // `#Область` — живая директива; подмена сообщения не должна её задевать.
        var result = new BslParserService().Parse("""
        #Область Тест
        Функция Тест() КонецФункции
        #КонецОбласти
        """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    // ───────────── Двухстадийный разбор (P3-19: SLL → LL) ─────────────

    [Fact]
    public void Valid_Code_With_Calls_And_Args_Parses_Without_Errors()
    {
        // Именно эти конструкции раньше уводили предикцию в LL (см.
        // BslParserService.ParseTwoStage); SLL-прогон должен их разобрать.
        var result = new BslParserService().Parse("""
        Рекорд Запись(Код: Число, Цена: Число, Активен: Булево) КонецРекорда

        Функция Сумма(Строки: Массив<Запись>): Число
            Отфильтрованные = Строки.Фильтр(с => с.Активен);
            Возврат Отфильтрованные.Свернуть((Сумма, с) => Сумма + с.Цена, 0);
        КонецФункции
        """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
        Assert.Empty(result.Errors);
    }

    [Fact]
    public void Invalid_Code_Still_Reports_Errors_After_TwoStage_Parse()
    {
        // SLL не справился → повторный проход в LL: диагностика обязана остаться.
        var result = new BslParserService().Parse("""
        Функция Тест(): Число
            Возврат 1;
        """);
        Assert.False(result.Success);
        Assert.NotEmpty(result.Errors);
    }

    [Fact]
    public void TwoStage_Parse_Reports_Same_Semicolon_Error()
    {
        // Пост-проверка `;` идёт уже по финальному дереву (после LL-прохода).
        var result = new BslParserService().Parse("""
        Функция Тест()
            А = 1
            Б = 2;
        КонецФункции
        """);
        Assert.False(result.Success);
        Assert.Contains(result.Errors, e => e.Message.Contains("Пропущен символ ';'"));
    }

    [Fact]
    public void TwoStage_Parse_Keeps_Multiline_Strings()
    {
        // Предикаты `|`-строк перенесены внутрь правила (P3-19): лексер не
        // должен потерять многострочные строки.
        var result = new BslParserService().Parse("""
        Функция Тест(): Строка
            Возврат "Первая строка
            |Вторая строка";
        КонецФункции
        """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    // P4-11: английские алиасы ключевых слов зарезервированы и в русской
    // конфигурации (список — в README, «Зарезервированные слова»).
    [Theory]
    [InlineData("Raise")]
    [InlineData("Function")]
    [InlineData("If")]
    [InlineData("Case")]
    [InlineData("Await")]
    [InlineData("Record")]
    [InlineData("ВызватьИсключение")]
    [InlineData("Рекорд")]
    public void Keyword_Cannot_Be_Used_As_Identifier(string keyword)
    {
        var result = new BslParserService().Parse($"Перем {keyword} = 1;");
        Assert.False(result.Success);
    }

    [Fact]
    public void Keyword_Is_Allowed_After_Dot()
    {
        var result = new BslParserService().Parse("""
        Процедура П()
            С = Новый Структура;
            С.Record = 2;
        КонецПроцедуры
        """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    // ───────────── T-9: зарезервированное слово в позиции имени ─────────────

    // T-9: «Исключение» — ключевое слово (`Попытка … Исключение … КонецПопытки`),
    // поэтому в имени параметра/поля компилятор обязан сказать по-русски, что
    // слово зарезервировано, а не выдавать «mismatched input … expecting
    // {'&', VAL_KEYWORD, IDENTIFIER}».
    [Fact]
    public void ReservedWord_As_Record_Field_Gives_Clear_Message()
    {
        var result = new BslParserService().Parse("Рекорд Итог(Код: Число, Исключение: Строка);");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 1 && e.Message.Contains("«Исключение» — зарезервированное слово языка") &&
            e.Message.Contains("Переименуйте"));
    }

    [Fact]
    public void ReservedWord_As_Param_Name_Gives_Clear_Message()
    {
        var result = new BslParserService().Parse("""
        Функция Ф(Исключение: Строка): Число
            Возврат 1;
        КонецФункции
        """);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 1 && e.Message.Contains("«Исключение» — зарезервированное слово языка"));
    }

    [Fact]
    public void ReservedWord_As_Var_Name_Gives_Clear_Message()
    {
        var result = new BslParserService().Parse("Перем Исключение: Строка;");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 1 && e.Message.Contains("«Исключение» — зарезервированное слово языка"));
        Assert.DoesNotContain(result.Errors, e => e.Message.Contains("mismatched input"));
    }

    [Fact]
    public void ReservedWord_In_Statement_Gives_Clear_Message()
    {
        var result = new BslParserService().Parse("""
        Процедура П()
            Исключение = 1;
        КонецПроцедуры
        """);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 2 && e.Message.Contains("«Исключение» — зарезервированное слово языка") &&
            e.Message.Contains("не может быть именем"));
    }

    // Обычное употребление ключевого слова по назначению не должно ломаться:
    // `Исключение` в блоке `Попытка … КонецПопытки` — не имя, а часть синтаксиса.
    [Fact]
    public void Exception_Keyword_In_Try_Block_Is_Still_Valid()
    {
        var result = new BslParserService().Parse("""
        Процедура П()
            Попытка
                А = 1;
            Исключение
                А = 2;
            КонецПопытки;
        КонецПроцедуры
        """);
        Assert.True(result.Success, string.Join("; ", result.Errors));
    }

    // Латиница-алиас (`Except`) тоже зарезервирована.
    [Fact]
    public void ReservedWord_English_Alias_As_Param_Name_Gives_Clear_Message()
    {
        var result = new BslParserService().Parse("Функция Ф(Except: Строка): Число Возврат 1; КонецФункции");

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Message.Contains("«Except» — зарезервированное слово языка"));
    }

    // ───────────── P4-32: `Record` объявляется до функций ─────────────

    // Record ниже функций — слово на своём месте: сообщение T-9 про
    // «переименование» отправляет читателя не туда (см. §6.6 руководства).
    [Fact]
    public void Record_After_Function_Gives_Move_To_Top_Message()
    {
        var result = new BslParserService().Parse("""
        Функция Описание(): Строка
            Возврат "x";
        КонецФункции

        Record Заказ(Номер: Строка);
        """);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 5 &&
            e.Message.Contains("Record объявляется до функций и процедур") &&
            e.Message.Contains("перенесите его в начало модуля"));
        Assert.DoesNotContain(result.Errors, e => e.Message.Contains("зарезервированное слово"));
    }

    [Fact]
    public void Cyrillic_Record_After_Procedure_Gives_Move_To_Top_Message()
    {
        var result = new BslParserService().Parse("""
        Процедура П()
            А = 1;
        КонецПроцедуры

        Рекорд Заказ(Номер: Строка);
        """);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 5 && e.Message.Contains("Record объявляется до функций и процедур"));
    }

    // Производный Record (`Рекорд X = Расширить<…>`, P2-15h) ниже функций —
    // тоже «перенесите вверх», а не «переименуйте».
    [Fact]
    public void Derived_Record_After_Function_Gives_Move_To_Top_Message()
    {
        var result = new BslParserService().Parse("""
        Функция Описание(): Строка
            Возврат "x";
        КонецФункции

        Record Полный = Расширить<Базовый, {Поле: Булево}>;
        """);

        Assert.False(result.Success);
        Assert.Contains(result.Errors, e =>
            e.Line == 5 && e.Message.Contains("Record объявляется до функций и процедур"));
    }

    // Record до функций — валидный модуль (подмена не должна ломать норму).
    [Fact]
    public void Record_Before_Functions_Is_Still_Valid()
    {
        var result = new BslParserService().Parse("""
        Record Заказ(Номер: Строка);

        Функция Описание(): Строка
            Возврат "x";
        КонецФункции
        """);

        Assert.True(result.Success, string.Join("; ", result.Errors));
    }
}
