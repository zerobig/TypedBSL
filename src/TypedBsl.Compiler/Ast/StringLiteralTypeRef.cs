using TypedBsl.Compiler.Semantics.Analysis;
namespace TypedBsl.Compiler.Ast;

/// <summary>
/// P2-15g: строковый литерал в позиции типа — имя поля в конструкторах
/// производных Record'ов: <c>БезПолей&lt;Point, "А"&gt;</c>,
/// <c>ТолькоПоля&lt;Point, "А", "Б"&gt;</c>.
///
/// Типом сам по себе не является: в обычной аннотации
/// (<c>Перем X: "А"</c>) семантика выдаёт диагностику. Значение хранится без
/// кавычек и с раскрытыми удвоенными кавычками (<c>""</c> → <c>"</c>).
/// </summary>
public sealed record StringLiteralTypeRef(SourceSpan Span, string Value) : TypeRef(Span);
