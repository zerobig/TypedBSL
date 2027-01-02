namespace TypedBsl.Compiler.Semantics.Metadata;

/// <summary>
/// Тип-кандидат для диалога выбора типа реквизита (мастер VS Code, LSP
/// <c>typedbsl/metadata/types</c>). <see cref="Text"/> — в синтаксисе TypedBSL:
/// <c>Строка</c>, <c>СправочникСсылка.Товары</c>; он же принимается
/// <see cref="MetadataTypeText.TryParse"/>.
/// </summary>
/// <param name="Text">Текст типа — то, что уходит в <c>metadata add|set-type</c>.</param>
/// <param name="Qualifier">
/// Какие квалификаторы спросить после выбора: у <c>Строка</c> — длину и
/// допустимую длину, у <c>Число</c> — разрядность, дробную часть и знак, у
/// <c>Дата</c> — состав даты (<see cref="MetadataTypeChoices.Fields"/>).
/// </param>
public sealed record MetadataTypeChoice(
    string Text,
    MetadataTypeQualifier Qualifier = MetadataTypeQualifier.None);

/// <summary>
/// Группа кандидатов одной ветки дерева типов: «Примитивы», «Справочники»,
/// «Документы», … — заголовок <see cref="MetadataKind.Plural"/>, как в
/// Конфигураторе.
/// </summary>
public sealed record MetadataTypeChoiceGroup(
    string Title,
    IReadOnlyList<MetadataTypeChoice> Types);

/// <summary>Вид поля квалификатора в форме выбора типа.</summary>
public enum MetadataQualifierFieldKind
{
    /// <summary>Целое число (<c>Длина</c>, <c>Разрядность</c>); пусто — значение не задано.</summary>
    Integer,

    /// <summary>Выбор из <see cref="MetadataQualifierField.Options"/> (<c>Допустимый знак</c>).</summary>
    Choice,
}

/// <summary>Вариант выбора: <see cref="Value"/> подставляется в текст типа.</summary>
/// <param name="Value">Как в тексте типа: <c>Фиксированная</c>, <c>Неотрицательное</c>, <c>ДатаВремя</c>.</param>
/// <param name="Title">Как видит человек: <c>Фиксированная</c>, <c>Неотрицательное</c>, <c>Дата и время</c>.</param>
public sealed record MetadataQualifierOption(string Value, string Title);

/// <summary>
/// Поле квалификатора в диалоге выбора типа: длина строки, допустимый знак
/// числа, состав даты. Форма рисует поля по этой схеме — знание о том, что
/// спрашивать у какого примитива, остаётся в компиляторе
/// (<see cref="MetadataTypeChoices.Fields"/>), а не дублируется в TypeScript.
/// </summary>
/// <param name="Id">Идентификатор поля: <c>length</c>, <c>allowedLength</c>, …</param>
/// <param name="Title">Заголовок поля в форме: <c>Длина</c>.</param>
/// <param name="Kind">Число либо выбор из <paramref name="Options"/>.</param>
/// <param name="Min">Нижняя граница для <see cref="MetadataQualifierFieldKind.Integer"/>.</param>
/// <param name="Max">Верхняя граница для <see cref="MetadataQualifierFieldKind.Integer"/>.</param>
/// <param name="Placeholder">Подсказка пустого поля: <c>не ограничена</c>.</param>
/// <param name="Hint">Пояснение под полем.</param>
/// <param name="Options">Варианты для <see cref="MetadataQualifierFieldKind.Choice"/>.</param>
/// <param name="Default">Значение по умолчанию (пустое поле — оно же).</param>
public sealed record MetadataQualifierField(
    string Id,
    string Title,
    MetadataQualifierFieldKind Kind = MetadataQualifierFieldKind.Integer,
    int? Min = null,
    int? Max = null,
    string? Placeholder = null,
    string? Hint = null,
    IReadOnlyList<MetadataQualifierOption>? Options = null,
    string? Default = null);

/// <summary>
/// Список типов для диалога выбора: примитивы (<see cref="MetadataTypeText.Primitives"/>)
/// и ссылки на объекты метаданных (<c>СправочникСсылка.Товары</c>) — из индекса
/// проекта, то есть из вклада и конфигурации.
///
/// Диалог строится из того же разбора, что и <c>metadata add --attr</c>:
/// предложенное всегда принимается (<see cref="MetadataTypeText.TryParse"/>),
/// а опечатка невозможна — тип не набирается руками.
/// </summary>
public static class MetadataTypeChoices
{
    /// <summary>Заголовок группы примитивов (<c>Строка</c>, <c>Число</c>, …).</summary>
    public const string PrimitivesTitle = "Примитивы";

