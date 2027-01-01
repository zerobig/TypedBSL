using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ProjectLoadTests
{
    // Временная директория, чистится после теста
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public TempProject()
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-tests-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
        }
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

    private static ProjectContext Load(TempProject p, bool strict = false)
    {
        var ctx = new ProjectContext(strict, p.Root);
        var result = new LoadProjectPass().Run(ctx);
        return ctx;
    }

    [Fact]
    public void Loads_Single_Module()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "A.tbsl", "kind": "server-common", "name": "A" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Test(): Число Экспорт
            Возврат 42;
        КонецФункции
        """);

        var ctx = Load(p);
        Assert.Single(ctx.Modules);
        Assert.Equal("A", ctx.Modules[0].Name);
        Assert.Equal(ModuleKind.ServerCommon, ctx.Modules[0].Kind);
    }

    [Fact]
    public void Missing_File_Is_Error()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "Nope.tbsl", "name": "Nope" }
        ] }
        """);

        var ctx = new ProjectContext(false, p.Root);
        var result = new LoadProjectPass().Run(ctx);
        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("не найден"));
        Assert.Empty(ctx.Modules);
    }

    [Fact]
    public void Missing_Name_Is_Error()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "A.tbsl" }
        ] }
        """);
        p.Write("A.tbsl", "Функция T() КонецФункции");

        var ctx = new ProjectContext(false, p.Root);
        var result = new LoadProjectPass().Run(ctx);
        Assert.Contains(result.Diagnostics, d =>
            d.Message.Contains("Не задано имя модуля"));
    }

    [Fact]
    public void Control_Comment_Provides_Name_And_Kind()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "A.tbsl" }
        ] }
        """);
        p.Write("A.tbsl", """
        // typedbsl --module-type=client-common --module-name=Клиент
        Функция T(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);

        var ctx = Load(p);
        Assert.Single(ctx.Modules);
        Assert.Equal("Клиент", ctx.Modules[0].Name);
        Assert.Equal(ModuleKind.ClientCommon, ctx.Modules[0].Kind);
    }

    [Fact]
    public void Duplicate_Module_Name_Is_Error()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "X" },
            { "file": "B.tbsl", "name": "X" }
        ] }
        """);
        p.Write("A.tbsl", "Функция T() КонецФункции");
        p.Write("B.tbsl", "Функция U() КонецФункции");

        var ctx = new ProjectContext(false, p.Root);
        var result = new LoadProjectPass().Run(ctx);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Дублирующееся имя модуля"));
        // Сообщение называет записи списка "modules" (с 1), а не только файлы:
        // так конфликт видно в манифесте, не сверяя пути глазами.
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("№1 ('A.tbsl') и №2 ('B.tbsl')"));
        Assert.Single(ctx.Modules);  // только первый прошёл
    }

    [Fact]
    public void Legacy_Using_Directive_Is_Parse_Error_With_Hint()
    {
        // `#Использовать` удалена из языка: модули манифеста видны друг другу.
        // Вместо generic syntax error — понятная подсказка, что делать.
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" },
            { "file": "B.tbsl", "name": "B" }
        ] }
        """);
        p.Write("A.tbsl", "Функция T() КонецФункции");
        p.Write("B.tbsl", """
        #Использовать "A"
        Функция U() КонецФункции
        """);

        var ctx = new ProjectContext(false, p.Root);
        var result = new LoadProjectPass().Run(ctx);
        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("#Использовать больше не поддерживается"));
    }

    // ───────────── ProjectSymbolTable ─────────────

    [Fact]
    public void Symbols_Contain_Only_Exported_Functions()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Публичная(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции

        Функция Внутренняя(X: Число): Число
            Возврат X + 1;
        КонецФункции
        """);

        var ctx = Load(p);
        new BuildProjectSymbolsPass().Run(ctx);

        Assert.NotNull(ctx.Symbols);
        Assert.NotNull(ctx.Symbols!.ResolveQualified("A", "Публичная"));
        Assert.Null(ctx.Symbols.ResolveQualified("A", "Внутренняя"));
    }

    [Fact]
    public void Symbols_Have_Correct_FunctionType()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);

        var ctx = Load(p);
        new BuildProjectSymbolsPass().Run(ctx);

        var t = ctx.Symbols!.ResolveQualified("A", "Удвоить");
        var ft = Assert.IsType<TypedBsl.Compiler.Semantics.Types.FunctionType>(t);
        Assert.Single(ft.Parameters);
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Number, ft.Parameters[0]);
        Assert.Equal(TypedBsl.Compiler.Semantics.Types.Type.Number, ft.Return);
    }
    [Fact]
    public void Unsupported_Manifest_Version_Is_Error()
    {
        using var p = new TempProject();
        var future = ProjectManifest.CurrentVersion + 1;
        p.Write("typedbsl.json", $$"""{ "version": {{future}}, "modules": [] }""");

        var result = new LoadProjectPass().Run(new ProjectContext(false, p.Root));

        var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains($"версия typedbsl.json: {future}", error.Message);
        Assert.Contains($"поддерживаются: {ProjectManifest.MinVersion}–{ProjectManifest.CurrentVersion}", error.Message);
    }

    [Fact]
    public void Version_2_Manifest_Is_Accepted()
    {
        // Версия 2 — манифест с зависимостями (поле dependencies): загрузчик
        // обязан принимать и 1, и 2.
        using var p = new TempProject();
        p.Write("typedbsl.json", """{ "version": 2, "dependencies": {}, "modules": [] }""");

        var result = new LoadProjectPass().Run(new ProjectContext(false, p.Root));

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Metadata_Path_Resolved_Relative_To_Manifest()
    {
        using var p = new TempProject();
        p.Write("project/typedbsl.json",
            """{ "version": 1, "metadata": "../dump", "modules": [] }""");
        Directory.CreateDirectory(Path.Combine(p.Root, "dump"));

        var ctx = new ProjectContext(false, Path.Combine(p.Root, "project"));
        var result = new LoadProjectPass().Run(ctx);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal(Path.GetFullPath(Path.Combine(p.Root, "dump")), ctx.MetadataDirectory);
    }

    [Fact]
    public void Missing_Metadata_Path_Is_Warning()
    {
        using var p = new TempProject();
        p.Write("project/typedbsl.json",
            """{ "version": 1, "metadata": "../nope", "modules": [] }""");

        var ctx = new ProjectContext(false, Path.Combine(p.Root, "project"));
        var result = new LoadProjectPass().Run(ctx);

        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(result.Diagnostics,
            d => d.Severity == DiagnosticSeverity.Warning && d.Message.Contains("../nope"));
        Assert.Null(ctx.MetadataDirectory);
    }

    [Fact]
    public void Metadata_Field_Loads_Dump_Outside_Project_Directory()
    {
        using var p = new TempProject();
        p.Write("project/typedbsl.json",
            """{ "version": 1, "metadata": "../dump", "modules": [] }""");
        p.Write("dump/Configuration.xml", """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
          <Configuration uuid="00000000-0000-0000-0000-000000000000">
            <ChildObjects>
              <CommonPicture>Логотип</CommonPicture>
            </ChildObjects>
          </Configuration>
        </MetaDataObject>
        """);

        var ctx = new ProjectContext(false, Path.Combine(p.Root, "project"));
        var load = new LoadProjectPass().Run(ctx);
        Assert.DoesNotContain(load.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);

        new LoadMetadataPass().Run(ctx);

        Assert.NotNull(ctx.Metadata);
        Assert.Contains("Логотип", ctx.Metadata!.GetConfigurationNames("CommonPicture"));
    }

    [Fact]
    public void Module_From_Nested_Project_Is_Warned_And_Still_Loaded()
    {
        using var p = new TempProject();
        p.Write("typedbsl.json", """
        { "version": 1, "modules": [
            { "file": "lib/Core.tbsl", "name": "Core" }
        ] }
        """);
        // Вложенный проект: свой typedbsl.json — файл принадлежит ему.
        p.Write("lib/typedbsl.json", """{ "version": 1, "modules": [] }""");
        p.Write("lib/Core.tbsl", """
        Функция T(): Число Экспорт
            Возврат 1;
        КонецФункции
        """);

        var ctx = new ProjectContext(false, p.Root);
        var result = new LoadProjectPass().Run(ctx);

        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Warning
            && d.Message.Contains("вложенном проекте")
            && d.Message.Contains("typedbsl.json"));
        Assert.DoesNotContain(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
        // Модуль загружен: предупреждение не меняет поведение компиляции.
        Assert.Contains("Core", ctx.ByName.Keys);
    }
}
