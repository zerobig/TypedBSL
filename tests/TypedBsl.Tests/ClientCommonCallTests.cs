using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// P5-40: вызов экспортного метода клиентского общего модуля
/// (kind <c>client-common</c>) из серверного кода — ошибка семантики.
///
/// В 1С у клиентского общего модуля нет серверных методов: такой BSL платформа
/// не выполнит («Общий модуль … не может быть использован на сервере»).
/// Проверка идёт по виду модуля из манифеста и контексту вызывающего кода:
/// директива метода (<c>&amp;НаКлиенте</c> в модуле формы — клиентский код) либо
/// контекст модуля по умолчанию. Обратное направление (серверный общий модуль из
/// <c>&amp;НаКлиенте</c>) не ловится: в 1С это зависит от флага «Вызов сервера»,
/// которого в манифесте нет.
/// </summary>
public class ClientCommonCallTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-client-common-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            File.WriteAllText(ManifestPath, manifest);
        }

        public void Write(string rel, string content)
        {
            var full = Path.Combine(Root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            File.WriteAllText(full, content);
        }

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    /// <summary>Клиентский общий модуль-фикстура: одна экспортная функция.</summary>
    private const string ClientLibrary = """
        Функция Сумма(А: Число, Б: Число): Число Экспорт
            Возврат А + Б;
        КонецФункции
        """;

    /// <summary>Проект из двух модулей: client-common и модуль-потребитель.</summary>
    private static TempProject Project(string consumerKind, string consumerSource)
    {
        var p = new TempProject($$"""
        { "version": 1, "name": "app", "modules": [
            { "file": "Клиент.tbsl", "name": "Клиент", "kind": "client-common" },
            { "file": "Потребитель.tbsl", "name": "Потребитель", "kind": "{{consumerKind}}" }
        ] }
        """);
        p.Write("Клиент.tbsl", ClientLibrary);
        p.Write("Потребитель.tbsl", consumerSource);
        return p;
    }

    private static IReadOnlyList<Diagnostic> Run(TempProject project)
    {
        var result = new ProjectPipeline().Run(project.ManifestPath);
        // Ошибки разбора и прочих проходов не должны маскировать предмет теста.
        Assert.DoesNotContain(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Code != LintRuleCodes.ClientCommonFromServer);
        return result.Diagnostics;
    }

    private static bool IsClientCommonFromServer(Diagnostic d)
        => d.Severity == DiagnosticSeverity.Error && d.Code == LintRuleCodes.ClientCommonFromServer;

    // ───────────── серверный код — ошибка ─────────────

    [Fact]
    public void ServerCommon_Calling_ClientCommon_Is_Error()
    {
        using var p = Project("server-common", """
            Функция Тест(): Число Экспорт
                Возврат Клиент.Сумма(2, 3);
            КонецФункции
            """);

        var error = Assert.Single(Run(p), IsClientCommonFromServer);
        Assert.Contains("Клиентский общий модуль 'Клиент' недоступен с сервера", error.Message);
        Assert.Contains("'Сумма'", error.Message);
    }

    [Fact]
    public void ServerContext_In_Form_Module_Is_Error()
    {
        // Модуль формы (kind server): контекст задаёт директива метода.
        using var p = Project("server", """
            &НаСервере
            Функция Тест(): Число
                Возврат Клиент.Сумма(2, 3);
            КонецФункции
            """);

        Assert.Single(Run(p), IsClientCommonFromServer);
    }

    [Fact]
    public void ServerNoContext_Is_Error()
    {
        using var p = Project("server", """
            &НаСервереБезКонтекста
            Функция Тест(): Число
                Возврат Клиент.Сумма(2, 3);
            КонецФункции
            """);

        Assert.Single(Run(p), IsClientCommonFromServer);
    }

    [Fact]
    public void TopLevel_Code_Is_Server_Context()
    {
        using var p = Project("server-common", """
            Х = Клиент.Сумма(2, 3);
            """);

        Assert.Single(Run(p), IsClientCommonFromServer);
    }

    // ───────────── клиентский код — можно ─────────────

    [Fact]
    public void Client_Context_In_Form_Module_Is_Allowed()
    {
        // &НаКлиенте модуля формы — клиентский код: клиентский общий модуль
        // оттуда доступен (в BSL-выводе директива остаётся).
        using var p = Project("server", """
            &НаКлиенте
            Функция Тест(): Число
                Возврат Клиент.Сумма(2, 3);
            КонецФункции
            """);

        Assert.DoesNotContain(Run(p), IsClientCommonFromServer);
    }

    [Fact]
    public void ClientCommon_Calling_ClientCommon_Is_Allowed()
    {
        using var p = new TempProject("""
        { "version": 1, "name": "app", "modules": [
            { "file": "Клиент.tbsl", "name": "Клиент", "kind": "client-common" },
            { "file": "Клиент2.tbsl", "name": "Клиент2", "kind": "client-common" }
        ] }
        """);
        p.Write("Клиент.tbsl", ClientLibrary);
        p.Write("Клиент2.tbsl", """
            Функция Тест(): Число Экспорт
                Возврат Клиент.Сумма(2, 3);
            КонецФункции
            """);

        Assert.DoesNotContain(Run(p), IsClientCommonFromServer);
    }

    [Fact]
    public void ServerCommon_Calling_ServerCommon_Is_Allowed()
    {
        using var p = Project("server-common", """
            Функция Тест(): Число Экспорт
                Возврат Потребитель.Безопасно();
            КонецФункции

            Функция Безопасно(): Число Экспорт
                Возврат 1;
            КонецФункции
            """);

        Assert.DoesNotContain(Run(p), IsClientCommonFromServer);
    }

    // ───────────── подавление ─────────────

    [Fact]
    public void Suppression_Comment_Disables_Rule()
    {
        // Код исполняет не 1С, а OneScript (фикстуры прогона): ошибка снимается
        // управляющим комментарием — как у `module-var-in-common-module`.
        using var p = Project("server-common", """
            Функция Тест(): Число Экспорт
                // typedbsl-lint-disable-next-line client-common-from-server
                Возврат Клиент.Сумма(2, 3);
            КонецФункции
            """);

        Assert.DoesNotContain(Run(p), IsClientCommonFromServer);
    }
}
