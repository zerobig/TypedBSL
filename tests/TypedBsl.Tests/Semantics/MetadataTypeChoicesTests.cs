using TypedBsl.Compiler.Semantics.Metadata;
using Xunit;

/// <summary>
/// Типы-кандидаты для диалога выбора типа реквизита: таблица примитивов
/// (<see cref="MetadataTypeText.Primitives"/>) — она же таблица разбора
/// <see cref="MetadataTypeText.TryParse"/>, и группы с ссылками из индекса
/// метаданных (<see cref="MetadataTypeChoices.Groups"/>). Главный инвариант:
/// всё, что диалог предлагает, разбор принимает — иначе мастер записал бы в
/// файл тип, который потом не читается.
/// </summary>
public class Semantic_MetadataTypeChoicesTests
{
    [Fact]
    public void Primitives_Are_Parsed_Exactly_As_Listed()
    {
        Assert.NotEmpty(MetadataTypeText.Primitives);

        foreach (var primitive in MetadataTypeText.Primitives)
        {
            Assert.True(
                MetadataTypeText.TryParse(primitive.Name, out var entries, out var error),
                $"{primitive.Name}: {error}");
            if (primitive.XmlType.Length == 0)
            {
                // «Неопределено» — синоним «Любое»: в XML это пустой <Type/>.
                Assert.Empty(entries);
            }
            else
            {
                Assert.Equal(primitive.XmlType, Assert.Single(entries).XmlType);
            }

            // Английские алиасы (String, Number) — та же строка таблицы.
            foreach (var alias in primitive.Aliases ?? Array.Empty<string>())
            {
                Assert.True(
                    MetadataTypeText.TryParse(alias, out var aliased, out var aliasError),
                    $"{alias}: {aliasError}");
                Assert.Equal(entries.Select(e => e.XmlType), aliased.Select(e => e.XmlType));
            }
        }
    }

    [Theory]
    [InlineData("Строка(200)", "xs:string", 200, null, null)]
    [InlineData("Число(10,2)", "xs:decimal", null, 10, 2)]
    [InlineData("Булево", "xs:boolean", null, null, null)]
    public void Qualifier_Is_Taken_From_The_Primitive_Row(
        string text, string xmlType, int? length, int? precision, int? scale)
    {
        Assert.True(MetadataTypeText.TryParse(text, out var entries, out var error), error);

        var entry = Assert.Single(entries);
        Assert.Equal(xmlType, entry.XmlType);
        Assert.Equal(length, entry.Length);
        Assert.Equal(precision, entry.Precision);
        Assert.Equal(scale, entry.Scale);
    }

    [Theory]
    [InlineData("Булево(1)")]
    [InlineData("Дата(1)")]
    [InlineData("Строка(0)")]
    [InlineData("Число(10,20)")]
    public void Qualifier_Not_Allowed_By_The_Row_Is_Rejected(string text)
        => Assert.False(MetadataTypeText.TryParse(text, out _, out _));

    // ───────────── квалификаторы 1С: фиксированная длина, знак числа, состав даты ─────────────

    [Theory]
    [InlineData("Строка(50)", 50, MetadataAllowedLength.Variable)]
    [InlineData("Строка(50, Переменная)", 50, MetadataAllowedLength.Variable)]
    [InlineData("Строка(50, Фиксированная)", 50, MetadataAllowedLength.Fixed)]
    [InlineData("Строка(50, Fixed)", 50, MetadataAllowedLength.Fixed)]
    public void String_Allowed_Length_Is_Parsed(string text, int length, MetadataAllowedLength allowed)
    {
        Assert.True(MetadataTypeText.TryParse(text, out var entries, out var error), error);

        var entry = Assert.Single(entries);
        Assert.Equal(length, entry.Length);
        Assert.Equal(allowed, entry.AllowedLength);
    }

    [Theory]
    [InlineData("Число(10)", 10, 0, MetadataAllowedSign.Any)]
    [InlineData("Число(10,2)", 10, 2, MetadataAllowedSign.Any)]
    [InlineData("Число(10,2, Любой)", 10, 2, MetadataAllowedSign.Any)]
    [InlineData("Число(10,2, Неотрицательное)", 10, 2, MetadataAllowedSign.NonNegative)]
    [InlineData("Число(10, 2, Неотрицательное)", 10, 2, MetadataAllowedSign.NonNegative)]
    [InlineData("Число(10,0, Неотрицательный)", 10, 0, MetadataAllowedSign.NonNegative)]
    [InlineData("Число(10,2, NonNegative)", 10, 2, MetadataAllowedSign.NonNegative)]
    public void Number_Allowed_Sign_Is_Parsed(
        string text, int precision, int scale, MetadataAllowedSign sign)
    {
        Assert.True(MetadataTypeText.TryParse(text, out var entries, out var error), error);

        var entry = Assert.Single(entries);
        Assert.Equal(precision, entry.Precision);
        Assert.Equal(scale, entry.Scale);
        Assert.Equal(sign, entry.AllowedSign);
    }

