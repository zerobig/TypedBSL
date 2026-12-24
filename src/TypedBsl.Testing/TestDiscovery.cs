using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.Testing;

/// <summary>
/// Кейс, найденный в исходнике набора статически (без запуска): <c>Тесты.Набор</c>
/// задаёт имя набора, <c>Тесты.Кейс</c> — имя кейса и позицию для «Go to test».
/// </summary>
/// <param name="Suite">Имя набора: аргумент <c>Тесты.Набор("...")</c>, а без него — имя модуля.</param>
/// <param name="Case">Имя кейса: первый аргумент <c>Тесты.Кейс("...", …)</c>.</param>
/// <param name="Module">Имя модуля-набора (<c>Тесты&lt;...&gt;</c>).</param>
/// <param name="FilePath">Абсолютный путь к <c>.tbsl</c> модуля.</param>
/// <param name="Span">Позиция вызова <c>Тесты.Кейс(...)</c> в исходнике.</param>
public sealed record DiscoveredTestCase(
    string Suite, string Case, string Module, string FilePath, SourceSpan Span);

/// <summary>
/// Набор кейсов — один <c>Тесты.Набор("...")</c> в модуле-наборе (или весь модуль,
/// если <c>Набор</c> не вызывался). <see cref="Span"/> — позиция вызова
/// <c>Набор</c> (для «Go to test» из заголовка набора).
/// </summary>
public sealed record DiscoveredTestSuite(
    string Suite, string Module, string FilePath, SourceSpan Span, IReadOnlyList<DiscoveredTestCase> Cases);

/// <summary>
/// Статический поиск тестов: наборы — это модули <c>Тесты&lt;...&gt;</c> (как в
/// лаунчере <c>tools/onescript/smoke.os</c>), кейсы — вызовы
/// <c>Тесты.Кейс("Имя", …)</c> с группировкой по <c>Тесты.Набор("Имя")</c>.
/// Нужен Test Explorer'у, чтобы показать дерево тестов до прогона.
/// Динамические кейсы (имя из выражения, регистрация в цикле) не находятся.
/// </summary>
public static class TestDiscovery
{
    /// <summary>Префикс имени модуля-набора (совпадает с маской лаунчера <c>Тесты*.os</c>).</summary>
    public const string SuiteModulePrefix = "Тесты";

    /// <summary>Имя раннера фреймворка: тоже <c>Тесты*</c>, но не набор.</summary>
    public const string RunnerModuleName = "Тесты";

    /// <summary>Имя модуля-набора: <c>Тесты&lt;...&gt;</c>, но не сам раннер.</summary>
    public static bool IsSuiteModule(string? moduleName)
        => !string.IsNullOrEmpty(moduleName)
           && moduleName.StartsWith(SuiteModulePrefix, StringComparison.OrdinalIgnoreCase)
           && !string.Equals(moduleName, RunnerModuleName, StringComparison.OrdinalIgnoreCase);

    /// <summary>Наборы всех модулей-наборов контекста в порядке исходника.</summary>
    public static IReadOnlyList<DiscoveredTestSuite> FindSuites(ProjectContext context)
    {
        var suites = new List<DiscoveredTestSuite>();
        foreach (var module in context.Modules)
        {
            if (!IsSuiteModule(module.Name)) continue;
            CollectSuites(module, suites);
        }
        return suites;
    }

    /// <summary>Наборы одного модуля (по AST, без прогона).</summary>
    public static IReadOnlyList<DiscoveredTestSuite> FindSuites(ModuleInfo module)
    {
        var suites = new List<DiscoveredTestSuite>();
        if (IsSuiteModule(module.Name)) CollectSuites(module, suites);
        return suites;
    }

    /// <summary>Все кейсы контекста в порядке исходника (плоский список).</summary>
    public static IReadOnlyList<DiscoveredTestCase> FindCases(ProjectContext context)
        => FindSuites(context).SelectMany(s => s.Cases).ToList();

    private readonly record struct Marker(SourceSpan Span, bool IsSuite, string Name);

    private sealed class SuiteBuilder
    {
        public SourceSpan Span { get; init; }
        public List<DiscoveredTestCase> Cases { get; } = new();
    }

    private static void CollectSuites(ModuleInfo module, List<DiscoveredTestSuite> suites)
    {
        var markers = new List<Marker>();
        CollectMarkers(module.Ast, markers);
        if (markers.Count == 0) return;

        // Порядок исходника: регистрация в модуле — последовательность вызовов
        // (Набор задаёт заголовок для следующих за ним Кейс).
        markers.Sort((a, b) => a.Span.Line != b.Span.Line
            ? a.Span.Line.CompareTo(b.Span.Line)
            : a.Span.Column.CompareTo(b.Span.Column));

        var order = new List<string>();
        var byName = new Dictionary<string, SuiteBuilder>(StringComparer.Ordinal);
        var suiteName = module.Name;
        var builder = GetOrAdd(order, byName, suiteName, module.Ast.Span);
        foreach (var marker in markers)
        {
            if (marker.IsSuite)
            {
                suiteName = marker.Name;
                builder = GetOrAdd(order, byName, suiteName, marker.Span);
                continue;
            }
            builder.Cases.Add(new DiscoveredTestCase(
                suiteName, marker.Name, module.Name, module.FilePath, marker.Span));
        }

        foreach (var name in order)
        {
            var entry = byName[name];
            if (entry.Cases.Count == 0) continue;
            suites.Add(new DiscoveredTestSuite(name, module.Name, module.FilePath, entry.Span, entry.Cases));
        }
    }

    private static SuiteBuilder GetOrAdd(
        List<string> order, Dictionary<string, SuiteBuilder> byName, string name, SourceSpan span)
    {
        if (byName.TryGetValue(name, out var existing)) return existing;
        var builder = new SuiteBuilder { Span = span };
        byName[name] = builder;
        order.Add(name);
        return builder;
    }

    private static void CollectMarkers(AstNode node, List<Marker> markers)
    {
        if (node is CallExprAst call
            && call.Target is MemberAccessExprAst
            {
                Target: IdentifierExprAst { Name: var receiver },
                Member: var member,
            }
            && string.Equals(receiver, "Тесты", StringComparison.OrdinalIgnoreCase)
            && FirstStringArgument(call) is { } name)
        {
            if (string.Equals(member, "Набор", StringComparison.OrdinalIgnoreCase))
            {
                markers.Add(new Marker(call.Span, IsSuite: true, name));
                return;
            }
            if (string.Equals(member, "Кейс", StringComparison.OrdinalIgnoreCase))
            {
                markers.Add(new Marker(call.Span, IsSuite: false, name));
                return;
            }
        }

        foreach (var child in AstQuery.ChildrenOf(node))
            CollectMarkers(child, markers);
    }

    /// <summary>
    /// Первый аргумент, если это строковый литерал. В AST строковый литерал
    /// хранится с кавычками и удвоенными кавычками внутри (<c>"Имя ""в кавычках"""</c>).
    /// </summary>
    private static string? FirstStringArgument(CallExprAst call)
    {
        if (call.Arguments.Count == 0
            || call.Arguments[0] is not LiteralExprAst { Kind: LiteralKind.String, Value: string raw })
            return null;

        var text = raw;
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
            text = text[1..^1].Replace("\"\"", "\"");
        return text;
    }
}
