using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// P2-10: параметры типа helper'а метода Record'а.
///
/// Метод Record'а разворачивается в helper-функцию модуля
/// (<c>RecordDesugarPass</c>), а у функции модуля нет «своего» Record'а, от
/// которого можно было бы унаследовать параметры типа. Поэтому helper
/// объявляется обобщённым — от параметров типа Record'а и параметров типа
/// самого метода:
///
///   Рекорд Box&lt;T&gt;(Value: T)
///       Функция Get&lt;U&gt;(Default: U): T
///           Возврат this.Value;
///       КонецФункции
///   КонецРекорда
///
///   ↓
///
///   Функция __typedbsl_record_Box_Get&lt;T, U&gt;(__this, Default) …
///
/// Первый параметр helper'а типизируется инстансом схемы (<c>Box&lt;T&gt;</c>), так
/// что вывод типа-параметра из фактического аргумента (<c>Box&lt;Число&gt;</c>) даёт
/// <c>T = Число</c> — как у обычной generic-функции (<c>Читать&lt;T&gt;(С: Схема&lt;T&gt;)</c>).
///
/// Единственное ограничение: параметр типа метода не может называться так же,
/// как параметр типа Record'а — в helper'е это был бы один и тот же параметр, и
/// смысл потерялся бы (ошибка компиляции, см. <see cref="HasCollision"/>).
/// </summary>
public static class RecordMethodGenerics
{
    /// <summary>
    /// Параметр типа метода совпадает с параметром типа Record'а? Тогда helper
    /// не генерируется, а семантика сообщает ошибку.
    /// </summary>
    public static bool HasCollision(RecordDeclAst rec, FuncDeclAst method)
    {
        if (rec.GenericParamsOrEmpty.Count == 0 || method.GenericParamsOrEmpty.Count == 0)
            return false;
        var recordParams = new HashSet<string>(rec.GenericParamsOrEmpty, StringComparer.Ordinal);
        return method.GenericParamsOrEmpty.Any(recordParams.Contains);
    }

    /// <summary>
    /// Параметры типа helper'а: сначала параметры Record'а, затем параметры
    /// метода. <c>null</c> — параметров нет вовсе (обычный не-generic Record и
    /// не-generic метод) — helper остаётся обычной функцией.
    /// </summary>
    public static IReadOnlyList<string>? Parameters(RecordDeclAst rec, FuncDeclAst method)
    {
        var recordParams = rec.GenericParamsOrEmpty;
        var methodParams = method.GenericParamsOrEmpty;
        if (recordParams.Count == 0) return method.GenericParams;
        if (methodParams.Count == 0) return rec.GenericParams;
        var merged = new List<string>(recordParams.Count + methodParams.Count);
        merged.AddRange(recordParams);
        merged.AddRange(methodParams);
        return merged;
    }

    /// <summary>
    /// Bounds параметров типа helper'а: Record'а + метода (коллизия имён
    /// запрещена — <see cref="HasCollision"/>). <c>null</c> — ни одного bound'а.
    /// </summary>
    public static IReadOnlyDictionary<string, TypeRef>? Bounds(RecordDeclAst rec, FuncDeclAst method)
    {
        var recordBounds = rec.GenericParamBoundsOrEmpty;
        var methodBounds = method.GenericParamBoundsOrEmpty;
        if (recordBounds.Count == 0) return method.GenericParamBounds;
        if (methodBounds.Count == 0) return rec.GenericParamBounds;
        var merged = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        foreach (var (name, bound) in recordBounds) merged[name] = bound;
        foreach (var (name, bound) in methodBounds) merged[name] = bound;
        return merged;
    }

    /// <summary>Текст диагностики коллизии имён параметров типа.</summary>
    public static string CollisionMessage(RecordDeclAst rec, FuncDeclAst method)
    {
        var clash = method.GenericParamsOrEmpty
            .First(p => rec.GenericParamsOrEmpty.Contains(p, StringComparer.Ordinal));
        return $"Record '{rec.Name}': параметр типа метода '{method.Name}' — '<{clash}>' — " +
               "совпадает с параметром типа Record'а — переименуйте один из них.";
    }
}
