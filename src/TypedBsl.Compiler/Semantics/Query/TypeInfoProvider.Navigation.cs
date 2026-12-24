using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Types;

namespace TypedBsl.Compiler.Semantics.Query;

/// <summary>
/// Навигация для LSP: переход к определению/типу, использования, подсветка
/// вхождений, переименование, иерархия вызовов. Всё — поверх
/// <see cref="NavigationIndex"/>, построенного по <b>исходному</b> AST
/// (передаётся вызывающим: <c>doc.Ast</c> в LSP), а не по десугарённому
/// <see cref="_module"/>.
/// </summary>
public sealed partial class TypeInfoProvider
{
    // Доступ для NavigationIndexBuilder (внутри сборки компилятора).
    internal SemanticAnalyzer Analyzer => _analyzer;
    internal ModuleAst AnalyzedModule => _module;
    internal ProjectContext? Project => _project;
    internal string? CurrentModuleName => _module.ModuleName;

    private NavigationIndex? _navIndex;
    private ModuleAst? _navOriginal;

    /// <summary>
    /// Навигационный индекс модуля. Строится один раз на (uri, version):
    /// провайдер живёт в <c>AnalysisCache</c> до следующего didChange.
    /// </summary>
    public NavigationIndex GetNavigationIndex(ModuleAst original)
    {
        if (_navIndex is not null && ReferenceEquals(_navOriginal, original))
            return _navIndex;

        _navIndex = new NavigationIndexBuilder(original, this).Build();
        _navOriginal = original;
        return _navIndex;
    }

    /// <summary>Объявление под курсором (F12). <c>null</c> — переходить некуда
    /// (платформенный член, литерал, неизвестное имя).</summary>
    public NavigationSymbol? GetDefinitionAtPosition(ModuleAst original, int line, int col)
        => FindOccurrence(GetNavigationIndex(original), line, col)?.Target;

    /// <summary>
    /// Определение типа под курсором: для имени Record'а в аннотации — сам
    /// Record, для выражения/переменной — Record'ы его типа (у union — все
    /// альтернативы-Record'ы, у контейнеров — тип элемента).
    /// </summary>
    public IReadOnlyList<NavigationSymbol> GetTypeDefinitionAtPosition(
        ModuleAst original, int line, int col)
    {
        var occurrence = FindOccurrence(GetNavigationIndex(original), line, col);
        if (occurrence is not null
            && occurrence.Target.Kind is NavigationKind.Record or NavigationKind.Alias)
            return new[] { occurrence.Target };

        var result = new List<NavigationSymbol>();
        CollectRecordSymbols(GetTypeAtPosition(line, col), result);
        return result;
    }

    private void CollectRecordSymbols(Type? type, List<NavigationSymbol> result)
    {
        switch (type)
        {
            case RecordType rt:
                if (RecordSymbolOf(rt.Name) is { } sym) result.Add(sym);
                break;
            case UnionType u:
                foreach (var alt in u.Alternatives) CollectRecordSymbols(alt, result);
                break;
            case ArrayType arr:
                CollectRecordSymbols(arr.Element, result);
                break;
            case MapType map:
                CollectRecordSymbols(map.Value, result);
                break;
            case ValueTableType vt:
                CollectRecordSymbols(vt.Row, result);
                break;
        }
    }

    /// <summary>Объявление Record'а по имени из семантики (<c>Модуль.R</c> или <c>R</c>).
    /// <c>null</c> — inline-производный (<c>Расширить&lt;…&gt;</c>) или Record не найден.</summary>
    private NavigationSymbol? RecordSymbolOf(string recordName)
    {
        if (DerivedRecords.IsDerivedName(recordName)) return null;
        var (moduleName, recName) = NavigationLookup.SplitRecordName(recordName);
        var decl = NavigationLookup.FindRecord(ModuleAstOf(moduleName), recName);
        if (decl is null) return null;
        return new NavigationSymbol(
            NavigationKind.Record, decl.Name, moduleName ?? _module.ModuleName,
            decl.NameSpan is { } ns && ns != SourceSpan.None && ns.Line > 0
                ? ns
                : new SourceSpan(decl.Span.Line, decl.Span.Column,
                    decl.Span.Line, decl.Span.Column + decl.Name.Length),
            SourceSpan.None, decl.Span, decl.IsExport);
    }

