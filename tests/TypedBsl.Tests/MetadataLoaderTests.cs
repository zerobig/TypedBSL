using System.Reflection.Metadata;
using TypedBsl.LanguageServer;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class MetadataLoaderTests
{
    [Fact]
    public void TryLoadFromFile_ParsesSimpleConfig()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
                  <Configuration uuid="00000000-0000-0000-0000-000000000000">
                    <ChildObjects>
                      <Catalog>Номенклатура</Catalog>
                      <Catalog>Сотрудники</Catalog>
                      <Document>Заказ</Document>
                      <Enum>Статусы</Enum>
                      <InformationRegister>Курсы</InformationRegister>
                      <DataProcessor>ЗагрузкаДанных</DataProcessor>
                      <Report>Продажи</Report>
                      <Subsystem>Продажи</Subsystem>
                      <StyleItem>ЖирныйШрифт</StyleItem>
                    </ChildObjects>
                  </Configuration>
                </MetaDataObject>
                """);

            var meta = MetadataLoader.TryLoadFromFile(path);
            Assert.NotNull(meta);
            Assert.Equal(new[] { "Номенклатура", "Сотрудники" },
                meta!["Справочники"].OrderBy(x => x));
            Assert.Single(meta["Документы"]);
            Assert.Equal("Заказ", meta["Документы"].First());
            Assert.Single(meta["Перечисления"]);
            Assert.Single(meta["РегистрыСведений"]);
            // Обработки и отчёты — те же корни-коллекции (completion `Обработки.`).
            Assert.Equal("ЗагрузкаДанных", meta["Обработки"].Single());
            Assert.Equal("Продажи", meta["Отчеты"].Single());
            Assert.False(meta.ContainsKey("Subsystem"));   // не наш root
            Assert.False(meta.ContainsKey("StyleItem"));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void TryLoadFromFile_NoChildObjects_ReturnsNull()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, """
                <?xml version="1.0"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses">
                  <Configuration/>
                </MetaDataObject>
                """);
            Assert.Null(MetadataLoader.TryLoadFromFile(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void FindConfigurationXml_WalksUp()
    {
        var root = Path.Combine(Path.GetTempPath(), "mdloader_" + Guid.NewGuid().ToString("N"));
        var sub = Path.Combine(root, "src", "common", "Модули");
        Directory.CreateDirectory(sub);
        var configPath = Path.Combine(root, "Configuration.xml");
        File.WriteAllText(configPath, "<x/>");
        try
        {
            var found = MetadataLoader.FindConfigurationXml(sub);
            Assert.Equal(configPath, found);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
