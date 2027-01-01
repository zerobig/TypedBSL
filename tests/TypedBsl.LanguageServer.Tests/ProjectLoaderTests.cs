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

    [Fact]
    public void SetStrict_Reloads_Project_With_New_Flag()
    {
        // `typedbsl.strict` зашит в ProjectContext на момент загрузки, поэтому
        // смена настройки сбрасывает кэш проектов и поднимает ProjectReloaded
        // (по нему LSP инвалидирует анализ и переопубликовывает diagnostics).
        var dir = Path.Combine(Path.GetTempPath(), "ls_strict_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 1, "modules": [
                { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
            ] }
            """);
            var mainPath = Path.GetFullPath(Path.Combine(dir, "Main.tbsl"));
            File.WriteAllText(mainPath, """
            Функция F(): Число Экспорт
                Возврат 0;
            КонецФункции
            """);
            var uri = new Uri(mainPath);

            var loader = new ProjectLoader();
            Assert.False(loader.Strict);
            var before = loader.GetProject(uri);
            Assert.NotNull(before);
            Assert.False(before!.IsStrict);

            var reloaded = 0;
            loader.ProjectReloaded += () => reloaded++;

            loader.SetStrict(true);
            Assert.Equal(1, reloaded);
            Assert.True(loader.Strict);
            Assert.True(loader.GetProject(uri)!.IsStrict);

            // То же значение — кэш не трогаем.
            loader.SetStrict(true);
            Assert.Equal(1, reloaded);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void GetProject_External_Declaration_Is_Visible_To_Analysis()
    {
        // LSP грузит проект через LoadProjectPass, поэтому `external: true`
        // в typedbsl.json достаточно: декларация попадает в symbol table
        // и `_JSON.ИзСтроки(...)` типизируется в редакторе без доп. настроек.
        var dir = Path.Combine(Path.GetTempPath(), "ls_extern_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "extern"));
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 1, "modules": [
                { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true },
                { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(dir, "extern", "_JSON.d.tbsl"), """
            Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
            КонецФункции
            """);
            File.WriteAllText(Path.Combine(dir, "Main.tbsl"), """
            Функция Разобрать(): Строка Экспорт
                Возврат _JSON.ИзСтроки("{}");
            КонецФункции
            """);

            var loader = new ProjectLoader();
            var ctx = loader.GetProject(
                new Uri(Path.GetFullPath(Path.Combine(dir, "Main.tbsl"))));

            Assert.NotNull(ctx);
            Assert.Contains(ctx!.Modules, m => m.Name == "_JSON" && m.External);
            Assert.NotNull(ctx.Symbols!.ResolveQualified("_JSON", "ИзСтроки"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void GetMetadataRoot_Uses_Metadata_Path_From_Manifest()
    {
        // Выгрузка конфигурации рядом с проектом (../dump): поле metadata
        // направляет KnownPlatformNames/LoadMetadataPass в неё, а не в walk-up.
        var root = Path.Combine(Path.GetTempPath(), "ls_metaroot_" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        var dump = Path.Combine(root, "dump");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(dump);
        try
        {
            File.WriteAllText(Path.Combine(project, "typedbsl.json"),
                """{ "version": 1, "metadata": "../dump", "modules": [] }""");
            File.WriteAllText(Path.Combine(dump, "Configuration.xml"),
                "<MetaDataObject xmlns=\"http://v8.1c.ru/8.3/MDClasses\"><Configuration/></MetaDataObject>");

            var loader = new ProjectLoader();
            var uri = new Uri(Path.GetFullPath(Path.Combine(project, "Main.tbsl")));

            Assert.Equal(Path.GetFullPath(dump), loader.GetMetadataRoot(uri));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    /// <summary>
    /// PKG-7b: LSP-загрузчик отдаёт вклад метаданных (<c>provides.metadata</c>)
    /// вместе с каталогом выгрузки — ключ индекса известных имён включает вклад,
    /// поэтому два проекта окна с одной выгрузкой и разными вкладами не делят
    /// один индекс.
    /// </summary>
    [Fact]
    public void GetMetadataSources_Includes_Own_Metadata_Contribution()
    {
        var root = Path.Combine(Path.GetTempPath(), "ls_contribsrc_" + Guid.NewGuid().ToString("N"));
        var project = Path.Combine(root, "project");
        var dump = Path.Combine(root, "dump");
        var contribution = Path.Combine(project, "metadata");
        Directory.CreateDirectory(project);
        Directory.CreateDirectory(dump);
        try
        {
            File.WriteAllText(Path.Combine(project, "typedbsl.json"), """
                { "version": 3, "metadata": "../dump",
                  "provides": { "metadata": "metadata" }, "modules": [] }
                """);
            File.WriteAllText(Path.Combine(dump, "Configuration.xml"),
                "<MetaDataObject xmlns=\"http://v8.1c.ru/8.3/MDClasses\"><Configuration/></MetaDataObject>");
            Directory.CreateDirectory(Path.Combine(contribution, "Catalogs"));
            File.WriteAllText(Path.Combine(contribution, "Catalogs", "ЗдНастройки.xml"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
                  <Catalog uuid="11111111-1111-1111-1111-111111111111">
                    <Properties><Name>ЗдНастройки</Name></Properties>
                    <ChildObjects/>
                  </Catalog>
                </MetaDataObject>
                """);

            var loader = new ProjectLoader();
            var uri = new Uri(Path.GetFullPath(Path.Combine(project, "Main.tbsl")));
            var sources = loader.GetMetadataSources(uri);

            Assert.Equal(Path.GetFullPath(dump), sources.MetadataRoot);
            Assert.Equal(new[] { Path.GetFullPath(contribution) }, sources.Contributions);
            // Ключ — не просто каталог выгрузки: состав вкладов в нём учтён.
            Assert.NotEqual(sources.MetadataRoot, sources.Key);
            Assert.Equal(sources.Key, loader.GetMetadataIndexKey(uri));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void GetProject_Returns_Cached_Context_While_Manifest_Unchanged()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ls_cache_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 1, "modules": [ { "file": "A.tbsl", "name": "A" } ] }
            """);
            File.WriteAllText(Path.Combine(dir, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 1; КонецФункции");

            var loader = new ProjectLoader();
            var reloaded = 0;
            loader.ProjectReloaded += () => reloaded++;
            var uri = new Uri(Path.GetFullPath(Path.Combine(dir, "A.tbsl")));

            var first = loader.GetProject(uri);
            var second = loader.GetProject(uri);

            Assert.NotNull(first);
            Assert.Same(first, second);
            Assert.Equal(0, reloaded);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void GetProject_Reloads_When_Manifest_Changes_On_Disk()
    {
        // Манифест правят руками, `typedbsl --init` в терминале или git checkout —
        // без didSave по .tbsl. ProjectLoader обязан сам заметить изменение файла
        // (штамп mtime+размер) и перечитать проект, не дожидаясь перезапуска LSP.
        var dir = Path.Combine(Path.GetTempPath(), "ls_reload_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var manifestPath = Path.Combine(dir, "typedbsl.json");
            File.WriteAllText(manifestPath, """
            { "version": 1, "modules": [
                { "file": "A.tbsl", "name": "A", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(dir, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 1; КонецФункции");
            File.WriteAllText(Path.Combine(dir, "B.tbsl"),
                "Функция B1(): Число Экспорт Возврат 2; КонецФункции");

            var loader = new ProjectLoader();
            var reloaded = 0;
            loader.ProjectReloaded += () => reloaded++;
            var uri = new Uri(Path.GetFullPath(Path.Combine(dir, "A.tbsl")));

            var first = loader.GetProject(uri);
            Assert.NotNull(first);
            Assert.Single(first!.Modules, m => m.Name == "A");
            Assert.Equal(0, reloaded);  // первичная загрузка — ещё не перечитывание

            // Манифест: добавили модуль B. mtime сдвигаем явно — не полагаемся на
            // разрешение часов ФС (размер при этом тоже меняется).
            File.WriteAllText(manifestPath, """
            { "version": 1, "modules": [
                { "file": "A.tbsl", "name": "A", "kind": "server-common" },
                { "file": "B.tbsl", "name": "B", "kind": "server-common" }
            ] }
            """);
            File.SetLastWriteTimeUtc(manifestPath, DateTime.UtcNow.AddSeconds(5));

            var second = loader.GetProject(uri);
            Assert.NotNull(second);
            Assert.NotSame(first, second);
            Assert.Contains(second!.Modules, m => m.Name == "B");
            Assert.Equal(1, reloaded);

            // Штамп не менялся — отдаётся кэш, событие не повторяется.
            Assert.Same(second, loader.GetProject(uri));
            Assert.Equal(1, reloaded);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Rebuild_Forces_Reload_Of_Module_Source()
    {
        // didSave по .tbsl: манифест не менялся, но содержимое модуля — да.
        // Rebuild сбрасывает кэш, следующий GetProject читает файл заново.
        var dir = Path.Combine(Path.GetTempPath(), "ls_rebuild_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 1, "modules": [ { "file": "A.tbsl", "name": "A" } ] }
            """);
            File.WriteAllText(Path.Combine(dir, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 1; КонецФункции");

            var loader = new ProjectLoader();
            var uri = new Uri(Path.GetFullPath(Path.Combine(dir, "A.tbsl")));

            var first = loader.GetProject(uri);
            Assert.Contains("Возврат 1", first!.Modules.Single().SourceText);

            File.WriteAllText(Path.Combine(dir, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 2; КонецФункции");
            loader.Rebuild(uri);

            var second = loader.GetProject(uri);
            Assert.NotNull(second);
            Assert.NotSame(first, second);
            Assert.Contains("Возврат 2", second!.Modules.Single().SourceText);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void ReloadManifest_Evicts_Cache_And_Raises_ProjectReloaded_Only_When_Cached()
    {
        // workspace/didChangeWatchedFiles по typedbsl.json: манифест — не .tbsl,
        // didSave по нему не приходит. Клиент прислал событие → кэш проекта
        // сбрасывается и поднимается ProjectReloaded, чтобы diagnostics открытых
        // модулей переопубликовались, не дожидаясь следующего запроса.
        var dir = Path.Combine(Path.GetTempPath(), "ls_watched_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var manifestPath = Path.GetFullPath(Path.Combine(dir, "typedbsl.json"));
            File.WriteAllText(manifestPath, """
            { "version": 1, "modules": [ { "file": "A.tbsl", "name": "A" } ] }
            """);
            File.WriteAllText(Path.Combine(dir, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 1; КонецФункции");

            var loader = new ProjectLoader();
            var reloaded = 0;
            loader.ProjectReloaded += () => reloaded++;

            // Проекта в кэше ещё нет — будить некого (первичная загрузка прочитает
            // манифест как есть).
            loader.ReloadManifest(manifestPath);
            Assert.Equal(0, reloaded);

            var uri = new Uri(Path.GetFullPath(Path.Combine(dir, "A.tbsl")));
            var first = loader.GetProject(uri);
            Assert.NotNull(first);
            Assert.Equal(0, reloaded);

            loader.ReloadManifest(manifestPath);
            Assert.Equal(1, reloaded);

            // Кэш пуст — повторное событие (клиент прислал change + delete)
            // второй раз событие не поднимает.
            loader.ReloadManifest(manifestPath);
            Assert.Equal(1, reloaded);

            // Следующий запрос читает манифест заново.
            var second = loader.GetProject(uri);
            Assert.NotNull(second);
            Assert.NotSame(first, second);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void GetProjectByManifest_Loads_Project_Without_Open_Document()
    {
        // Путь для workspace/didChangeWatchedFiles и workspace/symbol: точки
        // отсчёта в виде открытого модуля нет, есть только путь манифеста.
        var dir = Path.Combine(Path.GetTempPath(), "ls_bymanifest_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var manifestPath = Path.GetFullPath(Path.Combine(dir, "typedbsl.json"));
            File.WriteAllText(manifestPath, """
            { "version": 1, "modules": [ { "file": "A.tbsl", "name": "A" } ] }
            """);
            File.WriteAllText(Path.Combine(dir, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 1; КонецФункции");

            var loader = new ProjectLoader();
            var ctx = loader.GetProjectByManifest(manifestPath);

            Assert.NotNull(ctx);
            Assert.Contains(ctx!.Modules, m => m.Name == "A");
            // Кэш тот же, что у GetProject по файлу модуля.
            Assert.Same(ctx, loader.GetProject(new Uri(Path.Combine(dir, "A.tbsl"))));
            // Манифеста нет — null (в редакторе это значит «гасим прежние ошибки»).
            Assert.Null(loader.GetProjectByManifest(Path.Combine(dir, "nope.json")));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Broken_Manifest_Is_Reported_In_LoadDiagnostics()
    {
        // Битый typedbsl.json раньше выглядел в редакторе как молча пустой проект:
        // ошибку загрузки выдавал только CLI. Теперь она лежит в контексте, и LSP
        // показывает её на самом манифесте.
        var dir = Path.Combine(Path.GetTempPath(), "ls_loaddiag_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), "{ \"version\": 1, \"modules\": [ ");
            File.WriteAllText(Path.Combine(dir, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 1; КонецФункции");

            var loader = new ProjectLoader();
            var ctx = loader.GetProject(new Uri(Path.GetFullPath(Path.Combine(dir, "A.tbsl"))));

            Assert.NotNull(ctx);
            Assert.Empty(ctx!.Modules);
            Assert.Contains(ctx.LoadDiagnostics,
                d => d.Message.StartsWith("Не удалось загрузить typedbsl.json"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Broken_Module_Does_Not_Cause_Undefined_Variable_In_Consumer()
    {
        // P2-13: если модуль не разобрался (ошибка в нём), его имя всё равно
        // известно из манифеста. Раньше `LoadProjectPass` пропускал модуль и
        // потребитель получал ложное «Переменная '...' не определена».
        var dir = Path.Combine(Path.GetTempPath(), "ls_broken_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 1, "modules": [
                { "file": "УправлениеКонтактнойИнформацией.tbsl", "name": "УправлениеКонтактнойИнформацией", "kind": "server-common" },
                { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(dir, "УправлениеКонтактнойИнформацией.tbsl"),
                "Функция Х( КонецФункции");
            var mainSrc = """
            Процедура Тест() Экспорт
                Б = УправлениеКонтактнойИнформацией.ДанныеСтраныМира();
            КонецПроцедуры
            """;
            var mainPath = Path.Combine(dir, "Main.tbsl");
            File.WriteAllText(mainPath, mainSrc);

            var loader = new ProjectLoader();
            var ctx = loader.GetProject(new Uri(Path.GetFullPath(mainPath)));
            Assert.NotNull(ctx);
            Assert.False(ctx!.ByName.ContainsKey("УправлениеКонтактнойИнформацией"));
            Assert.True(ctx.IsKnownModuleName("УправлениеКонтактнойИнформацией"));

            var parse = new TypedBsl.Compiler.BslParserService().Parse(mainSrc);
            var ast = new TypedBsl.Compiler.AstBuilder().Build(parse.Tree);
            var provider = new TypedBsl.Compiler.Semantics.Query.TypeInfoProvider(
                ast, strict: false, project: ctx);
            Assert.DoesNotContain(provider.Diagnostics,
                d => d.Message.Contains("Переменная 'УправлениеКонтактнойИнформацией' не определена"));
            Assert.DoesNotContain(provider.Diagnostics,
                d => d.Message.Contains("не экспортная"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void GetProject_Reloads_When_Lock_File_Changes_On_Disk()
    {
        // PKG-6: `typedbsl package install` меняет только typedbsl.lock.json (он в
        // git) и .typedbsl/packages/ (кэш, в git не попадает) — сам манифест не
        // трогается. Штамп кэша обязан включать lock: иначе установка пакета не
        // видна редактору до перезапуска сервера.
        var dir = Path.Combine(Path.GetTempPath(), "ls_lock_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 2, "dependencies": { "zod-1c": "^0.5.0" },
              "modules": [ { "file": "A.tbsl", "name": "A", "kind": "server-common" } ] }
            """);
            File.WriteAllText(Path.Combine(dir, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 1; КонецФункции");

            var loader = new ProjectLoader();
            var reloaded = 0;
            loader.ProjectReloaded += () => reloaded++;
            var uri = new Uri(Path.GetFullPath(Path.Combine(dir, "A.tbsl")));

            var first = loader.GetProject(uri);
            Assert.NotNull(first);
            Assert.DoesNotContain(first!.Modules, m => m.Name == "Zod");
            Assert.Equal(0, reloaded);

            // package install: появился lock и распакованный пакет в .typedbsl.
            var packageDir = Path.Combine(dir, ".typedbsl", "packages", "zod-1c", "0.5.0");
            Directory.CreateDirectory(Path.Combine(packageDir, "src"));
            File.WriteAllText(Path.Combine(packageDir, "typedbsl.json"), """
            { "name": "zod-1c", "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
            """);
            File.WriteAllText(Path.Combine(packageDir, "src", "Zod.tbsl"),
                "Функция Удвоить(X: Число): Число Экспорт Возврат X * 2; КонецФункции");
            File.WriteAllText(Path.Combine(dir, "typedbsl.lock.json"), """
            { "version": 1, "packages": {
                "zod-1c": { "requested": "^0.5.0", "version": "0.5.0",
                  "source": { "type": "github", "repo": "zerobig/zod-1c", "commit": "abc123" } } } }
            """);

            var second = loader.GetProject(uri);
            Assert.NotNull(second);
            Assert.NotSame(first, second);
            Assert.Contains(second!.Modules, m => m.Name == "Zod");
            Assert.Equal(1, reloaded);

            // Штампы не менялись — отдаётся кэш, событие не повторяется.
            Assert.Same(second, loader.GetProject(uri));
            Assert.Equal(1, reloaded);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void GetProject_Of_Package_File_Uses_Consumer_Project()
    {
        // PKG-6: у распакованного пакета свой typedbsl.json в .typedbsl/packages/…,
        // но файл пакета принадлежит проекту-потребителю. Иначе переход в исходники
        // пакета открывал бы «проект» из одного пакета — без модулей потребителя
        // и без его метаданных.
        var dir = Path.Combine(Path.GetTempPath(), "ls_pkgfile_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 2, "name": "consumer", "dependencies": { "zod-1c": "^0.5.0" },
              "modules": [ { "file": "A.tbsl", "name": "A", "kind": "server-common" } ] }
            """);
            File.WriteAllText(Path.Combine(dir, "A.tbsl"),
                "Функция A1(): Число Экспорт Возврат 1; КонецФункции");

            var packageDir = Path.Combine(dir, ".typedbsl", "packages", "zod-1c", "0.5.0");
            Directory.CreateDirectory(Path.Combine(packageDir, "src"));
            File.WriteAllText(Path.Combine(packageDir, "typedbsl.json"), """
            { "name": "zod-1c", "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
            """);
            var zodPath = Path.Combine(packageDir, "src", "Zod.tbsl");
            File.WriteAllText(zodPath,
                "Функция Удвоить(X: Число): Число Экспорт Возврат X * 2; КонецФункции");
            File.WriteAllText(Path.Combine(dir, "typedbsl.lock.json"), """
            { "version": 1, "packages": {
                "zod-1c": { "requested": "^0.5.0", "version": "0.5.0",
                  "source": { "type": "github", "repo": "zerobig/zod-1c", "commit": "abc123" } } } }
            """);

            var loader = new ProjectLoader();
            var ctx = loader.GetProject(new Uri(zodPath));

            Assert.NotNull(ctx);
            // Контекст — проект потребителя (а не «проект» из одного пакета).
            Assert.Equal(Path.GetFullPath(dir), Path.GetFullPath(ctx!.ManifestDirectory));
            Assert.Contains(ctx.Modules, m => m.Name == "A");
            var zod = Assert.Single(ctx.Modules, m => m.Name == "Zod");
            Assert.Equal("zod-1c", zod.Package!.Name);
            Assert.Equal("0.5.0", zod.Package.Version);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
