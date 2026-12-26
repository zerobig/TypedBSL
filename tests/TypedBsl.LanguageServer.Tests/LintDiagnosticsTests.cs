using Newtonsoft.Json.Linq;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Query;
using Xunit;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Линтер в LSP (P4-14, хвост): <c>typedbsl.lint</c> — правила 1–35 отдельным
/// заходом. Основной <see cref="TypeInfoProvider"/> линтер не считает (диагностики
/// синтаксиса и типов не ждут линтер), а <c>AnalysisCache.GetLintDiagnostics</c>
/// считает его вторым прогоном в фоне и кэширует по (uri, version).
/// </summary>
public class LintDiagnosticsTests
{
    /// <summary>Код с двумя lint-срабатываниями: self-assign в неэкспортной
    /// функции и отсутствие bsldoc у экспортной (правило 33).</summary>
    private const string SourceWithLintIssues = """
        Функция Тест(X: Число): Число
            X = X;
            Возврат X;
        КонецФункции

        Функция Экспортная(): Число Экспорт
            Возврат 1;
        КонецФункции
        """;

    [Fact]
    public void TypeInfoProvider_Without_Lint_Skips_Lint_Rules()
    {
        var h = new LspTestHarness();
        var doc = h.Open(SourceWithLintIssues);

        var provider = new TypeInfoProvider(doc.Ast!, strict: true);

        Assert.DoesNotContain(provider.Diagnostics, d => LintRuleCodes.IsKnown(d.Code));
    }

    [Fact]
    public void TypeInfoProvider_With_Lint_Reports_Lint_Rules_And_Bsldoc()
    {
        var h = new LspTestHarness();
        var doc = h.Open(SourceWithLintIssues);

        var provider = new TypeInfoProvider(
            doc.Ast!, strict: true, lint: true, sourceText: doc.Source);

        Assert.Contains(provider.Diagnostics, d => d.Code == LintRuleCodes.SelfAssign);
        Assert.Contains(provider.Diagnostics, d => d.Code == LintRuleCodes.MissingBsldoc);
    }

    /// <summary>Правило 33 (bsldoc) работает только по исходнику: без текста
    /// модуля диагностик по нему нет, остальные lint-правила считаются.</summary>
    [Fact]
    public void TypeInfoProvider_Lint_Without_SourceText_Skips_Bsldoc_Rule()
    {
        var h = new LspTestHarness();
        var doc = h.Open(SourceWithLintIssues);

        var provider = new TypeInfoProvider(doc.Ast!, strict: true, lint: true);

        Assert.Contains(provider.Diagnostics, d => d.Code == LintRuleCodes.SelfAssign);
        Assert.DoesNotContain(
            provider.Diagnostics,
            d => d.Code == LintRuleCodes.MissingBsldoc || d.Code == LintRuleCodes.InvalidBsldoc);
    }

    [Fact]
    public void AnalysisCache_Lint_Diagnostics_Are_Cached_Per_Version()
    {
        var h = new LspTestHarness();
        var doc = h.Open(SourceWithLintIssues, version: 1);

        var first = h.Cache.GetLintDiagnostics(h.Uri, doc, null);
        var second = h.Cache.GetLintDiagnostics(h.Uri, doc, null);

        Assert.Same(first, second);
        Assert.Contains(first, d => d.Code == LintRuleCodes.SelfAssign);
        Assert.Contains(first, d => d.Code == LintRuleCodes.MissingBsldoc);

        // Новая версия документа — lint-прогон пересчитывается.
        var next = h.Open(SourceWithLintIssues, version: 2);
        var third = h.Cache.GetLintDiagnostics(h.Uri, next, null);
        Assert.NotSame(first, third);
    }

    /// <summary>Lint-результат — только lint-правила: ошибки типов и прочие
    /// семантические диагностики приходят основным прогоном, не дублируются.</summary>
    [Fact]
    public void AnalysisCache_Lint_Diagnostics_Contain_Only_Lint_Codes()
    {
        var h = new LspTestHarness();
        var doc = h.Open("""
            Функция Ф(): Число
                Возврат "строка";
            КонецФункции
            """);

        var provider = h.Cache.GetOrCreate(h.Uri, doc, null);
        Assert.Contains(provider!.Diagnostics, d => !LintRuleCodes.IsKnown(d.Code));

        var lint = h.Cache.GetLintDiagnostics(h.Uri, doc, null);
        Assert.All(lint, d => Assert.True(LintRuleCodes.IsKnown(d.Code)));
    }

    [Fact]
    public void AnalysisCache_InvalidateLintAll_Keeps_Main_Provider()
    {
        var h = new LspTestHarness();
        var doc = h.Open(SourceWithLintIssues);
        var provider = h.Cache.GetOrCreate(h.Uri, doc, null);
        var lint1 = h.Cache.GetLintDiagnostics(h.Uri, doc, null);

        h.Cache.InvalidateLintAll();

        Assert.Same(provider, h.Cache.GetOrCreate(h.Uri, doc, null));
        var lint2 = h.Cache.GetLintDiagnostics(h.Uri, doc, null);
        Assert.NotSame(lint1, lint2);
    }

