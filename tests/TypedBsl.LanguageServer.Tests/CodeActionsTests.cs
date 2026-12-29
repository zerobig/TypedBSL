using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Quick fix'ы линтера в LSP (<c>textDocument/codeAction</c>,
/// <see cref="CodeActionsHandler"/>). Текст правок считает компилятор
/// (<see cref="TypedBsl.Compiler.Semantics.Query.CodeActions"/>), здесь —
/// слой LSP: отбор по диапазону запроса, привязка к диагностике и
/// применимость <see cref="WorkspaceEdit"/> к тексту модуля.
/// </summary>
public class CodeActionsTests
{
    /// <summary>Самоприсваивание — правило <c>self-assign</c> на строке 2 (LSP: 1).</summary>
    private const string SourceWithSelfAssign = """
        Функция Тест(X: Число): Число
            X = X;
            Возврат X;
        КонецФункции
        """;

    private static CodeAction? Find(IReadOnlyList<CodeAction> actions, string titlePart)
        => actions.FirstOrDefault(a => a.Title.Contains(titlePart, StringComparison.Ordinal));

    /// <summary>Применить правку к тексту модуля (диапазоны LSP — 0-based).</summary>
    private static string Apply(string source, TextEdit edit)
    {
        var start = OffsetOf(source, edit.Range.Start);
        var end = OffsetOf(source, edit.Range.End);
        return source[..start] + edit.NewText + source[end..];
    }

    private static int OffsetOf(string text, Position position)
    {
        var offset = 0;
        for (var line = 0; line < position.Line; line++)
        {
            var nl = text.IndexOf('\n', offset);
            if (nl < 0) return text.Length;
            offset = nl + 1;
        }
        return Math.Min(offset + Math.Max(position.Character, 0), text.Length);
    }

    // ───────────── выдача правки ─────────────

    [Fact]
    public async Task SelfAssign_Offers_QuickFix_At_Diagnostic()
    {
        var h = new LspTestHarness();
        h.Open(SourceWithSelfAssign);

        var actions = await h.CodeActionsAtAsync(1, 5);
        var fix = Find(actions, "Удалить присваивание");

        Assert.NotNull(fix);
        Assert.Equal(CodeActionKind.QuickFix, fix!.Kind);
        Assert.True(fix.IsPreferred);
        const string code = LintRuleCodes.SelfAssign;
        var diagnostic = Assert.Single(fix.Diagnostics!);
        Assert.Equal(new DiagnosticCode(code), diagnostic.Code);
        Assert.Equal("typedbsl", diagnostic.Source);
    }

    [Fact]
    public async Task SelfAssign_QuickFix_Edit_Deletes_Line()
    {
        var h = new LspTestHarness();
        h.Open(SourceWithSelfAssign);

        var actions = await h.CodeActionsAtAsync(1, 5);
        var edit = Assert.Single(
            Find(actions, "Удалить присваивание")!.Edit!.Changes!).Value.Single();

        Assert.Equal("", edit.NewText);
        Assert.Equal("""
            Функция Тест(X: Число): Число
                Возврат X;
            КонецФункции
            """, Apply(SourceWithSelfAssign, edit));
    }

    /// <summary>Лампочка появляется только на диагностике: курсор в другом
    /// месте модуля правок не предлагает.</summary>
    [Fact]
    public async Task No_QuickFixes_When_Cursor_Outside_Diagnostic()
    {
        var h = new LspTestHarness();
        h.Open(SourceWithSelfAssign);

        Assert.Empty(await h.CodeActionsAtAsync(0, 0));   // строка объявления
        Assert.Empty(await h.CodeActionsAtAsync(2, 4));   // Возврат X;
    }

    [Fact]
    public async Task No_QuickFixes_For_Clean_Module()
    {
        var h = new LspTestHarness();
        h.Open("""
            Функция Тест(X: Число): Число
                Возврат X + 1;
            КонецФункции
            """);

        Assert.Empty(await h.CodeActionsAtAsync(1, 4));
    }

    /// <summary>Выделение, накрывающее диагностику, тоже даёт правку.</summary>
    [Fact]
    public async Task Selection_Covering_Diagnostic_Offers_QuickFix()
    {
        var h = new LspTestHarness();
        h.Open(SourceWithSelfAssign);

        var actions = await h.CodeActionsInRangeAsync(new LspRange(
            new Position(0, 0), new Position(3, 0)));

        Assert.NotNull(Find(actions, "Удалить присваивание"));
    }