    /// <summary>
    /// Группы типов-кандидатов: примитивы, затем ссылки по видам в порядке
    /// дерева Конфигуратора (<see cref="MetadataKind.All"/>). Вид без имён в
    /// индексе группу не даёт — пустой список в диалоге только мешает;
    /// <paramref name="index"/> = <c>null</c> (метаданных нет) — одни примитивы.
    /// </summary>
    public static IReadOnlyList<MetadataTypeChoiceGroup> Groups(MetadataIndex? index = null)
    {
        var groups = new List<MetadataTypeChoiceGroup>
        {
            new(PrimitivesTitle, MetadataTypeText.Primitives
                // «Неопределено» — синоним «Любое»: в мастере это отдельный
                // пункт «без типа», а не строка списка.
                .Where(p => p.XmlType.Length > 0)
                .Select(p => new MetadataTypeChoice(p.Name, p.Qualifier))
                .ToList()),
        };
        if (index is null) return groups;

        foreach (var kind in MetadataKind.All)
        {
            var prefix = ReferencePrefix(kind);
            if (prefix is null) continue;

            var names = index.GetEntityNames(kind.Kind)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToList();
            if (names.Count == 0) continue;

            groups.Add(new MetadataTypeChoiceGroup(
                kind.Plural,
                names.Select(n => new MetadataTypeChoice($"{prefix}.{n}")).ToList()));
        }

        return groups;
    }

    /// <summary>
    /// Русский префикс ссылочного типа вида: <c>Catalog</c> →
    /// <c>СправочникСсылка</c>. <c>null</c> — у вида ссылки нет (обработка,
    /// отчёт, регистр, HTTP-сервис): ссылаться в реквизите не на что.
    /// </summary>
    public static string? ReferencePrefix(MetadataKind kind)
        => kind.FamilySuffixes.Contains("Ссылка") ? kind.Prefix + "Ссылка" : null;

    /// <summary>
    /// Поля квалификаторов примитива — то, что форма спрашивает после выбора
    /// типа (как вкладка «Квалификаторы» в Конфигураторе). Порядок полей — он же
    /// порядок аргументов в тексте типа (<see cref="MetadataTypeText.TryParse"/>):
    /// у строки длина и допустимая длина, у числа разрядность, дробная часть и
    /// допустимый знак, у даты состав даты.
    /// </summary>
    public static IReadOnlyList<MetadataQualifierField> Fields(MetadataTypeQualifier qualifier) => qualifier switch
    {
        MetadataTypeQualifier.Length => StringFields,
        MetadataTypeQualifier.Precision => NumberFields,
        MetadataTypeQualifier.Date => DateFields,
        _ => Array.Empty<MetadataQualifierField>(),
    };

    /// <summary>Строка: длина (пусто — не ограничена) и допустимая длина.</summary>
    private static readonly IReadOnlyList<MetadataQualifierField> StringFields = new[]
    {
        new MetadataQualifierField(
            "length", "Длина", MetadataQualifierFieldKind.Integer,
            Min: 1, Placeholder: "не ограничена",
            Hint: "Пусто — строка не ограничена."),
        new MetadataQualifierField(
            "allowedLength", "Допустимая длина", MetadataQualifierFieldKind.Choice,
            Options: new[]
            {
                new MetadataQualifierOption("Переменная", "Переменная"),
                new MetadataQualifierOption("Фиксированная", "Фиксированная"),
            },
            Default: "Переменная",
            Hint: "Фиксированная длина требует, чтобы длина была задана."),
    };

    /// <summary>
    /// Число: разрядность, дробная часть и допустимый знак. Разрядность —
    /// до 38 значащих цифр: предел платформы, меньше — незачем, больше — не
    /// примет Конфигуратор.
    /// </summary>
    private static readonly IReadOnlyList<MetadataQualifierField> NumberFields = new[]
    {
        new MetadataQualifierField(
            "digits", "Разрядность", MetadataQualifierFieldKind.Integer,
            Min: 1, Max: 38, Placeholder: "10",
            Hint: "Всего значащих цифр, от 1 до 38."),
        new MetadataQualifierField(
            "scale", "Дробная часть", MetadataQualifierFieldKind.Integer,
            Min: 0, Max: 38, Placeholder: "0",
            Hint: "Знаков после запятой — не больше разрядности."),
        new MetadataQualifierField(
            "allowedSign", "Допустимый знак", MetadataQualifierFieldKind.Choice,
            Options: new[]
            {
                new MetadataQualifierOption("Любой", "Любой"),
                new MetadataQualifierOption("Неотрицательное", "Неотрицательное"),
            },
            Default: "Любой"),
    };

    /// <summary>Дата: состав даты — дата, дата и время (по умолчанию) либо время.</summary>
    private static readonly IReadOnlyList<MetadataQualifierField> DateFields = new[]
    {
        new MetadataQualifierField(
            "dateFractions", "Состав даты", MetadataQualifierFieldKind.Choice,
            Options: new[]
            {
                new MetadataQualifierOption("Дата", "Дата"),
                new MetadataQualifierOption("ДатаВремя", "Дата и время"),
                new MetadataQualifierOption("Время", "Время"),
            },
            Default: "ДатаВремя"),
    };
}
