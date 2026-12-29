using System.Text.Json;
using TypedBsl.Compiler.Packages;
using Xunit;

/// <summary>
/// <c>typedbsl.lock.json</c>: формат из дизайна (docs/design/packages.md, §2.2),
/// чтение/запись, необязательные поля и защита от испорченного файла.
/// </summary>
public class PackageLockTests
{
    private const string DesignExample = """
    {
      "version": 1,
      "packages": {
        "zod-1c": {
          "requested": "^0.5.0",
          "version": "0.5.0",
          "source": {
            "type": "github",
            "repo": "zerobig/zod-1c",
            "path": "typedbsl",
            "commit": "3f28a59826e45e7c8f19ae59714a405c2c501eea"
          },
          "contentHash": "sha256:abc123"
        }
      }
    }
    """;

    [Fact]
    public void Parse_Reads_Design_Example()
    {
        var lockFile = LockFile.Parse(DesignExample);

        Assert.Equal(1, lockFile.Version);
        var zod = Assert.Single(lockFile.Packages).Value;
        Assert.Equal("zod-1c", Assert.Single(lockFile.Packages).Key);

        Assert.Equal("^0.5.0", zod.Requested);
        Assert.Equal("0.5.0", zod.Version);
        Assert.Equal("github", zod.Source.Type);
        Assert.Equal("zerobig/zod-1c", zod.Source.Repo);
        Assert.Equal("typedbsl", zod.Source.Path);
        Assert.Equal("3f28a59826e45e7c8f19ae59714a405c2c501eea", zod.Source.Commit);
        Assert.Equal("sha256:abc123", zod.ContentHash);
    }

    [Fact]
    public void Roundtrip_Through_Serialize_Keeps_Data()
    {
        var original = LockFile.Parse(DesignExample);

        var json = original.Serialize();
        var again = LockFile.Parse(json);

        Assert.Equal(original.Version, again.Version);
        var zod = again.Packages["zod-1c"];
        Assert.Equal("^0.5.0", zod.Requested);
        Assert.Equal("0.5.0", zod.Version);
        Assert.Equal("3f28a59826e45e7c8f19ae59714a405c2c501eea", zod.Source.Commit);
        Assert.Equal("sha256:abc123", zod.ContentHash);
        // Имя пакета — как есть, не \uXXXX: lock читают в диффе.
        Assert.Contains("\"zod-1c\"", json);
        Assert.Equal(original.Serialize(), again.Serialize());
    }

    [Fact]
    public void Optional_Fields_Omitted_When_Not_Set()
    {
        var lockFile = LockFile.Parse("""
        {
          "version": 1,
          "packages": {
            "типы": {
              "requested": "1.0.0",
              "version": "1.0.0",
              "source": { "repo": "zerobig/types", "commit": "abc" }
            }
          }
        }
        """);

        var json = lockFile.Serialize();

        Assert.DoesNotContain("\"path\"", json);
        Assert.DoesNotContain("\"contentHash\"", json);
        Assert.Contains("\"типы\"", json);
    }

    [Fact]
    public void Unknown_Field_Is_Error()
    {
        // Опечатка в имени поля (lock пишет только typedbsl) — испорченный
        // файл: лучше ошибка, чем молча потерянная зависимость.
        Assert.ThrowsAny<JsonException>(() => LockFile.Parse("""
        { "version": 1, "packages": { "a": { "version": "1.0.0", "restored": true } } }
        """));
    }

    [Fact]
    public void Newer_Version_Is_Error()
    {
        var ex = Assert.Throws<InvalidOperationException>(
            () => LockFile.Parse("""{ "version": 2, "packages": {} }"""));

        Assert.Contains("typedbsl.lock.json: 2", ex.Message);
        Assert.Contains("поддерживается: 1", ex.Message);
    }

    [Fact]
    public void Null_Json_Is_Error()
    {
        var ex = Assert.Throws<InvalidOperationException>(() => LockFile.Parse("null"));
        Assert.Contains("пуст", ex.Message);
    }

    [Fact]
    public void Missing_Packages_Gives_Empty_Dictionary()
    {
        var lockFile = LockFile.Parse("""{ "version": 1 }""");

        Assert.Empty(lockFile.Packages);
    }
}
