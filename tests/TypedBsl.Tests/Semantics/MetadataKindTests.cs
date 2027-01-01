using TypedBsl.Compiler.Semantics.Metadata;
using Xunit;

/// <summary>
/// <see cref="MetadataKind"/> — единая таблица видов метаданных: из неё выводятся
/// папки выгрузки Designer, корни-менеджеры (<c>Обработки</c>), префиксы
/// платформенных типов (<c>ОбработкаОбъект</c>, <c>ОбработкаТабличнаяЧасть</c>)
/// и плейсхолдеры. Тесты фиксируют инварианты таблицы, а не конкретные потребители.
/// </summary>
public class Semantic_MetadataKindTests
{
    [Fact]
    public void All_Has_Unique_Kind_Folder_Root_And_Prefix()
    {
        Assert.NotEmpty(MetadataKind.All);
        AssertUnique(MetadataKind.All.Select(k => k.Kind));
        AssertUnique(MetadataKind.All.Select(k => k.Folder));
        AssertUnique(MetadataKind.All.Select(k => k.Root));
        AssertUnique(MetadataKind.All.Select(k => k.Prefix));
        AssertUnique(MetadataKind.All.Select(k => k.Placeholder));

        static void AssertUnique(IEnumerable<string> values)
        {
            var list = values.ToList();
            Assert.Equal(list.Count,
                list.Distinct(StringComparer.OrdinalIgnoreCase).Count());
        }
    }

    [Theory]
    [InlineData("Catalog", "Справочники", "Справочник")]
    [InlineData("Document", "Документы", "Документ")]
    [InlineData("DataProcessor", "Обработки", "Обработка")]
    [InlineData("Report", "Отчеты", "Отчет")]
    [InlineData("ExchangePlan", "ПланыОбмена", "ПланОбмена")]
    [InlineData("Task", "Задачи", "Задача")]
    [InlineData("InformationRegister", "РегистрыСведений", "РегистрСведений")]
    public void ByKind_And_ByRoot_Are_Mirrored(string kind, string root, string prefix)
    {
        var k = MetadataKind.ByKind(kind);
        Assert.NotNull(k);
        Assert.Equal(root, k!.Root);
        Assert.Equal(prefix, k.Prefix);
        Assert.Equal(k, MetadataKind.ByRoot(root));
    }

    [Fact]
    public void ByKind_And_ByRoot_Are_CaseInsensitive()
    {
        Assert.Equal("DataProcessor", MetadataKind.ByKind("dataprocessor")!.Kind);
        Assert.Equal("DataProcessor", MetadataKind.ByRoot("обработки")!.Kind);
        Assert.Null(MetadataKind.ByKind("Subsystem"));
        Assert.Null(MetadataKind.ByRoot("Массив"));
    }

    [Theory]
    [InlineData("ОбработкаОбъект", "DataProcessor", "Объект")]
    [InlineData("ОбработкаМенеджер", "DataProcessor", "Менеджер")]
    [InlineData("ОтчетОбъект", "Report", "Объект")]
    [InlineData("ОтчетМенеджер", "Report", "Менеджер")]
    [InlineData("СправочникСсылка", "Catalog", "Ссылка")]
    [InlineData("ДокументВыборка", "Document", "Выборка")]
    [InlineData("ПеречислениеСсылка", "Enum", "Ссылка")]
    [InlineData("РегистрСведенийНаборЗаписей", "InformationRegister", "НаборЗаписей")]
    public void ByTypePrefix_Resolves_Kind_And_Family(string prefix, string kind, string family)
    {
        var k = MetadataKind.ByTypePrefix(prefix, out var resolvedFamily);
        Assert.NotNull(k);
        Assert.Equal(kind, k!.Kind);
        Assert.Equal(family, resolvedFamily);
    }

    [Theory]
    [InlineData("ОбработкаСсылка")]          // у обработки нет ссылки
    [InlineData("ОбработкаВыборка")]          // и выборки
    [InlineData("ОтчетСсылка")]
    [InlineData("ПеречислениеОбъект")]        // у перечисления только Ссылка/Менеджер
    [InlineData("ПеречислениеВыборка")]
    [InlineData("СправочникТабличнаяЧасть")]  // ТЧ — отдельный префикс, не семейство
    [InlineData("Справочник")]
    [InlineData("Массив")]
    public void ByTypePrefix_Unknown_ReturnsNull(string prefix)
    {
        Assert.Null(MetadataKind.ByTypePrefix(prefix, out _));
    }

