using TypedBsl.Compiler.Semantics.Metadata;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

public class KnownPlatformNamesTests
{
    [Fact]
    public void GetTypePrefixNames_Maps_Prefix_To_Root()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ls_meta_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Configuration.xml"), """
            <?xml version="1.0" encoding="UTF-8"?>
            <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
              <Configuration uuid="00000000-0000-0000-0000-000000000000">
                <ChildObjects>
                  <Catalog>Номенклатура</Catalog>
                  <Document>Заказ</Document>
                  <ChartOfCalculationTypes>Начисления</ChartOfCalculationTypes>
                  <AccountingRegister>Хозрасчетный</AccountingRegister>
                  <CalculationRegister>РасчетыСотрудников</CalculationRegister>
                  <DataProcessor>ЗагрузкаДанных</DataProcessor>
                  <Report>Продажи</Report>
                </ChildObjects>
              </Configuration>
            </MetaDataObject>
            """);
        try
        {
            var known = new KnownPlatformNames();
            known.EnsureInitialized(dir);

            // Type-префикс → root → имена сущностей.
            Assert.Contains("Номенклатура", known.GetTypePrefixNames("СправочникСсылка")!);
            Assert.Contains("Номенклатура", known.GetTypePrefixNames("СправочникОбъект")!);
            Assert.Contains("Заказ", known.GetTypePrefixNames("ДокументСсылка")!);
            Assert.Contains("Заказ", known.GetTypePrefixNames("ДокументОбъект")!);

            // План видов расчёта — имеет Ссылка/Объект (это «план», как ПланСчетов).
            Assert.Contains("Начисления", known.GetTypePrefixNames("ПланВидовРасчетаСсылка")!);
            Assert.Contains("Начисления", known.GetTypePrefixNames("ПланВидовРасчетаОбъект")!);
            Assert.Contains("Начисления", known.GetTypePrefixNames("ПланВидовРасчетаМенеджер")!);

            // Обработки/Отчеты — вид «объект»: Объект/Менеджер (Ссылки у них нет).
            Assert.Contains("ЗагрузкаДанных", known.GetTypePrefixNames("ОбработкаОбъект")!);
            Assert.Contains("ЗагрузкаДанных", known.GetTypePrefixNames("ОбработкаМенеджер")!);
            Assert.Contains("Продажи", known.GetTypePrefixNames("ОтчетОбъект")!);
            Assert.Contains("Продажи", known.GetTypePrefixNames("ОтчетМенеджер")!);
            Assert.Null(known.GetTypePrefixNames("ОбработкаСсылка"));
            Assert.Null(known.GetTypePrefixNames("ОтчетСсылка"));

            // Регистры — Менеджер/НаборЗаписей/КлючЗаписи (Ссылка/Объект нет).
            Assert.Contains("Хозрасчетный", known.GetTypePrefixNames("РегистрБухгалтерииМенеджер")!);
            Assert.Contains("Хозрасчетный", known.GetTypePrefixNames("РегистрБухгалтерииНаборЗаписей")!);
            Assert.Contains("Хозрасчетный", known.GetTypePrefixNames("РегистрБухгалтерииКлючЗаписи")!);
            Assert.Contains("РасчетыСотрудников", known.GetTypePrefixNames("РегистрРасчетаМенеджер")!);
            Assert.Contains("РасчетыСотрудников", known.GetTypePrefixNames("РегистрРасчетаНаборЗаписей")!);
            Assert.Contains("РасчетыСотрудников", known.GetTypePrefixNames("РегистрРасчетаКлючЗаписи")!);

            // У регистров нет Ссылка/Объект → не type-префикс.
            Assert.Null(known.GetTypePrefixNames("РегистрБухгалтерииСсылка"));
            Assert.Null(known.GetTypePrefixNames("РегистрРасчетаОбъект"));

            // Не type-префикс → null.
            Assert.Null(known.GetTypePrefixNames("Массив"));
            Assert.Null(known.GetTypePrefixNames("Строка"));

            // Root — не type-префикс (IsTypePrefix false).
            Assert.True(known.IsTypePrefix("СправочникСсылка"));
            Assert.True(known.IsTypePrefix("РегистрБухгалтерииНаборЗаписей"));
            Assert.False(known.IsTypePrefix("Справочники"));
            Assert.False(known.IsTypePrefix("РегистрыРасчета"));
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void ScanMode_Collects_TypePrefix_Usages()
    {
        // Fallback (без Configuration.xml): сканируем .tbsl на type-префиксы.
        var dir = Path.Combine(Path.GetTempPath(), "ls_scan_" + Guid.NewGuid().ToString("N"));
        var src = Path.Combine(dir, "src");
        Directory.CreateDirectory(src);
        File.WriteAllText(Path.Combine(src, "m.tbsl"), """
            Функция F(Б: СправочникСсылка.Номенклатура)
                Б2: ДокументОбъект.Заказ;
                Возврат Б;
            КонецФункции
            """);
        try
        {
            var known = new KnownPlatformNames();
            known.EnsureInitialized(dir);

            Assert.Contains("Номенклатура", known.GetTypePrefixNames("СправочникСсылка")!);
            Assert.Contains("Заказ", known.GetTypePrefixNames("ДокументОбъект")!);
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void EnsureInitialized_Keeps_Indexes_Per_Root()
    {
        // В окне два проекта с разными выгрузками конфигурации: индексы
        // независимы, имена одного проекта не «прилипают» к другому.
        // Раньше индекс был один, и смена корня пересобирала его с нуля.
        var root = Path.Combine(Path.GetTempPath(), "ls_reroot_" + Guid.NewGuid().ToString("N"));
        var dir1 = Path.Combine(root, "dump1");
        var dir2 = Path.Combine(root, "dump2");
        Directory.CreateDirectory(dir1);
        Directory.CreateDirectory(dir2);
        try
        {
            File.WriteAllText(Path.Combine(dir1, "Configuration.xml"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
                  <Configuration uuid="00000000-0000-0000-0000-000000000000">
                    <ChildObjects><Catalog>Номенклатура</Catalog></ChildObjects>
                  </Configuration>
                </MetaDataObject>
                """);
            File.WriteAllText(Path.Combine(dir2, "Configuration.xml"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
                  <Configuration uuid="00000000-0000-0000-0000-000000000000">
                    <ChildObjects><Catalog>Контрагенты</Catalog></ChildObjects>
                  </Configuration>
                </MetaDataObject>
                """);

            var known = new KnownPlatformNames();
            known.EnsureInitialized(dir1);
            Assert.Contains("Номенклатура", known.GetTypePrefixNames(dir1, "СправочникСсылка")!);

            // Повторный вызов с тем же корнем — no-op (индекс не пересобирается).
            known.EnsureInitialized(dir1);
            Assert.Contains("Номенклатура", known.GetTypePrefixNames(dir1, "СправочникСсылка")!);

            // Второй проект: свой индекс, имена первого в него не попадают.
            known.EnsureInitialized(dir2);
            var names = known.GetTypePrefixNames(dir2, "СправочникСсылка")!;
            Assert.Contains("Контрагенты", names);
            Assert.DoesNotContain("Номенклатура", names);

            // И наоборот: индекс первого проекта не изменился.
            Assert.Contains("Номенклатура", known.GetTypePrefixNames(dir1, "СправочникСсылка")!);
            Assert.DoesNotContain("Контрагенты", known.GetTypePrefixNames(dir1, "СправочникСсылка")!);

            // Неизвестный корень — пусто (а не имена соседа).
            var unknown = known.GetTypePrefixNames(Path.Combine(root, "нет"), "СправочникСсылка")!;
            Assert.Empty(unknown);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>P5-21: выгрузка EDT (<c>src/&lt;Вид&gt;/&lt;Имя&gt;/&lt;Имя&gt;.mdo</c>).</summary>
    [Fact]
    public void EnsureInitialized_Edt_Reads_Mdo_Folders()
    {
        var root = Path.Combine(Path.GetTempPath(), "ls_edt_" + Guid.NewGuid().ToString("N"));
        var src = Path.Combine(root, "src");
        try
        {
            void Write(string relativePath, string content)
            {
                var full = Path.Combine(src, relativePath);
                Directory.CreateDirectory(Path.GetDirectoryName(full)!);
                File.WriteAllText(full, content);
            }

            Write(Path.Combine("Configuration", "Configuration.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:Configuration xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass">
                    <name>Тест</name>
                </mdclass:Configuration>
                """);
            Write(Path.Combine("Catalogs", "Номенклатура", "Номенклатура.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:Catalog xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="c0">
                    <name>Номенклатура</name>
                </mdclass:Catalog>
                """);
            Write(Path.Combine("Documents", "Заказ", "Заказ.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:Document xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="d0">
                    <name>Заказ</name>
                </mdclass:Document>
                """);
            Write(Path.Combine("DefinedTypes", "ПрисоединенныйФайл", "ПрисоединенныйФайл.mdo"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <mdclass:DefinedType xmlns:mdclass="http://g5.1c.ru/v8/dt/metadata/mdclass" uuid="t0">
                    <name>ПрисоединенныйФайл</name>
                    <type><types>String</types></type>
                </mdclass:DefinedType>
                """);

            var known = new KnownPlatformNames();
            known.EnsureInitialized(root);

            Assert.Contains("Номенклатура", known.GetTypePrefixNames(root, "СправочникСсылка")!);
            Assert.Contains("Заказ", known.GetTypePrefixNames(root, "ДокументСсылка")!);
            Assert.Contains("ПрисоединенныйФайл", known.GetNames(root, "ОпределяемыйТип"));

            // Корень — уже папка src: имена те же.
            known.EnsureInitialized(src);
            Assert.Contains("Номенклатура", known.GetTypePrefixNames(src, "СправочникСсылка")!);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    /// <summary>
    /// PKG-7b: имена объектов вклада метаданных (<c>provides.metadata</c>) попадают в
    /// индекс, а ключ индекса включает состав вкладов — два проекта окна с одной
    /// выгрузкой, но разными пакетами не делят один индекс.
    /// </summary>
    [Fact]
    public void EnsureInitialized_Merges_Contribution_Names_And_Keys_By_Composition()
    {
        var root = Path.Combine(Path.GetTempPath(), "ls_contrib_" + Guid.NewGuid().ToString("N"));
        var dump = Path.Combine(root, "dump");
        var contribA = Path.Combine(root, "pkgA", "metadata");
        var contribB = Path.Combine(root, "pkgB", "metadata");
        Directory.CreateDirectory(dump);
        try
        {
            File.WriteAllText(Path.Combine(dump, "Configuration.xml"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
                  <Configuration uuid="00000000-0000-0000-0000-000000000000">
                    <ChildObjects><Catalog>Номенклатура</Catalog></ChildObjects>
                  </Configuration>
                </MetaDataObject>
                """);

            static void WriteCatalog(string contributionDir, string name, string uuid)
            {
                var dir = Path.Combine(contributionDir, "Catalogs");
                Directory.CreateDirectory(dir);
                File.WriteAllText(Path.Combine(dir, name + ".xml"), $"""
                    <?xml version="1.0" encoding="UTF-8"?>
                    <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
                      <Catalog uuid="{uuid}">
                        <Properties><Name>{name}</Name></Properties>
                        <ChildObjects/>
                      </Catalog>
                    </MetaDataObject>
                    """);
            }

            WriteCatalog(contribA, "ЗдНастройки", "11111111-1111-1111-1111-111111111111");
            WriteCatalog(contribB, "Зод_Правила", "22222222-2222-2222-2222-222222222222");

            var known = new KnownPlatformNames();

            // Проект 1: выгрузка + вклад пакета A (ключ — каталог + вклад).
            var keyA = KnownPlatformNames.BuildKey(dump, new[]
            {
                new MetadataContribution(contribA, "metadata", "Вклад пакета pkgA"),
            });
            known.EnsureInitialized(keyA, dump, new[] { contribA });
            var namesA = known.GetTypePrefixNames(keyA, "СправочникСсылка")!;
            Assert.Contains("Номенклатура", namesA);   // из выгрузки
            Assert.Contains("ЗдНастройки", namesA);    // из вклада

            // Проект 2: та же выгрузка, другой пакет — свой индекс.
            var keyB = KnownPlatformNames.BuildKey(dump, new[]
            {
                new MetadataContribution(contribB, "metadata", "Вклад пакета pkgB"),
            });
            known.EnsureInitialized(keyB, dump, new[] { contribB });
            var namesB = known.GetTypePrefixNames(keyB, "СправочникСсылка")!;
            Assert.Contains("Зод_Правила", namesB);
            Assert.DoesNotContain("ЗдНастройки", namesB);

            // Индекс проекта 1 не изменился.
            Assert.DoesNotContain("Зод_Правила", known.GetTypePrefixNames(keyA, "СправочникСсылка")!);

            // Проект без вкладов: ключ равен каталогу выгрузки — имён вкладов нет.
            known.EnsureInitialized(dump);
            var plain = known.GetTypePrefixNames(dump, "СправочникСсылка")!;
            Assert.Contains("Номенклатура", plain);
            Assert.DoesNotContain("ЗдНастройки", plain);
            Assert.DoesNotContain("Зод_Правила", plain);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
