using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// Ссылка на функцию чужого модуля в позиции значения (<c>Применить(A.Удвоить, 5)</c>).
/// В BSL квалифицированное имя значением не является: <c>A.Удвоить</c> без скобок
/// 1С выполняет как вызов без параметров. Lowering превращает ссылку в
/// лямбду-делегат, а имя модуля при этом не должно стать захватом лямбды.
/// </summary>
public class CrossModuleFunctionReferenceTests
{
    private static ProjectContext MakeProject(
        (string Name, string Source, ModuleKind Kind)[] modules,
        bool external = false)
    {
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        foreach (var m in modules)
        {
            var parse = new BslParserService().Parse(m.Source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = m.Name };
            ctx.AddModule(new ModuleInfo(
                m.Name, "/tmp/" + m.Name + ".tbsl", m.Kind, ast, External: external));
        }
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));
        return ctx;
    }

    private static (string Code, IReadOnlyList<Diagnostic> Diags) Compile(
        ProjectContext ctx, string moduleName, string? dispatcher)
    {
        var module = ctx.ByName[moduleName].Ast;
        var pipeline = CompilationPipeline.CreateDefault().Run(
            module, isStrict: true, project: ctx, dispatcherModuleName: dispatcher);
        if (pipeline.HasErrors)
            return (string.Empty, pipeline.Diagnostics);
        var code = new BslCodeGenerator()
            .Generate(pipeline.FinalModule, emitDirectives: false,
                dispatcherModuleName: dispatcher, moduleNames: ctx.KnownModuleNames)
            .Code;
        return (code, pipeline.Diagnostics);
    }

    private const string ModuleA = """
        Функция Удвоить(Значение: Число): Число Экспорт
            Возврат Значение * 2;
        КонецФункции

        Функция Секретная(Значение: Число): Число
            Возврат Значение;
        КонецФункции

        Процедура Сделать(Значение: Число) Экспорт
        КонецПроцедуры

        Функция Применить(Ф: (Число) => Число, Значение: Число): Число Экспорт
            Возврат Ф(Значение);
        КонецФункции
        """;

    // ───────────── Positive ─────────────

    [Fact]
    public void Cross_Module_Function_As_Argument_Becomes_Delegate()
    {
        var ctx = MakeProject(new[]
        {
            ("A", ModuleA, ModuleKind.ServerCommon),
            ("B", """
            Функция Тест(): Число Экспорт
                Возврат A.Применить(A.Удвоить, 5);
            КонецФункции
            """, ModuleKind.ServerCommon),
        });

        var (code, diags) = Compile(ctx, "B", GeneratedNames.ServerRuntimeModuleName);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        // Ссылка — лямбда-делегат; имя модуля не захват (иначе `A` уехало бы в Cap0).
        Assert.Contains("A.Применить(__typedbsl_make_lambda_B__0(), 5)", code);
        Assert.Contains("Возврат A.Удвоить(__a_0);", code);
        Assert.DoesNotContain("__cap_0", code);
    }

    [Fact]
    public void Cross_Module_Function_As_Value_In_Variable()
    {
        var ctx = MakeProject(new[]
        {
            ("A", ModuleA, ModuleKind.ServerCommon),
            ("B", """
            Функция Тест(): Число Экспорт
                Ф = A.Удвоить;
                Возврат Ф(5);
            КонецФункции
            """, ModuleKind.ServerCommon),
        });

        var (code, diags) = Compile(ctx, "B", GeneratedNames.ServerRuntimeModuleName);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Ф = __typedbsl_make_lambda_B__0();", code);
        // Общий модуль — диспетчер в runtime-модуле проекта.
        Assert.Contains("Возврат __typedbsl_runtime_server.__typedbsl_invoke_1(Ф, 5);", code);
    }

    [Fact]
    public void Cross_Module_Function_From_External_Declaration_Becomes_Delegate()
    {
        // Скомпилированная библиотека описывается .d.tbsl: её `ПрименитьПравила`
        // и `БольшеНуля` — обычные экспортные функции декларации.
        var ctx = MakeProject(new[]
        {
            ("Схемы", """
            Функция БольшеНуля(Значение: Число): Массив<Число> Экспорт
            КонецФункции

            Функция ПрименитьПравила(Значение: Число, НаборПравил: Массив<(Число) => Массив<Число>>): Массив<Число> Экспорт
            КонецФункции
            """, ModuleKind.ServerCommon),
            ("Потребитель", """
            Функция Тест(): Число Экспорт
                Ошибки: Массив<Число> = Схемы.ПрименитьПравила(5, [Схемы.БольшеНуля]);
                Возврат Ошибки.Количество();
            КонецФункции
            """, ModuleKind.ServerCommon),
        }, external: true);

        var (code, diags) = Compile(ctx, "Потребитель", GeneratedNames.ServerRuntimeModuleName);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains(
            "Схемы.ПрименитьПравила(5, __typedbsl_array_1(__typedbsl_make_lambda_Потребитель__0()))",
            code);
        Assert.Contains("Возврат Схемы.БольшеНуля(__a_0);", code);
    }

    [Fact]
    public void Cross_Module_Function_In_Form_Module_Local_Use_Allowed()
    {
        // Форма: диспетчер локальный, но значение не покидает модуль — можно.
        var ctx = MakeProject(new[]
        {
            ("A", ModuleA, ModuleKind.ServerCommon),
            ("Форма", """
            Функция Тест(): Число Экспорт
                Ф = A.Удвоить;
                Возврат Ф(5);
            КонецФункции
            """, ModuleKind.Server /* форма: директивы + локальный диспетчер */),
        });

        var (code, diags) = Compile(ctx, "Форма", dispatcher: null);

        Assert.DoesNotContain(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Ф = __typedbsl_make_lambda_0();", code);
        Assert.Contains("Возврат A.Удвоить(__a_0);", code);
    }

    // ───────────── Diagnostics ─────────────

    [Fact]
    public void Cross_Module_Function_Reference_Is_Type_Checked()
    {
        // Сигнатура из декларации: (Число) => Число, передаём (Строка) => Строка.
        var ctx = MakeProject(new[]
        {
            ("A", """
            Функция ВзятьСтроку(Х: Строка): Строка Экспорт
                Возврат Х;
            КонецФункции

            Функция ПрименитьЧисло(Ф: (Число) => Число): Число Экспорт
                Возврат Ф(1);
            КонецФункции
            """, ModuleKind.ServerCommon),
            ("B", """
            Функция Тест(): Число Экспорт
                Возврат A.ПрименитьЧисло(A.ВзятьСтроку);
            КонецФункции
            """, ModuleKind.ServerCommon),
        });

        var (_, diags) = Compile(ctx, "B", GeneratedNames.ServerRuntimeModuleName);

        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("Аргумент 1"));
    }

    [Fact]
    public void Nonexported_Function_Reference_Reports_Error()
    {
        var ctx = MakeProject(new[]
        {
            ("A", ModuleA, ModuleKind.ServerCommon),
            ("B", """
            Функция Тест(): Число Экспорт
                Ф = A.Секретная;
                Возврат Ф(5);
            КонецФункции
            """, ModuleKind.ServerCommon),
        });

        var (_, diags) = Compile(ctx, "B", GeneratedNames.ServerRuntimeModuleName);

        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("'Секретная' в модуле 'A' не экспортная"));
    }

    [Fact]
    public void Procedure_Reference_Reports_Error()
    {
        var ctx = MakeProject(new[]
        {
            ("A", ModuleA, ModuleKind.ServerCommon),
            ("B", """
            Функция Тест(): Число Экспорт
                Ф = A.Сделать;
                Возврат 0;
            КонецФункции
            """, ModuleKind.ServerCommon),
        });

        var (_, diags) = Compile(ctx, "B", GeneratedNames.ServerRuntimeModuleName);

        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("Процедуру 'A.Сделать' нельзя использовать как значение"));
    }

    [Fact]
    public void Cross_Module_Reference_In_Form_Module_Call_Args_Reports_Error()
    {
        // Делегат материализуется в форме с локальным диспетчером, а вызов
        // уходит в общий модуль — тот его диспетчер лямбду не найдёт.
        var ctx = MakeProject(new[]
        {
            ("A", ModuleA, ModuleKind.ServerCommon),
            ("Форма", """
            Функция Тест(): Число Экспорт
                Возврат A.Применить(A.Удвоить, 5);
            КонецФункции
            """, ModuleKind.Server /* форма: директивы + локальный диспетчер */),
        });

        var (_, diags) = Compile(ctx, "Форма", dispatcher: null);

        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains(
                "Межмодульная функция высшего порядка со ссылкой на функцию 'A.Удвоить'"));
    }
}
