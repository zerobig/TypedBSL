using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class PlatformTypesTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Справочники.X ─────────────

    [Fact]
    public void CatalogManager_Method_ReturnsRefOrUndefined()
    {
        // НайтиПоКоду → СправочникСсылка.X | Неопределено.
        // Narrowing через <> Неопределено → СправочникСсылка.X.
        var diags = Analyze("""
        Функция F(): Строка
            Ссылка = Справочники.Номенклатура.НайтиПоКоду("001");
            Если Ссылка <> Неопределено Тогда
                Возврат Ссылка.Наименование;
            КонецЕсли;
            Возврат "";
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void CatalogManager_СоздатьЭлемент_ReturnsObject()
    {
        // Записать() в 1С — процедура (возвращает Неопределено), а не Булево.
        var diags = Analyze("""
        Процедура Тест()
            Объект = Справочники.Номенклатура.СоздатьЭлемент();
            Объект.Наименование = "Тест";
            Объект.Записать();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void CatalogRef_WrongField_NoError_UserAttribute()
    {
        // HasUnknownFields: true → пользовательский реквизит, unknown без error.
        var diags = Analyze("""
        Функция F(X: СправочникСсылка.Номенклатура): Строка
            Возврат X.ПользовательскийРеквизит;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void CatalogRef_StandardField_TypeChecked()
    {
        // Наименование: Строка → возврат из функции String.
        var diags = Analyze("""
        Функция F(X: СправочникСсылка.Номенклатура): Строка
            Возврат X.Наименование;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void CatalogRef_StandardField_WrongReturn_IsError()
    {
        // Наименование: Строка → присваивание в Number — error.
        var diags = Analyze("""
        Функция F(X: СправочникСсылка.Номенклатура): Число
            Возврат X.Наименование;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Документы.X ─────────────

    [Fact]
    public void DocumentManager_НайтиПоНомеру()
    {
        var diags = Analyze("""
        Функция F(): Дата
            Док = Документы.Заказ.НайтиПоНомеру("001", '20240101');
            Если Док <> Неопределено Тогда
                Возврат Док.Дата;
            КонецЕсли;
            Возврат '20240101';
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Для Каждого по manager ─────────────

    [Fact]
    public void ForEach_OverCatalogManager_IteratesRefs()
    {
        var diags = Analyze("""
        Функция F(): Число
            Итого: Число = 0;
            Для Каждого Элемент Из Справочники.Номенклатура Цикл
                // Элемент: СправочникСсылка.Номенклатура
                Если Элемент.Код = "" Тогда
                    Итого = Итого + 1;
                КонецЕсли;
            КонецЦикла;
            Возврат Итого;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── User Record не задет ─────────────

    [Fact]
    public void UserRecord_StillStrict_NoUnknownFields()
    {
        // User Record — HasUnknownFields: false → неизвестное поле = error.
        var diags = Analyze("""
        Record Point(X: Число) Экспорт

        Функция F(P: Point): Число
            Возврат P.NonExistent;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void PlatformRecord_HasUnknownFields_NoError()
    {
        var diags = Analyze("""
        Функция F(X: СправочникСсылка.Номенклатура): Число
            Возврат X.ЧтоУгодно;
        КонецФункции
        """);
        Assert.Empty(diags);
    }
}
