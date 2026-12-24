using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// BSL-совместимость экспортного API (R1: функциональные значения).
///
/// Скомпилированный модуль живёт в конфигурации 1С и вызывается не только из
/// кода TypedBSL, но и из обычного BSL. Функциональное значение из BSL не
/// передать: имени функции в позиции значения в языке 1С нет (<c>А.Удвоить</c>
/// без скобок — это вызов без параметров), а значение-структуру диспетчера
/// вручную не собрать. Поэтому экспортная функция с функциональным параметром
/// или возвратом — фактически «только для TypedBSL».
///
/// Диагностика — Warning (<see cref="LintRuleCodes.BslApiFunctionValue"/>):
/// автор библиотеки видит границу сразу и решает, нужен ли BSL-фасад
/// (функция принимает данные — код/имя правила — вместо функции-значения).
/// Тип определяется по синтаксической аннотации (<c>(…) => …</c> в любом
/// месте сигнатуры), поэтому проход не зависит от семантики и lowering'а.
/// Z8: <c>Псевдоним Правило = (Любое) =&gt; Любое</c> разворачивается по имени
/// (<c>Ф: Правило</c> — тот же функциональный тип, что и явная запись);
/// алиасы чужого модуля (<c>Модуль.Алиас</c>) не видны — проход идёт по AST
/// одного модуля, до `ProjectSymbolTable`.
/// </summary>
public static class BslApiLint
{
    public static IReadOnlyList<Diagnostic> Check(ModuleAst module)
    {
        var diagnostics = new List<Diagnostic>();

        var aliases = new Dictionary<string, AliasDeclAst>(StringComparer.OrdinalIgnoreCase);
        foreach (var a in module.AliasesOrEmpty)
            aliases[a.Name] = a;

        foreach (var f in module.Declarations)
        {
            if (!f.IsExport) continue;
            // Сгенерированные helper'ы (`__typedbsl_*`) — не авторский API.
            if (f.Name.StartsWith(GeneratedNames.Prefix, StringComparison.Ordinal)) continue;

            foreach (var p in f.Params)
            {
                if (!HasFunctionType(p.Type, aliases)) continue;
                diagnostics.Add(new Diagnostic(p.Span,
                    $"{Subject(f)} принимает функциональное значение (параметр '{p.Name}'): " +
                    "из обычного BSL такой вызов не записать — функцию-значение нельзя " +
                    "передать по имени. Добавьте BSL-обёртку, принимающую данные " +
                    "(код/имя правила), или уберите 'Экспорт'.",
                    DiagnosticSeverity.Warning, LintRuleCodes.BslApiFunctionValue));
            }

            if (HasFunctionType(f.ReturnType, aliases))
            {
                diagnostics.Add(new Diagnostic(f.Span,
                    $"{Subject(f)} возвращает функциональное значение: из обычного BSL " +
                    "его нельзя вызвать — только внутри кода TypedBSL. Добавьте BSL-обёртку, " +
                    "возвращающую данные, или уберите 'Экспорт'.",
                    DiagnosticSeverity.Warning, LintRuleCodes.BslApiFunctionValue));
            }
        }

        return diagnostics;
    }

    private static string Subject(FuncDeclAst f)
        => $"{(f.IsFunction ? "Экспортная функция" : "Экспортная процедура")} '{f.Name}'";

    /// <summary>
    /// Есть ли <c>(…) =&gt; …</c> в типе (в т.ч. внутри <c>Массив&lt;…&gt;</c>, union,
    /// структуры, через <c>Псевдоним</c>).
    /// <paramref name="expanding"/> — раскрываемые сейчас алиасы (прямые циклы уже
    /// ловит семантика, здесь важно не зациклиться), <paramref name="typeParams"/> —
    /// параметры типа раскрываемого generic-алиаса: одноимённый <c>NamedTypeRef</c>
    /// в теле — это параметр, а не алиас модуля.
    /// </summary>
    private static bool HasFunctionType(
        TypeRef? type,
        IReadOnlyDictionary<string, AliasDeclAst> aliases,
        HashSet<string>? expanding = null,
        IReadOnlyCollection<string>? typeParams = null) => type switch
    {
        null => false,
        FunctionTypeRef => true,
        NamedTypeRef n => n.TypeArgsOrEmpty.Any(a => HasFunctionType(a, aliases, expanding, typeParams))
            || HasFunctionTypeThroughAlias(n, aliases, expanding, typeParams),
        UnionTypeRef u => u.Alternatives.Any(a => HasFunctionType(a, aliases, expanding, typeParams)),
        StructTypeRef s => s.Fields.Values.Any(v => HasFunctionType(v, aliases, expanding, typeParams)),
        _ => false,
    };

    private static bool HasFunctionTypeThroughAlias(
        NamedTypeRef n,
        IReadOnlyDictionary<string, AliasDeclAst> aliases,
        HashSet<string>? expanding,
        IReadOnlyCollection<string>? typeParams)
    {
        // `Модуль.Алиас` — чужой модуль: его алиасов в AST этого модуля нет.
        if (n.Name.Parts.Count != 1) return false;
        var name = n.Name.Parts[0];
        if (typeParams is not null && typeParams.Contains(name, StringComparer.OrdinalIgnoreCase))
            return false;
        if (!aliases.TryGetValue(name, out var alias)) return false;
        // Арность — забота семантики: `Правило<Число>` при алиасе без параметров
        // там уже ошибка, разворачивать тело «как попало» не нужно.
        if (n.TypeArgsOrEmpty.Count != alias.GenericParamsOrEmpty.Count) return false;

        expanding ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (!expanding.Add(name)) return false;
        try
        {
            var inner = alias.GenericParamsOrEmpty;
            IReadOnlyCollection<string>? innerParams =
                inner.Count == 0 ? typeParams
                : typeParams is null ? inner
                : typeParams.Concat(inner).ToList();
            return HasFunctionType(alias.Type, aliases, expanding, innerParams);
        }
        finally
        {
            expanding.Remove(name);
        }
    }
}
