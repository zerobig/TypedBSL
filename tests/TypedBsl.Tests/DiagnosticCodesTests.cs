using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using TypedBsl.Cli;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// P4-30: <see cref="Diagnostic.Code"/> — публичный контракт (LSP
/// <c>code</c>/<c>codeDescription.href</c>, вывод CLI, правила CI, управляющие
/// комментарии). Сторожатся три вещи: (1) реестр <see cref="DiagnosticCodes"/> /
/// <see cref="LintRuleCodes"/> сам по себе консистентен (kebab-case, без дублей,
/// <c>All</c> = объявленные константы), (2) каждый код описан в
/// <c>docs/diagnostics.md</c> (строка + якорь для ссылки), (3) ни компилятор, ни
/// конвейер не создают диагностику без кода.
/// </summary>
public class DiagnosticCodesTests
{
    private static readonly Regex KebabCase =
        new(@"^[a-z][a-z0-9]*(-[a-z0-9]+)*$", RegexOptions.Compiled);

    // ───────────── реестр ─────────────

    [Fact]
    public void Codes_Are_Unique_Across_Both_Registries()
    {
        var all = DiagnosticCodes.All.Concat(LintRuleCodes.All).ToList();
        var duplicates = all.GroupBy(c => c).Where(g => g.Count() > 1).Select(g => g.Key).ToList();
        Assert.True(duplicates.Count == 0,
            "Дубли в реестре кодов: " + string.Join(", ", duplicates));
    }

    [Fact]
    public void Codes_Are_Kebab_Case()
    {
        var bad = DiagnosticCodes.All.Concat(LintRuleCodes.All)
            .Where(c => !KebabCase.IsMatch(c)).ToList();
        Assert.True(bad.Count == 0, "Код не в kebab-case: " + string.Join(", ", bad));
    }

    [Fact]
    public void All_Lists_Exactly_The_Declared_Constants()
    {
        // DocumentationUrl — не код, а корень раздела документации.
        AssertConstantsListed(typeof(DiagnosticCodes), DiagnosticCodes.All,
            nameof(DiagnosticCodes.DocumentationUrl));
        AssertConstantsListed(typeof(LintRuleCodes), LintRuleCodes.All);
    }

    [Fact]
    public void IsKnown_Knows_Every_Registered_Code()
    {
        Assert.All(DiagnosticCodes.All, c => Assert.True(DiagnosticCodes.IsKnown(c), c));
        Assert.All(LintRuleCodes.All, c => Assert.True(DiagnosticCodes.IsKnown(c), c));
        Assert.False(DiagnosticCodes.IsKnown("no-such-code"));
        Assert.False(DiagnosticCodes.IsKnown(null));
    }

    [Fact]
    public void DocumentationUrlFor_Points_To_The_Code_Anchor()
    {
        Assert.EndsWith("/docs/diagnostics.md", DiagnosticCodes.DocumentationUrl);
        foreach (var code in DiagnosticCodes.All)
            Assert.Equal($"{DiagnosticCodes.DocumentationUrl}#{code}",
                DiagnosticCodes.DocumentationUrlFor(code));
    }

    // ───────────── документация ─────────────

