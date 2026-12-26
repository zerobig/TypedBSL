using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using TypedBsl.Compiler;
using Xunit;

/// <summary>
/// Сниппеты расширения VS Code (<c>vscode-extension/snippets/typedbsl.json</c>) —
/// это код TypedBSL, который пользователь вставляет в модуль. Тест разворачивает
/// плейсхолдеры и проверяет, что каждый шаблон разбирается парсером (как модуль,
/// в теле функции или как выражение): правка грамматики не оставит сниппеты с
/// неверным синтаксисом, а подключение в <c>package.json</c> не разъедется с
/// файлом.
/// </summary>
public class SnippetTests
{
    /// <summary>Контексты, в которых сниппет может оказаться после вставки.</summary>
    private static readonly string[] Wrappers =
    [
        "{0}",                                            // модуль целиком
        "Функция __f()\n{0}\nКонецФункции",               // тело функции/процедуры
        "Функция __f()\nХ = {0};\nКонецФункции",          // выражение
        "Рекорд __R()\n{0}\nКонецРекорда",                // тело Record'а (метод)
    ];

    private sealed record Snippet(string Name, string[] Prefixes, string Text);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "vscode-extension", "snippets", "typedbsl.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            "Корень репозитория не найден (искали vscode-extension/snippets/typedbsl.json) " +
            $"от '{AppContext.BaseDirectory}'.");
    }

    private static string ExtensionDir() => Path.Combine(RepoRoot(), "vscode-extension");

    private static string SnippetsPath() => Path.Combine(ExtensionDir(), "snippets", "typedbsl.json");

    private static IReadOnlyList<Snippet> Snippets()
    {
        var file = JsonNode.Parse(File.ReadAllText(SnippetsPath()))!.AsObject();
        var result = new List<Snippet>();
        foreach (var (name, node) in file)
        {
            var obj = node!.AsObject();
            var prefixes = obj["prefix"] switch
            {
                JsonArray array => array.Select(p => p!.GetValue<string>()).ToArray(),
                JsonValue value => [value.GetValue<string>()],
                _ => throw new InvalidOperationException($"Сниппет '{name}' без prefix."),
            };
            var body = obj["body"] switch
            {
                JsonArray array => string.Join("\n", array.Select(l => l!.GetValue<string>())),
                JsonValue value => value.GetValue<string>(),
                _ => throw new InvalidOperationException($"Сниппет '{name}' без body."),
            };
            Assert.False(
                string.IsNullOrWhiteSpace(obj["description"]?.GetValue<string>()),
                $"Сниппет '{name}' без description — в IntelliSense не будет подсказки.");
            result.Add(new Snippet(name, prefixes, Expand(body)));
        }
        Assert.NotEmpty(result);
        return result;
    }

    /// <summary>
    /// Плейсхолдеры VS Code → текст по умолчанию: <c>${1:Имя}</c> → <c>Имя</c>
    /// (табы-близнецы с одним номером дают один текст), <c>$0</c> → пусто.
    /// </summary>
    private static string Expand(string body)
        => Regex.Replace(body, @"\$\{\d+:([^}]*)\}", "$1").Replace("$0", "");

    [Fact]
    public void Every_Snippet_Parses_As_TypedBsl()
    {
        var parser = new BslParserService();
        foreach (var snippet in Snippets())
        {
            var parsed = Wrappers.Any(wrapper =>
                parser.Parse(wrapper.Replace("{0}", snippet.Text)).Success);
            Assert.True(
                parsed,
                $"Сниппет '{snippet.Name}' не разбирается ни как модуль, ни в теле функции, ни как выражение.");
        }
    }

    [Fact]
    public void Snippet_Prefixes_Are_Unique()
    {
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var snippet in Snippets())
        {
            foreach (var prefix in snippet.Prefixes)
            {
                Assert.False(
                    seen.TryGetValue(prefix, out var other),
                    $"Префикс '{prefix}' сниппета '{snippet.Name}' уже занят сниппетом '{other}'.");
                seen[prefix] = snippet.Name;
            }
        }
    }

    [Fact]
    public void Extension_Registers_Snippets_For_TypedBsl()
    {
        var package = JsonNode.Parse(
            File.ReadAllText(Path.Combine(ExtensionDir(), "package.json")))!.AsObject();
        var snippets = package["contributes"]!.AsObject()["snippets"]!.AsArray();

        var entry = Assert.Single(snippets, s =>
            s!.AsObject()["language"]?.GetValue<string>() == "typedbsl")!.AsObject();
        Assert.Equal("./snippets/typedbsl.json", entry["path"]!.GetValue<string>());

        // Файл лежит в расширении и не выкинут из .vsix.
        Assert.True(File.Exists(SnippetsPath()));
        var ignore = File.ReadAllText(Path.Combine(ExtensionDir(), ".vscodeignore"));
        Assert.DoesNotContain("snippets", ignore);
    }
}
