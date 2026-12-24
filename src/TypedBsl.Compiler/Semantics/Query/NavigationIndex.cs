using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics.Query;

/// <summary>
/// Вид объявления, на которое можно перейти (F12 / Shift+F12 / F2).
/// Отличается от <see cref="Analysis.SymbolKind"/>: там символы языка
/// (переменная/параметр/функция/Record), а здесь — ещё и поля/методы Record'а,
/// переменные цикла и модуль (для <c>Модуль.Ф</c>).
/// </summary>
public enum NavigationKind
{
    /// <summary>Имя модуля проекта в <c>Модуль.Член</c> (переход — в начало модуля).</summary>
    Module,
    Function,
    Record,
    /// <summary>P-2: union-алиас типа (<c>Псевдоним Схема = A | B;</c>).</summary>
    Alias,
    RecordField,
    RecordMethod,
    Parameter,
    LocalVariable,
    ModuleVariable,
    LoopVariable,
}

/// <summary>
/// Объявление, на которое ведёт навигация. <see cref="ModuleName"/> — модуль-владелец
/// (<c>null</c> — имя модуля не известно: single-file режим без манифеста).
/// <see cref="ContainerSpan"/> различает одноимённые локальные символы разных
/// функций, <see cref="FullSpan"/> — полный диапазон объявления (структура файла,
/// иерархия вызовов), <see cref="NameSpan"/> — диапазон имени (куда прыгаем).
/// </summary>
public sealed record NavigationSymbol(
    NavigationKind Kind,
    string Name,
    string? ModuleName,
    SourceSpan NameSpan,
    SourceSpan ContainerSpan,
    SourceSpan FullSpan,
    bool IsExported = false)
{
    /// <summary>«Тот же символ» — для сопоставления вхождений между модулями.</summary>
    public bool SameSymbolAs(NavigationSymbol? other)
        => other is not null
           && Kind == other.Kind
           && Name.Equals(other.Name, StringComparison.OrdinalIgnoreCase)
           && string.Equals(ModuleName ?? "", other.ModuleName ?? "", StringComparison.OrdinalIgnoreCase)
           && ContainerSpan == other.ContainerSpan
           && NameSpan == other.NameSpan;
}

/// <summary>Роль вхождения имени в исходнике.</summary>
public enum OccurrenceRole
{
    /// <summary>Само объявление (<c>Функция Ф</c>, <c>Рекорд R</c>, <c>Перем X</c>, параметр).</summary>
    Declaration,
    /// <summary>Чтение символа (<c>Y = X</c>).</summary>
    Reference,
    /// <summary>Запись: слева от <c>=</c> (<c>X = 1</c>).</summary>
    Write,
    /// <summary>Цель вызова/конструктора (<c>Ф(...)</c>, <c>М.Ф(...)</c>, <c>Новый R(...)</c>).</summary>
    Call,
    /// <summary>Имя типа в аннотации/паттерне (<c>X: R</c>, <c>Расширить&lt;R, …&gt;</c>, <c>Когда R</c>).</summary>
    TypeReference,
}

/// <summary>Вхождение имени в исходнике вместе с объявлением, к которому оно ведёт.</summary>
public sealed record NavigationOccurrence(
    SourceSpan Span,
    NavigationSymbol Target,
    OccurrenceRole Role,
    SourceSpan? CallSpan = null);

/// <summary>
/// Навигационный индекс модуля: все объявления и все вхождения имён с
/// разрешённой целью. Строится <see cref="TypeInfoProvider.GetNavigationIndex"/>
/// по <b>исходному</b> AST (до desugar'ов): <c>X.M(a)</c> и <c>X: T = …</c>
/// существуют только в нём.
/// </summary>
public sealed class NavigationIndex
{
    private readonly List<NavigationOccurrence> _occurrences;

    public string? ModuleName { get; }
    public IReadOnlyList<NavigationOccurrence> Occurrences => _occurrences;
    public IReadOnlyList<NavigationSymbol> Declarations { get; }

