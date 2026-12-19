using Xunit;
using TypedBsl.LanguageServer;

namespace TypedBsl.LanguageServer.Tests;

public class ProjectLoaderTests
{
    [Fact]
    public void GetProject_SingleFile_LoadsMetadata_ForDefinedTypes()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ls_single_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Configuration.xml"),
                "<MetaDataObject xmlns=\"http://v8.1c.ru/8.3/MDClasses\"><Configuration/></MetaDataObject>");
            Directory.CreateDirectory(Path.Combine(dir, "DefinedTypes"));
            File.WriteAllText(Path.Combine(dir, "DefinedTypes", "ПрисоединенныйФайл.xml"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
                    <DefinedType uuid="dddd1111-2222-3333-4444-555555555555">
                        <Properties>
                            <Name>ПрисоединенныйФайл</Name>
                            <Type>
                                <Types>Строка</Types>
                            </Type>
                        </Properties>
                    </DefinedType>
                </MetaDataObject>
                """);

            var loader = new ProjectLoader();
            var uri = new Uri(Path.GetFullPath(Path.Combine(dir, "test.tbsl")));
            var ctx = loader.GetProject(uri);

            // Без typedbsl.json → single-file fallback всё равно грузит метаданные.
            Assert.NotNull(ctx);
            Assert.NotNull(ctx!.Metadata);
            Assert.NotNull(ctx.Metadata!.ResolveDefinedType("ОпределяемыйТип.ПрисоединенныйФайл"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
