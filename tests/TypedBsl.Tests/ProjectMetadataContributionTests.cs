using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// PKG-7a: манифест проекта/пакета объявляет вклад метаданных
/// (<c>provides.metadata</c>) — папку объектов, которые он приносит в
/// конфигурацию потребителя. Проход загрузки проверяет объявление (путь только
/// внутри проекта, без <c>Configuration.xml</c>), а <see cref="LoadMetadataPass"/>
/// сливает вклады в индекс потребителя (PKG-7b).
/// </summary>
public class ProjectMetadataContributionTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-contrib-proj-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }

        public string ManifestPath => Path.Combine(Root, "typedbsl.json");

        public string Write(string relativePath, string content)
        {
            var full = Path.Combine(Root, relativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
            return full;
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    private const string ConfigurationXml =
        "<MetaDataObject xmlns=\"http://v8.1c.ru/8.3/MDClasses\"><Configuration/></MetaDataObject>";

    /// <summary>Файл справочника: имя, uuid и реквизит (имя → тип xs).</summary>
    private static string Catalog(string name, string uuid, string attribute = "Артикул")
        => $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses"
                            xmlns:v8="http://v8.1c.ru/8.1/data/core" version="2.18">
                <Catalog uuid="{uuid}">
                    <Properties><Name>{name}</Name></Properties>
                    <ChildObjects>
                        <Attribute uuid="aaaaaaaa-0000-0000-0000-000000000001">
                            <Properties>
                                <Name>{attribute}</Name>
                                <Type><v8:Type>xs:string</v8:Type></Type>
                            </Properties>
                        </Attribute>
                    </ChildObjects>
                </Catalog>
            </MetaDataObject>
            """;

    private static (ProjectContext Context, ProjectPassResult Result) Load(TempProject p)
    {
        var ctx = new ProjectContext(false, p.Root);
        return (ctx, new LoadProjectPass().Run(ctx));
    }

    // ───────────── объявление в манифесте ─────────────

    [Fact]
    public void Provides_Metadata_Is_Registered_As_Contribution()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3,
          "provides": { "metadata": "metadata" },
          "modules": [ { "file": "App.tbsl", "name": "App" } ] }
        """);
        p.Write("App.tbsl", "Процедура Тест() Экспорт\nКонецПроцедуры");
        p.Write("metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "11111111-1111-1111-1111-111111111111"));

        var (ctx, result) = Load(p);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var contribution = Assert.Single(ctx.MetadataContributions);
        Assert.Equal(Path.Combine(p.Root, "metadata"), contribution.Directory);
        Assert.Equal("metadata", contribution.DeclaredPath);
        Assert.Equal("Вклад проекта", contribution.Origin);
    }

    [Fact]
    public void Provides_Requires_Manifest_Version_3()
    {
        // v0.12.0-beta: provides — поле версии 3. Манифест версии 2 с ним не
        // компилируется: иначе старый typedbsl молча проигнорировал бы объекты
        // пакета и потребитель получил бы другой набор метаданных.
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2,
          "provides": { "metadata": "metadata" },
          "modules": [] }
        """);
        Directory.CreateDirectory(Path.Combine(p.Root, "metadata"));

        var (ctx, result) = Load(p);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.ManifestInvalid, error.Code);
        Assert.Contains("provides", error.Message);
        Assert.Contains("3", error.Message);
        Assert.Empty(ctx.MetadataContributions);
    }

    [Fact]
    public void Provides_Missing_Folder_Is_Error()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3, "provides": { "metadata": "metadata" }, "modules": [] }
        """);

        var (ctx, result) = Load(p);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.MetadataContributionNotFound, error.Code);
        Assert.Contains("Вклад проекта", error.Message);
        Assert.Contains("metadata", error.Message);
        Assert.Empty(ctx.MetadataContributions);
    }

    [Fact]
    public void Provides_Path_Outside_Project_Is_Error()
    {
        // Вклад едет вместе с пакетом, поэтому — только внутри его папки
        // (в отличие от поля 'metadata', где '../Конфигурация' — норма).
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3, "provides": { "metadata": "../вклад" }, "modules": [] }
        """);

        var (ctx, result) = Load(p);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.MetadataContributionInvalid, error.Code);
        Assert.Contains("../вклад", error.Message);
        Assert.Empty(ctx.MetadataContributions);
    }

    [Fact]
    public void Provides_Empty_Path_Is_Error()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3, "provides": { "metadata": "" }, "modules": [] }
        """);

        var (_, result) = Load(p);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.MetadataContributionInvalid, error.Code);
        Assert.Contains("не заполнено", error.Message);
    }

    [Fact]
    public void Provides_ConfigurationXml_Is_Error()
    {
        // Вклад — папка объектов, а не выгрузка конфигурации: выгрузку задаёт
        // поле 'metadata' потребителя.
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3, "provides": { "metadata": "metadata" }, "modules": [] }
        """);
        p.Write("metadata/Configuration.xml", ConfigurationXml);

        var (ctx, result) = Load(p);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(DiagnosticCodes.MetadataContributionInvalid, error.Code);
        Assert.Contains("Configuration.xml", error.Message);
        Assert.Empty(ctx.MetadataContributions);
    }

    [Fact]
    public void Provides_Bsl_Files_Are_Warned_But_Contribution_Is_Registered()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3, "provides": { "metadata": "metadata" }, "modules": [] }
        """);
        p.Write("metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "11111111-1111-1111-1111-111111111111"));
        p.Write("metadata/Catalogs/Справочник.Zod_Схема/Ext/ObjectModule.bsl",
            "Процедура ПриЗаписи(Отказ)\nКонецПроцедуры");

        var (ctx, result) = Load(p);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var warning = Assert.Single(result.Diagnostics);
        Assert.Equal(DiagnosticCodes.MetadataContributionCode, warning.Code);
        Assert.Contains("ObjectModule.bsl", warning.Message);
        Assert.Single(ctx.MetadataContributions);   // вклад при этом живой
    }

    // ───────────── слияние в индекс потребителя ─────────────

    [Fact]
    public void Provides_Metadata_Is_Merged_Into_Own_Index()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3,
          "metadata": "dump",
          "provides": { "metadata": "metadata" },
          "modules": [] }
        """);
        p.Write("dump/Configuration.xml", ConfigurationXml);
        p.Write("dump/Catalogs/Справочник.Товары.xml",
            Catalog("Товары", "22222222-2222-2222-2222-222222222222", "Артикул"));
        p.Write("metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "11111111-1111-1111-1111-111111111111", "Версия"));

        var ctx = new ProjectContext(false, p.Root);
        var load = new LoadProjectPass().Run(ctx);
        Assert.DoesNotContain(load.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var metadata = new LoadMetadataPass().Run(ctx);

        Assert.Empty(metadata.Diagnostics);
        Assert.NotNull(ctx.Metadata);
        Assert.True(ctx.Metadata!.HasEntity("Catalog", "Товары"));    // выгрузка потребителя
        Assert.True(ctx.Metadata.HasEntity("Catalog", "Zod_Схема"));  // вклад проекта
    }

    [Fact]
    public void Contribution_Alone_Builds_Index_Without_Export()
    {
        // Тестовый проект без выгрузки: объекты вклада — единственный источник
        // метаданных, индекс всё равно собирается.
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3, "provides": { "metadata": "metadata" }, "modules": [] }
        """);
        p.Write("metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "11111111-1111-1111-1111-111111111111", "Версия"));

        var ctx = new ProjectContext(false, p.Root);
        new LoadProjectPass().Run(ctx);
        var metadata = new LoadMetadataPass().Run(ctx);

        Assert.Empty(metadata.Diagnostics);
        Assert.NotNull(ctx.Metadata);
        Assert.Equal("Версия",
            Assert.Single(ctx.Metadata!.Entities["Catalog.Zod_Схема"].Attributes).Name);
    }

    [Fact]
    public void Package_Provides_Metadata_Is_Merged_Into_Consumer_Index()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3,
          "dependencies": { "zod-1c": { "path": "lib/zod" } },
          "modules": [ { "file": "App.tbsl", "name": "App" } ] }
        """);
        p.Write("App.tbsl", """
            Функция Тест(С: СправочникСсылка.Zod_Схема): Строка Экспорт
                Возврат С.Версия;
            КонецФункции
            """);
        p.Write("lib/zod/typedbsl.json", """
        { "version": 3,
          "name": "zod-1c",
          "provides": { "metadata": "metadata" },
          "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
        """);
        p.Write("lib/zod/src/Zod.tbsl", """
            Функция Удвоить(X: Число): Число Экспорт
                Возврат X * 2;
            КонецФункции
            """);
        p.Write("lib/zod/metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "11111111-1111-1111-1111-111111111111", "Версия"));

        var ctx = new ProjectContext(false, p.Root);
        var load = new LoadProjectPass().Run(ctx);
        Assert.DoesNotContain(load.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var contribution = Assert.Single(ctx.MetadataContributions);
        Assert.StartsWith("Вклад пакета zod-1c", contribution.Origin);

        var metadata = new LoadMetadataPass().Run(ctx);

        Assert.Empty(metadata.Diagnostics);
        Assert.True(ctx.Metadata!.HasEntity("Catalog", "Zod_Схема"));
    }

    [Fact]
    public void Package_Contribution_Conflict_With_Export_Stops_Pipeline()
    {
        // Имена объектов конфигурации глобальны: у потребителя свой
        // Справочник.Zod_Схема с другим uuid — ошибка, а не тихая подмена.
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3,
          "metadata": "dump",
          "dependencies": { "zod-1c": { "path": "lib/zod" } },
          "modules": [ { "file": "App.tbsl", "name": "App" } ] }
        """);
        p.Write("App.tbsl", "Процедура Тест() Экспорт\nКонецПроцедуры");
        p.Write("dump/Configuration.xml", ConfigurationXml);
        p.Write("dump/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "99999999-9999-9999-9999-999999999999"));
        p.Write("lib/zod/typedbsl.json", """
        { "version": 3,
          "name": "zod-1c",
          "provides": { "metadata": "metadata" },
          "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
        """);
        p.Write("lib/zod/src/Zod.tbsl", "Процедура Пинг() Экспорт\nКонецПроцедуры");
        p.Write("lib/zod/metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "11111111-1111-1111-1111-111111111111"));

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.True(result.HasErrors);
        Assert.Empty(result.Modules);
        var error = Assert.Single(result.Diagnostics,
            d => d.Code == DiagnosticCodes.MetadataContributionConflict);
        Assert.Contains("Catalog.Zod_Схема", error.Message);
        Assert.Contains("Вклад пакета zod-1c", error.Message);
        Assert.Contains("Выгрузка конфигурации", error.Message);
    }

    [Fact]
    public void Package_Contribution_Same_Uuid_As_Export_Is_No_Error()
    {
        // Штатный сценарий: потребитель уже загрузил прошлую сборку пакета в
        // Конфигуратор и выгрузил обратно — uuid тот же, объект тот же.
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 3,
          "metadata": "dump",
          "dependencies": { "zod-1c": { "path": "lib/zod" } },
          "modules": [ { "file": "App.tbsl", "name": "App" } ] }
        """);
        p.Write("App.tbsl", """
            Функция Тест(С: СправочникСсылка.Zod_Схема): Строка Экспорт
                Возврат С.Версия;
            КонецФункции
            """);
        p.Write("dump/Configuration.xml", ConfigurationXml);
        p.Write("dump/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "11111111-1111-1111-1111-111111111111", "СтароеПоле"));
        p.Write("lib/zod/typedbsl.json", """
        { "version": 3,
          "name": "zod-1c",
          "provides": { "metadata": "metadata" },
          "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
        """);
        p.Write("lib/zod/src/Zod.tbsl", "Процедура Пинг() Экспорт\nКонецПроцедуры");
        p.Write("lib/zod/metadata/Catalogs/Справочник.Zod_Схема.xml",
            Catalog("Zod_Схема", "11111111-1111-1111-1111-111111111111", "Версия"));

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
    }
}