    private ModuleAst? ModuleAstOf(string? moduleName)
    {
        // Имя без префикса или с именем текущего модуля — это текущий модуль:
        // берём исходный AST (его передал вызывающий), а не десугарённый.
        if (moduleName is null
            || (_module.ModuleName is not null
                && moduleName.Equals(_module.ModuleName, StringComparison.OrdinalIgnoreCase)))
        {
            return _navOriginal ?? _module;
        }
        return _project is not null && _project.ByName.TryGetValue(moduleName, out var info)
            ? info.Ast
            : null;
    }

    // ───────────── использования и подсветка ─────────────

    /// <summary>
    /// Использования символа под курсором в этом модуле. Cross-module
    /// использования добавляет LSP-слой (проектный индекс) по
    /// <see cref="NavigationSymbol.SameSymbolAs"/>.
    /// </summary>
    public IReadOnlyList<NavigationOccurrence> GetReferencesAtPosition(
        ModuleAst original, int line, int col, bool includeDeclaration)
    {
        var index = GetNavigationIndex(original);
        var occurrence = FindOccurrence(index, line, col);
        if (occurrence is null) return Array.Empty<NavigationOccurrence>();

        return index.OccurrencesOf(occurrence.Target)
            .Where(o => includeDeclaration || o.Role != OccurrenceRole.Declaration)
            .ToList();
    }

    /// <summary>Вхождения символа под курсором в этом модуле (подсветка при
    /// установке курсора на имя).</summary>
    public IReadOnlyList<NavigationOccurrence> GetDocumentHighlightsAtPosition(
        ModuleAst original, int line, int col)
    {
        var index = GetNavigationIndex(original);
        var occurrence = FindOccurrence(index, line, col);
        return occurrence is null
            ? Array.Empty<NavigationOccurrence>()
            : index.OccurrencesOf(occurrence.Target).ToList();
    }

    // ───────────── переименование ─────────────

    /// <summary>
    /// Подготовка переименования (F2): все вхождения символа в модуле либо
    /// текст ошибки. Cross-module вхождения собирает LSP-слой (проектный индекс).
    /// </summary>
    public RenamePlan GetRenameAtPosition(ModuleAst original, int line, int col, string newName)
    {
        var index = GetNavigationIndex(original);
        var occurrence = FindOccurrence(index, line, col);
        if (occurrence is null)
            return RenamePlan.Fail("Символ под курсором не найден.");

        var error = ValidateNewName(index, occurrence.Target, newName);
        if (error is not null)
            return new RenamePlan(occurrence.Target, Array.Empty<NavigationOccurrence>(), error);

        return new RenamePlan(occurrence.Target, index.OccurrencesOf(occurrence.Target).ToList(), null);
    }

    /// <summary>Проверка нового имени: идентификатор, не ключевое слово, не
    /// конфликтует в той же области видимости, не ломает производные схемы.</summary>
    public string? ValidateNewName(NavigationIndex index, NavigationSymbol target, string newName)
    {
        if (string.IsNullOrWhiteSpace(newName))
            return "Имя не может быть пустым.";
        if (string.Equals(newName, target.Name, StringComparison.Ordinal))
            return "Имя совпадает с текущим.";
        if (!IsValidIdentifier(newName))
            return $"«{newName}» — недопустимое имя: должно начинаться с буквы или «_» и состоять из букв, цифр и «_».";
        if (ReservedWords.Contains(newName))
            return $"«{newName}» — зарезервированное слово языка.";
        if (target.Kind == NavigationKind.Module)
            return "Переименование модуля не поддерживается: имя модуля задаётся в typedbsl.json.";

        if (target.Kind == NavigationKind.RecordField
            && FindRecordNameForContainer(index, target.ContainerSpan) is { } recordName
            && index.DerivedSourceRecords.Contains(recordName))
        {
            return $"Поле «{target.Name}» участвует в производной схеме Record'а «{recordName}» " +
                "(Расширить/ТолькоПоля/БезПолей) — переименование не поддерживается.";
        }

        foreach (var decl in index.Declarations)
        {
            if (decl.SameSymbolAs(target)) continue;
            if (decl.ContainerSpan != target.ContainerSpan) continue;
            if (decl.Name.Equals(newName, StringComparison.OrdinalIgnoreCase))
                return $"Имя «{newName}» уже занято в этой области видимости ({Describe(decl)}).";
        }

        return null;
    }

    private static string? FindRecordNameForContainer(NavigationIndex index, SourceSpan containerSpan)
    {
        foreach (var decl in index.Declarations)
            if (decl.Kind == NavigationKind.Record && decl.FullSpan == containerSpan)
                return decl.Name;
        return null;
    }

