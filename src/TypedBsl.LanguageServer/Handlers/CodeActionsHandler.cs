using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Metadata;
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
/// Второй источник — битые ссылки в XML метаданных (PKG-7h,
/// <see cref="MetadataReferenceDiagnostics"/>): объект переименован в
/// <c>&lt;Name&gt;</c>, а <c>cfg:CatalogRef.СтароеИмя</c> в реквизитах других
/// объектов остались. Правка — по всем файлам проекта, где эта ссылка есть
/// (<see cref="WorkspaceEdit.Changes"/>: клиент покажет diff и даст отменить).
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
    private readonly MetadataReferenceDiagnostics _references;
    private readonly MetadataRenames _renames;

    /// <summary>
    /// <c>.tbsl</c> — правки линтера и семантики; <c>.xml</c>/<c>.mdo</c> —
    /// ссылки метаданных: выгрузка Designer, вклад проекта, выгрузка EDT.
    /// </summary>
    private static readonly TextDocumentSelector DocumentSelector = TextDocumentSelector.ForPattern(
        "**/*.tbsl", "**/*.xml", "**/*.mdo");

    public CodeActionsHandler(
        DocumentStore store, AnalysisCache cache, ProjectLoader loader,
        MetadataReferenceDiagnostics references, MetadataRenames renames)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
        _references = references;
        _renames = renames;
    }

    public override Task<CommandOrCodeActionContainer?> Handle(
        CodeActionParams request, CancellationToken token)
    {
        try
        {
            var uri = request.TextDocument.Uri.ToUri();
            if (!IsTbsl(uri))
                return Task.FromResult(MetadataReferenceFixes(uri, request.Range));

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

    private static bool IsTbsl(Uri uri)
        => uri.LocalPath.EndsWith(".tbsl", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Быстрая правка битой ссылки в XML метаданных (PKG-7h): объект
    /// переименован (<c>uuid</c> совпал, имя другое — см.
    /// <see cref="MetadataRenames"/>) — заменяем <c>cfg:CatalogRef.СтароеИмя</c> на
    /// новое имя во всех файлах проекта, где эта ссылка встречается. Правка
    /// применяется клиентом целиком (diff + отмена), а не молча при сохранении.
    /// </summary>
    private CommandOrCodeActionContainer? MetadataReferenceFixes(Uri uri, LspRange range)
    {
        var project = _loader.GetProject(uri);
        if (project?.Metadata is not { } index) return null;

        var projectKey = MetadataRenames.ProjectKey(project);
        var actions = new List<CommandOrCodeAction>();
        foreach (var reference in _references.BrokenIn(uri.LocalPath, index, projectKey))
        {
            if (!Overlaps(ReferenceRange(reference), range)) continue;

            var renamed = _renames.RenamedTo(projectKey, reference.Kind, reference.Name);
            if (renamed is null) continue;

            var changes = new Dictionary<DocumentUri, IEnumerable<TextEdit>>();
            foreach (var file in _references.FilesWith(projectKey, reference.Kind, reference.Name))
            {
                var edits = ReferenceEdits(file, reference, renamed);
                if (edits.Count > 0) changes[DocumentUri.From(new Uri(file))] = edits;
            }
            if (changes.Count == 0) continue;

            actions.Add(new CommandOrCodeAction(new CodeAction
            {
                Title = $"Переименовать ссылки: «{reference.Name}» → «{renamed}»",
                Kind = CodeActionKind.QuickFix,
                IsPreferred = true,
                Edit = new WorkspaceEdit { Changes = changes },
            }));
        }

        return actions.Count == 0 ? null : new CommandOrCodeActionContainer(actions);
    }

    /// <summary>Правки файла: все ссылки на тот же объект получают новое имя.</summary>
    private static List<TextEdit> ReferenceEdits(
        string file, MetadataReference reference, string newName)
    {
        var edits = new List<TextEdit>();
        string xml;
        try
        {
            xml = File.ReadAllText(file);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return edits;
        }

        foreach (var current in MetadataReferences.Find(xml))
        {
            if (!string.Equals(current.Kind, reference.Kind, StringComparison.OrdinalIgnoreCase)
                || !string.Equals(current.Name, reference.Name, StringComparison.OrdinalIgnoreCase))
                continue;
            edits.Add(new TextEdit
            {
                Range = ReferenceRange(current),
                NewText = current.WithName(newName),
            });
        }
        return edits;
    }

    private static LspRange ReferenceRange(MetadataReference reference)
        => new(new Position(reference.Line, reference.Column),
            new Position(reference.Line, reference.Column + reference.Length));

    protected override CodeActionRegistrationOptions CreateRegistrationOptions(
        CodeActionCapability capability, ClientCapabilities clientCapabilities)
        => new()
        {
            DocumentSelector = DocumentSelector,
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
        => Overlaps(LspNavigation.ToRange(span), range);

    private static bool Overlaps(LspRange target, LspRange range)
    {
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