    /// <summary>Record'ы модуля, для которых в модуле построена производная
    /// схема (<c>Расширить&lt;R, …&gt;</c> и т.п.): имена их полей участвуют в
    /// схеме как строки без спанов, поэтому переименование полей запрещено.</summary>
    public IReadOnlySet<string> DerivedSourceRecords { get; }

    /// <summary>Объявления без аннотации типа (неявные переменные, <c>Перем X;</c>
    /// без типа, параметры без типа): для inlay hints «выведенный тип».</summary>
    public IReadOnlyList<NavigationSymbol> UntypedDeclarations { get; }

    public NavigationIndex(
        string? moduleName,
        IEnumerable<NavigationOccurrence> occurrences,
        IEnumerable<NavigationSymbol> declarations,
        IReadOnlySet<string>? derivedSourceRecords = null,
        IReadOnlyList<NavigationSymbol>? untypedDeclarations = null)
    {
        ModuleName = moduleName;
        _occurrences = occurrences.ToList();
        Declarations = declarations.ToList();
        DerivedSourceRecords = derivedSourceRecords ?? new HashSet<string>();
        UntypedDeclarations = untypedDeclarations ?? Array.Empty<NavigationSymbol>();
    }

    /// <summary>Объявление без аннотации типа?</summary>
    public bool IsUntyped(NavigationSymbol symbol)
        => UntypedDeclarations.Any(d => d.SameSymbolAs(symbol));

    /// <summary>
    /// Вхождение под курсором (1-based line, 0-based col). При нескольких
    /// (вложенные диапазоны) побеждает самый узкий.
    /// </summary>
    public NavigationOccurrence? FindAt(int line, int col)
    {
        NavigationOccurrence? best = null;
        foreach (var o in _occurrences)
        {
            if (!AstQuery.SpanContains(o.Span, line, col)) continue;
            if (best is null || IsSmaller(o.Span, best.Span)) best = o;
        }
        return best;
    }

    /// <summary>Вхождения, ведущие на тот же символ.</summary>
    public IEnumerable<NavigationOccurrence> OccurrencesOf(NavigationSymbol symbol)
        => _occurrences.Where(o => o.Target.SameSymbolAs(symbol));

    private static bool IsSmaller(SourceSpan a, SourceSpan b)
    {
        var la = a.EndLine == a.Line ? a.EndColumn - a.Column : int.MaxValue;
        var lb = b.EndLine == b.Line ? b.EndColumn - b.Column : int.MaxValue;
        return la < lb;
    }
}

/// <summary>Результат подготовки переименования (F2): символ, все его вхождения
/// в модуле и текст ошибки, если переименование недопустимо.</summary>
public sealed record RenamePlan(
    NavigationSymbol? Symbol,
    IReadOnlyList<NavigationOccurrence> Occurrences,
    string? Error)
{
    public bool IsValid => Error is null && Symbol is not null;

    public static RenamePlan Fail(string error)
        => new(null, Array.Empty<NavigationOccurrence>(), error);
}

/// <summary>Общие для построителя индекса и запросов разборы имён.</summary>
internal static class NavigationLookup
{
    /// <summary>Квалифицированное имя Record'а из семантики (<c>Модуль.R</c>) →
    /// (модуль, простое имя). <c>Модуль</c> = <c>null</c> — имя без префикса.</summary>
    public static (string? Module, string Record) SplitRecordName(string qualified)
    {
        var dot = qualified.LastIndexOf('.');
        return dot > 0 ? (qualified[..dot], qualified[(dot + 1)..]) : (null, qualified);
    }

    /// <summary>Record по простому имени в AST модуля.</summary>
    public static RecordDeclAst? FindRecord(ModuleAst? module, string recordName)
        => module?.RecordsOrEmpty.FirstOrDefault(
            r => r.Name.Equals(recordName, StringComparison.OrdinalIgnoreCase));
}
