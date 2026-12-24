using System.Text;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;

namespace TypedBsl.Testing;

/// <summary>Модуль тестового фреймворка: имя модуля и его исходник на TypedBSL.</summary>
/// <param name="Name">Имя модуля в 1С/OneScript (<c>Утверждения</c>, <c>Тесты</c>).</param>
/// <param name="SourceText">Исходный текст на TypedBSL (вшит в сборку CLI ресурсом).</param>
public sealed record TestingModule(string Name, string SourceText);

/// <summary>
/// Тестовый фреймворк TypedBsl.Testing: утверждения и раннер на самом TypedBSL
/// (<c>src/TypedBsl.Testing</c>). Исходники вшиваются в CLI ресурсами сборки и
/// компилируются <c>typedbsl test</c> тем же конвейером, что и проект, — поэтому
/// версия фреймворка всегда совпадает с версией кодогенерации, а функциональные
/// значения кейсов и раннера живут в одном диспетчере лямбд.
/// </summary>
public static class TestingFramework
{
    /// <summary>Модули фреймворка в порядке подключения: утверждения, затем раннер.</summary>
    private static readonly string[] ModuleNames = { "Утверждения", "Тесты" };

    /// <summary>Префикс имени ресурса сборки: <c>TypedBsl.Testing.&lt;Модуль&gt;.tbsl</c>.</summary>
    private const string ResourcePrefix = "TypedBsl.Testing.";

    /// <summary>Модули фреймворка (имя + исходник).</summary>
    public static IReadOnlyList<TestingModule> Modules { get; } = Load();

    /// <summary>Модули фреймворка для <see cref="ProjectPipeline.Run"/>: обычные модули проекта.</summary>
    public static IReadOnlyList<SourceModule> SourceModules()
        => Modules.Select(m => new SourceModule(m.Name, ModuleKind.ServerCommon, m.SourceText)).ToList();

    /// <summary>
    /// Имя занято модулем фреймворка? Конфликт имён — ошибка запуска: сгенерированный
    /// BSL зовёт модуль по имени, и два одноимённых модуля в <c>lib</c> затёрли бы друг друга.
    /// </summary>
    public static bool IsFrameworkModule(string? name)
        => !string.IsNullOrEmpty(name)
           && Modules.Any(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<TestingModule> Load()
    {
        var assembly = typeof(TestingFramework).Assembly;
        var modules = new List<TestingModule>(ModuleNames.Length);
        foreach (var name in ModuleNames)
        {
            var resource = ResourcePrefix + name + ".tbsl";
            using var stream = assembly.GetManifestResourceStream(resource)
                ?? throw new InvalidOperationException(
                    $"В сборке TypedBsl.Testing нет исходника тестового фреймворка '{resource}'. " +
                    "Проверьте EmbeddedResource в TypedBsl.Testing.csproj.");
            using var reader = new StreamReader(stream, Encoding.UTF8);
            modules.Add(new TestingModule(name, reader.ReadToEnd()));
        }
        return modules;
    }
}