    [Theory]
    [InlineData("Дата", MetadataDateFractions.DateTime)]
    [InlineData("Дата(Дата)", MetadataDateFractions.Date)]
    [InlineData("Дата(ДатаВремя)", MetadataDateFractions.DateTime)]
    [InlineData("Дата(Дата и время)", MetadataDateFractions.DateTime)]
    [InlineData("Дата(Время)", MetadataDateFractions.Time)]
    [InlineData("Дата(Time)", MetadataDateFractions.Time)]
    public void Date_Fractions_Are_Parsed(string text, MetadataDateFractions fractions)
    {
        Assert.True(MetadataTypeText.TryParse(text, out var entries, out var error), error);

        var entry = Assert.Single(entries);
        Assert.Equal("xs:dateTime", entry.XmlType);
        Assert.Equal(fractions, entry.DateFractions);
    }

    [Theory]
    [InlineData("Строка(Фиксированная)")]          // фиксированная длина без длины
    [InlineData("Строка(50, Кривая)")]
    [InlineData("Число(10, Неотрицательное)")]      // знак на месте дробной части
    [InlineData("Число(10,2, Иногда)")]
    [InlineData("Дата(Никогда)")]
    [InlineData("Дата(Дата, Время)")]               // состав даты — один
    public void Bad_Qualifier_Value_Is_Rejected(string text)
        => Assert.False(MetadataTypeText.TryParse(text, out _, out _));

    /// <summary>
    /// Поля квалификатора идут в том же порядке, что аргументы в тексте типа:
    /// форма подставляет значения по порядку полей.
    /// </summary>
    [Fact]
    public void Qualifier_Fields_Repeat_Text_Arguments_Order()
    {
        Assert.Equal(new[] { "length", "allowedLength" }, Ids(MetadataTypeQualifier.Length));
        Assert.Equal(new[] { "digits", "scale", "allowedSign" }, Ids(MetadataTypeQualifier.Precision));
        Assert.Equal(new[] { "dateFractions" }, Ids(MetadataTypeQualifier.Date));
        Assert.Empty(MetadataTypeChoices.Fields(MetadataTypeQualifier.None));
    }

    [Fact]
    public void Every_Primitive_With_Qualifier_Has_Fields()
    {
        foreach (var primitive in MetadataTypeText.Primitives)
        {
            if (primitive.Qualifier == MetadataTypeQualifier.None) continue;
            Assert.NotEmpty(MetadataTypeChoices.Fields(primitive.Qualifier));
        }
    }

    /// <summary>
    /// Инвариант формы: любое значение из списка выбора подставляется в текст
    /// типа и разбирается тем же разбором, что у скаффолдера, — иначе форма
    /// предложила бы то, чего CLI не примет.
    /// </summary>
    [Fact]
    public void Every_Option_Value_Is_Accepted_By_Parser()
    {
        var templates = new (MetadataTypeQualifier Qualifier, Func<string, string> Template)[]
        {
            (MetadataTypeQualifier.Length, value => $"Строка(50, {value})"),
            (MetadataTypeQualifier.Precision, value => $"Число(10,2, {value})"),
            (MetadataTypeQualifier.Date, value => $"Дата({value})"),
        };

        foreach (var (qualifier, template) in templates)
        {
            var options = MetadataTypeChoices.Fields(qualifier)
                .SelectMany(f => f.Options ?? Array.Empty<MetadataQualifierOption>())
                .ToList();
            Assert.NotEmpty(options);

            foreach (var option in options)
            {
                var text = template(option.Value);
                Assert.True(
                    MetadataTypeText.TryParse(text, out _, out var error),
                    $"{text}: {error}");
            }
        }
    }

    private static IEnumerable<string> Ids(MetadataTypeQualifier qualifier)
        => MetadataTypeChoices.Fields(qualifier).Select(f => f.Id);

    [Fact]
    public void Groups_Start_With_Primitives_And_Skip_Any()
    {
        var groups = MetadataTypeChoices.Groups();

        var primitives = Assert.Single(groups);
        Assert.Equal(MetadataTypeChoices.PrimitivesTitle, primitives.Title);

        // «Неопределено» в списке не показывается: в мастере это отдельный
        // пункт «Любое (без типа)», а не строка дерева типов.
        Assert.DoesNotContain(primitives.Types, t => t.Text == "Неопределено");
        Assert.Equal(MetadataTypeText.Primitives.Count - 1, primitives.Types.Count);

        // Квалификатор едет вместе с типом: мастер спросит длину строки и
        // разрядность числа, а не оставит тип без параметров.
        Assert.Equal(MetadataTypeQualifier.Length,
            Assert.Single(primitives.Types, t => t.Text == "Строка").Qualifier);
        Assert.Equal(MetadataTypeQualifier.Precision,
            Assert.Single(primitives.Types, t => t.Text == "Число").Qualifier);
        Assert.Equal(MetadataTypeQualifier.None,
            Assert.Single(primitives.Types, t => t.Text == "Булево").Qualifier);
    }

