using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// Единственный критерий «block-лямбда — Процедура или Функция» (B-2, порт
/// zod-1c).
///
/// В системе типов TypedBSL отдельного «процедурного» типа нет: процедура —
/// это функция с возвратом <c>Неопределено</c>. Платформа же 1С не принимает
/// в <c>Процедуре</c> оператор <c>Возврат &lt;выражение&gt;</c> («Процедуры не
/// могут возвращать значение»), поэтому helper block-лямбды — <c>Процедура</c>
/// только тогда, когда в её теле нет ни одного <c>Возврат &lt;значение&gt;;</c>
/// (рекурсивно, включая вложенные <c>Если</c>/циклы/<c>Попытка</c>). Во всех
/// остальных случаях helper — <c>Функция</c>: лямбда, чей «эффективный
/// возврат» — <c>Неопределено</c>, возвращает значение, как и любая другая.
///
/// Раньше «Процедура или Функция» выводилось из «эффективного возврата»
/// (<see cref="LambdaExprAst.Body"/>), а он не отличает void-лямбду от лямбды
/// с <c>Возврат Неопределено;</c> в теле — получался невалидный для 1С гибрид
/// <c>Процедура</c> с <c>Возврат Неопределено;</c> внутри.
///
/// Тот же признак использует семантика (флаг «тело функции» в
/// <c>SemanticAnalyzer.TypeOfLambda</c>): голый <c>Возврат;</c> в лямбде,
/// которая станет <c>Функцией</c>, — ошибка (как в функции), в void-лямбде
/// (<c>Процедура</c>) — норма.
/// </summary>
internal static class LambdaReturns
{
    /// <summary>
    /// Есть ли в теле block-лямбды оператор <c>Возврат &lt;значение&gt;;</c>.
    /// У expression-лямбды <see cref="LambdaExprAst.BlockBody"/> нет — она
    /// всегда возвращает значение, поэтому <c>false</c> здесь не значит «void».
    /// </summary>
    public static bool HasValueReturn(LambdaExprAst lam)
        => lam.BlockBody is not null && HasValueReturn(lam.BlockBody);

    /// <summary>
    /// Есть ли в блоке <c>Возврат &lt;значение&gt;;</c>. Обходятся только
    /// операторы: вложенная лямбда живёт в выражении, и её <c>Возврат</c>
    /// относится к ней самой, а не к внешней лямбде.
    /// </summary>
    public static bool HasValueReturn(BlockStmtAst block)
    {
        foreach (var stmt in block.Statements)
            if (StmtHasValueReturn(stmt)) return true;
        return false;
    }

    private static bool StmtHasValueReturn(StmtAst stmt) => stmt switch
    {
        ReturnStmtAst r => r.Value is not null,
        IfStmtAst i => HasValueReturn(i.ThenBody)
            || i.ElseIfs.Any(ei => HasValueReturn(ei.Body))
            || (i.ElseBody is not null && HasValueReturn(i.ElseBody)),
        WhileStmtAst w => HasValueReturn(w.Body),
        ForStmtAst f => HasValueReturn(f.Body),
        ForEachStmtAst fe => HasValueReturn(fe.Body),
        TryStmtAst t => HasValueReturn(t.TryBody) || HasValueReturn(t.ExceptBody),
        BlockStmtAst b => HasValueReturn(b),
        LabelStmtAst lbl => lbl.Inner is not null && StmtHasValueReturn(lbl.Inner),
        _ => false,
    };
}