    // ───────────── управляющие комментарии ─────────────

    /// <summary>Подавленное правило не подсвечено — лампочки на нём тоже нет:
    /// правки привязаны к диагностикам, а не к синтаксису. Остальные правила
    /// на той же строке (<c>param-reassign</c>) свои правки сохраняют.</summary>
    [Fact]
    public async Task Suppressed_Diagnostic_Offers_No_QuickFix()
    {
        var h = new LspTestHarness();
        h.Open("""
            Функция Тест(X: Число): Число
                X = X;   // typedbsl-lint-disable-line self-assign
                Возврат X;
            КонецФункции
            """);

        var actions = await h.CodeActionsAtAsync(1, 5);

        Assert.Null(Find(actions, "Удалить присваивание"));
        Assert.NotNull(Find(actions, "Отключить правило 'param-reassign'"));
    }

    /// <summary>Подавление предлагается для любого lint-правила, а вставленный
    /// комментарий действительно гасит правило в lint-прогоне LSP.</summary>
    [Fact]
    public async Task Suppress_QuickFix_Inserts_Disable_Comment()
    {
        var h = new LspTestHarness();
        h.Open(SourceWithSelfAssign);

        var actions = await h.CodeActionsAtAsync(1, 5);
        var edit = Assert.Single(
            Find(actions, "Отключить правило")!.Edit!.Changes!).Value.Single();
        var patched = Apply(SourceWithSelfAssign, edit);

        Assert.Contains("// typedbsl-lint-disable-next-line self-assign", patched);

        var lint = h.Cache.GetLintDiagnostics(h.Uri, h.Open(patched, version: 2), null);
        Assert.DoesNotContain(lint, d => d.Code == LintRuleCodes.SelfAssign);
    }

    // ───────────── правка применяется и лечит диагностику ─────────────

    [Fact]
    public async Task Yoda_QuickFix_Applied_Removes_Diagnostic()
    {
        const string source = """
            Функция Тест(Х: Число): Булево
                Если 5 < Х Тогда
                    Возврат Истина;
                КонецЕсли;
                Возврат Ложь;
            КонецФункции
            """;
        var h = new LspTestHarness();
        h.Open(source);

        var actions = await h.CodeActionsAtAsync(1, 9);
        var fix = Find(actions, "Поменять операнды");
        Assert.NotNull(fix);
        var edit = Assert.Single(fix!.Edit!.Changes!).Value.Single();
        var patched = Apply(source, edit);

        Assert.Contains("Если Х > 5 Тогда", patched);
        var lint = h.Cache.GetLintDiagnostics(h.Uri, h.Open(patched, version: 2), null);
        Assert.DoesNotContain(lint, d => d.Code == LintRuleCodes.YodaConditions);
    }

    // ───────────── P5-46: лампочка на семантических диагностиках ─────────────

    [Fact]
    public async Task Semantic_Diagnostic_Offers_QuickFix()
    {
        // Несовместимость возврата `Число | Неопределено` → `Число`: правка —
        // проверить на Неопределено. Кода правила у диагностики нет.
        const string source = """
            Функция Тест(Х: Число | Неопределено): Число
                Возврат Х;
            КонецФункции
            """;
        var h = new LspTestHarness();
        h.Open(source);

        var actions = await h.CodeActionsAtAsync(1, 12);
        var fix = Find(actions, "Проверить 'Х' на Неопределено");

        Assert.NotNull(fix);
        var edit = Assert.Single(fix!.Edit!.Changes!).Value.Single();
        var patched = Apply(source, edit);
        Assert.Contains("Если Х = Неопределено Тогда", patched);
    }

    [Fact]
    public async Task Incomplete_Case_Offers_Branch_QuickFix()
    {
        const string source = """
            Функция Тест(Х: Число | Строка): Число
                Возврат Выбор Х
                    Когда Число => 1
                КонецВыбора;
            КонецФункции
            """;
        var h = new LspTestHarness();
        h.Open(source);

        var actions = await h.CodeActionsAtAsync(2, 12);
        var fix = Find(actions, "Добавить ветки для");

        Assert.NotNull(fix);
        var edit = Assert.Single(fix!.Edit!.Changes!).Value.Single();
        Assert.Contains("Когда Строка => Неопределено", Apply(source, edit));
    }
}