    [Fact]
    public void Every_Code_Is_Described_In_Docs()
    {
        var page = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "diagnostics.md"));
        var lintPage = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "lint-rules.md"));

        var missing = new List<string>();
        foreach (var code in DiagnosticCodes.All)
            if (!page.Contains($"<a id=\"{code}\"></a>", StringComparison.Ordinal))
                missing.Add($"{code} (нет <a id=\"{code}\"> в docs/diagnostics.md)");
        foreach (var code in LintRuleCodes.All)
        {
            if (!page.Contains($"`{code}`", StringComparison.Ordinal))
                missing.Add($"{code} (нет в docs/diagnostics.md)");
            if (!lintPage.Contains($"`{code}`", StringComparison.Ordinal))
                missing.Add($"{code} (нет в docs/lint-rules.md)");
        }

        Assert.True(missing.Count == 0,
            "Коды без описания в документации:\n" + string.Join("\n", missing));
    }

    [Fact]
    public void Docs_Have_No_Anchors_For_Unknown_Codes()
    {
        var page = File.ReadAllText(Path.Combine(RepoRoot(), "docs", "diagnostics.md"));
        var anchors = Regex.Matches(page, "<a id=\"([^\"]+)\"></a>")
            .Select(m => m.Groups[1].Value).ToList();

        Assert.Equal(DiagnosticCodes.All.Count, anchors.Count);
        Assert.All(anchors, a => Assert.Contains(a, DiagnosticCodes.All));
    }

    // ───────────── «нет диагностики без кода» ─────────────

    /// <summary>
    /// Конструктор <see cref="Diagnostic"/> разрешает <c>Code = null</c> (для
    /// сторонних вызывающих и тестов), а вся семантика идёт через
    /// <c>Error</c>/<c>Warn</c>/<c>TypeErrorOrWarn</c>, где код — обязательный
    /// параметр. Сторож — по исходникам: <c>new Diagnostic(</c> без ссылки на
    /// реестр (или на переменную <c>code</c>) в том же операторе.
    /// </summary>
    [Fact]
    public void Compiler_Never_Constructs_Diagnostic_Without_Code()
    {
        var root = RepoRoot();
        var codeArgument = new Regex(@"DiagnosticCodes\.|LintRuleCodes\.|\bcode\b|\.Code\b", RegexOptions.Compiled);
        var offenders = new List<string>();

        foreach (var file in Directory.EnumerateFiles(
                     Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories))
        {
            if (IsBuildOutput(file)) continue;
            // Playground строит свой UI-Diagnostic, а не тип компилятора.
            if (file.Contains($"src{Path.DirectorySeparatorChar}TypedBsl.Playground",
                    StringComparison.OrdinalIgnoreCase))
                continue;

            var lines = File.ReadAllLines(file);
            for (var i = 0; i < lines.Length; i++)
            {
                if (!lines[i].Contains("new Diagnostic(", StringComparison.Ordinal)) continue;

                var statement = new StringBuilder();
                for (var j = i; j < lines.Length && j < i + 20; j++)
                {
                    statement.AppendLine(lines[j]);
                    if (lines[j].Contains(");", StringComparison.Ordinal)) break;
                }

                if (codeArgument.IsMatch(statement.ToString())) continue;
                offenders.Add($"{Path.GetRelativePath(root, file)}:{i + 1}: {lines[i].Trim()}");
            }
        }

        Assert.True(offenders.Count == 0,
            "Диагностика компилятора без кода (нужен DiagnosticCodes.* или LintRuleCodes.*):\n"
            + string.Join("\n", offenders));
    }

    /// <summary>
    /// Модули с заведомыми ошибками: сквозной прогон (strict и lint) — каждая
    /// диагностика несёт непустой код из реестра. Набор покрывает основные
    /// эмиттеры: типы, имена, Record'ы, контекст, линтер, управляющие комментарии.
    /// </summary>
    private static readonly string[] BrokenSources =
    {
        "Перем Х: НетТакогоТипа;",
        "Х = НеОбъявленнаяПеременная;",
        "Х = НетТакойФункции();",
        "Функция Ф(Х: Число): Число Х = \"а\"; Возврат Х; КонецФункции",
        "Функция Ф(Х: Число): Число Возврат \"а\"; КонецФункции",
        "Функция Ф(): Число Возврат; КонецФункции",
        "Процедура П() Возврат 5; КонецПроцедуры",
        "Функция Ф(А: Число, А: Число): Число Возврат А; КонецФункции",
        "Функция Ф(Х: Число = \"а\"): Число Возврат Х; КонецФункции",
        "Рекорд Т(Номер: Строка, Номер: Число) КонецРекорда",
        "Рекорд Т(Номер) КонецРекорда",
        "Рекорд Т(Номер: Строка) КонецРекорда Ф = 1;",
        "Перем ЭтотОбъект;",
        "С = {А: 1, А: 2};",
        "Псевдоним А = Б; Псевдоним Б = А;",
        "Всего: Число = \"а\" - 1;",
        "Для Каждого Элемент Из 5 Цикл КонецЦикла;",
        "Х = 5; Х = Х;",
        "Если Истина Тогда КонецЕсли;",
        "Попытка Исключение КонецПопытки;",
        "Перем М: Любое;",
        "Процедура П() Ждать Ф(); КонецПроцедуры",
        "// typedbsl-lint-disable-next-line no-such-rule\nХ = 1;",
        "// typedbsl-disable-everything\nХ = 1;",
        "/** Описание */\n\nХ = 1;",
    };

    [Fact]
    public void Pipeline_Diagnostics_Always_Carry_A_Known_Code()
    {
        var offenders = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);

        foreach (var source in BrokenSources)
        {
            var parse = new BslParserService().Parse(source);
            Assert.True(parse.Success,
                $"Корпус должен разбираться: «{source}» → {string.Join("; ", parse.Errors)}");

            foreach (var withLint in new[] { false, true })
            {
                var module = new AstBuilder().Build(parse.Tree);
                var pipeline = withLint
                    ? CompilationPipeline.CreateWithLint()
                    : CompilationPipeline.CreateDefault();
                var diagnostics = pipeline
                    .Run(module, isStrict: true, sourceText: source).Diagnostics;

                foreach (var d in diagnostics)
                {
                    if (d.Code is null)
                        offenders.Add($"без кода: {d.Message} (источник: {source})");
                    else if (!DiagnosticCodes.IsKnown(d.Code))
                        offenders.Add($"неизвестный код '{d.Code}': {d.Message}");
                    else
                        seen.Add(d.Code);
                }
            }
        }

        Assert.True(offenders.Count == 0, string.Join("\n", offenders));
        // Корпус должен реально задевать несколько разных кодов, иначе тест
        // «зелёный» ни о чём.
        Assert.True(seen.Count >= 10,
            $"Корпус задел всего {seen.Count} кодов: {string.Join(", ", seen)}");
    }

    // ───────────── CLI ─────────────

    [Fact]
    public void Cli_Prints_The_Code_In_Square_Brackets()
    {
        var d = new Diagnostic(
            new SourceSpan(5, 10, 5, 12), "Нельзя присвоить 'Строка' в 'Число'.",
            DiagnosticSeverity.Error, DiagnosticCodes.TypeMismatch);

        Assert.Equal("Ошибка [type-mismatch] (5:10): Нельзя присвоить 'Строка' в 'Число'.",
            CliFormat.DiagnosticLine(d));

        var project = d with { File = "src/Модуль.tbsl" };
        Assert.Equal(
            "Ошибка [type-mismatch] (src/Модуль.tbsl:5:10): Нельзя присвоить 'Строка' в 'Число'.",
            CliFormat.DiagnosticLine(project));
    }

    [Fact]
    public void Cli_Keeps_Old_Format_When_Code_Is_Absent()
    {
        var d = new Diagnostic(new SourceSpan(1, 1, 1, 2), "Текст");

        Assert.Equal("Ошибка (1:1): Текст", CliFormat.DiagnosticLine(d));
    }

    // ───────────── инфраструктура ─────────────

    private static void AssertConstantsListed(
        Type registry, IReadOnlyList<string> declaredInAll, params string[] notCodes)
    {
        var declared = registry
            .GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy)
            .Where(f => f is { IsLiteral: true } && f.FieldType == typeof(string))
            .Select(f => f.Name)
            .Where(n => !notCodes.Contains(n))
            .Select(n => (string)registry.GetField(n)!.GetRawConstantValue()!)
            .ToList();

        var missing = declared.Except(declaredInAll).ToList();
        var extra = declaredInAll.Except(declared).ToList();

        Assert.True(missing.Count == 0,
            $"{registry.Name}: константы не попали в All: {string.Join(", ", missing)}");
        Assert.True(extra.Count == 0,
            $"{registry.Name}: в All есть строки без константы: {string.Join(", ", extra)}");
        Assert.Equal(declared.Count, declaredInAll.Count);
    }

    private static bool IsBuildOutput(string path)
        => path.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
           || path.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase);

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "examples", "tests", "typedbsl.json")))
                return dir.FullName;
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            $"Корень репозитория не найден (искали examples/tests/typedbsl.json) от '{AppContext.BaseDirectory}'.");
    }
}
