using OmniSharp.Extensions.LanguageServer.Protocol.Client.Capabilities;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.LanguageServer;

/// <summary>
/// Completion в двух режимах:
///   1. После <c>.</c> (member-completion): <c>R.|X</c> → члены типа R.
///   2. Expression-позиция: locals, params, module vars, functions, Records.
///
/// Контекст определяется символом перед cursor: если <c>.</c> — member.
///
/// Работает только на валидном AST. <c>P.</c> (incomplete) — parse error,
/// AST = null, completion пустой. Error recovery — P4-21 (следующая итерация).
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
            if (before != '.') return Task.FromResult(Empty());
            var dummy = TryMembersWithDummy(doc, request.Position, uri);
            return Task.FromResult(dummy is { Count: > 0 } ? ToCompletionList(dummy) : Empty());
        }

        var provider = _cache.GetOrCreate(uri, doc, _loader.GetProject(uri));
        if (provider is null) return Task.FromResult(Empty());

        var line = request.Position.Line + 1;
        var col = request.Position.Character;
        IReadOnlyList<MemberInfo> members;
        if (before == '.')
        {
            members = provider.GetMemberCompletionsAtPosition(line, col);
        }
        else
        {
            members = provider.GetExpressionCompletionsAtPosition(line, col);
        }

        return Task.FromResult(members.Count == 0 ? Empty() : ToCompletionList(members));
    }

    /// <summary>
    /// Resolve: дообогащение completion-item после выбора.
    /// Мы не используем (ResolveProvider = false) — detail/signature уже
    /// в initial response. Abstract в базовом классе, поэтому no-op.
    /// </summary>
    public override Task<CompletionItem> Handle(
        CompletionItem request, CancellationToken cancellationToken)
        => Task.FromResult(request);

    // ───────────── P4-21b: dummy-preprocess для incomplete code ─────────────

    /// <summary>
    /// Completion после `.` на incomplete source (`Справочники.`, `P.`).
    /// Preprocess: дописать "Dummy" в позиции cursor, parse, построить
    /// **raw** AST (без pipeline — быстро, `P.Dummy` не нужен desugar),
    /// Analyze, найти MemberAccess, MembersOf.
    ///
    /// Cursor в patched source — на `D` (первый char `Dummy`), `.` на `col-1`.
    /// <c>NodeAtPosition(line, col-1)</c> → <c>MemberAccess(Ident(P), "Dummy")</c>,
    /// `.Target` = Ident(P), TypeOf → type.
    /// </summary>
    private IReadOnlyList<MemberInfo>? TryMembersWithDummy(
        DocumentStore.Entry doc, Position pos, Uri uri)
    {
        try
        {
            var offset = OffsetOf(doc.Source, pos.Line, pos.Character);
            if (offset > doc.Source.Length) offset = doc.Source.Length;

            // `X.Dummy()` — валидный callStatement. Без `()` `X.Dummy;` — не
            // statement (member access в expression-position), parse fail.
            // С `()`: CallExpr(MemberAccess(X, "Dummy"), []), MemberAccess.Span
            // = [X..Dummy], NodeAtPosition(dotCol) → MemberAccess (smallest-wins).
            var patched = doc.Source[..offset] + "Dummy()" + doc.Source[offset..];
            var parse = new BslParserService().Parse(patched);
            if (!parse.Success)
            {
                return null;
            }

            var module = new AstBuilder().Build(parse.Tree);
            var name = _loader.GetModuleName(uri);
            if (!string.IsNullOrEmpty(name))
                module = module with { ModuleName = name };

            var analyzer = new SemanticAnalyzer(
                strict: false, projectContext: _loader.GetProject(uri));
            analyzer.Analyze(module);

            // `.` в patched на pos.Character - 1 (cursor на D=pos.Character, `.` на -1).
            var dotCol = pos.Character - 1;
            if (dotCol < 0) return null;

            var node = AstQuery.NodeAtPosition(module, pos.Line + 1, dotCol);
            if (node is not MemberAccessExprAst ma)
            {
                return null;
            }

            // P2-11a: `Справочники.` / `Документы.` / `Перечисления.` в dummy-пути.
            if (ma.Target is IdentifierExprAst id && _knownNames.IsKnownRoot(id.Name))
            {
                return _knownNames.GetNames(id.Name)
                    .Select(n => new MemberInfo(n, TypedBsl.Compiler.Semantics.Type.Unknown, MemberKind.Field))
                    .ToList();
            }

            var scope = analyzer.GetScopeAtPosition(module, pos.Line + 1, dotCol);
            if (scope is null)
            {
                return null;
            }

            var baseType = analyzer.TypeOf(ma.Target, scope);
            var members = TypeMembers.MembersOf(baseType).ToList();
            return members;
        }
        catch
        {
            // Patched AST может бросить на null-узле — не падаем, fallback.
            return null;
        }
    }

    private static int OffsetOf(string source, int lspLine, int lspCol)
    {
        var offset = 0;
        var curLine = 0;
        foreach (var ch in source)
        {
            if (curLine == lspLine) break;
            if (ch == '\n') curLine++;
            offset++;
        }
        return offset + lspCol;
    }

    private static CompletionList ToCompletionList(IReadOnlyList<MemberInfo> members)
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
                Detail = m.Signature ?? m.Type.ToString(),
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

    private static char CharBefore(string source, int lspLine, int lspCol)
    {
        if (lspCol == 0) return '\0';
        // Найти абсолютный offset: сумма длин строк + lspCol.
        int offset = 0;
        int curLine = 0;
        foreach (var ch in source)
        {
            if (curLine == lspLine) break;
            if (ch == '\n') curLine++;
            offset++;
        }
        var abs = offset + lspCol - 1;
        return abs >= 0 && abs < source.Length ? source[abs] : '\0';
    }

    private static readonly TextDocumentSelector TbslSelector =
        TextDocumentSelector.ForPattern("**/*.tbsl");
}