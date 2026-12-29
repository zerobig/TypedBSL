using TypedBsl.Compiler.Compilation;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ProjectManifestTests
{
    [Fact]
    public void Empty_Manifest_Parses()
    {
        var m = ProjectManifest.Parse("""{ "version": 1, "modules": [] }""");
        Assert.Equal(1, m.Version);
        Assert.Empty(m.Modules);
    }

    [Fact]
    public void Module_Entry_Parsed()
    {
        var m = ProjectManifest.Parse("""
        {
            "version": 1,
            "modules": [
                {
                    "file": "common/Коллекции.tbsl",
                    "kind": "server-common",
                    "name": "Коллекции"
                }
            ]
        }
        """);
        Assert.Single(m.Modules);
        var e = m.Modules[0];
        Assert.Equal("common/Коллекции.tbsl", e.File);
        Assert.Equal("server-common", e.Kind);
        Assert.Equal("Коллекции", e.Name);
    }

    [Fact]
    public void Comments_And_Trailing_Commas_Are_Tolerated()
    {
        // typedbsl.json правит человек (`typedbsl --init` — только первый шаг):
        // комментарии (`//`, `/* … */`) и висячая запятая — как в tsconfig.json —
        // не должны ронять загрузку проекта целиком.
        var m = ProjectManifest.Parse("""
        // конфигурация проекта
        {
            "version": 1,   /* формат манифеста */
            "modules": [
                { "file": "common/Коллекции.tbsl", "name": "Коллекции", },
            ],
        }
        """);
        Assert.Single(m.Modules);
        Assert.Equal("common/Коллекции.tbsl", m.Modules[0].File);
        Assert.Equal("Коллекции", m.Modules[0].Name);
    }

    [Fact]
    public void Config_Path_Parsed_For_Forms()
    {
        var m = ProjectManifest.Parse("""
        {
            "modules": [
                {
                    "file": "forms/ЗаказФорма.tbsl",
                    "kind": "form",
                    "config-path": "Документ.Заказ.Форма"
                }
            ]
        }
        """);
        Assert.Equal("Документ.Заказ.Форма", m.Modules[0].ConfigPath);
    }

    [Fact]
    public void External_And_Target_Parsed()
    {
        var m = ProjectManifest.Parse("""
        {
            "version": 1,
            "modules": [
                { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true,
                  "target": "CommonModule._JSON" }
            ]
        }
        """);
        Assert.True(m.Modules[0].External);
        Assert.Equal("CommonModule._JSON", m.Modules[0].Target);
    }

    [Fact]
    public void Metadata_Path_Parsed_And_Roundtripped()
    {
        var m = ProjectManifest.Parse("""
        { "version": 1, "metadata": "../SSL_3_2_1_619.xml", "modules": [] }
        """);
        Assert.Equal("../SSL_3_2_1_619.xml", m.Metadata);

        var json = m.Serialize();
        Assert.Contains("\"metadata\"", json);
        Assert.Equal("../SSL_3_2_1_619.xml", ProjectManifest.Parse(json).Metadata);
    }

    [Fact]
    public void Metadata_Omitted_When_Not_Set_And_Version_Defaults_To_Min()
    {
        var m = ProjectManifest.Parse("""{ "modules": [] }""");
        Assert.Null(m.Metadata);
        Assert.Equal(ProjectManifest.MinVersion, m.Version);
        Assert.DoesNotContain("\"metadata\"", m.Serialize());
    }

    [Fact]
    public void Version_Missing_Is_Min()
    {
        // Старые манифесты без version (examples) читаются как версия 1:
        // манифест без поля не должен требовать нового компилятора.
        var m = ProjectManifest.Parse("""{ "modules": [] }""");
        Assert.Equal(ProjectManifest.MinVersion, m.Version);
        Assert.Equal(1, m.Version);
    }

    // ───────────── Сценарии тестов (поле tests) ─────────────

    [Fact]
    public void Tests_Field_Parsed()
    {
        var m = ProjectManifest.Parse("""
        { "version": 1, "modules": [], "tests": ["smoke.os", "tests/Прочее.os"] }
        """);

        Assert.Equal(new[] { "smoke.os", "tests/Прочее.os" }, m.Tests);
    }

    [Fact]
    public void Tests_Is_Null_And_Not_Serialized_When_Absent()
    {
        var m = ProjectManifest.Parse("""{ "version": 1, "modules": [] }""");

        Assert.Null(m.Tests);
        Assert.DoesNotContain("\"tests\"", m.Serialize());
    }

    [Fact]
    public void Tests_Roundtrip_Through_Serialize()
    {
        var m = ProjectManifest.Parse("""
        { "version": 1, "modules": [], "tests": ["smoke.os"] }
        """);

        var again = ProjectManifest.Parse(m.Serialize());

        Assert.Equal(new[] { "smoke.os" }, again.Tests);
    }

    [Fact]
    public void ContainsFile_Ignores_Separators_And_Case()
    {
        var m = ProjectManifest.Parse("""
        { "version": 1, "modules": [
            { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true }
        ] }
        """);

        Assert.True(m.ContainsFile("extern/_JSON.d.tbsl"));
        Assert.True(m.ContainsFile(@"extern\_JSON.D.TBSL"));
        Assert.False(m.ContainsFile("extern/other.d.tbsl"));
    }

    // ───────────── Сериализация (Save) ─────────────

    [Fact]
    public void Serialize_Omits_Defaults_And_Nulls()
    {
        var m = ProjectManifest.Parse("""
        {
            "version": 1,
            "modules": [
                { "file": "common/Модели.tbsl", "kind": "server-common", "name": "Модели" },
                { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true }
            ]
        }
        """);

        var json = m.Serialize();

        // У обычного модуля не появляются «шумные» external/target/config-path.
        Assert.DoesNotContain("\"external\": false", json);
        Assert.DoesNotContain("\"target\"", json);
        Assert.DoesNotContain("\"config-path\"", json);
        Assert.Contains("\"external\": true", json);

        // Roundtrip сохраняет всё значимое.
        var again = ProjectManifest.Parse(json);
        Assert.Equal(2, again.Modules.Count);
        Assert.False(again.Modules[0].External);
        Assert.Equal("server-common", again.Modules[0].Kind);
        Assert.True(again.Modules[1].External);
        Assert.Equal("_JSON", again.Modules[1].Name);
    }

    [Fact]
    public void Serialize_Keeps_Cyrillic_Readable()
    {
        var m = ProjectManifest.Parse("""
        { "version": 1, "modules": [ { "file": "common/Модели.tbsl", "name": "Модели" } ] }
        """);

        var json = m.Serialize();

        Assert.Contains("\"file\": \"common/Модели.tbsl\"", json);
        Assert.Contains("\"name\": \"Модели\"", json);
        Assert.DoesNotContain("\\u04", json);
    }

    // ───────────── Регистрация внешних деклараций (E7) ─────────────

    [Fact]
    public void RegisterExternal_Adds_Entry_And_Is_Idempotent()
    {
        var m = ProjectManifest.Parse("""
        { "version": 1, "modules": [
            { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
        ] }
        """);

        Assert.True(m.RegisterExternalDeclaration("extern/_JSON.d.tbsl", "_JSON"));
        Assert.Equal(2, m.Modules.Count);
        var e = m.Modules[1];
        Assert.Equal("extern/_JSON.d.tbsl", e.File);
        Assert.Equal("_JSON", e.Name);
        Assert.True(e.External);

        // Повторный вызов (в т.ч. с виндовыми разделителями) — не дубликат.
        Assert.False(m.RegisterExternalDeclaration("extern\\_JSON.d.tbsl", "_JSON"));
        Assert.Equal(2, m.Modules.Count);
    }

    [Fact]
    public void RegisterExternal_Marks_Existing_Entry_As_External()
    {
        var m = ProjectManifest.Parse("""
        { "version": 1, "modules": [
            { "file": "extern/_JSON.d.tbsl", "name": "_JSON" }
        ] }
        """);

        Assert.True(m.RegisterExternalDeclaration("extern/_JSON.d.tbsl", "_JSON"));
        Assert.Single(m.Modules);
        Assert.True(m.Modules[0].External);
    }

    [Fact]
    public void RegisterExternal_Name_Taken_By_Other_File_Throws()
    {
        var m = ProjectManifest.Parse("""
        { "version": 1, "modules": [
            { "file": "common/_JSON.tbsl", "name": "_JSON" }
        ] }
        """);

        var ex = Assert.Throws<InvalidOperationException>(
            () => m.RegisterExternalDeclaration("extern/_JSON.d.tbsl", "_JSON"));
        Assert.Contains("_JSON", ex.Message);
        Assert.Single(m.Modules);
    }
}
