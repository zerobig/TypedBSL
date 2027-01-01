using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Query;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;
using Type = TypedBsl.Compiler.Semantics.Types.Type;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Completion в двух режимах:
///   1. После <c>.</c> (member-completion): <c>R.|X</c> → члены типа R.
///   2. Expression-позиция: locals, params, module vars, functions, Records.
///
/// Контекст определяется символом перед cursor: если <c>.</c> — member.
///
/// Член-completion работает на валидном AST. Для <c>P.</c> (incomplete, parse
/// error) AST может быть null; type-префикс (<c>СправочникСсылка.</c>) при этом
/// резолвится text-fallback'ом из метаданных (P4-21b).
/// </summary>
public sealed class CompletionHandler : CompletionHandlerBase
{
    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ProjectLoader _loader;
    private readonly KnownPlatformNames _knownNames;

    public CompletionHandler(
        DocumentStore store, AnalysisCache cache, ProjectLoader loader,
        KnownPlatformNames knownNames)
    {
        _store = store;
        _cache = cache;
        _loader = loader;
        _knownNames = knownNames;
    }

    public override Task<CompletionList> Handle(
        CompletionParams request, CancellationToken token)
    {
        try
        {
            return HandleCoreAsync(request, token);
        }
        catch (Exception)
        {
            return Task.FromResult(Empty());
        }
    }

    private Task<CompletionList> HandleCoreAsync(
        CompletionParams request, CancellationToken token)
    {
        var uri = request.TextDocument.Uri.ToUri();
        var doc = _store.Get(uri);
        if (doc is null) return Task.FromResult(Empty());

        // Не в комментарии/строке.
        if (DocumentStore.IsInCommentOrString(doc.Source,
            request.Position.Line, request.Position.Character))
            return Task.FromResult(Empty());

        var before = CharBefore(doc.Source, request.Position.Line, request.Position.Character);

        if (doc.Ast is null)
        {
            // P4-21b: без валидного AST (parse error, напр. trailing dot в
            // type-аннотации) — text-fallback для type-префикса не зависит от AST.
            if (before != '.') return Task.FromResult(Empty());
            var fallback = TypePrefixCompletion(
                uri, doc.Source, request.Position.Line, request.Position.Character);
            return Task.FromResult(fallback.Count == 0 ? Empty() : ToCompletionList(fallback));
        }

        var provider = _cache.GetOrCreate(uri, doc, _loader.GetProject(uri));
        if (provider is null) return Task.FromResult(Empty());

        var line = request.Position.Line + 1;
        var col = request.Position.Character;

        // P2-7g: после `Процедура`/`Функция` в модуле объекта — имена событий типа
        // (`Процедура П…` → `ОбработкаПроверкиЗаполнения`): обработчик должен
        // называться как событие из справки 1С (`platform-types.json → events`).
        if (before != '.'
            && IsAfterDeclarationKeyword(doc.Source, request.Position.Line, request.Position.Character))
        {
            var events = provider.GetEventHandlerCompletions();
            if (events.Count > 0) return Task.FromResult(ToCompletionList(events, provider));
        }

        IReadOnlyList<MemberInfo> members;
        if (before == '.')
        {
            members = provider.GetMemberCompletionsAtPosition(line, col);
            // P4-21b: `СправочникСсылка.` в type-аннотации — AST-based completion
            // не покрывает (type-ref не traversится, после desugar аннотация исчезает).
            // Text-fallback: имя непосредственно перед точкой → entity-имена из метаданных.
            if (members.Count == 0)
                members = TypePrefixCompletion(uri, doc.Source, request.Position.Line, request.Position.Character);
        }
        else
        {
            members = provider.GetExpressionCompletionsAtPosition(line, col);
        }

        return Task.FromResult(members.Count == 0 ? Empty() : ToCompletionList(members, provider));
    }

    /// <summary>
    /// Resolve: дообогащение completion-item после выбора.
    /// Мы не используем (ResolveProvider = false) — detail/signature уже
    /// в initial response. Abstract в базовом классе, поэтому no-op.
    /// </summary>
    public override Task<CompletionItem> Handle(
        CompletionItem request, CancellationToken cancellationToken)
        => Task.FromResult(request);

    private static CompletionList ToCompletionList(
        IReadOnlyList<MemberInfo> members, TypeInfoProvider? provider = null)
    {
        var items = members.Select(m =>
        {
            var isMethod = m.Kind == MemberKind.Method;
            var hasParams = isMethod && m.Type is FunctionType { Parameters.Count: > 0 };
            var insertText = isMethod
                ? (hasParams ? $"{m.Name}($0)" : $"{m.Name}()")
                : m.Name;

            return new CompletionItem
            {
                Label = m.Name,
                Kind = m.Kind switch
                {
                    MemberKind.Method => CompletionItemKind.Method,
                    MemberKind.Field => CompletionItemKind.Field,
                    _ => CompletionItemKind.Text,
                },
                // Detail: явно заданный («человеческий» тип колонки, P2-8b) >
                // сигнатура метода > русский текст типа (TypeText.Format:
                // `Строка`/`Число`, а не английское Type.ToString(); Record'ы
                // текущего модуля — без префикса модуля).
                Detail = m.Detail ?? m.Signature
                    ?? (provider is null ? TypeText.Format(m.Type) : provider.FormatType(m.Type)),
                // Документация — bsldoc над объявлением (markdown), если он есть:
                // у методов Record'а и функций модуля проекта (`Модуль.|`).
                Documentation = m.Documentation is null
                    ? null
                    : new StringOrMarkupContent(new MarkupContent
                    {
                        Kind = MarkupKind.Markdown,
                        Value = m.Documentation,
                    }),
                InsertText = insertText,
                InsertTextFormat = isMethod
                    ? InsertTextFormat.Snippet
                    : InsertTextFormat.PlainText,
                // После вставки сниппета программно не приходит LSP-триггер `(` —
                // просим VS Code принудительно показать signature help.
                Command = isMethod && hasParams
                    ? new Command
                    {
                        Name = "editor.action.triggerParameterHints",
                        Title = "Trigger parameter hints",
                    }
                    : null,
            };
        }).ToList();
        return new CompletionList(items);
    }

