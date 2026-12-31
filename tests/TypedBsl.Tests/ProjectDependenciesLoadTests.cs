using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// PKG-2: модули пакетов-зависимостей в проекте потребителя
/// (docs/design/packages.md §3). Пакет подключается через <c>dependencies</c>
/// (в основном через <c>path</c> — без lock и без сети), его модули
/// компилируются наравне со своими, но не линтуются, а совпадение имён — ошибка
/// с указанием обеих сторон.
/// </summary>
public class ProjectDependenciesLoadTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }

        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-pkgdeps-" + Guid.NewGuid().ToString("N"));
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

    private static (ProjectContext Context, ProjectPassResult Result) Load(
        TempProject p, bool strict = false)
    {
        var ctx = new ProjectContext(strict, p.Root);
        var result = new LoadProjectPass().Run(ctx);
        return (ctx, result);
    }

    /// <summary>
    /// Пакет-библиотека в <c>lib/zod</c>: один экспортный метод <c>Удвоить</c>
    /// (имя модуля — <c>Zod</c>, без <c>publish: false</c>).
    /// </summary>
    private static void WriteZodPackage(TempProject p)
    {
        p.Write("lib/zod/typedbsl.json", """
        { "name": "zod-1c", "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
        """);
        p.Write("lib/zod/src/Zod.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);
    }

    [Fact]
    public void Package_Module_Is_Loaded_Into_Consumer_Project()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2,
          "dependencies": { "zod-1c": { "path": "lib/zod" } },
          "modules": [ { "file": "App.tbsl", "name": "App" } ] }
        """);
        p.Write("App.tbsl", """
        Функция Тест(): Число Экспорт
            Возврат Zod.Удвоить(21);
        КонецФункции
        """);
        WriteZodPackage(p);

        var (ctx, result) = Load(p);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var zod = Assert.Single(ctx.Modules, m => m.Name == "Zod");
        Assert.True(zod.FromPackage);
        Assert.Equal("zod-1c", zod.Package!.Name);
        Assert.Null(zod.Package.Version);            // path: версия не прибита к коммиту
        Assert.Equal("zod-1c", zod.Package.DisplayName);
        Assert.False(zod.Lint);                      // чужой код правилами потребителя не линтуем
        Assert.True(Assert.Single(ctx.Modules, m => m.Name == "App").Lint);
        Assert.True(Assert.Single(ctx.Packages).IsPath);
    }

    [Fact]
    public void Module_With_Publish_False_Is_Not_Loaded()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2,
          "dependencies": { "zod-1c": { "path": "lib/zod" } },
          "modules": [ { "file": "App.tbsl", "name": "App" } ] }
        """);
        p.Write("App.tbsl", "Процедура Тест() Экспорт\nКонецПроцедуры");
        p.Write("lib/zod/typedbsl.json", """
        { "name": "zod-1c", "modules": [
            { "file": "src/Zod.tbsl", "name": "Zod" },
            { "file": "examples/Пример.tbsl", "name": "Пример", "publish": false }
        ] }
        """);
        p.Write("lib/zod/src/Zod.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);
        p.Write("lib/zod/examples/Пример.tbsl", "Процедура Показать() Экспорт\nКонецПроцедуры");

        var (ctx, result) = Load(p);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(ctx.Modules, m => m.Name == "Zod");
        Assert.DoesNotContain(ctx.Modules, m => m.Name == "Пример");
    }

    [Fact]
    public void External_Module_Of_Package_Is_Declaration()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2,
          "dependencies": { "zod-1c": { "path": "lib/zod" } },
          "modules": [ { "file": "App.tbsl", "name": "App" } ] }
        """);
        p.Write("App.tbsl", "Процедура Тест() Экспорт\nКонецПроцедуры");
        p.Write("lib/zod/typedbsl.json", """
        { "name": "zod-1c", "modules": [
            { "file": "src/Zod.d.tbsl", "name": "Zod", "external": true }
        ] }
        """);
        p.Write("lib/zod/src/Zod.d.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
        КонецФункции
        """);

        var (ctx, result) = Load(p);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var zod = Assert.Single(ctx.Modules, m => m.Name == "Zod");
        Assert.True(zod.External);
        Assert.True(zod.FromPackage);
    }

    [Fact]
    public void Name_Conflict_With_Project_Module_Is_Error()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2,
          "dependencies": { "zod-1c": { "path": "lib/zod" } },
          "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
        """);
        p.Write("src/Zod.tbsl", """
        Функция Своя(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        WriteZodPackage(p);

        var (ctx, result) = Load(p);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(
            "Модуль 'Zod' пакета zod-1c (path:lib/zod) конфликтует с модулем проекта 'src/Zod.tbsl': " +
            "имя модуля глобально в конфигурации потребителя — переименуйте один из них.",
            error.Message);
        // Свой модуль остаётся: модуль пакета его не подменяет.
        Assert.False(Assert.Single(ctx.Modules, m => m.Name == "Zod").FromPackage);
    }

    [Fact]
    public void Name_Conflict_Between_Packages_Is_Error()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2,
          "dependencies": { "zod-a": { "path": "lib/a" }, "zod-b": { "path": "lib/b" } },
          "modules": [ { "file": "App.tbsl", "name": "App" } ] }
        """);
        p.Write("App.tbsl", "Процедура Тест() Экспорт\nКонецПроцедуры");
        foreach (var (name, dir) in new[] { ("zod-a", "lib/a"), ("zod-b", "lib/b") })
        {
            p.Write($"{dir}/typedbsl.json", $$"""
            { "name": "{{name}}", "modules": [ { "file": "Zod.tbsl", "name": "Zod" } ] }
            """);
            p.Write($"{dir}/Zod.tbsl", "Функция Удвоить(X: Число): Число Экспорт\n" +
                "    Возврат X * 2;\nКонецФункции");
        }

        var (ctx, result) = Load(p);

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(
            "Модуль 'Zod' пакета zod-b (path:lib/b) конфликтует с модулем пакета zod-a: " +
            "имя модуля глобально в конфигурации потребителя — переименуйте один из них.",
            error.Message);
        Assert.Equal("zod-a", Assert.Single(ctx.Modules, m => m.Name == "Zod").Package!.Name);
    }

    [Fact]
    public void Locked_Package_Module_Knows_Package_Version()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2, "dependencies": { "zod-1c": "^0.5.0" },
          "modules": [ { "file": "App.tbsl", "name": "App" } ] }
        """);
        p.Write("App.tbsl", "Процедура Тест() Экспорт\nКонецПроцедуры");
        p.Write("typedbsl.lock.json", """
        { "version": 1, "packages": {
            "zod-1c": { "requested": "^0.5.0", "version": "0.5.0",
              "source": { "type": "github", "repo": "zerobig/zod-1c", "commit": "abc123" } } } }
        """);
        p.Write(".typedbsl/packages/zod-1c/0.5.0/typedbsl.json", """
        { "name": "zod-1c", "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
        """);
        p.Write(".typedbsl/packages/zod-1c/0.5.0/src/Zod.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);

        var (ctx, result) = Load(p);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        var zod = Assert.Single(ctx.Modules, m => m.Name == "Zod");
        Assert.Equal("0.5.0", zod.Package!.Version);
        Assert.Equal("zod-1c 0.5.0", zod.Package.DisplayName);
        Assert.False(Assert.Single(ctx.Packages).IsPath);
    }

    [Fact]
    public void Missing_Lock_Surfaces_In_Load_Diagnostics()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2, "dependencies": { "zod-1c": "^0.5.0" },
          "modules": [ { "file": "App.tbsl", "name": "App" } ] }
        """);
        p.Write("App.tbsl", "Процедура Тест() Экспорт\nКонецПроцедуры");

        var (ctx, result) = Load(p);

        Assert.Contains(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("не зафиксирована в typedbsl.lock.json")
            && d.Message.Contains("typedbsl package install"));
        Assert.Equal(new[] { "App" }, ctx.Modules.Select(m => m.Name));
        Assert.Empty(ctx.Packages);
    }

    [Fact]
    public void Module_In_Package_Cache_Is_Not_Nested_Project()
    {
        // свой typedbsl.json внутри .typedbsl — это пакет, а не вложенный проект:
        // предупреждения «лежит во вложенном проекте» быть не должно.
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": ".typedbsl/packages/zod-1c/0.5.0/src/Zod.tbsl", "name": "Zod" }
        ] }
        """);
        p.Write(".typedbsl/packages/zod-1c/0.5.0/typedbsl.json", """
        { "name": "zod-1c", "modules": [ { "file": "src/Zod.tbsl", "name": "Zod" } ] }
        """);
        p.Write(".typedbsl/packages/zod-1c/0.5.0/src/Zod.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);

        var (ctx, result) = Load(p);

        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("вложенном проекте"));
        Assert.Contains(ctx.Modules, m => m.Name == "Zod");
    }

    // ───────────── pipeline: модули пакета компилируются, но не линтуются ─────────────

    [Fact]
    public void Package_Module_Is_Compiled_Flat_And_Not_Linted()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2,
          "dependencies": { "zod-1c": { "path": "lib/zod" } },
          "modules": [ { "file": "App.tbsl", "name": "App", "kind": "server-common" } ] }
        """);
        p.Write("App.tbsl", """
        Функция Тест(): Число Экспорт
            Возврат Zod.Удвоить(21);
        КонецФункции
        """);
        p.Write("lib/zod/typedbsl.json", """
        { "name": "zod-1c", "modules": [
            { "file": "src/Zod.tbsl", "name": "Zod", "kind": "server-common" }
        ] }
        """);
        // Экспортный метод без bsldoc: у своего модуля это missing-bsldoc,
        // у модуля пакета — забота автора пакета, а не потребителя.
        p.Write("lib/zod/src/Zod.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, lint: true);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        // Свой модуль линтуется (missing-bsldoc есть), модуль пакета — нет.
        var bsldoc = Assert.Single(result.Diagnostics,
            d => d.Code == LintRuleCodes.MissingBsldoc);
        Assert.Equal("App.tbsl", bsldoc.File);

        // Модуль пакета в выводе — плоско по имени модуля (Zod.bsl), а не деревом пакета.
        var zod = Assert.Single(result.Modules, m => m.Name == "Zod");
        Assert.Equal("Zod.bsl", zod.RelativePath);
        Assert.Contains("Функция Удвоить(X)", zod.Code);

        var app = Assert.Single(result.Modules, m => m.Name == "App");
        Assert.Contains("Возврат Zod.Удвоить(21);", app.Code);
    }

    // ───────────── P5-2: карта строк модуля пакета ─────────────

    [Fact]
    public void Package_Module_Gets_Map_With_Package_Source_Path()
    {
        // Карта пишется и для модуля пакета. `source` — логический путь
        // «<пакет>/<путь в пакете>» (как в диагностиках), а не путь машины:
        // каталог пакета (`.typedbsl/packages/<имя>/<версия>` или `path:`) знает
        // только резолвер зависимостей.
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2,
          "dependencies": { "zod-1c": { "path": "lib/zod" } },
          "modules": [ { "file": "App.tbsl", "name": "App", "kind": "server-common" } ] }
        """);
        p.Write("App.tbsl", """
        Функция Тест(): Число Экспорт
            Возврат Zod.Удвоить(21);
        КонецФункции
        """);
        p.Write("lib/zod/typedbsl.json", """
        { "name": "zod-1c", "modules": [
            { "file": "src/Zod.tbsl", "name": "Zod", "kind": "server-common" }
        ] }
        """);
        p.Write("lib/zod/src/Zod.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        var zod = Assert.Single(result.Modules, m => m.Name == "Zod");
        Assert.Equal("Zod.bsl", zod.RelativePath);
        Assert.Equal("zod-1c/src/Zod.tbsl", zod.SourcePath);
        Assert.NotNull(zod.Map);
        Assert.False(zod.Map!.IsEmpty);
        // Строка `Возврат X * 2;` сгенерированного модуля ссылается на вторую
        // строку файла пакета.
        var generated = zod.Code.Replace("\r\n", "\n").Split('\n');
        var bodyLine = Array.FindIndex(generated, l => l.Contains("Возврат X * 2;")) + 1;
        Assert.True(bodyLine > 0);
        Assert.Equal(2, zod.Map.SourceLineOf(bodyLine));
    }

    [Fact]
    public void Output_Path_Collision_With_Package_Module_Is_Error()
    {
        // Модуль пакета выводится плоско по имени модуля (Zod.bsl), и модуль
        // проекта с файлом Zod.tbsl в корне манифеста упирается в тот же файл.
        // Раньше один молча перезаписывал другой (вместе с картой строк).
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 2,
          "dependencies": { "zod-1c": { "path": "lib/zod" } },
          "modules": [ { "file": "Zod.tbsl", "name": "МойZod", "kind": "server-common" } ] }
        """);
        p.Write("Zod.tbsl", """
        Функция Своя(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);
        p.Write("lib/zod/typedbsl.json", """
        { "name": "zod-1c", "modules": [
            { "file": "src/Zod.tbsl", "name": "Zod", "kind": "server-common" }
        ] }
        """);
        p.Write("lib/zod/src/Zod.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.True(result.HasErrors);
        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("один файл вывода 'Zod.bsl'", error.Message);
        Assert.Contains("МойZod", error.Message);
        Assert.Contains("'Zod'", error.Message);
        Assert.Contains("Модули пакетов выводятся плоско по имени модуля", error.Message);
        // Диагностика указывает на файл второго модуля (пакетного).
        Assert.Equal("zod-1c/src/Zod.tbsl", error.File);
    }
}