    [Fact]
    public void Groups_Add_References_From_Index_In_Configurator_Order()
    {
        var index = new MetadataIndex();
        index.Add(Entity("Enum", "Зд_ВидыОбработки"));
        index.Add(Entity("Catalog", "ЗдНастройки"));
        index.Add(Entity("Catalog", "Товары"));
        index.Add(Entity("Document", "Заказ"));
        index.Add(Entity("DataProcessor", "ЗдОбмен"));       // ссылки у обработки нет
        index.Add(Entity("InformationRegister", "ЗдКурсы")); // и у регистра тоже

        var groups = MetadataTypeChoices.Groups(index);

        // Примитивы — первой группой, дальше — ветки дерева Конфигуратора:
        // справочники выше документов и перечислений.
        Assert.Equal(
            new[] { "Примитивы", "Справочники", "Документы", "Перечисления" },
            groups.Select(g => g.Title));

        var catalogs = Assert.Single(groups, g => g.Title == "Справочники");
        Assert.Equal(
            new[] { "СправочникСсылка.ЗдНастройки", "СправочникСсылка.Товары" },
            catalogs.Types.Select(t => t.Text));

        var documents = Assert.Single(groups, g => g.Title == "Документы");
        Assert.Equal(new[] { "ДокументСсылка.Заказ" }, documents.Types.Select(t => t.Text));

        var enums = Assert.Single(groups, g => g.Title == "Перечисления");
        Assert.Equal(new[] { "ПеречислениеСсылка.Зд_ВидыОбработки" },
            enums.Types.Select(t => t.Text));
    }

    [Fact]
    public void Groups_Skip_Empty_Kinds_And_Parse_Every_Proposed_Type()
    {
        var index = new MetadataIndex();
        index.Add(Entity("Catalog", "Товары"));

        var groups = MetadataTypeChoices.Groups(index);
        Assert.Equal(new[] { "Примитивы", "Справочники" }, groups.Select(g => g.Title));

        foreach (var choice in groups.SelectMany(g => g.Types))
        {
            Assert.True(
                MetadataTypeText.TryParse(choice.Text, out _, out var error),
                $"{choice.Text}: {error}");
            // Ссылка предлагается без квалификатора: спрашивать у неё нечего.
            if (choice.Text.Contains('.'))
                Assert.Equal(MetadataTypeQualifier.None, choice.Qualifier);
        }
    }

    [Theory]
    [InlineData("Catalog", "СправочникСсылка")]
    [InlineData("Document", "ДокументСсылка")]
    [InlineData("Enum", "ПеречислениеСсылка")]
    [InlineData("ChartOfAccounts", "ПланСчетовСсылка")]
    [InlineData("Task", "ЗадачаСсылка")]
    [InlineData("DataProcessor", null)]
    [InlineData("Report", null)]
    [InlineData("InformationRegister", null)]
    [InlineData("HTTPService", null)]
    public void ReferencePrefix_Only_For_Kinds_With_References(string kind, string? prefix)
    {
        var metadataKind = MetadataKind.ByKind(kind);
        Assert.NotNull(metadataKind);
        Assert.Equal(prefix, MetadataTypeChoices.ReferencePrefix(metadataKind!));
    }

    /// <summary>
    /// Префикс ссылки выводится из таблицы видов (<see cref="MetadataKind.FamilySuffixes"/>),
    /// а не из отдельного списка: каждое предложенное семейство разбор
    /// <see cref="MetadataTypeText.TryParse"/> знает — иначе мастер предлагал бы
    /// тип, который CLI отвергает.
    /// </summary>
    [Fact]
    public void Every_Reference_Prefix_Is_Accepted_By_Parser()
    {
        foreach (var kind in MetadataKind.All)
        {
            var prefix = MetadataTypeChoices.ReferencePrefix(kind);
            if (prefix is null) continue;
            Assert.True(
                MetadataTypeText.TryParse($"{prefix}.Товары", out var entries, out var error),
                $"{prefix}.Товары: {error}");
            Assert.Single(entries);
        }
    }

    private static MetadataEntity Entity(string kind, string name)
        => new(kind, name, Array.Empty<MetadataAttribute>(), Array.Empty<string>());
}
