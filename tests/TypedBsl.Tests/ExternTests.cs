using TypedBsl.Compiler.Extern;
using Xunit;

public class ExternDeclarationGeneratorTests
{
    [Fact]
    public void Generates_From_BslDoc()
    {
        var result = new ExternDeclarationGenerator().Generate("""
        // Возвращает структуру из JSON.
        //
        // Параметры:
        //  * СтрокаJSON - Строка - JSON в виде строки
        //  * ПрочитатьВСоответствие - Булево - читать в соответствие
        //
        // Возвращаемое значение:
        //  * Структура - результат
        Функция ИзСтроки(Знач СтрокаJSON, Знач ПрочитатьВСоответствие = Истина) Экспорт
        КонецФункции
        """, "_JSON");

        Assert.Contains("Функция ИзСтроки(", result.Declaration);
        Assert.Contains("Знач СтрокаJSON: Строка", result.Declaration);
        Assert.Contains("Знач ПрочитатьВСоответствие: Булево = Истина", result.Declaration);
        Assert.Contains("): Структура Экспорт", result.Declaration);
    }

    [Fact]
    public void Procedure_No_Return_Type()
    {
        var result = new ExternDeclarationGenerator().Generate("""
        // Параметры:
        //  * Данные - Структура - данные
        Процедура Заполнить(Знач Данные) Экспорт
        КонецПроцедуры
        """, "Модуль");

        Assert.Contains("Процедура Заполнить(", result.Declaration);
        Assert.Contains("Знач Данные: Структура", result.Declaration);
        Assert.Contains("КонецПроцедуры", result.Declaration);
        Assert.DoesNotContain("): ", result.Declaration);  // процедура без возврата
    }

    // T-8: тире (—) внутри описания параметра не ломает разбор строки bsldoc —
    // иначе вместо типа «Структура» в объявление попадал мусор.
    [Fact]
    public void Generates_From_BslDoc_With_Em_Dash_In_Description()
    {
        var result = new ExternDeclarationGenerator().Generate("""
        // Возвращает значение по имени.
        //
        // Параметры:
        //  * Значения - Структура - описание — по имени
        //
        // Возвращаемое значение:
        //  * Число - результат
        Функция Найти(Знач Значения) Экспорт
        КонецФункции
        """, "Модуль");

        Assert.Contains("Знач Значения: Структура", result.Declaration);
        Assert.DoesNotContain("описание", result.Declaration);
        Assert.Empty(result.UnknownTypes);
    }

    [Fact]
    public void Unknown_Type_Left_Unannotated_And_Reported()
    {
        var result = new ExternDeclarationGenerator().Generate("""
        // Параметры:
        //  * Данные - ПрозаНеизвестная - что-то
        Функция Обработать(Данные) Экспорт
        КонецФункции
        """, "Модуль");

        // Без аннотации, но имя в отчёте.
        Assert.Contains("Данные", result.Declaration);
        Assert.DoesNotContain("Данные:", result.Declaration);
        Assert.Contains("ПрозаНеизвестная", result.UnknownTypes);
    }
}

public class BslDocTypeMapperTests
{
    [Theory]
    [InlineData("Булево", "Булево")]
    [InlineData("Число", "Число")]
    [InlineData("Строка", "Строка")]
    [InlineData("Дата", "Дата")]
    [InlineData("Массив", "Массив")]
    [InlineData("Массив из Строка", "Массив<Строка>")]
    [InlineData("СправочникСсылка.Номенклатура", "СправочникСсылка.Номенклатура")]
    [InlineData("Булево, Строка", "Булево | Строка")]
    [InlineData("Число | Строка", "Число | Строка")]
    [InlineData("<Булево>", "Булево")]
    [InlineData("Дата (момент времени)", "Дата")]
    public void Maps_Known_Types(string input, string expected)
    {
        var mapped = BslDocTypeMapper.Map(input, out var unknown);
        Assert.False(unknown);
        Assert.Equal(expected, mapped);
    }

    [Theory]
    [InlineData("Произвольный")]
    [InlineData("Любое")]
    public void Any_Type_No_Annotation(string input)
    {
        var mapped = BslDocTypeMapper.Map(input, out var unknown);
        Assert.False(unknown);   // не «unknown», а осознанный пропуск аннотации
        Assert.Null(mapped);
    }

    [Fact]
    public void Unknown_Type_Is_Reported()
    {
        var mapped = BslDocTypeMapper.Map("Какая-то проза", out var unknown);
        Assert.True(unknown);
        Assert.Null(mapped);
    }
}
