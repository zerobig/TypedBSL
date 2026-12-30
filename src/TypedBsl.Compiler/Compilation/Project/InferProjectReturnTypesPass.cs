using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// P4-24a: вывод типов возврата <c>Экспорт</c>-функций без явной аннотации
/// <b>через границу модуля</b>. Идёт после <see cref="BuildProjectSymbolsPass"/>
/// (таблица символов уже собрана и установлена в
/// <see cref="ProjectContext.Symbols"/> — иначе тихий анализ модулей не видел бы
/// чужих экспортных функций) и до семантического анализа модулей: тот тогда
/// получает в таблице уже настоящий тип вместо <c>Unknown</c>.
///
/// Вся работа — в <see cref="ProjectSymbolTable.InferReturnTypes"/>. Проход
/// тихий: диагностик не даёт (ошибки тел модулей выдаст их обычный
/// семантический анализ).
/// </summary>
public sealed class InferProjectReturnTypesPass : IProjectPass
{
    public string Name => "Infer Return Types";

    public ProjectPassResult Run(ProjectContext context)
    {
        context.Symbols?.InferReturnTypes(context);
        return new ProjectPassResult(Array.Empty<Diagnostic>());
    }
}
