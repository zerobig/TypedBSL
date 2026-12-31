using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// P4-30: код диагностики доезжает до клиента полем <c>code</c> и ссылкой на
/// описание <c>codeDescription.href</c> (<c>docs/diagnostics.md#&lt;код&gt;</c>) —
/// по ним VS Code показывает код в списке проблем и делает его кликабельным.
/// </summary>
public class DiagnosticCodeTests
{
    private static readonly LspRange AnyRange =
        new(new Position(0, 0), new Position(0, 1));

    private static OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic ToLsp(
        Compiler.Semantics.Diagnostic d) => DiagnosticsHandler.ToProtocolDiagnostic(d, AnyRange);

    // ───────────── code + codeDescription ─────────────

    [Fact]
    public void Semantic_Diagnostics_Reach_Client_With_Code_And_Doc_Link()
    {
        var h = new LspTestHarness();
        var doc = h.Open("""
            Функция Тест(): Число
                Х: Число = "строка";
                Возврат Х;
            КонецФункции
            """);
        var provider = h.Cache.GetOrCreate(h.Uri, doc, null);
        var merged = DiagnosticsHandler.MergeDiagnostics(doc, provider);

        Assert.NotEmpty(merged);
        Assert.All(merged, d => Assert.Equal(DiagnosticCodes.TypeMismatch, d.Code));

        var lsp = ToLsp(merged[0]);
        Assert.Equal(new DiagnosticCode(DiagnosticCodes.TypeMismatch), lsp.Code);
        Assert.Equal("typedbsl", lsp.Source);
        Assert.NotNull(lsp.CodeDescription);
        Assert.Equal(
            new Uri($"{DiagnosticCodes.DocumentationUrl}#{DiagnosticCodes.TypeMismatch}"),
            lsp.CodeDescription!.Href);
    }

    [Fact]
    public void Parse_Errors_Reach_Client_With_SyntaxError_Code()
    {
        var h = new LspTestHarness();
        var doc = h.Open("""
            Процедура Тест()
                Х = 1
            КонецПроцедуры
            Х = ;
            """);
        var provider = h.Cache.GetOrCreate(h.Uri, doc, null);
        var merged = DiagnosticsHandler.MergeDiagnostics(doc, provider);

        Assert.NotEmpty(merged);
        Assert.All(merged, d => Assert.Equal(DiagnosticCodes.SyntaxError, d.Code));
        Assert.All(merged, d =>
            Assert.Equal(new DiagnosticCode(DiagnosticCodes.SyntaxError), ToLsp(d).Code));
    }

    [Fact]
    public async Task Lint_Diagnostics_Reach_Client_With_Rule_Code()
    {
        var h = new LspTestHarness();
        h.Open("""
            Функция Тест(X: Число): Число
                X = X;
                Возврат X;
            КонецФункции
            """);

        // Линтер включён там, где он нужен клиенту, — в быстрых исправлениях.
        var actions = await h.CodeActionsAtAsync(1, 5);
        var diagnostic = actions
            .SelectMany(a => a.Diagnostics ?? Enumerable.Empty<
                OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic>())
            .FirstOrDefault(d => d.Code is not null
                && Equals(d.Code, new DiagnosticCode(LintRuleCodes.SelfAssign)));

        Assert.NotNull(diagnostic);
        Assert.Equal(
            new Uri($"{DiagnosticCodes.DocumentationUrl}#{LintRuleCodes.SelfAssign}"),
            diagnostic!.CodeDescription!.Href);
    }

    // ───────────── диагностика без кода ─────────────

    [Fact]
    public void Diagnostic_Without_Code_Has_No_Code_And_No_Link()
    {
        // Сторонний вызов (конструктор разрешает Code = null) — LSP не должен
        // подставлять ни пустой код, ни битую ссылку.
        var d = new Compiler.Semantics.Diagnostic(
            Compiler.Ast.SourceSpan.None, "Текст");

        var lsp = ToLsp(d);

        Assert.Null(lsp.Code);
        Assert.Null(lsp.CodeDescription);
    }

    // ───────────── каждый код реестра даёт валидный href ─────────────

    [Fact]
    public void Every_Registered_Code_Gives_Valid_Href()
    {
        var codes = DiagnosticCodes.All.Concat(Compiler.Semantics.Analysis.LintRuleCodes.All);
        foreach (var code in codes)
        {
            var d = new Compiler.Semantics.Diagnostic(
                Compiler.Ast.SourceSpan.None, "Текст", Compiler.Semantics.DiagnosticSeverity.Warning, code);
            var lsp = ToLsp(d);

            Assert.Equal(new DiagnosticCode(code), lsp.Code);
            var href = lsp.CodeDescription!.Href;
            Assert.True(href.IsAbsoluteUri, $"{code}: href не абсолютный");
            Assert.Equal(code, href.Fragment.TrimStart('#'));
        }
    }
}
