using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Query;
using Xunit;

/// <summary>
/// P1-6: Record'ы и значения (переменные, параметры, функции) — <b>разные</b>
/// пространства имён, как <c>interface Point {}</c> + <c>function Point()</c>
/// в TypeScript/Rust. Одноимённые <c>Рекорд X</c> и <c>Функция X()</c> /
/// <c>Перем X</c> / параметр <c>X</c> в модуле сосуществуют: в позиции типа
/// (<c>Z: X</c>, <c>Новый X(…)</c>, <c>ЭтоТипЗнч(v, X)</c>) берётся Record,
/// в позиции значения — переменная/функция.
/// </summary>
public class RecordNamespaceTests
{
    private static ModuleAst Parse(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        return new AstBuilder().Build(parse.Tree);
    }

    private static (string Code, IReadOnlyList<Diagnostic> Diags) Compile(string source)
    {
        var module = Parse(source);
        var pipeline = CompilationPipeline.CreateDefault().Run(module, isStrict: true);
        if (pipeline.HasErrors)
            return ("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(pipeline.FinalModule, emitDirectives: true);
        return (cg.Code, pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    // ───────────── Record + функция ─────────────

    [Fact]
    public void Record_And_Function_Same_Name_Coexist()
    {
        var (code, diags) = Compile("""
        Рекорд X(A: Число)
        КонецРекорда

        Функция X(): Число
            Возврат 1;
        КонецФункции

        Функция F(): Число
            P: X = Новый X(5);
            Возврат X() + P.A;
        КонецФункции
        """);

        Assert.Empty(diags.Where(d => d.Severity == DiagnosticSeverity.Error));
        // Оба имени в одном BSL-модуле не конфликтуют: конструктор Record'а —
        // `__typedbsl_record_X`, функция — `X`.
        Assert.Contains("Функция X()", code);
        Assert.Contains("__typedbsl_record_X(", code);
    }

    // ───────────── Record + переменная модуля ─────────────

    [Fact]
    public void Module_Variable_After_Record_Is_Parsed()
    {
        var m = Parse("""
        Рекорд Z(A: Число)
        КонецРекорда
        Перем Z;
        """);

        Assert.Single(m.RecordsOrEmpty);
        Assert.Contains(m.Variables, v => v.Name == "Z");
    }

    [Fact]
    public void Record_And_Module_Variable_Same_Name_Coexist()
    {
        var (_, diags) = Compile("""
        Рекорд Y(A: Число)
        КонецРекорда
        Перем Y: Число;

        Функция F(): Число
            P: Y = Новый Y(5);
            Y = P.A;
            Возврат Y;
        КонецФункции
        """);

        Assert.Empty(diags.Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    // ───────────── Record + параметр ─────────────


    [Fact]
    public void Record_And_Parameter_Same_Name_Coexist()
    {
        var (_, diags) = Compile("""
        Рекорд T(A: Число)
        КонецРекорда

        Функция F(T: Число): Число
            P: T = Новый T(5);
            Возврат T + P.A;
        КонецФункции
        """);

        Assert.Empty(diags.Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    // ───────────── Record в позиции типа не затеняется значением ─────────────

    [Fact]
    public void EtoTipZnch_Prefers_Record_Over_Same_Named_Variable()
    {
        var (_, diags) = Compile("""
        Рекорд Точка(A: Число)
        КонецРекорда

        Перем Точка: Массив;

        Функция F(V: Точка | Неопределено): Число
            Если ЭтоТипЗнч(V, Точка) Тогда
                Возврат V.A;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);

        Assert.Empty(diags.Where(d => d.Severity == DiagnosticSeverity.Error));
    }

    // ───────────── Cross-module: одинаковые имена функции и Record ─────────────

    private static ProjectContext MakeProject(params (string Name, string Source)[] modules)
    {
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        foreach (var m in modules)
        {
            var ast = Parse(m.Source) with { ModuleName = m.Name };
            ctx.AddModule(new ModuleInfo(m.Name, "/tmp/" + m.Name, ModuleKind.ServerCommon, ast));
        }
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));
        return ctx;
    }

    [Fact]
    public void CrossModule_Same_Name_Function_And_Record_Resolve_By_Position()
    {
        var ctx = MakeProject(
            ("A", """
            Рекорд X(A: Число) Экспорт;
            Функция X(): Число Экспорт
                Возврат 1;
            КонецФункции
            """),
            ("B", """
            Процедура Тест()
                P = Новый A.X(5);
                N: Число = P.A + A.X();
            КонецПроцедуры
            """));

        var module = ctx.ByName["B"].Ast;
        var pipeline = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true, project: ctx);
        Assert.False(pipeline.HasErrors, string.Join("; ", pipeline.Diagnostics));
    }

    // ───────────── LSP: semantic tokens ─────────────

    [Fact]
    public void SemanticTokens_Record_Name_In_Value_Position_Is_Type()
    {
        var module = Parse("""
        Рекорд Точка(A: Число)
        КонецРекорда

        Функция F(V: Точка | Неопределено)
            Если ЭтоТипЗнч(V, Точка) Тогда
                Возврат;
            КонецЕсли;
        КонецФункции
        """);
        var tokens = new TypeInfoProvider(module).GetSemanticTokens();

        // line 4 (0-based): "    Если ЭтоТипЗнч(V, Точка) Тогда"
        //   Точка — аргумент-тип, col 22 → type
        var t = tokens.FirstOrDefault(x => x.Line == 4 && x.StartChar == 22);
        Assert.NotNull(t);
        Assert.Equal(SemanticTokens.Type, t!.TokenType);
    }
}

