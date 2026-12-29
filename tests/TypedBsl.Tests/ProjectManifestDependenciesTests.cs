using System.Text.Json;
using TypedBsl.Compiler.Compilation;
using Xunit;

/// <summary>
/// Поле <c>dependencies</c> манифеста (версия формата 2) и
/// <c>modules[].publish</c>: разбор обеих форм зависимости (диапазон версий и
/// локальный <c>path</c>), ошибки разбора и сериализация без «шумных» полей.
/// </summary>
public class ProjectManifestDependenciesTests
{
    [Fact]
    public void Dependencies_Parsed_From_String_And_Object()
    {
        var m = ProjectManifest.Parse("""
        {
            "version": 2,
            "dependencies": {
                "zod-1c": "^0.5.0",
                "моя-библиотека": { "path": "../lib" },
                "типы": { "version": "~1.0.0" }
            },
            "modules": []
        }
        """);

        Assert.Equal(2, m.Version);
        Assert.NotNull(m.Dependencies);
        Assert.Equal(3, m.Dependencies!.Count);

        var zod = m.Dependencies["zod-1c"];
        Assert.False(zod.IsPath);
        Assert.Equal("^0.5.0", zod.Version);
        Assert.Null(zod.Path);

        var local = m.Dependencies["моя-библиотека"];
        Assert.True(local.IsPath);
        Assert.Equal("../lib", local.Path);
        Assert.Null(local.Version);

        Assert.Equal("~1.0.0", m.Dependencies["типы"].Version);
    }

    [Fact]
    public void Dependencies_Absent_Is_Null_And_Not_Serialized()
    {
        var m = ProjectManifest.Parse("""{ "version": 1, "modules": [] }""");

        Assert.Null(m.Dependencies);
        Assert.DoesNotContain("\"dependencies\"", m.Serialize());
    }

    [Fact]
    public void Dependencies_Roundtrip_Through_Serialize()
    {
        var m = ProjectManifest.Parse("""
        {
            "version": 2,
            "dependencies": { "zod-1c": "^0.5.0", "моя-библиотека": { "path": "../lib" } },
            "modules": []
        }
        """);

        var json = m.Serialize();
        var again = ProjectManifest.Parse(json);

        // Диапазон пишется строкой, путь — объектом: манифест читает человек.
        Assert.Contains("\"zod-1c\": \"^0.5.0\"", json);
        Assert.Contains("\"path\": \"../lib\"", json);
        Assert.Equal("^0.5.0", again.Dependencies!["zod-1c"].Version);
        Assert.Equal("../lib", again.Dependencies["моя-библиотека"].Path);
    }

    [Fact]
    public void Dependency_Unknown_Field_Is_Parse_Error()
    {
        // Опечатка (`paths` вместо `path`) не должна молча давать зависимость
        // без версии и без пути.
        var ex = Assert.ThrowsAny<JsonException>(() => ProjectManifest.Parse("""
        { "version": 2, "dependencies": { "a": { "paths": "../lib" } }, "modules": [] }
        """));

        Assert.Contains("paths", ex.Message);
    }

    [Fact]
    public void Dependency_With_Both_Version_And_Path_Is_Parse_Error()
    {
        var ex = Assert.ThrowsAny<JsonException>(() => ProjectManifest.Parse("""
        {
            "version": 2,
            "dependencies": { "a": { "version": "^0.5.0", "path": "../lib" } },
            "modules": []
        }
        """));

        Assert.Contains("path", ex.Message);
    }

    [Fact]
    public void Dependency_Empty_And_Non_String_Values_Are_Parse_Errors()
    {
        Assert.ThrowsAny<JsonException>(() => ProjectManifest.Parse("""
        { "version": 2, "dependencies": { "a": "  " }, "modules": [] }
        """));

        Assert.ThrowsAny<JsonException>(() => ProjectManifest.Parse("""
        { "version": 2, "dependencies": { "a": 5 }, "modules": [] }
        """));

        Assert.ThrowsAny<JsonException>(() => ProjectManifest.Parse("""
        { "version": 2, "dependencies": { "a": {} }, "modules": [] }
        """));
    }

    // ───────────── modules[].publish (служебные модули пакета) ─────────────

    [Fact]
    public void Publish_False_Parsed_And_Serialized()
    {
        var m = ProjectManifest.Parse("""
        {
            "version": 2,
            "modules": [
                { "file": "common/Ядро.tbsl", "name": "Ядро", "kind": "server-common" },
                { "file": "examples/Пример.tbsl", "name": "Пример", "publish": false }
            ]
        }
        """);

        Assert.Null(m.Modules[0].Publish);
        Assert.False(m.Modules[1].Publish);

        var json = m.Serialize();

        Assert.Contains("\"publish\": false", json);
        // У обычного модуля поле не появляется: манифест не засоряется дефолтами.
        Assert.Equal(1, json.Split("\"publish\"").Length - 1);
    }

    [Fact]
    public void Publish_True_Parsed_Explicitly()
    {
        // `true` и отсутствие поля значат одно и то же (модуль поставляется),
        // но явно написанное значение не теряется при перезаписи манифеста.
        var m = ProjectManifest.Parse("""
        { "version": 2, "modules": [ { "file": "A.tbsl", "name": "A", "publish": true } ] }
        """);

        Assert.True(m.Modules[0].Publish);
        Assert.Contains("\"publish\": true", m.Serialize());
    }
}
