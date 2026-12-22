using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Semantics;

public enum SymbolKind {
    Variable,
    Parameter,
    Function,
    Record,
}

public sealed record Symbol(string Name, Type Type, SymbolKind Kind);

// Не sealed: NarrowScope (flow-analysis narrowing) наследуется и
// переопределяет TryDeclare — объявления новых переменных внутри
// narrow-ветки должны идти в родительский scope (function-scoped семантика 1С).
public class Scope
{
    private readonly Dictionary<string, Symbol> _symbols = new(StringComparer.OrdinalIgnoreCase);

    // P1-6: type-namespace (Records) отделён от value-namespace (переменные,
    // параметры, методы). Как в TS/Rust: `interface Point {}` + `function Point()`
    // не конфликтуют, а `Новый Point(...)` / `ЭтоТипЗнч(X, Point)` однозначно
    // указывают в type-namespace.
    private readonly Dictionary<string, Symbol> _types = new(StringComparer.OrdinalIgnoreCase);

    public Scope? Parent { get; }

    public Scope(Scope? parent = null) { Parent = parent; }

    public virtual bool TryDeclare(string name, Type type, SymbolKind kind)
        => _symbols.TryAdd(name, new Symbol(name, type, kind));

    /// <summary>
    /// P1-6: объявление имени типа (Record) в type-namespace. Не конфликтует с
    /// одноимёнными переменной/параметром/методом.
    /// </summary>
    public virtual bool TryDeclareType(string name, Type type)
        => _types.TryAdd(name, new Symbol(name, type, SymbolKind.Record));

    /// <summary>P1-6: поиск имени типа (Record) по цепочке scope'ов.</summary>
    public Symbol? LookupType(string name)
        => _types.TryGetValue(name, out var s) ? s : Parent?.LookupType(name);

    /// <summary>P1-6: имя типа, объявленное непосредственно в этом scope.</summary>
    public Symbol? LookupTypeLocal(string name)
        => _types.TryGetValue(name, out var s) ? s : null;

    /// <summary>Все имена типов, объявленные непосредственно в этом scope.</summary>
    public IEnumerable<Symbol> AllTypes() => _types.Values;

    /// <summary>
    /// Перезаписывает символ в этом scope (в отличие от <see cref="TryDeclare"/>).
    /// Нужно для flow-analysis narrowing: внутри <c>Если ЭтоТипЗнч(X, T) Тогда</c>
    /// переменная <c>X</c> временно сужается до <c>T</c> в дочернем scope.
    /// </summary>
    public void Shadow(string name, Type type, SymbolKind kind)
        => _symbols[name] = new Symbol(name, type, kind);

    public Symbol? Lookup(string name)
        => _symbols.TryGetValue(name, out var s) ? s : Parent?.Lookup(name);

    /// <summary>
    /// Символ, объявленный непосредственно в этом scope (без parent'ов).
    /// Нужен, когда символы разных видов ищутся по отдельности: в 1С
    /// одноимённые переменная и метод модуля не конфликтуют (P4-25).
    /// </summary>
    public Symbol? LookupLocal(string name)
        => _symbols.TryGetValue(name, out var s) ? s : null;

    /// <summary>Все символы, объявленные непосредственно в этом scope (без parent'ов).</summary>
    public IEnumerable<Symbol> AllSymbols() => _symbols.Values;
}

/// <summary>
/// Дочерний scope для flow-analysis narrowing. Переопределяет <see cref="TryDeclare"/>:
/// объявления новых переменных идут в <see cref="Scope.Parent"/>, как если бы
/// narrowing-scope'а не было. Это сохраняет function-scoped семантику 1С —
/// <c>Y = 5</c> внутри <c>Если ЭтоТипЗнч(X, T) Тогда</c> добавляет <c>Y</c> в
/// function-scope, а не в narrowing-ветку.
///
/// <see cref="Scope.Shadow"/> работает локально (в словаре этого scope) —
/// это и есть сужение. <see cref="Scope.Lookup"/> идёт по цепочке:
/// сначала shadow'енный тип, потом parent.
/// </summary>
public sealed class NarrowScope : Scope
{
    public NarrowScope(Scope parent) : base(parent) { }

    public override bool TryDeclare(string name, Type type, SymbolKind kind)
        => Parent is not null
            ? Parent.TryDeclare(name, type, kind)
            : base.TryDeclare(name, type, kind);

    public override bool TryDeclareType(string name, Type type)
        => Parent is not null
            ? Parent.TryDeclareType(name, type)
            : base.TryDeclareType(name, type);
}
