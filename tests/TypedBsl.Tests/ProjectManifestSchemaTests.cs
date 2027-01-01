using System.Reflection;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using TypedBsl.Compiler.Compilation;
using Xunit;

/// <summary>
/// Контракт JSON-схемы манифеста (<c>vscode-extension/schemas/typedbsl.schema.json</c>,
/// подключена в расширении через <c>contributes.jsonValidation</c>) с моделью
/// <see cref="ProjectManifest"/>. Схема — то, что пользователь видит в редакторе,
/// поэтому новое поле манифеста без строки в схеме (и наоборот), лишнее значение
/// <c>kind</c> или поднятая версия формата должны ломать тест, а не всплывать
/// красным крестиком в VS Code.
/// </summary>
public class ProjectManifestSchemaTests
{
    /// <summary>Поля, которые есть только в схеме: подсказка редактору, не манифест.</summary>
    private static readonly string[] SchemaOnlyRootFields = ["$schema"];

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "vscode-extension", "schemas", "typedbsl.schema.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            "Корень репозитория не найден (искали vscode-extension/schemas/typedbsl.schema.json) " +
            $"от '{AppContext.BaseDirectory}'.");
    }

    private static string ExtensionDir() => Path.Combine(RepoRoot(), "vscode-extension");

    private static JsonObject Schema()
        => JsonNode.Parse(File.ReadAllText(
            Path.Combine(ExtensionDir(), "schemas", "typedbsl.schema.json")))!.AsObject();

    private static JsonObject ModuleSchema()
        => Schema()["definitions"]!.AsObject()["module"]!.AsObject();

    private static SortedSet<string> PropertyNames(JsonObject schemaObject)
        => new(schemaObject["properties"]!.AsObject().Select(p => p.Key), StringComparer.Ordinal);

    /// <summary>Имена полей модели, как они пишутся в JSON (<c>[JsonPropertyName]</c>).</summary>
    private static SortedSet<string> ModelJsonNames(Type type)
    {
        var names = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var property in type.GetProperties(BindingFlags.Public | BindingFlags.Instance))
        {
            var attribute = property.GetCustomAttribute<JsonPropertyNameAttribute>();
            Assert.NotNull(attribute);
            names.Add(attribute!.Name);
        }
        return names;
    }

    private static string[] Strings(JsonNode? array)
        => array!.AsArray().Select(n => n!.GetValue<string>()).ToArray();

    // ───────────── Соответствие модели ─────────────

    [Fact]
    public void Schema_Root_Fields_Match_ProjectManifest()
    {
        var declared = PropertyNames(Schema());
        declared.ExceptWith(SchemaOnlyRootFields);

        Assert.Equal(ModelJsonNames(typeof(ProjectManifest)), declared);
    }

    [Fact]
    public void Schema_Module_Fields_Match_ModuleEntry()
    {
        Assert.Equal(ModelJsonNames(typeof(ModuleEntry)), PropertyNames(ModuleSchema()));
    }

    [Fact]
    public void Schema_Rejects_Unknown_Fields_And_Requires_Modules()
    {
        var schema = Schema();
        var module = ModuleSchema();

        // Опечатка в имени поля — ошибка редактора, а не молчаливый пропуск.
        Assert.False(schema["additionalProperties"]!.GetValue<bool>());
        Assert.False(module["additionalProperties"]!.GetValue<bool>());

        Assert.Contains("modules", Strings(schema["required"]));
        Assert.Contains("file", Strings(module["required"]));
    }

    [Fact]
    public void Schema_Provides_Fields_Match_ProvidesSpec()
    {
        var provides = Schema()["properties"]!.AsObject()["provides"]!.AsObject();

        Assert.Equal(ModelJsonNames(typeof(ProvidesSpec)), PropertyNames(provides));
        // Опечатка в имени поля вклада — ошибка редактора.
        Assert.False(provides["additionalProperties"]!.GetValue<bool>());
    }

    [Fact]
    public void Schema_Version_Bounds_Match_CurrentVersion()
    {
        var version = Schema()["properties"]!.AsObject()["version"]!.AsObject();

        Assert.Equal(1, version["minimum"]!.GetValue<int>());
        Assert.Equal(ProjectManifest.CurrentVersion, version["maximum"]!.GetValue<int>());
    }

    [Fact]
    public void Schema_Kind_Enum_Matches_ModuleKindExtensions()
    {
        var kind = ModuleSchema()["properties"]!.AsObject()["kind"]!.AsObject();
        var expected = ModuleKindExtensions.ValidKindNames.Split('|');

        Assert.Equal(expected, Strings(kind["enum"]));
        // Описание на каждое значение enum (подсказка в Completion).
        Assert.Equal(expected.Length, kind["enumDescriptions"]!.AsArray().Count);
    }

    [Fact]
    public void Schema_Tests_Is_Array_Of_NonEmpty_Strings()
    {
        var tests = Schema()["properties"]!.AsObject()["tests"]!.AsObject();

        Assert.Equal("array", tests["type"]!.GetValue<string>());
        var items = tests["items"]!.AsObject();
        Assert.Equal("string", items["type"]!.GetValue<string>());
        Assert.Equal(1, items["minLength"]!.GetValue<int>());
        Assert.False(string.IsNullOrWhiteSpace(items["markdownDescription"]?.GetValue<string>()));
    }

    [Fact]
    public void Schema_Documents_Every_Field()
    {
        foreach (var properties in new[]
                 {
                     Schema()["properties"]!.AsObject(),
                     ModuleSchema()["properties"]!.AsObject(),
                 })
        {
            foreach (var (name, node) in properties)
            {
                var description = node?["markdownDescription"]?.GetValue<string>()
                    ?? node?["description"]?.GetValue<string>();
                Assert.False(
                    string.IsNullOrWhiteSpace(description),
                    $"Поле '{name}' без описания в схеме.");
            }
        }
    }

    // ───────────── Подключение в расширении ─────────────

    [Fact]
    public void Extension_Registers_Schema_For_TypedbslJson()
    {
        var package = JsonNode.Parse(
            File.ReadAllText(Path.Combine(ExtensionDir(), "package.json")))!.AsObject();
        var validations = package["contributes"]!.AsObject()["jsonValidation"]!.AsArray();

        // Глоб, а не просто имя файла: проектов в окне может быть несколько,
        // манифесты лежат во вложенных каталогах папок окна.
        var matches = validations
            .Where(v => v!.AsObject()["fileMatch"]?.GetValue<string>() == "**/typedbsl.json")
            .ToList();
        var entry = Assert.Single(matches)!.AsObject();
        Assert.Equal("./schemas/typedbsl.schema.json", entry["url"]!.GetValue<string>());

        // Схема действительно лежит в расширении и не выкинута из .vsix.
        Assert.True(File.Exists(Path.Combine(ExtensionDir(), "schemas", "typedbsl.schema.json")));
        var ignore = File.ReadAllText(Path.Combine(ExtensionDir(), ".vscodeignore"));
        Assert.DoesNotContain("schemas", ignore);
    }

    // ───────────── Пример из документации ─────────────

    [Fact]
    public void Example_Manifest_Fits_Schema()
    {
        var rootProps = PropertyNames(Schema());
        var moduleSchema = ModuleSchema();
        var moduleProps = PropertyNames(moduleSchema);
        var kinds = Strings(moduleSchema["properties"]!.AsObject()["kind"]!.AsObject()["enum"]);

        var example = JsonNode.Parse(
            File.ReadAllText(Path.Combine(RepoRoot(), "examples", "src", "typedbsl.json")))!.AsObject();

        foreach (var (name, value) in example)
        {
            Assert.Contains(name, rootProps);
            if (name == "version")
                Assert.InRange(value!.GetValue<int>(), 1, ProjectManifest.CurrentVersion);
        }

        var modules = example["modules"]!.AsArray();
        Assert.NotEmpty(modules);
        foreach (var node in modules)
        {
            var entry = node!.AsObject();
            Assert.True(entry.ContainsKey("file"), "Запись примера без 'file'.");
            foreach (var (name, value) in entry)
            {
                Assert.Contains(name, moduleProps);
                if (name == "kind")
                    Assert.Contains(value!.GetValue<string>(), kinds);
            }
        }
    }
}
