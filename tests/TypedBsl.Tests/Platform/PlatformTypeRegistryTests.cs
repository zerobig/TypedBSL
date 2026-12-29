using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class PlatformTypeRegistryTests
{
    [Fact]
    public void Registry_Loads_Json_Without_Errors()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out _));
    }

    [Fact]
    public void Array_Has_Add_And_Count_Methods()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out var array));
        Assert.True(array.Methods.ContainsKey("Добавить"));
        Assert.True(array.Methods.ContainsKey("Количество"));

        var count = array.Methods["Количество"];
        Assert.Empty(count.Type.Parameters);
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Number, count.ReturnType);
        Assert.Equal("Количество(): Число", count.Signature);

        var add = array.Methods["Добавить"];
        Assert.Single(add.Type.Parameters);
        Assert.IsType<TypeVarType>(add.Type.Parameters[0]);   // P2-7: "$Element" → TypeVar
        Assert.Equal("$Element", ((TypeVarType)add.Type.Parameters[0]).Name);
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Undefined, add.ReturnType);
        Assert.Single(add.Params);
        Assert.Equal("Значение", add.Params[0].Name);
        Assert.Equal("Добавить(Значение: $Element = Неопределено): Неопределено", add.Signature);
    }

    [Fact]
    public void Query_Execute_Returns_ResultQuery()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Запрос", out var query));
        Assert.True(query.Methods.ContainsKey("Выполнить"));

        var exec = query.Methods["Выполнить"];
        Assert.Empty(exec.Type.Parameters);
        Assert.IsType<NamedType>(exec.ReturnType);
        var rt = (NamedType)exec.ReturnType;
        Assert.Equal("РезультатЗапроса", rt.QualifiedName);
        Assert.Equal("Выполнить(): РезультатЗапроса", exec.Signature);
    }

    [Fact]
    public void ResultQuery_Has_Empty_Method_As_Boolean()
    {
        Assert.True(PlatformTypeRegistry.TryGet("РезультатЗапроса", out var result));
        Assert.True(result.Methods.ContainsKey("Пустой"));

        var empty = result.Methods["Пустой"];
        Assert.Empty(empty.Type.Parameters);
        Assert.IsType<PrimitiveType>(empty.ReturnType);
        var rt = (PrimitiveType)empty.ReturnType;
        Assert.Equal("Булево", rt.ToString());
        Assert.Equal("Пустой(): Булево", empty.Signature);

    }

    [Fact]
    public void Unknown_Type_Returns_False()
    {
        Assert.False(PlatformTypeRegistry.TryGet("НесуществующийТип", out _));
    }

    // ───────────── версия typedbsl.json: 2: Params / NameEn / Signature ─────────────

    [Fact]
    public void Array_Add_Has_Named_Params()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out var array));
        var add = array.Methods["Добавить"];
        Assert.Single(add.Params);
        Assert.Equal("Значение", add.Params[0].Name);
        Assert.IsType<TypeVarType>(add.Params[0].Type);   // P2-7: "$Element"
        Assert.Equal("$Element", ((TypeVarType)add.Params[0].Type).Name);
        Assert.True(add.Params[0].IsOptional);
        Assert.False(add.Params[0].IsVariadic);
    }

    [Fact]
    public void Array_Insert_Has_Two_Named_Params()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out var array));
        var insert = array.Methods["Вставить"];
        Assert.Equal(2, insert.Params.Count);
        Assert.Equal("Индекс", insert.Params[0].Name);
        Assert.Equal("Значение", insert.Params[1].Name);
        Assert.Equal("Вставить(Индекс: Число, Значение: $Element = Неопределено): Неопределено", insert.Signature);
    }

    [Fact]
    public void Method_Has_NameEn_And_Kind()
    {
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out var array));
        Assert.Equal("Array", array.NameEn);
        // В схеме v3 коллекции помечены kind: "collection" (у hbk все типы были "class").
        Assert.Equal("collection", array.Kind);
        var add = array.Methods["Добавить"];
        Assert.Equal("Add", add.NameEn);
    }

    // ───────────── Библиотеки значений (platform-overrides.json → valueLibraries) ─────────────

    [Fact]
    public void PictureLib_Is_ValueLibrary_Not_Enum()
    {
        // В platform-types.json значения `БиблиотекаКартинок` самотипизированы
        // (статьи «Значения» без «Типа:»), из-за чего объект выглядел системным
        // перечислением. valueLibraries задаёт реальный тип значения (`Картинка`).
        Assert.True(PlatformTypeRegistry.TryGet("БиблиотекаКартинок", out var info));
        Assert.False(PlatformTypeRegistry.IsEnumLike(info));
        Assert.Equal("Картинка", info.Properties["АктивироватьЗадачу"]);
        Assert.Equal("Картинка", info.Properties["<Имя картинки>"]);

        Assert.True(PlatformTypeRegistry.TryGetValueLibrary("БиблиотекаКартинок", out var lib));
        Assert.Equal("Картинка", lib.ValueType);
        Assert.Equal("CommonPicture", lib.MetadataKind);
        Assert.True(PlatformTypeRegistry.IsValueQualifier("БиблиотекаКартинок"));
    }

    [Fact]
    public void StyleLibraries_Have_MetadataKind_StyleItem()
    {
        foreach (var name in new[] { "ЦветаСтиля", "ШрифтыСтиля", "РамкиСтиля" })
        {
            Assert.True(PlatformTypeRegistry.TryGetValueLibrary(name, out var lib));
            Assert.Equal("StyleItem", lib.MetadataKind);
        }
    }

    [Fact]
    public void Closed_ValueLibrary_Has_No_MetadataKind()
    {
        Assert.True(PlatformTypeRegistry.TryGetValueLibrary("WebЦвета", out var lib));
        Assert.Equal("Цвет", lib.ValueType);
        Assert.Null(lib.MetadataKind);
    }

    [Fact]
    public void System_Enum_Stays_EnumLike()
    {
        Assert.True(PlatformTypeRegistry.TryGet("ДопустимыйЗнак", out var info));
        Assert.True(PlatformTypeRegistry.IsEnumLike(info));
        Assert.False(PlatformTypeRegistry.TryGetValueLibrary("ДопустимыйЗнак", out _));
        Assert.True(PlatformTypeRegistry.IsValueQualifier("ДопустимыйЗнак"));
    }

    // ───────────── ОбъектМетаданных (виды объектов метаданных) ─────────────

    [Fact]
    public void MetadataObject_Kinds_Are_Short_Names()
    {
        // В platform-types.json (v3) виды записаны как в исходнике — через точку:
        // `ОбъектМетаданных.Справочник`. В справке 1С они называются
        // «ОбъектМетаданных: Справочник», двоеточие снимает генератор артефакта.
        var kinds = PlatformTypeRegistry.MetadataObjectKinds;
        Assert.Equal(70, kinds.Count);
        Assert.Contains("Справочник", kinds);
        Assert.Contains("Документ", kinds);
        Assert.Contains("Форма", kinds);
        Assert.DoesNotContain(kinds, k => k.Contains(':') || k.Contains('.'));
    }

    [Fact]
    public void MetadataObject_Kind_Resolves_By_Source_Spelling()
    {
        Assert.True(PlatformTypeRegistry.TryGet("ОбъектМетаданных.Справочник", out var catalog));
        Assert.Equal("ОбъектМетаданных.Справочник", catalog.Name);
        Assert.True(catalog.Properties.ContainsKey("Владельцы"));
        Assert.True(catalog.Methods.ContainsKey("ПолноеИмя"));
    }

    [Fact]
    public void MetadataObject_Unknown_Kind_Is_Not_Found()
    {
        Assert.False(PlatformTypeRegistry.TryGet("ОбъектМетаданных.НесуществующийВид", out _));
        // Вид — одно слово: `ОбъектМетаданных.Справочник.X` — не имя типа.
        Assert.False(PlatformTypeRegistry.TryGet("ОбъектМетаданных.Справочник.X", out _));
    }

    [Fact]
    public void MetadataObject_Base_Is_Synthesized_From_Kinds()
    {
        // Статьи «ОбъектМетаданных» в hbk нет — реестр собирает её из членов,
        // общих для подавляющего большинства видов (2/3 и больше): 5 свойств + 5 методов.
        Assert.True(PlatformTypeRegistry.TryGet("ОбъектМетаданных", out var baseType));

        Assert.Equal("Строка", baseType.Properties["Имя"]);
        Assert.True(baseType.Properties.ContainsKey("Синоним"));
        Assert.True(baseType.Properties.ContainsKey("Комментарий"));
        Assert.True(baseType.Properties.ContainsKey("ПринадлежностьОбъекта"));
        Assert.True(baseType.Properties.ContainsKey("ОбъектРасширяемойКонфигурации"));

        Assert.True(baseType.Methods.ContainsKey("ПолноеИмя"));
        Assert.True(baseType.Methods.ContainsKey("Представление"));
        Assert.True(baseType.Methods.ContainsKey("Родитель"));
        Assert.True(baseType.Methods.ContainsKey("РасширениеКонфигурации"));
        Assert.True(baseType.Methods.ContainsKey("ЕстьИзмененияРасширениямиКонфигурации"));

        Assert.Equal(5, baseType.Properties.Count);
        Assert.Equal(5, baseType.Methods.Count);

        // Члены конкретных видов в базу не попадают.
        Assert.False(baseType.Properties.ContainsKey("Владельцы"));
        Assert.False(baseType.Properties.ContainsKey("Реквизиты"));
        Assert.False(baseType.Methods.ContainsKey("ПолучитьИменаПредопределенных"));
    }

    [Fact]
    public void MetadataObjectTypes_Recognizes_Only_Single_Word_Kinds()
    {
        Assert.Equal("Справочник",
            MetadataObjectTypes.KindFromRegistryName("ОбъектМетаданных.Справочник"));
        Assert.Equal("ОбъектМетаданных.Справочник",
            MetadataObjectTypes.FromRegistryName("ОбъектМетаданных.Справочник"));
        Assert.True(MetadataObjectTypes.IsKindRegistryName("ОбъектМетаданных.Справочник"));

        // Не вид: база, соседний тип с тем же префиксом, два сегмента после точки.
        Assert.Null(MetadataObjectTypes.KindFromRegistryName("ОбъектМетаданных"));
        Assert.Null(MetadataObjectTypes.KindFromRegistryName("ОбъектМетаданныхКонфигурация"));
        Assert.Null(MetadataObjectTypes.KindFromRegistryName("ОбъектМетаданных.Справочник.X"));
        Assert.Null(MetadataObjectTypes.FromRegistryName("ОбъектМетаданныхКонфигурация"));
        Assert.False(MetadataObjectTypes.IsKindRegistryName("ОбъектМетаданных"));
    }

    // ───────────── «Типы»-описания из справки (проза) ─────────────

    [Fact]
    public void Prose_Type_Names_From_Help_Become_Unknown()
    {
        // В platform-types.json часть «типов» — словесные описания из справки:
        // «Тип: Произвольный», «Элемент формы», «Тип ключа строки (…)».
        // Это не имена типов → «Любое» (Unknown), иначе они всплывали
        // в диагностиках («ожидается 'Тип ключа строки (…)'»).
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Unknown, TypeConversion.FromName("Тип: Произвольный"));
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Unknown, TypeConversion.FromName("Элемент формы"));

        Assert.True(PlatformTypeRegistry.TryGet("СтрокиДинамическогоСписка", out var rows));
        var get = rows.Methods["Получить"];
        Assert.Single(get.Type.Parameters);
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Unknown, get.Type.Parameters[0]);
        Assert.IsType<NamedType>(get.ReturnType);

        Assert.True(PlatformTypeRegistry.TryGet("СписокXDTO", out var list));
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Unknown, list.Methods["Получить"].ReturnType);
    }

    [Fact]
    public void Placeholder_Type_Names_Are_Not_Treated_As_Prose()
    {
        // Шаблоны (`СправочникСсылка.<Имя справочника>`) содержат пробелы внутри
        // плейсхолдера, но прозой не считаются — иначе сломалась бы специализация
        // фабрики (`PlatformTypeFactory`). В схеме v3 плейсхолдеры записаны как
        // есть (htm-энтити снимает генератор артефакта).
        Assert.Equal("СправочникСсылка.<Имя справочника>",
            TypeConversion.FromName("СправочникСсылка.<Имя справочника>").ToString());
        // «Произвольный» — синоним «Любое» в данных платформы.
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Unknown,
            TypeConversion.FromName("Произвольный"));
    }

    // ───────────── схема v3: kind, values, события, конструкторы ─────────────

    [Fact]
    public void Enum_Has_Kind_And_Values()
    {
        Assert.True(PlatformTypeRegistry.TryGet("ДопустимыйЗнак", out var info));
        Assert.Equal("enum", info.Kind);
        Assert.Contains("Неотрицательный", info.Values);
        // Свойства перечисления синтезированы из значений: анализатор читает
        // `ДопустимыйЗнак.Неотрицательный` как значение этого перечисления.
        Assert.Equal("ДопустимыйЗнак", info.Properties["Неотрицательный"]);
        Assert.True(PlatformTypeRegistry.IsEnumLike(info));
    }

    [Fact]
    public void ValueLibrary_Is_Enum_With_ValueType_But_Not_EnumLike()
    {
        Assert.True(PlatformTypeRegistry.TryGet("БиблиотекаКартинок", out var lib));
        Assert.Equal("enum", lib.Kind);
        Assert.False(PlatformTypeRegistry.IsEnumLike(lib));

        // Вид объектов конфигурации платформа не знает — он из оверрайда.
        Assert.True(PlatformTypeRegistry.TryGetValueLibrary("БиблиотекаКартинок", out var vl));
        Assert.Equal("Картинка", vl.ValueType);
        Assert.Equal("CommonPicture", vl.MetadataKind);
    }

    [Fact]
    public void Template_Context_Lives_Under_Base_Name_With_Placeholder()
    {
        Assert.True(PlatformTypeRegistry.TryGet("СправочникМенеджер", out var info));
        Assert.Equal("<Имя справочника>", info.Placeholder);
        // В схеме v3 члены шаблонного контекста — без префикса-плейсхолдера
        // (у hbk было «<Имя справочника>.Выбрать»).
        Assert.True(info.Methods.ContainsKey("Выбрать"));
        Assert.DoesNotContain(info.Methods.Keys, k => k.Contains('<'));
    }

    [Fact]
    public void Type_Has_Events_And_Constructors_From_Artifact()
    {
        Assert.True(PlatformTypeRegistry.TryGet("ПолеВвода", out var field));
        Assert.Contains("ПриИзменении", field.Events);

        Assert.True(PlatformTypeRegistry.TryGet("ТаблицаЗначений", out var table));
        Assert.Single(table.Constructors);
        Assert.Empty(table.Constructors[0].Params);

        Assert.True(PlatformTypeRegistry.TryGet("Запрос", out var query));
        Assert.Single(query.Constructors);
        Assert.Equal("ТекстЗапроса", query.Constructors[0].Params[0].Name);
    }

    // P2-7g: параметры формы (`formParameters` в справке 1С) — типизированные
    // члены контекста формы. Без них `Форма.ПараметрыФункциональныхОпций` был бы
    // Unknown, а у расширения формы не было бы `Ключ`/`Основание`.
    [Fact]
    public void FormParameters_Become_Typed_Properties()
    {
        Assert.True(PlatformTypeRegistry.TryGet("ФормаКлиентскогоПриложения", out var form));
        Assert.Equal("Структура", form.Properties["ПараметрыФункциональныхОпций"]);
        Assert.Equal("Булево", form.Properties["ВыборДобавлением"]);

        Assert.True(PlatformTypeRegistry.TryGet(
            "Расширение формы клиентского приложения для справочника", out var ext));
        Assert.Equal("Структура", ext.Properties["ДополнительныеПараметры"]);
        Assert.Equal("Строка", ext.Properties["ТекстЗаполнения"]);
        // Свойство, уже описанное в `properties`, не перетирается.
        Assert.Equal("Булево", ext.Properties["РежимВыбора"]);
    }

    // P2-7h: у `Дата` в справке 1С две подписи — читаются обе, основная первая.
    [Fact]
    public void Overloaded_Function_Has_Signatures_From_Artifact()
    {
        Assert.True(PlatformFunctionRegistry.TryGet("Дата", out var date));
        Assert.Equal(2, date.Signatures.Count);
        Assert.Equal("Значение", date.Signatures[0].Params[0].Name);
        Assert.Equal("Год", date.Signatures[1].Params[0].Name);
        Assert.Contains("Строка", date.Signatures[0].Signature);
    }

    // P2-7h: перегруженные методы платформенных типов тоже читают `signatures`.
    [Fact]
    public void Overloaded_Method_Has_Signatures_From_Artifact()
    {
        Assert.True(PlatformTypeRegistry.TryGet("ДанныеФормыКоллекция", out var collection));
        Assert.True(collection.Methods.TryGetValue("Удалить", out var delete));
        Assert.Equal(2, delete.Signatures.Count);
        Assert.Contains(delete.Signatures, s => s.Params[0].TypeName == "Число");
        // У методов с одной подписью список пуст — подпись в `Params`/`Signature`.
        Assert.True(PlatformTypeRegistry.TryGet("Массив", out var array));
        Assert.True(array.Methods.TryGetValue("Количество", out var count));
        Assert.Empty(count.Signatures);
    }
}
