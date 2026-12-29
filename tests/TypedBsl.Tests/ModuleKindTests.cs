using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ModuleKindTests
{
    private static CodegenResult RunCode(
        string source,
        ModuleKind moduleKind,
        bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict, moduleKind: moduleKind);
        if (pipeline.HasErrors)
            return new CodegenResult("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(
            pipeline.FinalModule, emitDirectives: moduleKind.EmitsDirectives());
        return new CodegenResult(cg.Code, pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    private static string N(string s) => s.Replace("\r\n", "\n");

    [Fact]
    public void ServerCommon_NoDirectives()
    {
        var r = RunCode("""
        Функция Тест(): Массив
            Возврат [1, 2, 3];
        КонецФункции
        """, ModuleKind.ServerCommon);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.DoesNotContain("&НаСервере", r.Code);
        Assert.DoesNotContain("&НаКлиенте", r.Code);
        Assert.Contains("Функция Тест()", r.Code);
    }

    [Fact]
    public void ServerCommon_Forbids_Client_Context()
    {
        var diags = CompilationPipeline.CreateDefault()
            .Run(
                new AstBuilder().Build(
                    new BslParserService().Parse("""
                    &НаКлиенте
                    Процедура Клиент() КонецПроцедуры
                    """).Tree),
                isStrict: true, moduleKind: ModuleKind.ServerCommon)
            .Diagnostics;

        Assert.Contains(diags, d =>
            d.Message.Contains("недопустим в серверном общем модуле"));
    }

    [Fact]
    public void ClientCommon_NoDirectives()
    {
        var r = RunCode("""
        Функция Тест(): Массив
            Возврат [1, 2, 3];
        КонецФункции
        """, ModuleKind.ClientCommon);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.DoesNotContain("&НаКлиенте", r.Code);
        Assert.DoesNotContain("&НаСервере", r.Code);
    }

    [Fact]
    public void ClientCommon_Forbids_Server_Context()
    {
        var diags = CompilationPipeline.CreateDefault()
            .Run(
                new AstBuilder().Build(
                    new BslParserService().Parse("""
                    &НаСервере
                    Процедура Сервер() КонецПроцедуры
                    """).Tree),
                isStrict: true, moduleKind: ModuleKind.ClientCommon)
            .Diagnostics;

        Assert.Contains(diags, d =>
            d.Message.Contains("недопустим в клиентском общем модуле"));
    }

    [Fact]
    public void ClientCommon_Allows_Client_Context()
    {
        var r = RunCode("""
        &НаКлиенте
        Функция Тест(): Число
            Возврат 42;
        КонецФункции
        """, ModuleKind.ClientCommon);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Директива не эмитится, но функция остаётся
        Assert.Contains("Функция Тест()", r.Code);
        Assert.DoesNotContain("&НаКлиенте", r.Code);
    }

    [Fact]
    public void ServerCommon_Intrinsic_Helper_No_Directive()
    {
        var r = RunCode("""
        Функция Тест(): Массив
            Возврат Преобразовать([1, 2, 3], x => x * 2);
        КонецФункции
        """, ModuleKind.ServerCommon);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция __typedbsl_map_0", r.Code);
        Assert.DoesNotContain("&НаСервере\nФункция __typedbsl_map_0", N(r.Code));
        Assert.DoesNotContain("&НаКлиенте", r.Code);
    }

    [Fact]
    public void NonContext_Directives_Still_Emitted_In_ServerCommon()
    {
        // &Перед — аннотация, не директива контекста. Она валидна и должна
        // эмититься даже в общем модуле.
        var r = RunCode("""
        &Перед("Метод")
        Процедура Тест() КонецПроцедуры
        """, ModuleKind.ServerCommon);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("&Перед(\"Метод\")", r.Code);
        Assert.DoesNotContain("&НаСервере", r.Code);
    }

    // ───────────── переменные модуля в общих модулях ─────────────
    //
    // Общий модуль в 1С без состояния: `Перем` там не пройдёт проверку модуля
    // на платформе, поэтому для видов server-common / client-common это
    // ошибка компиляции (а не предупреждение).

    private static IReadOnlyList<Diagnostic> RunPipeline(
        string source, ModuleKind kind, bool passSourceText = false)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        return CompilationPipeline.CreateDefault()
            .Run(
                new AstBuilder().Build(parse.Tree),
                isStrict: true,
                moduleKind: kind,
                sourceText: passSourceText ? source : null)
            .Diagnostics;
    }

    [Fact]
    public void ServerCommon_Forbids_Module_Variables()
    {
        var diags = RunPipeline("""
        Перем Счётчик: Число;

        Процедура Увеличить() Экспорт
            Счётчик = Счётчик + 1;
        КонецПроцедуры
        """, ModuleKind.ServerCommon);

        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Переменная модуля 'Счётчик' недопустима в серверном общем модуле"));
    }

    [Fact]
    public void ClientCommon_Forbids_Module_Variables()
    {
        var diags = RunPipeline("""
        Перем Кэш: Число;

        Функция Взять(): Число Экспорт
            Возврат Кэш;
        КонецФункции
        """, ModuleKind.ClientCommon);

        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Переменная модуля 'Кэш' недопустима в клиентском общем модуле"));
    }

    [Fact]
    public void ServerCommon_Forbids_TopLevel_Let_As_Module_Variable()
    {
        // `X: Число = 5;` на верхнем уровне разворачивается в переменную модуля
        // (LetDesugarPass) — ловится той же проверкой.
        var diags = RunPipeline("""
        X: Число = 5;

        Функция Тест(): Число Экспорт
            Возврат X;
        КонецФункции
        """, ModuleKind.ServerCommon);

        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Переменная модуля 'X' недопустима в серверном общем модуле"));
    }

    [Fact]
    public void Server_Legacy_Allows_Module_Variables()
    {
        // Legacy-вид `server` (модуль формы с эмитом директив) переменные модуля
        // по-прежнему разрешает.
        var r = RunCode("""
        Перем Счётчик: Число;

        Процедура Увеличить() Экспорт
            Счётчик = Счётчик + 1;
        КонецПроцедуры
        """, ModuleKind.Server);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Перем Счётчик;", r.Code);
    }

    [Fact]
    public void ServerCommon_Module_Variable_Can_Be_Suppressed_By_Control_Comment()
    {
        // Модули, которые исполняет не 1С, а OneScript (раннер `Тесты.tbsl`),
        // держат состояние в переменных модуля осознанно: правило подавляется
        // управляющим комментарием (нужен исходник — как в проектном режиме).
        var diags = RunPipeline("""
        // typedbsl-lint-disable module-var-in-common-module -- раннер исполняет OneScript
        Перем Зарегистрированные;

        Процедура Добавить() Экспорт
            Зарегистрированные = Новый Массив;
        КонецПроцедуры
        """, ModuleKind.ServerCommon, passSourceText: true);

        Assert.DoesNotContain(diags, d => d.Message.Contains("недопустима в"));
    }

    [Fact]
    public void ObjectModule_Allows_Module_Variables()
    {
        // В модуле объекта обработки переменные модуля платформа разрешает.
        var diags = RunPipeline("""
        Перем Кэш: Число;

        Функция Взять(): Число Экспорт
            Возврат Кэш;
        КонецФункции
        """, ModuleKind.ObjectModule);

        Assert.DoesNotContain(diags, d => d.Message.Contains("недопустима в"));
    }
}
