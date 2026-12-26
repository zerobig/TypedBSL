using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Query;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Hover: тип выражения под cursor. Позиция от клиента — 0-based line/col,
/// наш Span — 1-based line, 0-based col. Конвертация на входе.
/// </summary>
public sealed class HoverHandler : HoverHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");

    public HoverHandler(DocumentStore store, AnalysisCache cache, ProjectLoader loader)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
    }

    public override Task<Hover?> Handle(HoverParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToUri();
        var doc = _store.Get(uri);
        if (doc?.Ast is null) return Task.FromResult<Hover?>(null);
        if (DocumentStore.IsInCommentOrString(doc.Source,
            request.Position.Line, request.Position.Character))
            return Task.FromResult<Hover?>(null);

        var project = _loader.GetProject(uri);
        var provider = _cache.GetOrCreate(uri, doc, project);
        if (provider is null) return Task.FromResult<Hover?>(null);

        var line = request.Position.Line + 1;
        var col = request.Position.Character;

        // Диапазон имени под курсором — чтобы VS Code подчеркнул слово,
        // к которому относится подсказка (как в C#/TS).
        var index = provider.GetNavigationIndex(doc.Ast);
        var occurrence = index.FindAt(line, col) ?? (col > 0 ? index.FindAt(line, col - 1) : null);
        Range? range = occurrence is null ? null : LspNavigation.ToRange(occurrence.Span);
        var documentation = DocumentationFor(occurrence, doc, project);

        // Приоритет: сигнатура (для CallExpr и имён функций) > заголовок
        // объявления типа > тип значения.
        if (provider.GetSignatureAtPosition(line, col) is { } signature)
            return BuildHoverAsync(signature, range, documentation);

        // Имя объявления типа — как quick info TS/C# на `interface`/`type`:
        // `Рекорд Точка`, `Псевдоним Состояние = Точка | Неопределено` (без
        // разворота полей — схема видна в completion после точки).
        if (provider.GetTypeDeclarationHeaderAtPosition(line, col) is { } header)
            return BuildHoverAsync(header, range, documentation);

        // Имя типа в аннотации (`С: СостояниеСхемы`, `): Схема`, альтернатива
        // union'а) — тоже объявление, как TS на `interface`/`type` в позиции
        // типа; само имя типа (`СостояниеСхемы`) — тавтология.
        if (occurrence is { Role: OccurrenceRole.TypeReference }
            && provider.GetTypeReferenceHeader(occurrence.Target) is { } referenceHeader)
            return BuildHoverAsync(referenceHeader, range, documentation);

        var type = provider.GetTypeAtPosition(line, col);
        if (type is null) return Task.FromResult<Hover?>(null);

        // Краткий русский текст типа (Число/Строка, Массив<...>, Точка,
        // Расширить<...>, `А | Б | В`), а не `Type.ToString`: тот для
        // примитивов даёт английское `Number`/`String`, а для Record'а —
        // список полей, который в подсказке превращается в шум. Record'ы
        // текущего модуля — без префикса модуля (`FormatType`).
        return BuildHoverAsync(provider.FormatType(type), range, documentation);
    }

    /// <summary>
    /// bsldoc над объявлением символа под курсором: описание, параметры и
    /// возврат — как в std453. Комментарий ищется в тексте того модуля, где
    /// лежит объявление: свой модуль — исходник редактора (в нём несохранённые
    /// правки), чужой — <see cref="ModuleInfo.SourceText"/> из проекта
    /// (кросс-модульный bsldoc). У переменных/полей bsldoc не бывает.
    /// </summary>
    private static BsldocSummary? DocumentationFor(
        NavigationOccurrence? occurrence, DocumentStore.Entry doc, ProjectContext? project)
    {
        var target = occurrence?.Target;
        if (target is null) return null;
        if (target.Kind is not (NavigationKind.Function or NavigationKind.RecordMethod
            or NavigationKind.Record or NavigationKind.Alias)) return null;
        if (!string.IsNullOrEmpty(target.ModuleName)
            && !string.Equals(target.ModuleName, doc.Ast?.ModuleName, StringComparison.OrdinalIgnoreCase))
        {
            // Объявление в другом модуле проекта: AST комментариев не хранит —
            // берём исходник модуля (он загружен вместе с проектом).
            if (project is null || string.IsNullOrEmpty(target.ModuleName)) return null;
            return project.ByName.TryGetValue(target.ModuleName, out var module)
                ? BsldocSummary.Above(module, target.NameSpan.Line)
                : null;
        }
        return BsldocSummary.Above(doc.Source, target.NameSpan.Line);
    }

    /// <summary>
    /// Подсказка одним блоком кода <c>typedbsl</c> — как в исходнике; описание
    /// из bsldoc (если есть) — отдельным разделом ниже, как документация в C#/TS.
    /// </summary>
    private static Task<Hover?> BuildHoverAsync(string text, Range? range, BsldocSummary? documentation = null)
    {
        var value = $"```typedbsl\n{text}\n```";
        if (documentation is { IsEmpty: false })
            value += "\n\n---\n\n" + documentation.ToMarkdown();

        return Task.FromResult<Hover?>(new Hover
        {
            Contents = new MarkedStringsOrMarkupContent(new MarkupContent
            {
                Kind = MarkupKind.Markdown,
                Value = value,
            }),
            Range = range,
        });
    }

    protected override HoverRegistrationOptions CreateRegistrationOptions(
        HoverCapability capability, ClientCapabilities clientCapabilities)
        => new() { DocumentSelector = TbslSelector };
}
