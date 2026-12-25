using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Platform;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class PlatformTypeFactoryTests
{
    // ───────────── IsManagerRoot ─────────────

    [Theory]
    [InlineData("Справочники", true)]
    [InlineData("справочники", true)]
    [InlineData("Документы", true)]
    [InlineData("Перечисления", true)]
    [InlineData("РегистрыСведений", true)]
    [InlineData("РегистрыНакопления", true)]
    [InlineData("ПланыСчетов", true)]
    [InlineData("БизнесПроцессы", true)]
    [InlineData("Задачи", true)]
    [InlineData("Обработки", true)]
    [InlineData("Отчеты", true)]
    [InlineData("обработки", true)]
    [InlineData("ПланыОбмена", true)]
    [InlineData("ПланыВидовХарактеристик", true)]
    [InlineData("ПланыВидовРасчета", true)]
    [InlineData("Обработка", false)]     // префикс типа, а не корень-коллекция
    [InlineData("ОтчетСсылка", false)]
    [InlineData("Массив", false)]
    [InlineData("Структура", false)]
    [InlineData("X", false)]
    public void IsManagerRoot(string name, bool expected)
        => Assert.Equal(expected, PlatformTypeFactory.IsManagerRoot(name));

    // ───────────── ResolveManager ─────────────

    [Fact]
    public void ResolveManager_Справочники_ReturnsCatalogManager()
    {
        var rt = PlatformTypeFactory.ResolveManager("Справочники", "Номенклатура");
        Assert.NotNull(rt);
        Assert.Equal("СправочникМенеджер.Номенклатура", rt!.Name);
        Assert.NotNull(rt.GetMethod("НайтиПоКоду"));
        Assert.NotNull(rt.GetMethod("СоздатьЭлемент"));
        Assert.NotNull(rt.GetMethod("Выбрать"));
        Assert.True(rt.HasUnknownFields);
    }

    [Fact]
    public void ResolveManager_Документы_ReturnsDocumentManager()
    {
        var rt = PlatformTypeFactory.ResolveManager("Документы", "Заказ");
        Assert.NotNull(rt);
        Assert.Equal("ДокументМенеджер.Заказ", rt!.Name);
        Assert.NotNull(rt.GetMethod("НайтиПоНомеру"));
        Assert.NotNull(rt.GetMethod("СоздатьДокумент"));
    }

    [Fact]
    public void ResolveManager_Перечисления_ReturnsEmptyPlatform()
    {
        var rt = PlatformTypeFactory.ResolveManager("Перечисления", "Статусы");
        Assert.NotNull(rt);
        Assert.Equal("ПеречислениеМенеджер.Статусы", rt!.Name);
        Assert.True(rt.HasUnknownFields);
        // Значения перечисления (Перечисления.Статусы.Активен) — из metadata (P2-12).
    }

    [Fact]
    public void ResolveManager_Обработки_ReturnsDataProcessorManager()
    {
        var rt = PlatformTypeFactory.ResolveManager("Обработки", "ЗагрузкаДанных");
        Assert.NotNull(rt);
        Assert.Equal("ОбработкаМенеджер.ЗагрузкаДанных", rt!.Name);
        Assert.NotNull(rt.GetMethod("Создать"));
        // Реквизиты/ТЧ обработки платформе не известны — wildcard.
        Assert.True(rt.HasUnknownFields);
    }

    [Fact]
    public void ResolveManager_Отчеты_ReturnsReportManager()
    {
        var rt = PlatformTypeFactory.ResolveManager("Отчеты", "Продажи");
        Assert.NotNull(rt);
        Assert.Equal("ОтчетМенеджер.Продажи", rt!.Name);
        Assert.NotNull(rt.GetMethod("Создать"));
    }

    [Fact]
    public void ResolvePlatformType_ОбработкаОбъект_Is_Specialized_From_Registry()
    {
        // Тип неявной переменной ЭтотОбъект в модуле объекта обработки.
        var rt = PlatformTypeFactory.ResolvePlatformType("ОбработкаОбъект.ЗагрузкаДанных");
        Assert.NotNull(rt);
        Assert.Equal("ОбработкаОбъект.ЗагрузкаДанных", rt!.Name);
        Assert.Same(rt, PlatformTypeFactory.ResolveDataProcessorObject("ЗагрузкаДанных"));
    }

    [Fact]
    public void ResolvePlatformType_ОбработкаТабличнаяЧасть_Returns_PlatformType()
    {
        var ts = PlatformTypeFactory.ResolvePlatformType("ОбработкаТабличнаяЧасть.ЗагрузкаДанных.Параметры");
        Assert.NotNull(ts);
        Assert.Equal("ОбработкаТабличнаяЧасть.ЗагрузкаДанных.Параметры", ts!.Name);
        Assert.NotNull(ts.GetMethod("Добавить"));
        Assert.True(ts.HasUnknownFields);   // колонки — из metadata (Enrich)
    }

    [Fact]
    public void ResolvePlatformType_ОтчетСсылка_ReturnsNull()
        => Assert.Null(PlatformTypeFactory.ResolvePlatformType("ОтчетСсылка.Продажи"));

    [Fact]
    public void ResolveManager_Caches_SameInstance()
    {
        var a = PlatformTypeFactory.ResolveManager("Справочники", "Номенклатура");
        var b = PlatformTypeFactory.ResolveManager("Справочники", "Номенклатура");
        Assert.Same(a, b);
    }

    [Fact]
    public void ResolveManager_DifferentNames_DifferentInstances()
    {
        var a = PlatformTypeFactory.ResolveManager("Справочники", "Номенклатура");
        var b = PlatformTypeFactory.ResolveManager("Справочники", "Сотрудники");
        Assert.NotSame(a, b);
    }

    // ───────────── ResolvePlatformType ─────────────

    [Fact]
    public void ResolvePlatformType_СправочникСсылка_ReturnsRecordWithStandardFields()
    {
        var rt = PlatformTypeFactory.ResolvePlatformType("СправочникСсылка.Номенклатура");
        Assert.NotNull(rt);
        Assert.Equal("СправочникСсылка.Номенклатура", rt!.Name);
        Assert.NotNull(rt.GetField("Наименование"));
        Assert.NotNull(rt.GetField("Код"));
        Assert.NotNull(rt.GetField("Родитель"));
        Assert.NotNull(rt.GetField("ЭтоГруппа"));
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.String, rt.GetField("Наименование")!.Type);
        Assert.True(rt.HasUnknownFields);
    }

    [Fact]
    public void ResolvePlatformType_ДокументСсылка_ReturnsRecord()
    {
        var rt = PlatformTypeFactory.ResolvePlatformType("ДокументСсылка.Заказ");
        Assert.NotNull(rt);
        Assert.Equal("ДокументСсылка.Заказ", rt!.Name);
        Assert.NotNull(rt.GetField("Дата"));
        Assert.NotNull(rt.GetField("Номер"));
        Assert.NotNull(rt.GetField("Проведен"));
    }

    [Fact]
    public void ResolvePlatformType_НеизвестныйPrefix_ReturnsNull()
    {
        Assert.Null(PlatformTypeFactory.ResolvePlatformType("Массив.Число"));
        Assert.Null(PlatformTypeFactory.ResolvePlatformType("НеизвестныйТип.X"));
        Assert.Null(PlatformTypeFactory.ResolvePlatformType("БезТочки"));
    }

    [Fact]
    public void ResolvePlatformType_Caches()
    {
        var a = PlatformTypeFactory.ResolvePlatformType("СправочникСсылка.Номенклатура");
        var b = PlatformTypeFactory.ResolvePlatformType("СправочникСсылка.Номенклатура");
        Assert.Same(a, b);
    }

    // ───────────── ElementTypeOfManager ─────────────

    [Fact]
    public void ElementTypeOfManager_Справочник_ReturnsСправочникСсылка()
    {
        var t = PlatformTypeFactory.ElementTypeOfManager("СправочникМенеджер.Номенклатура");
        Assert.NotNull(t);
        var rt = Assert.IsType<PlatformType>(t);
        Assert.Equal("СправочникСсылка.Номенклатура", rt.Name);
    }

    [Fact]
    public void ElementTypeOfManager_Документ_ReturnsДокументСсылка()
    {
        var t = PlatformTypeFactory.ElementTypeOfManager("ДокументМенеджер.Заказ");
        Assert.NotNull(t);
        var rt = Assert.IsType<PlatformType>(t);
        Assert.Equal("ДокументСсылка.Заказ", rt.Name);
    }

    [Fact]
    public void ElementTypeOfManager_NonManager_ReturnsNull()
    {
        Assert.Null(PlatformTypeFactory.ElementTypeOfManager("СправочникСсылка.Номенклатура"));
        Assert.Null(PlatformTypeFactory.ElementTypeOfManager("ПростоеИмя"));
    }

    // ───────────── MethodInfo (P2-7a) ─────────────

    [Fact]
    public void PlatformMethod_Info_Preserves_Param_Names_And_Russian_Types()
    {
        var rt = PlatformTypeFactory.ResolveManager("Справочники", "Номенклатура");
        Assert.NotNull(rt);

        // Раньше (до P2-7a) здесь терялись имена: signature help показывал
        // "a0: String, a1: ?" вместо "ИмяРеквизита: Строка, ЗначениеРеквизита: Любое".
        var mi = rt!.GetMethodInfo("НайтиПоРеквизиту");
        Assert.NotNull(mi);
        Assert.Equal("ИмяРеквизита", mi!.Params[0].Name);
        Assert.Equal("Строка", mi.Params[0].TypeName);
        Assert.Equal("ЗначениеРеквизита", mi.Params[1].Name);
        Assert.Equal("Любое", mi.Params[1].TypeName);

        // Сигнатура — специализированная (плейсхолдер заменён на имя сущности),
        // с русскими именами типов и " | Неопределено" для nullable-возврата.
        Assert.Contains("ИмяРеквизита: Строка", mi.Signature);
        Assert.Contains("ЗначениеРеквизита: Любое", mi.Signature);
        Assert.Contains("СправочникСсылка.Номенклатура", mi.Signature);
        Assert.DoesNotContain("<Имя справочника>", mi.Signature);
    }

    [Fact]
    public void PlatformMethod_Info_НайтиПоКоду_Keeps_Код_Param()
    {
        // Раньше параметр `Код` задавался оверрайдом (hbk давал строку только);
        // в схеме v3 данные приходят из bsl-context: `Код: Число | Строка`.
        var rt = PlatformTypeFactory.ResolveManager("Справочники", "Номенклатура");
        var mi = rt!.GetMethodInfo("НайтиПоКоду");
        Assert.NotNull(mi);
        Assert.Equal("Код", mi!.Params[0].Name);
        Assert.Equal("Число | Строка", mi.Params[0].TypeName);
        Assert.IsType<UnionType>(mi.Params[0].Type);
    }
}
