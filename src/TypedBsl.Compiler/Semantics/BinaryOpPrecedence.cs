using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics;

/// <summary>
/// Приоритеты бинарных операторов BSL/1С. Совпадают с C#/TS для этих
/// операторов, что делает язык предсказуемым для разработчиков,
/// приходящих из современных языков.
///
/// Уровни (чем выше число — тем выше приоритет):
///   5: * / %                       (мультипликативные)
///   4: + -                         (аддитивные)
///   3: = &lt;&gt; &lt; &gt; &lt;= &gt;= (сравнения)
///   2: И                           (логическое И)
///   1: ИЛИ                         (логическое ИЛИ)
///   0: ??                          (значение по умолчанию — ниже ИЛИ, как в C#:
///                                   `А ИЛИ Б ?? В` = `(А ИЛИ Б) ?? В`)
///
/// Все бинарные операторы лево-ассоциативны.
/// Унарные операторы (НЕ, -унарный, +унарный) — приоритет выше всех
/// бинарных, обрабатываются в <c>AstBuilder.VisitMember</c> до
/// <c>VisitExpression</c>, в этой таблице не участвуют.
/// </summary>
public static class BinaryOpPrecedence
{
    public static int Get(BinaryOp op) => op switch
    {
        BinaryOp.Mul or BinaryOp.Div or BinaryOp.Mod => 5,
        BinaryOp.Add or BinaryOp.Sub => 4,
        BinaryOp.Eq or BinaryOp.Neq
            or BinaryOp.Lt or BinaryOp.Gt
            or BinaryOp.Lte or BinaryOp.Gte => 3,
        BinaryOp.And => 2,
        BinaryOp.Or => 1,
        BinaryOp.Coalesce => 0,
        _ => 0,
    };
}
