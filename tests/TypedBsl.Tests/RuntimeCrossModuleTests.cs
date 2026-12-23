using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class RuntimeCrossModuleTests
{
    /// <summary>
    /// Прогоняет один модуль через lowering в runtime-режиме и проверяет код.
    /// </summary>
    private static CodegenResult RunModule(
        string source,
        string moduleName,
        ModuleKind kind,
        ProjectContext? project,
        string? dispatcherModuleName)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree) with { ModuleName = moduleName };

        var pipeline = CompilationPipeline.CreateDefault().Run(
            module, isStrict: true, moduleKind: kind,
            project: project, dispatcherModuleName: dispatcherModuleName);
        if (pipeline.HasErrors)
            return new CodegenResult("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(
            pipeline.FinalModule,
            emitDirectives: kind.EmitsDirectives(),
            dispatcherModuleName: dispatcherModuleName);
        return new CodegenResult(cg.Code,
            pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    private static string N(string s) => s.Replace("\r\n", "\n");

    // ───────────── Межмодульная функция высшего порядка без runtime — ошибка (как раньше) ─────────────

    [Fact]
    public void CrossModule_HoF_Without_Dispatcher_Is_Error()
    {
        var (ctx, _) = MakeProject(new[]
        {
            ("A", "Функция Применить(Ф: (Число) => Число, X: Число): Число Экспорт Возврат Ф(X); КонецФункции"),
            ("B", """
            Функция Тест(): Число
                Перем R: Число;
                R = A.Применить(x => x * 2, 5);
                Возврат R;
            КонецФункции
            """),
        });

        var bAst = ctx.ByName["B"].Ast;
        var result = CompilationPipeline.CreateDefault().Run(
            bAst, isStrict: true, project: ctx, dispatcherModuleName: null);

        Assert.Contains(result.Diagnostics, d =>
            d.Message.Contains("Межмодульная функция высшего порядка"));
    }

    // ───────────── Межмодульная функция высшего порядка с runtime — OK ─────────────

    [Fact]
    public void CrossModule_HoF_With_Dispatcher_Compiles()
    {
        var (ctx, _) = MakeProject(new[]
        {
            ("A", "Функция Применить(Ф: (Число) => Число, X: Число): Число Экспорт Возврат Ф(X); КонецФункции"),
            ("B", """
            Функция Тест(): Число
                Перем R: Число;
                R = A.Применить(x => x * 2, 5);
                Возврат R;
            КонецФункции
            """),
        });

        var bAst = ctx.ByName["B"].Ast;
        var pipeline = CompilationPipeline.CreateDefault().Run(
            bAst, isStrict: true, project: ctx,
            dispatcherModuleName: GeneratedNames.ServerRuntimeModuleName);

        Assert.False(pipeline.HasErrors, string.Join("; ", pipeline.Diagnostics));
        Assert.DoesNotContain(pipeline.Diagnostics, d => d.Message.Contains("Межмодульная функция высшего порядка"));
    }

    [Fact]
    public void CrossModule_HoF_Qualified_Works_When_Dispatcher_Present()
    {
        var (ctx, _) = MakeProject(new[]
        {
        ("A", "Функция Применить(Ф: (Число) => Число, X: Число): Число Экспорт Возврат Ф(X); КонецФункции"),
        ("B", """
        Функция Тест(): Число
            Перем R: Число;
            R = A.Применить(x => x * 2, 5);
            Возврат R;
        КонецФункции
        """),
    });

        var bAst = ctx.ByName["B"].Ast;
        var result = RunModule(
            "Функция Тест(): Число Перем R: Число; R = A.Применить(x => x * 2, 5); Возврат R; КонецФункции",
            "B", ModuleKind.ServerCommon, ctx,
            GeneratedNames.ServerRuntimeModuleName);

        Assert.True(result.Success, string.Join("; ", result.Diagnostics));
        var code = N(result.Code);

        // Лямбда материализована с префиксом модуля-хозяина
        Assert.Contains("__typedbsl_make_lambda_B__0", code);
        Assert.Contains("Функция __typedbsl_make_lambda_B__0() Экспорт", code);
        Assert.Contains("Функция __typedbsl_lambda_B__0(__a_0) Экспорт", code);

        // Вызов A.Применить с материализованной лямбдой
        Assert.Contains("A.Применить(__typedbsl_make_lambda_B__0(), 5)", code);

        // В B invoke не появляется — это тело A.Применить (другой модуль),
        // и в этом тесте A через pipeline не прогоняется.
        Assert.DoesNotContain("__typedbsl_runtime_server.__typedbsl_invoke", code);
    }

    // ───────────── UFCS fix ─────────────

    [Fact]
    public void Ufcs_Does_Not_Desugar_Intrinsic_Via_Module()
    {
        // Коллекции — модуль, Преобразовать — интринсик. UFCS не должен
        // разворачивать, потому что Коллекции.Преобразовать — не доступ
        // к интринсику, а попытка вызвать метод модуля.
        var (ctx, _) = MakeProject(new[]
        {
            ("Коллекции", "Функция Удвоить(X: Число): Число Экспорт Возврат X * 2; КонецФункции"),
            ("B", """
            Функция Тест(): Массив
                Перем R: Массив;
                R = Коллекции.Преобразовать([1, 2], x => x * 2);
                Возврат R;
            КонецФункции
            """),
        });

        var result = RunModule(
            """
            Функция Тест(): Массив
                Перем R: Массив;
                R = Коллекции.Преобразовать([1, 2], x => x * 2);
                Возврат R;
            КонецФункции
            """,
            "B", ModuleKind.ServerCommon, ctx,
            GeneratedNames.ServerRuntimeModuleName);

        // Ожидаемо: UFCS не сработал → SemanticAnalyzer ругается
        // «Function 'Преобразовать' в модуле 'Коллекции' не экспортная»
        Assert.False(result.Success);
        Assert.Contains(result.Diagnostics, d =>
            d.Message.Contains("'Преобразовать' в модуле 'Коллекции' не экспортная"));
    }

    [Fact]
    public void Ufcs_Still_Desugars_On_Variable()
    {
        // Обратная совместимость: Перем-переменная, не модуль — UFCS работает
        var r = RunModule(
            "Функция Тест(): Массив Перем A: Массив; A = [1, 2]; Возврат A.Преобразовать(x => x * 2); КонецФункции",
            "B", ModuleKind.ServerCommon, project: null, dispatcherModuleName: null);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_map_0(", r.Code);
    }

    // ───────────── P2-5: вызов поля-функции Record'а из другого модуля ─────────────

    [Fact]
    public void CrossModule_Record_FieldFunction_Uses_Runtime_Dispatcher()
    {
        // В runtime-режиме своего диспетчера у модуля нет — вызов идёт
        // через общий __typedbsl_runtime_server.__typedbsl_invoke.
        var (ctx, _) = MakeProject(new[]
        {
            ("A", """
                Record Обработчик(Ф: (Число) => Число) Экспорт;

                Функция Двойка(): Обработчик Экспорт
                    Возврат Новый Обработчик(x => x * 2);
                КонецФункции
                """),
            ("B", """
                Функция Тест(): Число
                    H = A.Двойка();
                    Возврат H.Ф(5);
                КонецФункции
                """),
        });

        var r = RunModule(
            """
            Функция Тест(): Число
                H = A.Двойка();
                Возврат H.Ф(5);
            КонецФункции
            """,
            "B", ModuleKind.ServerCommon, ctx, dispatcherModuleName: "__typedbsl_runtime_server");

        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains(
            "Возврат __typedbsl_runtime_server.__typedbsl_invoke_1(H.Ф, 5);", r.Code);
    }

    [Fact]
    public void CrossModule_Record_FieldFunction_Local_Dispatcher_In_SingleFile()
    {
        // Без runtime-режима (single-file / модуль формы) — локальный диспетчер.
        var (ctx, _) = MakeProject(new[]
        {
            ("A", """
                Record Обработчик(Ф: (Число) => Число) Экспорт;

                Функция Двойка(): Обработчик Экспорт
                    Возврат Новый Обработчик(x => x * 2);
                КонецФункции
                """),
        });

        var r = RunModule(
            """
            Функция Тест(): Число
                H = A.Двойка();
                Возврат H.Ф(5);
            КонецФункции
            """,
            "B", ModuleKind.ServerCommon, ctx, dispatcherModuleName: null);

        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Возврат __typedbsl_invoke_1(H.Ф, 5);", r.Code);
    }

    // ───────────── helpers ─────────────

    private static (ProjectContext Ctx, Dictionary<string, ModuleAst> Asts) MakeProject(
        (string Name, string Source)[] modules)
    {
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        var asts = new Dictionary<string, ModuleAst>(StringComparer.OrdinalIgnoreCase);

        foreach (var m in modules)
        {
            var parse = new BslParserService().Parse(m.Source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = m.Name };
            var info = new ModuleInfo(
                Name: m.Name,
                FilePath: "/tmp/" + m.Name + ".tbsl",
                Kind: ModuleKind.ServerCommon,
                Ast: ast);
            ctx.AddModule(info);
            asts[m.Name] = ast;
        }

        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));
        return (ctx, asts);
    }
}
