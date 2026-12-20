using TypedBsl.Compiler.Semantics.Types;

namespace TypedBsl.Compiler.Semantics;

/// <summary>
/// P2-15h: Record'ы модуля, построенные семантикой (имя → <see cref="RecordType"/>
/// с полями и методами).
///
/// Заполняется <c>SemanticAnalyzePass</c> из <c>SemanticAnalyzer.ModuleRecords</c>,
/// читается lowering-проходом <c>RecordAliasMaterializePass</c>: у именованного
/// производного Record'а (<c>Рекорд Полный = Расширить&lt;...&gt;</c>) поля
/// известны только семантике, а кодогенератору нужны их имена (хелпер
/// конструктора и список ключей <c>Новый Структура(...)</c>).
/// </summary>
public sealed class ModuleRecordTypes
{
    public ModuleRecordTypes(IReadOnlyDictionary<string, RecordType> byName)
        => ByName = byName;

    public IReadOnlyDictionary<string, RecordType> ByName { get; }

    public RecordType? Get(string name)
        => ByName.TryGetValue(name, out var r) ? r : null;
}
