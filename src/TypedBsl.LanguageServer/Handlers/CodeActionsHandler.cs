using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Query;
using BslDiagnostic = TypedBsl.Compiler.Semantics.Diagnostic;
using LspDiagnostic = OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic;
using LspRange = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Quick fix'ы линтера (лампочка в редакторе): <c>textDocument/codeAction</c>.
/// Сами правки считает компилятор (<see cref="CodeActions"/>), здесь —
/// только отбор по запрошенному диапазону и перевод в LSP-модели
/// (<see cref="WorkspaceEdit"/> для текущего документа).
///
/// Источник диагностик — lint-кэш (<see cref="AnalysisCache.GetLintDiagnostics"/>):
/// быстрые правки привязаны к lint-правилам, а их кэш отдельный от
/// синтаксиса/типов и уже учитывает управляющие комментарии
/// (<c>// typedbsl-lint-disable-next-line</c>) — подавленное правило не
/// подсвечено, значит и лампочки на нём нет.
///
/// Версия документа в <see cref="TextDocumentEdit"/> не передаётся (правка
/// идёт через <c>Changes</c>): клиент применит её к текущему буферу, а сам
/// запрос codeAction всегда приходит по актуальному состоянию документа.
/// </summary>
public sealed class CodeActionsHandler : CodeActionHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public CodeActionsHandler(DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    public override Task<CommandOrCodeActionContainer?> Handle(
        CodeActionParams request, CancellationToken token)
    {
        try
        {
            var uri = request.TextDocument.Uri.ToUri();
            var doc = _store.Get(uri);
            if (doc?.Ast is null) return Task.FromResult<CommandOrCodeActionContainer?>(null);

            var project = _loader.GetProject(uri);
            var lint = _cache.GetLintDiagnostics(uri, doc, project);
            // P5-46: лампочка и на семантических диагностиках (неполный «Выбор»,
            // несовместимость возврата) — их данные для правки лежат в
            // Diagnostic.Fix, а кода правила у них нет.
            var diagnostics = new List<BslDiagnostic>(lint);
            if (_cache.GetOrCreate(uri, doc, project) is { } provider)
            {
                diagnostics.AddRange(provider.Diagnostics.Where(
                    d => !LintRuleCodes.IsKnown(d.Code)));
            }
            var fixes = CodeActions.Compute(doc.Ast, doc.Source, diagnostics);
            if (fixes.Count == 0) return Task.FromResult<CommandOrCodeActionContainer?>(null);

            var actions = new List<CommandOrCodeAction>();
            foreach (var fix in fixes)
            {
                if (!Overlaps(fix.DiagnosticSpan, request.Range)) continue;
                actions.Add(new CommandOrCodeAction(ToLspAction(fix, diagnostics, request)));
            }

            return Task.FromResult<CommandOrCodeActionContainer?>(
                actions.Count == 0 ? null : new CommandOrCodeActionContainer(actions));
        }
        catch (Exception ex)
        {
            LspLog.Write("CodeActionsHandler", $"{ex.GetType().Name}: {ex.Message}");
            return Task.FromResult<CommandOrCodeActionContainer?>(null);
        }
    }

    /// <summary>Resolve: правка (правки текста) уже в initial-ответе.</summary>
    public override Task<CodeAction> Handle(CodeAction request, CancellationToken cancellationToken)
        => Task.FromResult(request);

    protected override CodeActionRegistrationOptions CreateRegistrationOptions(
        CodeActionCapability capability, ClientCapabilities clientCapabilities)
        => new()
        {
            DocumentSelector = TbslSelector,
            CodeActionKinds = new Container<CodeActionKind>(CodeActionKind.QuickFix),
            ResolveProvider = false,
        };

    private static CodeAction ToLspAction(
        CodeActionFix fix, IReadOnlyList<BslDiagnostic> diagnostics, CodeActionParams request)
        => new()
        {
            Title = fix.Title,
            Kind = CodeActionKind.QuickFix,
            IsPreferred = fix.IsPreferred,
            Diagnostics = diagnostics
                .Where(d => d.Code == fix.Code && d.Span == fix.DiagnosticSpan)
                .Select(d => DiagnosticsHandler.ToProtocolDiagnostic(
                    d, LspNavigation.ToRange(d.Span)))
                .ToList(),
            Edit = new WorkspaceEdit
            {
                Changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>
                {
                    [request.TextDocument.Uri] = fix.Edits.Select(e => new TextEdit
                    {
                        Range = LspNavigation.ToRange(e.Span),
                        NewText = e.NewText,
                    }).ToList(),
                },
            },
        };

    /// <summary>
    /// Пересекается ли диапазон диагностики с запрошенным. Пустой запрошенный
    /// диапазон (курсор без выделения) — точка внутри диагностики: лампочка
    /// должна появляться и когда курсор стоит в начале слова.
    /// </summary>
    private static bool Overlaps(SourceSpan span, LspRange range)
    {
        var target = LspNavigation.ToRange(span);
        if (Compare(range.Start, range.End) == 0)
            return Compare(target.Start, range.Start) <= 0
                && Compare(range.Start, target.End) < 0;
        return Compare(target.Start, range.End) < 0 && Compare(range.Start, target.End) < 0;
    }

    /// <summary>Сравнение позиций: отрицательное — <paramref name="a"/> раньше.</summary>
    private static int Compare(Position a, Position b)
    {
        var byLine = a.Line.CompareTo(b.Line);
        return byLine != 0 ? byLine : a.Character.CompareTo(b.Character);
    }
}
