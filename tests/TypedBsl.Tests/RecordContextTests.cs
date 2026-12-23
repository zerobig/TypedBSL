using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class RecordContextTests
{
    private static CodegenResult RunCode(string source, ModuleKind kind = ModuleKind.Server, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict, moduleKind: kind);
        if (pipeline.HasErrors)
            return new CodegenResult("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(
            pipeline.FinalModule, emitDirectives: kind.EmitsDirectives());
        return new CodegenResult(cg.Code,
            pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source, ModuleKind kind = ModuleKind.Server, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict, moduleKind: kind).Diagnostics;
    }

    private static string N(string s) => s.Replace("\r\n", "\n");

    // ───────────── Constructor per-context ─────────────

    [Fact]
    public void Server_Record_Helper_Only()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число);
        &НаСервере
        Функция Тест(): Point
            Возврат Новый Point(1, 2);
        КонецФункции
        """, ModuleKind.Server);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаСервере\nФункция __typedbsl_record_Point(X, Y)", code);
        Assert.DoesNotContain("__typedbsl_record_Point_client", code);
    }

    [Fact]
    public void Client_Record_Helper_Has_AtClient()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число);
        &НаКлиенте
        Функция Тест(): Point
            Возврат Новый Point(1, 2);
        КонецФункции
        """, ModuleKind.Server);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_record_Point_client(X, Y)", code);
        Assert.Contains("Возврат __typedbsl_record_Point_client(1, 2);", code);
    }

    [Fact]
    public void Both_Contexts_Two_Helpers()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число);
        &НаСервере
        Функция С(): Point
            Возврат Новый Point(1, 2);
        КонецФункции
        &НаКлиенте
        Функция К(): Point
            Возврат Новый Point(3, 4);
        КонецФункции
        """, ModuleKind.Server);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("Функция __typedbsl_record_Point(X, Y)", code);
        Assert.Contains("Функция __typedbsl_record_Point_client(X, Y)", code);
        Assert.Contains("Возврат __typedbsl_record_Point(1, 2);", code);
        Assert.Contains("Возврат __typedbsl_record_Point_client(3, 4);", code);
    }

    [Fact]
    public void Unused_Record_Helper_Still_Emitted()
    {
        // Helper генерится даже для неиспользуемых Record'ов, чтобы пользователь
        // видел результат объявления без создания экземпляра. Мёртвый код —
        // осознанный компромисс в пользу предсказуемости UX.
        var r = RunCode("""
    Record Point(X: Число, Y: Число);
    Record Unused(Z: Число);
    &НаСервере
    Функция Тест(): Point
        Возврат Новый Point(1, 2);
    КонецФункции
    """, ModuleKind.Server);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));

        // Оба helper'а есть
        Assert.Contains("__typedbsl_record_Point(X, Y)", r.Code);
        Assert.Contains("__typedbsl_record_Unused(Z)", r.Code);
    }

    // ───────────── Client method calls blocked ─────────────

    [Fact]
    public void Client_Method_Call_Uses_Client_Helper()
    {
        // R5: метод Record'а вызывается из клиента через клиентский вариант
        // helper'а (как конструктор — `…_client`), а не ошибкой.
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда

        &НаКлиенте
        Функция Тест(): Число
            P = Новый Point(1, 2);
            Возврат P.Sum();
        КонецФункции
        """, ModuleKind.Server);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("Возврат __typedbsl_record_Point_Sum_client(P);", code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_record_Point_Sum_client(__this)", code);
    }

    [Fact]
    public void Client_Method_Chain_Clones_Nested_Helpers()
    {
        // Метод, вызывающий другой метод: клиентская копия транзитивно
        // переводит вложенный вызов на клиентский helper.
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
            Функция DoubleSum(): Число
                Возврат this.Sum() * 2;
            КонецФункции
        КонецРекорда

        &НаКлиенте
        Функция Тест(): Число
            P = Новый Point(1, 2);
            Возврат P.DoubleSum();
        КонецФункции
        """, ModuleKind.Server);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("Функция __typedbsl_record_Point_DoubleSum_client(__this)", code);
        Assert.Contains("Функция __typedbsl_record_Point_Sum_client(__this)", code);
        Assert.Contains(
            "__typedbsl_record_Point_Sum_client(__this) * 2", code);
    }

    [Fact]
    public void Both_Contexts_Method_Calls_Two_Helpers()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда

        &НаСервере
        Функция С(): Число
            P = Новый Point(1, 2);
            Возврат P.Sum();
        КонецФункции

        &НаКлиенте
        Функция К(): Число
            P = Новый Point(3, 4);
            Возврат P.Sum();
        КонецФункции
        """, ModuleKind.Server);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("Возврат __typedbsl_record_Point_Sum(P);", code);
        Assert.Contains("Возврат __typedbsl_record_Point_Sum_client(P);", code);
    }

    [Fact]
    public void Client_Method_Call_Is_Allowed_In_Client_Only_Module()
    {
        // Общий клиентский модуль: только клиентский контекст — клиентский
        // helper метода эмитится с директивой &НаКлиенте и без ошибок.
        var diags = Analyze("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда

        Функция Тест(): Число
            P = Новый Point(1, 2);
            Возврат P.Sum();
        КонецФункции
        """, ModuleKind.Client);
        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Server_Method_Call_Works()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда

        &НаСервере
        Функция Тест(): Число
            P = Новый Point(1, 2);
            Возврат P.Sum();
        КонецФункции
        """, ModuleKind.Server);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
    }

    // ───────────── Reserved names ─────────────

    [Fact]
    public void User_Function_Named_Invoke_Is_Error()
    {
        var diags = Analyze("""
        Функция __typedbsl_invoke(X: Число): Число
            Возврат X;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("зарезервировано компилятором"));
    }
}