    [Fact]
    public void Settings_Lint_Defaults_To_True_And_Is_Read_From_Options()
    {
        // `typedbsl.lint` по умолчанию включён: в редакторе линтер работает
        // как ESLint (считается в фоне, основные диагностики не задерживает).
        var settings = new TypedBslSettings();
        Assert.True(settings.Lint);

        settings.Apply(JToken.Parse("""{"lint":false}"""));
        Assert.False(settings.Lint);

        settings.Apply((object)JToken.Parse("""{"typedbsl":{"lint":true}}"""));
        Assert.True(settings.Lint);

        // Не булево значение — настройка не меняется.
        settings.Apply(JToken.Parse("""{"typedbsl":{"lint":"нет"}}"""));
        Assert.True(settings.Lint);
    }

    [Fact]
    public void Settings_Lint_Raises_Changed_Only_On_Change()
    {
        var settings = new TypedBslSettings();
        var changes = 0;
        settings.LintChanged += () => changes++;

        settings.Lint = true;    // уже true — события нет
        settings.Lint = false;   // изменение
        settings.Lint = false;   // без изменения
        settings.Apply(JToken.Parse("""{"lint":true}"""));   // изменение

        Assert.Equal(2, changes);
    }

    [Fact]
    public async Task Settings_Lint_Follows_DidChangeConfiguration_Notification()
    {
        var h = new LspTestHarness();
        var settingsHandler = new SettingsHandler(h.Settings, h.Loader);

        await settingsHandler.Handle(new DidChangeConfigurationParams
        {
            Settings = JToken.Parse("""{"typedbsl":{"lint":false}}"""),
        }, CancellationToken.None);

        Assert.False(h.Settings.Lint);
    }

    /// <summary>
    /// Управляющие комментарии действуют и в LSP:
    /// <c>// typedbsl-lint-disable-line</c> гасит lint-правило в
    /// <see cref="AnalysisCache.GetLintDiagnostics"/>. <see cref="TypeInfoProvider"/>
    /// отдаёт диагностики «сырыми» (без <c>LintSuppressions</c>), поэтому фильтр
    /// применяется в кэше — иначе подавление работало бы только в CLI.
    /// </summary>
    [Fact]
    public void AnalysisCache_Lint_Diagnostics_Honor_Suppression_Comments()
    {
        var h = new LspTestHarness();
        var doc = h.Open("""
            Функция Тест(X: Число): Число
                X = X;   // typedbsl-lint-disable-line self-assign
                Возврат X;
            КонецФункции
            """);

        var lint = h.Cache.GetLintDiagnostics(h.Uri, doc, null);

        Assert.DoesNotContain(lint, d => d.Code == LintRuleCodes.SelfAssign);
    }

    /// <summary>Правило 35 (<c>explicit-any</c>) считается в lint-прогоне LSP:
    /// аннотация <c>Любое</c> даёт предупреждение, конкретный тип — нет.</summary>
    [Fact]
    public void AnalysisCache_Lint_Reports_Explicit_Any()
    {
        var h = new LspTestHarness();
        var any = h.Open("""
            Функция Тест(З: Любое): Число
                Возврат 1;
            КонецФункции
            """);

        var lint = h.Cache.GetLintDiagnostics(h.Uri, any, null);
        Assert.Contains(lint, d =>
            d.Code == LintRuleCodes.ExplicitAny &&
            d.Message.Contains("'Любое'"));

        var concrete = h.Open("""
            Функция Тест(З: Число): Число
                Возврат 1;
            КонецФункции
            """);

        var lintConcrete = h.Cache.GetLintDiagnostics(h.Uri, concrete, null);
        Assert.DoesNotContain(lintConcrete, d => d.Code == LintRuleCodes.ExplicitAny);
    }

    /// <summary>
    /// Внешняя декларация (<c>.d.tbsl</c>, <c>external: true</c>) в редакторе —
    /// как в CLI: тел у методов нет, поэтому правила про тела
    /// (<c>missing-return</c>/<c>missing-return-value</c>) не считаются, а
    /// bsldoc экспортного метода — считается.
    /// </summary>
    [Fact]
    public void AnalysisCache_Lint_On_External_Declaration_Skips_Body_Rules()
    {
        var dir = Path.Combine(Path.GetTempPath(), "ls_lint_ext_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(dir, "extern"));
        try
        {
            const string decl = """
                Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
                КонецФункции
                """;
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 1, "modules": [
                { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true }
            ] }
            """);
            var path = Path.Combine(dir, "extern", "_JSON.d.tbsl");
            File.WriteAllText(path, decl);
            var uri = new Uri(path);

            var h = new LspTestHarness(uri: uri);
            var doc = h.Open(decl, moduleName: "_JSON");
            var project = h.Loader.GetProject(uri);

            var lint = h.Cache.GetLintDiagnostics(uri, doc, project);

            Assert.DoesNotContain(lint, d =>
                d.Code == LintRuleCodes.MissingReturn ||
                d.Code == LintRuleCodes.MissingReturnValue);
            Assert.Contains(lint, d => d.Code == LintRuleCodes.MissingBsldoc);
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }
}
