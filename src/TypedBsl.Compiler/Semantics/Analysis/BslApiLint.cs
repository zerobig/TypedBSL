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
/// </summary>
public static class BslApiLint
{
    public static IReadOnlyList<Diagnostic> Check(ModuleAst module)
    {
        var diagnostics = new List<Diagnostic>();

        foreach (var f in module.Declarations)
        {
            if (!f.IsExport) continue;
            // Сгенерированные helper'ы (`__typedbsl_*`) — не авторский API.
            if (f.Name.StartsWith(GeneratedNames.Prefix, StringComparison.Ordinal)) continue;

            foreach (var p in f.Params)
            {
                if (!HasFunctionType(p.Type)) continue;
                diagnostics.Add(new Diagnostic(p.Span,
                    $"{Subject(f)} принимает функциональное значение (параметр '{p.Name}'): " +
                    "из обычного BSL такой вызов не записать — функцию-значение нельзя " +
                    "передать по имени. Добавьте BSL-обёртку, принимающую данные " +
                    "(код/имя правила), или уберите 'Экспорт'.",
                    DiagnosticSeverity.Warning, LintRuleCodes.BslApiFunctionValue));
            }

            if (HasFunctionType(f.ReturnType))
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

    /// <summary>Есть ли <c>(…) =&gt; …</c> в типе (в т.ч. внутри <c>Массив&lt;…&gt;</c>, union, структуры).</summary>
    private static bool HasFunctionType(TypeRef? type) => type switch
    {
        null => false,
        FunctionTypeRef => true,
        NamedTypeRef n => n.TypeArgsOrEmpty.Any(HasFunctionType),
        UnionTypeRef u => u.Alternatives.Any(HasFunctionType),
        StructTypeRef s => s.Fields.Values.Any(HasFunctionType),
        _ => false,
    };
}
