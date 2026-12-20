using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.Tests.Compilation;

/// <summary>
/// P5-22: невалидный код — AstBuilder / SemanticAnalyzer должны выживать.
/// ANTLR DefaultErrorStrategy восстанавливается (missing tokens), но не
/// гарантирует валидные узлы; AstBuilder должен терпеть null/partial.
/// </summary>
public class ErrorRecoveryTests
{
    private static (ModuleAst? Ast, IReadOnlyList<ParseError> ParseErrors) TryBuild(string source)
    {
        var parse = new BslParserService().Parse(source);
        try
        {
            var ast = new AstBuilder().Build(parse.Tree);
            return (ast, parse.Errors);
        }
        catch
        {
            return (null, parse.Errors);
        }
    }

    private static T? FindFirst<T>(AstNode node) where T : AstNode
    {
        if (node is T t) return t;
        foreach (var child in AstQuery.ChildrenOf(node))
            if (FindFirst<T>(child) is { } found) return found;
        return null;
    }

    // ───────────── Trailing dot ─────────────

    [Fact]
    public void Trailing_Dot_In_Assignment()
    {
        var (ast, _) = TryBuild("""
        Функция F()
            X = Справочники.
        КонецФункции
        """);
        Assert.NotNull(ast);   // AstBuilder не упал
    }

    [Fact]
    public void Trailing_Dot_In_Call_Statement_Marks_Call_Incomplete()
    {
        // `Модуль.` — callStatement с incompleteAccess: AstBuilder помечает
        // синтетический CallExprAst флагом Incomplete, чтобы семантика не
        // считала его вызовом (иначе P2-13 — «функция 'Модуль' не найдена»).
        var (ast, _) = TryBuild("""
        Функция F()
            Модуль.
        КонецФункции
        """);
        Assert.NotNull(ast);
        var call = FindFirst<CallStmtAst>(ast!)!.Call;
        Assert.True(call.Incomplete);
        Assert.Empty(call.Arguments);
        Assert.IsType<IdentifierExprAst>(call.Target);
    }

    [Fact]
    public void Normal_Call_Statement_Is_Not_Incomplete()
    {
        var (ast, _) = TryBuild("""
        Функция F()
            Модуль.Метод();
        КонецФункции
        """);
        Assert.NotNull(ast);
        var call = FindFirst<CallStmtAst>(ast!)!.Call;
        Assert.False(call.Incomplete);
        Assert.IsType<MemberAccessExprAst>(call.Target);
    }

    [Fact]
    public void Trailing_Dot_In_Return()
    {
        var (ast, _) = TryBuild("""
        Функция F(): Число
            Возврат X.
        КонецФункции
        """);
        Assert.NotNull(ast);
    }

    // ───────────── Выбор incomplete ─────────────

    [Fact]
    public void Выбор_Without_Branches()
    {
        var (ast, _) = TryBuild("""
        Функция F()
            X = Выбор Y
            КонецВыбора;
        КонецФункции
        """);
        Assert.NotNull(ast);
    }

    [Fact]
    public void Выбор_Missing_Arrow()
    {
        var (ast, _) = TryBuild("""
        Функция F()
            X = Выбор Y
                Когда 0 = "a"
                Иначе => "b"
            КонецВыбора;
        КонецФункции
        """);
        Assert.NotNull(ast);
    }

    // ───────────── Функция без тела ─────────────

    [Fact]
    public void Function_Missing_Return_Type()
    {
        var (ast, _) = TryBuild("""
        Функция F():
        КонецФункции
        """);
        Assert.NotNull(ast);
    }

    [Fact]
    public void Function_Empty_Body()
    {
        var (ast, _) = TryBuild("""
        Функция F()
        КонецФункции
        """);
        Assert.NotNull(ast);
    }

    // ───────────── Незакрытые скобки ─────────────

    [Fact]
    public void Unclosed_Paren()
    {
        var (ast, _) = TryBuild("""
        Функция F(): Число
            Возврат СтрДлина("abc"
        КонецФункции
        """);
        Assert.NotNull(ast);
    }

    [Fact]
    public void Unclosed_String()
    {
        var (ast, _) = TryBuild("""
        Функция F()
            X = "abc
        КонецФункции
        """);
        Assert.NotNull(ast);
    }

    // ───────────── Невалидный statement ─────────────

    [Fact]
    public void Garbage_Statement()
    {
        var (ast, _) = TryBuild("""
        Функция F()
            X = 5;
            ??? ??? ???
            Y = 6;
        КонецФункции
        """);
        Assert.NotNull(ast);   // AstBuilder может вернуть AST с пропущенным statement
    }

    // ───────────── SemanticAnalyzer терпимость ─────────────

    [Fact]
    public void SemanticAnalyzer_Survives_Trailing_Dot()
    {
        var parse = new BslParserService().Parse("""
        Функция F()
            X = Справочники.
        КонецФункции
        """);
        var ast = new AstBuilder().Build(parse.Tree);
        var analyzer = new SemanticAnalyzer();
        var ex = Record.Exception(() => analyzer.Analyze(ast));
        Assert.Null(ex);
    }

    [Fact]
    public void SemanticAnalyzer_Survives_Incomplete_Выбор()
    {
        var parse = new BslParserService().Parse("""
        Функция F()
            X = Выбор Y
                Когда 0 = "a"
                Иначе => "b"
            КонецВыбора;
        КонецФункции
        """);
        var ast = new AstBuilder().Build(parse.Tree);
        var analyzer = new SemanticAnalyzer();
        var ex = Record.Exception(() => analyzer.Analyze(ast));
        Assert.Null(ex);
    }

    [Fact]
    public void LetStatement_Trailing_Dot_In_Type()
    {
        // `A: СправочникСсылка.` — ANTLR recovery создаёт letStatement
        // без typeExpr → Visit(null) → NRE (до фикса).
        var (ast, _) = TryBuild("""
    Функция F()
        A: СправочникСсылка. = 5;
    КонецФункции
    """);
        Assert.NotNull(ast);  // AstBuilder не упал
    }
}
