using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// P2-15h: материализует поля именованных производных Record'ов
/// (<c>Рекорд Полный = Расширить&lt;Данные, {Цвет: Строка}&gt;</c>).
///
/// У такой записи поля вычисляет семантика (выражение типа справа), а
/// кодогенератору нужны их имена: хелпер-конструктор
/// <c>__typedbsl_record_Полный(Ссылка, Цвет)</c> и список ключей
/// <c>Новый Структура("__typedbsl_type, Ссылка, Цвет", ...)</c>.
///
/// Проход заменяет объявление-алиас обычным <see cref="RecordDeclAst"/> с
/// синтетическими полями (<c>Type: null</c> — типы уже проверены семантикой,
/// дальше lowering'у и кодогенерации нужны только имена). AST после семантики
/// повторно не анализируется, поэтому пустой тип поля безопасен.
///
/// Идёт сразу после <c>SemanticAnalyzePass</c> (как и остальные lowering'и —
/// пропускается, если семантика уже дала Error).
/// </summary>
public sealed class RecordAliasMaterializePass : ILoweringPass
{
    public string Name => "Record Alias Materialize";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var records = context.Get<ModuleRecordTypes>();
        if (records is null || !module.RecordsOrEmpty.Any(r => r.IsAlias))
            return new PassResult(module, Array.Empty<Diagnostic>());

        var newRecords = new List<RecordDeclAst>(module.RecordsOrEmpty.Count);
        foreach (var r in module.RecordsOrEmpty)
        {
            if (!r.IsAlias)
            {
                newRecords.Add(r);
                continue;
            }

            // Не нашли — семантика уже отчиталась (или запись без схемы,
            // например ошибка в правой части): оставляем как есть.
            if (records.Get(r.Name) is not { } rt)
            {
                newRecords.Add(r);
                continue;
            }

            var fields = rt.Fields
                .Select(f => new ParamAst(
                    r.Span, f.Name, Type: null, DefaultValue: null, ByVal: false))
                .ToList();
            newRecords.Add(r with { Fields = fields });
        }

        return new PassResult(module with { Records = newRecords },
            Array.Empty<Diagnostic>());
    }
}