    private static string Describe(NavigationSymbol symbol) => symbol.Kind switch
    {
        NavigationKind.Function => "функция",
        NavigationKind.Record => "Record",
        NavigationKind.Alias => "алиас типа",
        NavigationKind.RecordField => "поле Record'а",
        NavigationKind.RecordMethod => "метод Record'а",
        NavigationKind.Parameter => "параметр",
        NavigationKind.LocalVariable => "локальная переменная",
        NavigationKind.ModuleVariable => "переменная модуля",
        NavigationKind.LoopVariable => "переменная цикла",
        _ => "объявление",
    };

    private static bool IsValidIdentifier(string name)
    {
        if (name.Length == 0) return false;
        if (!char.IsLetter(name[0]) && name[0] != '_') return false;
        foreach (var c in name)
            if (!char.IsLetterOrDigit(c) && c != '_') return false;
        return true;
    }

    private static NavigationOccurrence? FindOccurrence(NavigationIndex index, int line, int col)
        => index.FindAt(line, col) ?? (col > 0 ? index.FindAt(line, col - 1) : null);

    /// <summary>
    /// Ключевые слова языка (<c>Grammar/BSLLexer.g4</c>: пары русский|английский
    /// плюс литералы <c>Истина</c>/<c>Ложь</c>/<c>Неопределено</c>/<c>Null</c>).
    /// Имя из этого списка нельзя получить при переименовании.
    /// </summary>
    private static readonly HashSet<string> ReservedWords = new(StringComparer.OrdinalIgnoreCase)
    {
        "процедура", "procedure", "функция", "function",
        "конецпроцедуры", "endprocedure", "конецфункции", "endfunction",
        "экспорт", "export", "знач", "val",
        "если", "if", "иначеесли", "elsif", "иначе", "else", "тогда", "then",
        "конецесли", "endif", "пока", "while", "цикл", "do", "конеццикла", "enddo",
        "для", "for", "по", "to", "каждого", "each", "из", "in",
        "попытка", "try", "исключение", "except", "конецпопытки", "endtry",
        "возврат", "return", "продолжить", "continue", "прервать", "break",
        "вызватьисключение", "raise", "перем", "var",
        "не", "not", "или", "or", "и", "and",
        "новый", "new", "перейти", "goto", "выполнить", "execute",
        "добавитьобработчик", "addhandler", "удалитьобработчик", "removehandler",
        "асинх", "async", "ждать", "await",
        "рекорд", "record", "конецрекорда", "endrecord",
        "выбор", "case", "когда", "when", "конецвыбора", "endcase",
        "истина", "true", "ложь", "false", "неопределено", "undefined", "null",
    };

    // ───────────── иерархия вызовов ─────────────

    /// <summary>Входящие вызовы символа в этом модуле (остальные модули — LSP-слой).</summary>
    public IReadOnlyList<NavigationOccurrence> GetIncomingCalls(
        ModuleAst original, NavigationSymbol symbol)
        => GetNavigationIndex(original).Occurrences
            .Where(o => o.Role == OccurrenceRole.Call && o.Target.SameSymbolAs(symbol))
            .ToList();

    /// <summary>Исходящие вызовы из тела символа (функции/метода Record'а).</summary>
    public IReadOnlyList<NavigationOccurrence> GetOutgoingCalls(
        ModuleAst original, NavigationSymbol symbol)
        => GetNavigationIndex(original).Occurrences
            .Where(o => o.Role == OccurrenceRole.Call
                && AstQuery.SpanContains(symbol.FullSpan, o.Span.Line, o.Span.Column)
                && o.Target.FullSpan != symbol.FullSpan)
            .ToList();

    // ───────────── inlay hints ─────────────

    /// <summary>
    /// Inlay hints модуля: выведенный тип неявных переменных и имена полей
    /// в позиционных вызовах конструкторов Record'ов.
    /// </summary>
    public IReadOnlyList<InlayHintInfo> GetInlayHints(
        ModuleAst original, bool includeVariableTypes = true)
        => InlayHints.Compute(
            original,
            GetNavigationIndex(original),
            span => _analyzer.TryGetType(span),
            ResolveRecordForNew,
            includeVariableTypes,
            _module.ModuleName);

    private RecordType? ResolveRecordForNew(NewExprAst n)
    {
        if (n.TypeName is null) return null;

        if (n.TypeName.Parts.Count == 1)
        {
            return _analyzer.ModuleRecords.TryGetValue(n.TypeName.Parts[0], out var local)
                ? local
                : null;
        }

        var module = n.TypeName.Parts[0];
        var recName = string.Join(".", n.TypeName.Parts.Skip(1));
        return _project?.Symbols?.ResolveRecord(module, recName);
    }
}