    protected override CompletionRegistrationOptions CreateRegistrationOptions(
        CompletionCapability capability, ClientCapabilities clientCapabilities)
    {
        return new()
        {
            DocumentSelector = TbslSelector,
            TriggerCharacters = new Container<string>(".", "<", "(", ","),
            ResolveProvider = false,
        };
    }

    // ───────────── helpers ─────────────

    private static CompletionList Empty() => new(Array.Empty<CompletionItem>());

    /// <summary>
    /// Completion type-префикса: <c>СправочникСсылка.|</c> → entity-имена из метаданных.
    /// Определяет идентификатор непосредственно перед точкой и резолвит его через
    /// <see cref="KnownPlatformNames.GetTypePrefixNames(string, string)"/> — только
    /// для проекта документа: в рабочей области может быть несколько
    /// <c>typedbsl.json</c>, имена соседней конфигурации в подсказку не попадают.
    /// </summary>
    private IReadOnlyList<MemberInfo> TypePrefixCompletion(
        Uri uri, string source, int lspLine, int lspCol)
    {
        var word = WordBeforeDot(source, lspLine, lspCol);
        if (word is null) return Array.Empty<MemberInfo>();

        // `ОбъектМетаданных.|` → виды объектов метаданных (`Справочник`, `Документ`, ...).
        // Список статический (реестр платформенных типов), метаданные проекта не нужны.
        if (MetadataObjectTypes.IsBase(word))
            return PlatformTypeRegistry.MetadataObjectKinds
                .Select(k => new MemberInfo(
                    k, new NamedType($"{MetadataObjectTypes.BaseName}.{k}"), MemberKind.Field))
                .ToList();

        var names = _knownNames.GetTypePrefixNames(_loader.GetMetadataIndexKey(uri), word);
        if (names is null || names.Count == 0) return Array.Empty<MemberInfo>();

        return names
            .Select(n => new MemberInfo(n, Type.Unknown, MemberKind.Field))
            .ToList();
    }

    /// <summary>
    /// Идентификатор, заканчивающийся непосредственно перед точкой в позиции
    /// (lspLine, lspCol-1). <c>null</c> — перед курсором не точка или нет слова.
    /// </summary>
    private static string? WordBeforeDot(string source, int lspLine, int lspCol)
    {
        if (lspCol < 2) return null;
        var dot = AbsoluteOffset(source, lspLine, lspCol - 1);
        if (dot <= 0 || dot >= source.Length || source[dot] != '.') return null;

        var end = dot;               // позиция точки (исключающий конец слова)
        var start = end - 1;         // последний символ слова
        if (!IsWordChar(source[start])) return null;

        while (start > 0 && IsWordChar(source[start - 1]))
            start--;
        return source[start..end];
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>
    /// Стоит ли курсор сразу после ключевого слова объявления
    /// (<c>Процедура |</c>, <c>Процедура П|</c>, <c>Функция О|</c>): набираемое
    /// имя (часть слова под курсором) отбрасывается, сравнивается предыдущее
    /// слово строки. <c>КонецПроцедуры</c> — не оно (слово другое).
    /// </summary>
    private static bool IsAfterDeclarationKeyword(string source, int lspLine, int lspCol)
    {
        var lineStart = AbsoluteOffset(source, lspLine, 0);
        var end = AbsoluteOffset(source, lspLine, lspCol);
        if (end > source.Length) end = source.Length;
        if (lineStart >= end) return false;

        var text = source.AsSpan(lineStart, end - lineStart);
        var i = text.Length;
        while (i > 0 && IsWordChar(text[i - 1])) i--;
        var head = text[..i].ToString().TrimEnd();
        if (head.Length == 0) return false;

        var start = head.Length;
        while (start > 0 && IsWordChar(head[start - 1])) start--;
        var last = head[start..];
        return last.Equals("Процедура", StringComparison.OrdinalIgnoreCase)
            || last.Equals("Функция", StringComparison.OrdinalIgnoreCase)
            || last.Equals("Procedure", StringComparison.OrdinalIgnoreCase)
            || last.Equals("Function", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Абсолютный offset позиции (lspLine, lspCol) в исходнике.</summary>
    private static int AbsoluteOffset(string source, int lspLine, int lspCol)
    {
        int offset = 0;
        int curLine = 0;
        foreach (var ch in source)
        {
            if (curLine == lspLine) break;
            if (ch == '\n') curLine++;
            offset++;
        }
        return offset + lspCol;
    }

    private static char CharBefore(string source, int lspLine, int lspCol)
    {
        if (lspCol == 0) return '\0';
        var abs = AbsoluteOffset(source, lspLine, lspCol - 1);
        return abs >= 0 && abs < source.Length ? source[abs] : '\0';
    }

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");
}
