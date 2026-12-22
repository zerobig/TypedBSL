using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ContextValidateTests
{
    private static IReadOnlyList<Diagnostic> Run(
        string source,
        ModuleKind moduleKind = ModuleKind.Server)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true, moduleKind: moduleKind)
            .Diagnostics;
    }

    // ───────────── call-context rules ─────────────

    [Fact]
    public void Server_Calling_Client_Is_Error()
    {
        var diags = Run("""
        &НаКлиенте
        Процедура Клиент() КонецПроцедуры

        &НаСервере
        Процедура Сервер()
            Клиент();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Нельзя вызвать 'Клиент'"));
    }

    [Fact]
    public void ServerNoContext_Calling_Server_Is_Error()
    {
        var diags = Run("""
        &НаСервере
        Процедура Сервер() КонецПроцедуры

        &НаСервереБезКонтекста
        Процедура БезКонтекста()
            Сервер();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Нельзя вызвать 'Сервер'"));
    }

    [Fact]
    public void ServerNoContext_Calling_Client_Is_Error()
    {
        var diags = Run("""
        &НаКлиенте
        Процедура Клиент() КонецПроцедуры

        &НаСервереБезКонтекста
        Процедура БезКонтекста()
            Клиент();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Message.Contains("Нельзя вызвать 'Клиент'"));
    }

    [Fact]
    public void Client_Calling_Server_Is_Allowed()
    {
        // Легально в модуле формы (RPC). В клиентском общем модуле — нет,
        // но это отдельная тема (тип модуля).
        var diags = Run("""
        &НаСервере
        Функция Сервер(): Число
            Возврат 42;
        КонецФункции

        &НаКлиенте
        Процедура Клиент()
            Х = Сервер();
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Нельзя вызвать"));
    }

    [Fact]
    public void Server_Calling_ServerNoContext_Is_Allowed()
    {
        var diags = Run("""
        &НаСервереБезКонтекста
        Функция БезКонтекста(): Число
            Возврат 42;
        КонецФункции

        &НаСервере
        Процедура Сервер()
            Х = БезКонтекста();
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Нельзя вызвать"));
    }

    [Fact]
    public void Server_Calling_ClientOnServerNoContext_Is_Allowed()
    {
        var diags = Run("""
        &НаКлиентеНаСервереБезКонтекста
        Функция Общая(): Число
            Возврат 42;
        КонецФункции

        &НаСервере
        Процедура Сервер()
            Х = Общая();
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Нельзя вызвать"));
    }

    [Fact]
    public void Server_Same_Context_Is_Allowed()
    {
        var diags = Run("""
        &НаСервере
        Функция Первая(): Число
            Возврат 1;
        КонецФункции

        &НаСервере
        Процедура Вторая()
            Х = Первая();
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("Нельзя вызвать"));
    }

    // ───────────── no-context restrictions ─────────────

    [Fact]
    public void Wait_In_ServerNoContext_Is_Error()
    {
        // Ждать запрещён в no-context контекстах (нет асинхронного выполнения).
        // Синтаксис `Ждать` разбирается в любом методе (P3-1: AWAIT_KEYWORD
        // есть и в default mode), а вне `Асинх` даёт отдельную диагностику.
        var diags = Run("""
    &НаСервереБезКонтекста
    Асинх Процедура Тест()
        Р = Ждать АсинхФункция();
    КонецПроцедуры
    """);
        Assert.Contains(diags, d =>
            d.Message.Contains("'Ждать' не поддерживается"));
    }

    [Fact]
    public void Wait_In_Server_Is_Allowed()
    {
        var diags = Run("""
    &НаСервере
    Асинх Процедура Тест()
        Р = Ждать АсинхФункция();
    КонецПроцедуры
    """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("'Ждать' не поддерживается"));
    }

    [Fact]
    public void Wait_As_Statement_In_NoContext_Is_Error()
    {
        var diags = Run("""
    &НаСервереБезКонтекста
    Асинх Процедура Тест()
        Ждать АсинхФункция();
    КонецПроцедуры
    """);
        Assert.Contains(diags, d => d.Message.Contains("'Ждать' не поддерживается"));
    }

    [Fact]
    public void EtoT_Objekt_In_ServerNoContext_Is_Error()
    {
        var diags = Run("""
        &НаСервереБезКонтекста
        Процедура Тест()
            Х = ЭтотОбъект;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("'ЭтотОбъект' недоступен"));
    }

    [Fact]
    public void EtoT_Objekt_In_ClientOnServerNoContext_Is_Error()
    {
        var diags = Run("""
        &НаКлиентеНаСервереБезКонтекста
        Процедура Тест()
            Х = ЭтотОбъект;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("'ЭтотОбъект' недоступен"));
    }

    [Fact]
    public void EtoT_Objekt_In_Server_Is_Allowed()
    {
        var diags = Run("""
        &НаСервере
        Процедура Тест()
            Х = ЭтотОбъект;
        КонецПроцедуры
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("'ЭтотОбъект'"));
    }

    [Fact]
    public void ClientOnServerNoContext_Calling_Server_Is_Error()
    {
        var diags = Run("""
        &НаСервере
        Процедура Сервер() КонецПроцедуры

        &НаКлиентеНаСервереБезКонтекста
        Процедура Общая()
            Сервер();
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("Нельзя вызвать 'Сервер'"));
    }

    // ───────────── P4-19: общий обход AstQuery.ChildrenOf ─────────────

    [Fact]
    public void EtoT_Objekt_In_Case_Expression_NoContext_Is_Error()
    {
        // Раньше собственный CheckNoContextExpr не заходил в `Выбор` —
        // `ЭтотОбъект` в ветке не диагностировался.
        var diags = Run("""
        &НаСервереБезКонтекста
        Процедура Тест()
            Х = Выбор 1
                Когда 1 => ЭтотОбъект
                Иначе => 0
            КонецВыбора;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("'ЭтотОбъект' недоступен"));
    }

    [Fact]
    public void Wait_Nested_In_Wait_Operand_NoContext_Is_Error()
    {
        // Раньше `Ждать <оператор>;` не обходил операнд — вложенный `Ждать`
        // в аргументе не диагностировался.
        var diags = Run("""
        &НаСервереБезКонтекста
        Асинх Процедура Тест()
            Ждать Ф(Ждать АсинхФункция());
        КонецПроцедуры
        """);
        Assert.Equal(2, diags.Count(d => d.Message.Contains("'Ждать' не поддерживается")));
    }

    // ───────────── P3-1: `Ждать` вне `Асинх` ─────────────

    [Fact]
    public void Wait_In_Sync_Method_Is_Error()
    {
        // Раньше `ЖДАТЬ` вне `АСИНХ` вообще не был ключевым словом лексера
        // (AWAIT_KEYWORD жил только в ASYNC_MODE): код не разбирался, и
        // выдавалось «Пропущен символ ';' между операторами».
        var diags = Run("""
        &НаСервере
        Функция Ф(): Число
            Р = Ждать Метод();
            Возврат Р;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'Ждать' допустим только в 'Асинх' методе"));
    }

    [Fact]
    public void Wait_In_Async_Method_No_Async_Error()
    {
        var diags = Run("""
        &НаСервере
        Асинх Функция Ф(): Число
            Р = Ждать Метод();
            Возврат Р;
        КонецФункции
        """);
        Assert.DoesNotContain(diags,
            d => d.Message.Contains("'Ждать' допустим только в 'Асинх' методе"));
    }
}