    [Theory]
    [InlineData("СправочникТабличнаяЧасть", "Catalog")]
    [InlineData("ДокументТабличнаяЧасть", "Document")]
    [InlineData("ОбработкаТабличнаяЧасть", "DataProcessor")]
    [InlineData("ОтчетТабличнаяЧасть", "Report")]
    [InlineData("ПланСчетовТабличнаяЧасть", "ChartOfAccounts")]
    public void ByTabularSectionPrefix_Resolves_Kind(string prefix, string kind)
        => Assert.Equal(kind, MetadataKind.ByTabularSectionPrefix(prefix)!.Kind);

    [Theory]
    [InlineData("ПеречислениеТабличнаяЧасть")]        // у перечисления ТЧ не бывает
    [InlineData("РегистрСведенийТабличнаяЧасть")]     // и у регистра
    [InlineData("РегистрНакопленияТабличнаяЧасть")]
    [InlineData("Справочник")]                       // сам префикс — не ТЧ
    [InlineData("Обработка")]
    public void ByTabularSectionPrefix_NotTabularSection_ReturnsNull(string prefix)
        => Assert.Null(MetadataKind.ByTabularSectionPrefix(prefix));

    [Fact]
    public void DataProcessor_Has_Object_And_Manager_And_TabularSections()
    {
        var kind = MetadataKind.ByKind("DataProcessor")!;
        Assert.Equal(new[] { "ОбработкаОбъект", "ОбработкаМенеджер" },
            kind.TypePrefixes.ToArray());
        Assert.True(kind.HasTabularSections);
    }

    // ───────────── состав вида (MetadataMemberKind) ─────────────

    /// <summary>
    /// Состав вида — один список на вид, а не флаги по местам: у регистра
    /// сведений табличных частей не бывает, зато есть измерения и ресурсы; у
    /// перечисления — значения; у константы — тип значения; у HTTP-сервиса —
    /// шаблоны URL. Из него выводятся проверки команд и действия мастера VS Code.
    /// </summary>
    [Theory]
    [InlineData("Catalog", "реквизиты, табличные части")]
    [InlineData("Document", "реквизиты, табличные части")]
    [InlineData("DataProcessor", "реквизиты, табличные части")]
    [InlineData("Report", "реквизиты, табличные части")]
    [InlineData("ExchangePlan", "реквизиты, табличные части")]
    [InlineData("Task", "реквизиты, табличные части")]
    [InlineData("Enum", "значения перечисления")]
    [InlineData("Constant", "тип значения")]
    [InlineData("SessionParameter", "тип значения")]
    [InlineData("InformationRegister", "измерения, ресурсы, реквизиты")]
    [InlineData("AccumulationRegister", "измерения, ресурсы, реквизиты")]
    [InlineData("HTTPService", "шаблоны URL")]
    public void Composition_Is_Declared_By_Kind(string kind, string composition)
        => Assert.Equal(composition, MetadataKind.ByKind(kind)!.Composition);

    [Fact]
    public void Register_Has_Dimensions_And_Resources_But_No_TabularSections()
    {
        var register = MetadataKind.ByKind("InformationRegister")!;
        Assert.True(register.HasDimensions);
        Assert.True(register.HasResources);
        Assert.True(register.HasAttributes);
        Assert.False(register.HasTabularSections);
        Assert.False(register.HasValueType);
        Assert.False(register.HasEnumValues);
    }

    [Fact]
    public void Enum_Has_Only_Values()
    {
        var @enum = MetadataKind.ByKind("Enum")!;
        Assert.True(@enum.HasEnumValues);
        Assert.False(@enum.HasAttributes);
        Assert.False(@enum.HasTabularSections);
        Assert.False(@enum.HasValueType);
        Assert.False(@enum.HasDimensions);
    }

    /// <summary>
    /// Каждый вид описывает состав явно и без противоречий: пустого состава не
    /// бывает, реквизиты не соседствуют с типом значения (у константы их нет),
    /// а табличные части — с измерениями/ресурсами (это состав регистра).
    /// </summary>
    [Fact]
    public void Every_Kind_Declares_Consistent_Composition()
    {
        foreach (var kind in MetadataKind.All)
        {
            Assert.NotEmpty(kind.Members);
            Assert.False(kind.HasAttributes && kind.HasValueType, kind.Kind);
            Assert.False(kind.HasTabularSections && (kind.HasDimensions || kind.HasResources), kind.Kind);
        }
    }
}
