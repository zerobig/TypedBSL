using TypedBsl.Compiler;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ProjectPipelineTests
{
    /// <summary>Имя проекта в тестовых манифестах: суффикс имён runtime-модулей.</summary>
    private const string ProjectName = "proj";

    /// <summary>Серверный runtime-модуль проекта с суффиксом <see cref="ProjectName"/>.</summary>
    private const string ServerRuntime = "__typedbsl_runtime_server_proj";

    /// <summary>Клиентский runtime-модуль проекта с суффиксом <see cref="ProjectName"/>.</summary>
    private const string ClientRuntime = "__typedbsl_runtime_client_proj";

    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        /// <param name="manifest">JSON манифеста; <c>"name"</c> подставляется сам
        /// (если <paramref name="projectName"/> не <c>null</c>), чтобы ожидания в
        /// тестах не зависели от случайного имени временного каталога.</param>
        /// <param name="projectName">Имя проекта; <c>null</c> — не писать поле
        /// (тогда суффикс берётся из имени каталога).</param>
        public TempProject(string manifest, string? projectName = ProjectName)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-proj-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Root);
            ManifestPath = Path.Combine(Root, "typedbsl.json");
            var json = projectName is null
                ? manifest
                : manifest.Replace("\"modules\"", $"\"name\": \"{projectName}\", \"modules\"",
                    StringComparison.Ordinal);
            File.WriteAllText(ManifestPath, json);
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

    [Fact]
    public void Loads_And_Compiles_Single_Module()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.Single(result.Modules);
        Assert.Equal("A", result.Modules[0].Name);
        Assert.Contains("Функция Удвоить(X)", result.Modules[0].Code);
        Assert.Contains("Возврат X * 2;", result.Modules[0].Code);
    }

    // ───────────── P2-5: поле-функция Record'а через границу модулей ─────────────

    [Fact]
    public void CrossModule_Record_FieldFunction_Goes_Through_Runtime_Dispatcher()
    {
        // H.Ф(5) в модуле B: своего диспетчера у модуля нет, вызов уходит
        // в общий runtime-модуль проекта (__typedbsl_runtime_server_<проект>).
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" },
            { "file": "B.tbsl", "name": "B", "kind": "server-common" }
        ] }
        """);
        p.Write("A.tbsl", """
        Record Обработчик(Ф: (Число) => Число) Экспорт;

        Функция Двойка(): Обработчик Экспорт
            Возврат Новый Обработчик(x => x * 2);
        КонецФункции
        """);
        p.Write("B.tbsl", """
        Функция Тест(): Число
            H = A.Двойка();
            Возврат H.Ф(5);
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        var b = result.Modules.First(m => m.Name == "B");
        Assert.Contains($"Возврат {ServerRuntime}.__typedbsl_invoke_1(H.Ф, 5);", b.Code);
        var runtime = result.Modules.First(m => m.Name == ServerRuntime);
        Assert.Contains("__typedbsl_lambda_A__0", runtime.Code);
    }

    // ───────────── External declarations (.d.tbsl) ─────────────

    [Fact]
    public void External_Module_Is_Resolved_And_Not_Emitted()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true, "kind": "server-common" },
            { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
        ] }
        """);
        p.Write("extern/_JSON.d.tbsl", """
        Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
        КонецФункции
        """);
        p.Write("Main.tbsl", """
        Функция Разобрать(): Строка Экспорт
            Возврат _JSON.ИзСтроки("{}");
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        // Декларация не эмитится в BSL.
        Assert.DoesNotContain(result.Modules, m => m.Name == "_JSON");
        Assert.Contains(result.Modules, m => m.Name == "Main");
    }

    [Fact]
    public void External_Module_Return_Type_Is_Checked()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true, "kind": "server-common" },
            { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
        ] }
        """);
        p.Write("extern/_JSON.d.tbsl", """
        Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
        КонецФункции
        """);
        p.Write("Main.tbsl", """
        Функция Разобрать(): Число Экспорт
            Возврат _JSON.ИзСтроки("{}");
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);
        Assert.True(result.HasErrors);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void Trailing_Dot_After_External_Module_Name_No_NotFound_Warning(bool isStrict)
    {
        // P2-13/P4-21a: `_JSON.` — недописанное обращение (incompleteAccess),
        // а не вызов функции `_JSON()`. Раньше давало ложное
        // «Функция или процедура '_JSON' не найдена».
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true, "kind": "server-common" },
            { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
        ] }
        """);
        p.Write("extern/_JSON.d.tbsl", """
        Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
        КонецФункции
        """);
        p.Write("Main.tbsl", """
        Функция Разобрать() Экспорт
            _JSON.
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: isStrict);
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("не найдена"));
    }

    [Fact]
    public void External_Module_Call_Is_Typed_Without_Any_Directive()
    {
        // `_JSON.ИзСтроки(...)` без директив: модуль известен из манифеста
        // (external-декларация), импортов в языке нет. Возврат — Строка по
        // декларации, поэтому `Функция Разобрать(): Строка` валидна в strict.
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true, "kind": "server-common" },
            { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
        ] }
        """);
        p.Write("extern/_JSON.d.tbsl", """
        Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
        КонецФункции
        """);
        p.Write("Main.tbsl", """
        Функция Разобрать(): Строка Экспорт
            Возврат _JSON.ИзСтроки("{}");
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("не определена"));
    }

    [Fact]
    public void Registered_External_Declaration_Works_In_Pipeline()
    {
        // Полный путь генератора: декларация регистрируется в манифесте
        // (RegisterExternalDeclaration + Save) и сразу участвует в выводе типов.
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
        ] }
        """);
        p.Write("extern/_JSON.d.tbsl", """
        Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
        КонецФункции
        """);
        p.Write("Main.tbsl", """
        Функция Разобрать(): Строка Экспорт
            Возврат _JSON.ИзСтроки("{}");
        КонецФункции
        """);

        var manifest = ProjectManifest.Load(p.ManifestPath);
        Assert.True(manifest.RegisterExternalDeclaration("extern/_JSON.d.tbsl", "_JSON"));
        manifest.Save(p.ManifestPath);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain(result.Modules, m => m.Name == "_JSON");
        Assert.Contains(result.Modules, m => m.Name == "Main");
    }

    [Fact]
    public void Cross_Module_Derived_Record_Text_Has_No_Duplicated_Fields()
    {
        // P2-15g: производный Record из чужого модуля. Каноническое имя несёт
        // квалификатор модуля и уже описывает добавленные поля
        // (`{УчастникЕАЭС: Булево}`), поэтому список полей к нему не
        // дописывается — иначе текст типа печатается дважды (и с полями базы).
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/УправлениеКонтактнойИнформацией.d.tbsl", "name": "УправлениеКонтактнойИнформацией", "external": true, "kind": "server-common" },
            { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
        ] }
        """);
        p.Write("extern/УправлениеКонтактнойИнформацией.d.tbsl", """
        Рекорд ДанныеОСтране(Наименование: Строка) КонецРекорда

        Функция ДанныеСтраныМира(): Расширить<ДанныеОСтране, {УчастникЕАЭС: Булево}> | Неопределено Экспорт
        КонецФункции
        """);
        p.Write("Main.tbsl", """
        Процедура Тест() Экспорт
            Х: Число = УправлениеКонтактнойИнформацией.ДанныеСтраныМира();
        КонецПроцедуры
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);
        var diag = Assert.Single(result.Diagnostics);
        // Диагностика печатает типы как в исходнике (`Неопределено`); `ToString`
        // производного Record'а — только каноническое имя.
        Assert.Contains(
            "Расширить<УправлениеКонтактнойИнформацией.ДанныеОСтране, {УчастникЕАЭС: Булево}> | Неопределено",
            diag.Message);
        Assert.DoesNotContain("Наименование", diag.Message);   // поля базы не дублируются
    }

    [Fact]
    public void Cross_Module_Named_Derived_Record_Is_Exported_And_Constructed()
    {
        // P2-15h: экспортный именованный производный Record. Модуль-владелец
        // объявляет его один раз, потребитель пишет короткое имя `Модуль.Имя`,
        // а `Новый Модуль.Имя(...)` эмитится в квалифицированный хелпер.
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/УправлениеКонтактнойИнформацией.d.tbsl", "name": "УправлениеКонтактнойИнформацией", "external": true, "kind": "server-common" },
            { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
        ] }
        """);
        p.Write("extern/УправлениеКонтактнойИнформацией.d.tbsl", """
        Рекорд ДанныеОСтране(Наименование: Строка) Экспорт КонецРекорда

        Рекорд ПолныйКонтакт = Расширить<ДанныеОСтране,
            {УчастникЕАЭС: Булево, МеждународноеНаименование: Строка}> Экспорт;
        """);
        p.Write("Main.tbsl", """
        Функция Данные(): УправлениеКонтактнойИнформацией.ПолныйКонтакт Экспорт
            Возврат Новый УправлениеКонтактнойИнформацией.ПолныйКонтакт(
                "Россия", Истина, "Russian Federation");
        КонецФункции

        Процедура Тест()
            Д: УправлениеКонтактнойИнформацией.ПолныйКонтакт = Данные();
            ЕАЭС: Булево = Д.УчастникЕАЭС;
        КонецПроцедуры
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain(result.Modules, m => m.Name == "УправлениеКонтактнойИнформацией");
        var main = result.Modules.Single(m => m.Name == "Main");
        Assert.Contains("УправлениеКонтактнойИнформацией.__typedbsl_record_ПолныйКонтакт(", main.Code);
    }

    [Fact]
    public void External_Module_With_Body_Is_Error()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true, "kind": "server-common" }
        ] }
        """);
        p.Write("extern/_JSON.d.tbsl", """
        Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
            Возврат СтрокаJSON;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("пустое тело"));
    }

    [Fact]
    public void External_Module_With_TopLevel_Code_Is_Error()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true, "kind": "server-common" }
        ] }
        """);
        p.Write("extern/_JSON.d.tbsl", """
        Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
        КонецФункции

        Сообщить("выполнится при загрузке");
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("верхнего уровня"));
    }

    [Fact]
    public void External_Module_With_Regions_Is_Allowed()
    {
        // Разметка областей (#Область / #КонецОбласти) — не исполняемый код:
        // декларации БСП приходят с ней (репозиторий TypedBSL.types).
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true, "kind": "server-common" },
            { "file": "Main.tbsl", "name": "Main", "kind": "server-common" }
        ] }
        """);
        p.Write("extern/_JSON.d.tbsl", """
        #Область ПрограммныйИнтерфейс

        Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
        КонецФункции

        #КонецОбласти

        #Область СлужебныеПроцедурыИФункции
        #КонецОбласти
        """);
        p.Write("Main.tbsl", """
        Функция Разобрать(): Строка Экспорт
            Возврат _JSON.ИзСтроки("{}");
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain(result.Modules, m => m.Name == "_JSON");
    }

    [Fact]
    public void External_Module_Is_Not_Linted()
    {
        // Тела декларации пустые по определению: правила «объявляет возврат,
        // но в теле нет 'Возврат'» и «нет 'Возврат X'» к ней не применимы.
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/_JSON.d.tbsl", "name": "_JSON", "external": true, "kind": "server-common" }
        ] }
        """);
        p.Write("extern/_JSON.d.tbsl", """
        Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
        КонецФункции

        Функция БезТипа() Экспорт
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, lint: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics, d => d.Message.Contains("нет 'Возврат'"));
    }

    [Fact]
    public void Compiles_Multiple_Modules()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" },
            { "file": "B.tbsl", "name": "B" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);
        p.Write("B.tbsl", """
        Функция Тест(): Число Экспорт
            Перем R: Число;
            R = A.Удвоить(5);
            Возврат R;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.Equal(2, result.Modules.Count);
        Assert.Contains("A.Удвоить(5)", result.Modules.Single(m => m.Name == "B").Code);
    }

    [Fact]
    public void Cross_Module_Type_Mismatch_Is_Error()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" },
            { "file": "B.tbsl", "name": "B" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);
        p.Write("B.tbsl", """
        Функция Тест(): Число Экспорт
            Перем R: Число;
            R = A.Удвоить("hi");
            Возврат R;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Legacy_Using_Directive_Is_Error_With_Hint()
    {
        // `#Использовать` удалена из языка: модули манифеста видны друг другу.
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" }
        ] }
        """);
        p.Write("A.tbsl", """
        #Использовать "Nope"
        Функция T(): Число Экспорт Возврат 1; КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d =>
            d.Message.Contains("#Использовать больше не поддерживается"));
    }

    [Fact]
    public void Modules_Call_Each_Other_Without_Imports()
    {
        // Импортов нет — нет и графа импортов: взаимные вызовы модулей
        // (A → B и B → A) разрешены, как в 1С.
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" },
            { "file": "B.tbsl", "name": "B" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция T(): Число Экспорт
            Возврат B.U() + 1;
        КонецФункции
        """);
        p.Write("B.tbsl", """
        Функция U(): Число Экспорт
            Возврат 2;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.Contains("B.U() + 1", result.Modules.Single(m => m.Name == "A").Code);
    }

    [Fact]
    public void ServerCommon_Module_Has_No_Directives()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Т(): Число Экспорт
            Возврат Преобразовать([1, 2, 3], x => x * 2).Количество();
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        var code = result.Modules[0].Code;
        Assert.DoesNotContain("&НаСервере", code);
        Assert.DoesNotContain("&НаКлиенте", code);
        Assert.Contains("__typedbsl_map_0", code);
    }

    [Fact]
    public void Cross_Module_HoF_With_Lambda_Reports_Error()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" },
            { "file": "B.tbsl", "name": "B" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Применить(Ф: (Число) => Число, X: Число): Число Экспорт
            Возврат Ф(X);
        КонецФункции
        """);
        p.Write("B.tbsl", """
        Функция Тест(): Число Экспорт
            Перем R: Число;
            R = A.Применить(x => x * 2, 5);
            Возврат R;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Межмодульная функция высшего порядка"));
    }

    [Fact]
    public void Manifest_Not_Found_Is_Error()
    {
        var result = new ProjectPipeline().Run("/tmp/nonexistent-manifest-xxx/typedbsl.json");
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Манифест не найден"));
    }

    [Fact]
    public void Cross_Module_HoF_With_Lambda_Compiles_In_Project_Mode()
    {
        using var p = new TempProject("""
    { "version": 1, "modules": [
        { "file": "A.tbsl", "name": "A", "kind": "server-common" },
        { "file": "B.tbsl", "name": "B", "kind": "server-common" }
    ] }
    """);
        p.Write("A.tbsl", """
    Функция Применить(Ф: (Число) => Число, X: Число): Число Экспорт
        Возврат Ф(X);
    КонецФункции
    """);
        p.Write("B.tbsl", """
    Функция Тест(): Число Экспорт
        Перем R: Число;
        R = A.Применить(x => x * 2, 5);
        Возврат R;
    КонецФункции
    """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        // Runtime-модуль сгенерирован и знает про B
        var runtime = result.Modules.Single(m => m.Name == ServerRuntime);
        Assert.Contains("Функция __typedbsl_invoke", runtime.Code);
        Assert.Contains("\"B\"", runtime.Code);
        Assert.Contains("B.__typedbsl_lambda_B__0", runtime.Code);

        // B: лямбда материализована с префиксом и Экспортом
        var b = result.Modules.Single(m => m.Name == "B");
        Assert.Contains("__typedbsl_make_lambda_B__0", b.Code);
        Assert.Contains("Функция __typedbsl_make_lambda_B__0() Экспорт", b.Code);
        Assert.Contains("A.Применить(__typedbsl_make_lambda_B__0(), 5)", b.Code);

        // A: тело HoF зовёт диспетчер (вот где runtime-обращение)
        var a = result.Modules.Single(m => m.Name == "A");
        Assert.Contains($"{ServerRuntime}.__typedbsl_invoke_1(Ф, X)", a.Code);
    }

    [Fact]
    public void Two_Server_Common_Modules_Share_One_Runtime()
    {
        using var p = new TempProject("""
    { "version": 1, "modules": [
        { "file": "A.tbsl", "name": "A", "kind": "server-common" },
        { "file": "B.tbsl", "name": "B", "kind": "server-common" }
    ] }
    """);
        p.Write("A.tbsl", """
    Функция Т(X: Число): Число Экспорт
        Ф = y => y * 2;
        Возврат Ф(X);
    КонецФункции
    """);
        p.Write("B.tbsl", """
    Функция U(X: Число): Число Экспорт
        Ф = y => y + 1;
        Возврат Ф(X);
    КонецФункции
    """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var runtimes = result.Modules
            .Where(m => m.Name == ServerRuntime)
            .ToList();
        Assert.Single(runtimes);
        var rt = runtimes[0];
        Assert.Contains("\"A\"", rt.Code);
        Assert.Contains("\"B\"", rt.Code);
        Assert.Contains("A.__typedbsl_lambda_A__0", rt.Code);
        Assert.Contains("B.__typedbsl_lambda_B__0", rt.Code);
    }

    [Fact]
    public void Form_Module_Does_Not_Produce_Runtime()
    {
        using var p = new TempProject("""
    { "version": 1, "modules": [
        { "file": "Form.tbsl", "name": "ФормаЗаказа", "kind": "form" }
    ] }
    """);
        p.Write("Form.tbsl", """
    &НаСервере
    Функция Т(X: Число): Число
        Ф = y => y * 2;
        Возврат Ф(X);
    КонецФункции
    """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        // Runtime-модулей нет (форма — локальный диспетчер)
        Assert.DoesNotContain(result.Modules, m => m.Name == ServerRuntime);
        Assert.DoesNotContain(result.Modules, m => m.Name == ClientRuntime);

        // В модуле формы — локальный диспетчер
        var form = result.Modules.Single(m => m.Name == "ФормаЗаказа");
        Assert.Contains("Функция __typedbsl_invoke", form.Code);
        Assert.Contains("__typedbsl_make_lambda_0", form.Code);
    }

    [Fact]
    public void Reserved_Runtime_Module_Name_Is_Error()
    {
        using var p = new TempProject("""
    { "version": 1, "modules": [
        { "file": "R.tbsl", "name": "__typedbsl_runtime_server" }
    ] }
    """);
        p.Write("R.tbsl", "Функция F(): Число Экспорт Возврат 1; КонецФункции");

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("зарезервировано за runtime"));
    }

    [Fact]
    public void Runtime_Modules_Come_First_In_Output()
    {
        using var p = new TempProject("""
    { "version": 1, "modules": [
        { "file": "A.tbsl", "name": "A", "kind": "server-common" },
        { "file": "B.tbsl", "name": "B", "kind": "server-common" }
    ] }
    """);
        p.Write("A.tbsl", """
    Функция Т(X: Число): Число Экспорт
        Ф = y => y * 2;
        Возврат Ф(X);
    КонецФункции
    """);
        p.Write("B.tbsl", """
    Функция Тест(): Число Экспорт
        Перем R: Число;
        R = A.Т(x => x * 2);
        Возврат R;
    КонецФункции
    """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        // Runtime идёт первым — порядок важен для CLI (сначала положить runtime в конфиг,
        // потом пользовательские модули, чтобы `Экспорт`-функции лямбд были доступны)
        Assert.StartsWith("__typedbsl_runtime_", result.Modules[0].Name);
    }

    [Fact]
    public void DefinedType_In_Project_ResolvesToUnion()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция F(В: Массив<ОпределяемыйТип.ПрисоединенныйФайл>) Экспорт
        КонецФункции
        """);
        p.Write("Configuration.xml",
            "<MetaDataObject xmlns=\"http://v8.1c.ru/8.3/MDClasses\"><Configuration/></MetaDataObject>");
        p.Write("DefinedTypes/ПрисоединенныйФайл.xml", """
        <?xml version="1.0" encoding="UTF-8"?>
        <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
            <DefinedType uuid="dddd1111-2222-3333-4444-555555555555">
                <Properties>
                    <Name>ПрисоединенныйФайл</Name>
                    <Type>
                        <Types>Строка</Types>
                        <Types>СправочникСсылка.ПрисоединенныеФайлы</Types>
                    </Type>
                </Properties>
            </DefinedType>
        </MetaDataObject>
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
    }

    // ───────────── P5-33: модули, переданные текстом (тестовый фреймворк) ─────────────

    [Fact]
    public void Source_Modules_Are_Compiled_With_Project()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Тест(): Число Экспорт
            Возврат Б.Удвоить(2);
        КонецФункции
        """);

        // Б — не файл манифеста, а модуль «из памяти» (так CLI подключает
        // Утверждения/Тесты): для остальной компиляции он обычный модуль проекта.
        var result = new ProjectPipeline().Run(p.ManifestPath, sourceModules:
        [
            new SourceModule("Б", ModuleKind.ServerCommon, """
                Функция Удвоить(X: Число): Число Экспорт
                    Возврат X * 2;
                КонецФункции
                """),
        ]);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.Contains(result.Modules, m => m.Name == "Б");
        var a = result.Modules.Single(m => m.Name == "A");
        Assert.Contains("Возврат Б.Удвоить(2);", a.Code);
    }

    [Fact]
    public void Source_Module_Duplicate_Name_Is_Error()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, sourceModules:
        [
            new SourceModule("A", ModuleKind.ServerCommon, "Функция Другое(): Число Экспорт Возврат 1; КонецФункции"),
        ]);

        Assert.True(result.HasErrors);
        Assert.Contains("Имя модуля 'A' уже занято", string.Join("; ", result.Diagnostics));
    }

    [Fact]
    public void Module_Diagnostics_Carry_Source_File()
    {
        // В проекте модулей много: диагностика должна знать свой файл
        // (относительно каталога манифеста), иначе CLI не подскажет, где искать.
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A", "kind": "server-common" },
            { "file": "sub/B.tbsl", "name": "B", "kind": "server-common" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Удвоить(X: Число): Число Экспорт
            Возврат X * 2;
        КонецФункции
        """);
        p.Write("sub/B.tbsl", """
        Функция Сломано(): Число Экспорт
            Возврат "строка";
        КонецФункции
        """);

        // strict: присваивание строки в Число — ошибка (в нестрогом режиме — предупреждение).
        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.True(result.HasErrors);
        var error = result.Diagnostics.First(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Equal("sub/B.tbsl", error.File);
    }

    [Fact]
    public void Lint_On_Declaration_Runs_Signature_Rules_Only()
    {
        // `.d.tbsl` — только объявления: тел нет, поэтому правила про тела
        // («объявляет возврат, но в теле нет 'Возврат'») к нему не применяются,
        // а правила уровня сигнатур и bsldoc — применяются.
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/Модуль.d.tbsl", "name": "Модуль", "external": true }
        ] }
        """);
        p.Write("extern/Модуль.d.tbsl", """
        Функция БезАннотации(Х: Число) Экспорт
        КонецФункции

        Функция САннотацией(Х: Число): Число Экспорт
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, lint: true);

        var diags = result.Diagnostics
            .Where(d => d.Code is not null)
            .Select(d => d.Code!)
            .ToList();
        Assert.Contains(LintRuleCodes.MissingReturnAnnotation, diags);
        Assert.Contains(LintRuleCodes.MissingBsldoc, diags);
        Assert.DoesNotContain(LintRuleCodes.MissingReturn, diags);
    }

    [Fact]
    public void External_Declaration_Is_Not_Linted_Without_Lint_Flag()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "extern/Модуль.d.tbsl", "name": "Модуль", "external": true }
        ] }
        """);
        p.Write("extern/Модуль.d.tbsl", """
        Функция САннотацией(Х: Число): Число Экспорт
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);

        Assert.False(result.HasErrors);
        Assert.DoesNotContain(result.Diagnostics, d => d.Code == LintRuleCodes.MissingBsldoc);
    }

    // ───────────── P4-24a: вывод типа возврата через границу модулей ─────────────

    [Fact]
    public void CrossModule_Exported_Return_Type_Is_Inferred_By_Pipeline()
    {
        // Экспорт-функция без аннотации: конвейер выводит её тип возврата
        // (InferProjectReturnTypesPass), поэтому несовместимое присваивание в
        // другом модуле — ошибка, а не молчание из-за Unknown.
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" },
            { "file": "B.tbsl", "name": "B" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Пять() Экспорт
            Возврат 5;
        КонецФункции
        """);
        p.Write("B.tbsl", """
        Функция Тест()
            Б: Строка = A.Пять();
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void CrossModule_Exported_Return_Type_Is_Inferred_Without_False_Errors()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" },
            { "file": "B.tbsl", "name": "B" }
        ] }
        """);
        p.Write("A.tbsl", """
        Функция Пять() Экспорт
            Возврат 5;
        КонецФункции
        """);
        p.Write("B.tbsl", """
        Функция Тест(): Число
            Возврат A.Пять();
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
    }

    // ───────────── P4-29: вывод не уходит из --out-dir ─────────────

    [Fact]
    public void Module_Outside_Manifest_Is_Written_Flat_Inside_Output()
    {
        // Запись манифеста может указать за пределы каталога манифеста
        // (`"file": "../src/Модуль.tbsl"`). Путь вывода не должен начинаться с
        // `..`: иначе `Path.Combine(out, ..)` уводит файл из `--out-dir` в дерево
        // исходников. Внешний исходник кладётся плоско по имени файла.
        var root = Path.Combine(Path.GetTempPath(), "typedbsl-p429-" + Guid.NewGuid().ToString("N"));
        try
        {
            var proj = Path.Combine(root, "proj");
            var src = Path.Combine(root, "src");
            Directory.CreateDirectory(proj);
            Directory.CreateDirectory(src);
            File.WriteAllText(Path.Combine(src, "Модуль.tbsl"), """
            Функция Удвоить(X: Число): Число Экспорт
                Возврат X * 2;
            КонецФункции
            """);
            var manifest = Path.Combine(proj, "typedbsl.json");
            File.WriteAllText(manifest, """
            { "version": 1, "modules": [
                { "file": "../src/Модуль.tbsl", "name": "Модуль" }
            ] }
            """);

            var result = new ProjectPipeline().Run(manifest);
            Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

            var module = Assert.Single(result.Modules);
            Assert.Equal("Модуль.bsl", module.RelativePath);
            Assert.DoesNotContain("..", module.RelativePath);

            // Тот же путь, что выберет CLI: файл лёг внутрь --out-dir, а не рядом с .tbsl.
            var outDir = Path.Combine(root, "out");
            var target = TypedBsl.Cli.OutputPaths.Resolve(outDir, module.RelativePath);
            Assert.Equal(Path.Combine(Path.GetFullPath(outDir), "Модуль.bsl"), target);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.WriteAllText(target, module.Code);
            Assert.True(File.Exists(target));
            Assert.Contains("Возврат X * 2;", File.ReadAllText(target));
            Assert.False(File.Exists(Path.Combine(src, "Модуль.bsl")));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Same_File_Name_In_Subfolders_Is_Fine_But_Outside_Manifest_Collides()
    {
        // Одинаковое имя файла в подкаталогах каталога манифеста — не проблема:
        // пути вывода сохраняют структуру (a/Модели.bsl, b/Модели.bsl) и карты
        // строк не пересекаются. Проблема — у внешних исходников: они кладутся
        // плоско по имени файла, и два `../…/Модели.tbsl` дают один путь вывода.
        // Раньше один молча перезаписывал другой (вместе с картой) — теперь Error.
        var root = Path.Combine(Path.GetTempPath(), "typedbsl-col-" + Guid.NewGuid().ToString("N"));
        try
        {
            var proj = Path.Combine(root, "proj");
            Directory.CreateDirectory(Path.Combine(proj, "a"));
            Directory.CreateDirectory(Path.Combine(proj, "b"));
            Directory.CreateDirectory(Path.Combine(root, "src1"));
            Directory.CreateDirectory(Path.Combine(root, "src2"));
            const string body = "Функция Ф(): Число Экспорт\n    Возврат 1;\nКонецФункции\n";
            File.WriteAllText(Path.Combine(proj, "a", "Модели.tbsl"), body);
            File.WriteAllText(Path.Combine(proj, "b", "Модели.tbsl"), body);
            File.WriteAllText(Path.Combine(root, "src1", "Модели.tbsl"), body);
            File.WriteAllText(Path.Combine(root, "src2", "Модели.tbsl"), body);

            // Внутри каталога манифеста — без ошибок, пути вывода различны.
            var ok = Path.Combine(proj, "typedbsl.json");
            File.WriteAllText(ok, """
            { "version": 1, "modules": [
                { "file": "a/Модели.tbsl", "name": "МоделиА", "kind": "server-common" },
                { "file": "b/Модели.tbsl", "name": "МоделиБ", "kind": "server-common" }
            ] }
            """);
            var fine = new ProjectPipeline().Run(ok);
            Assert.False(fine.HasErrors, string.Join("; ", fine.Diagnostics));
            Assert.Equal(
                new[] { "a/Модели.bsl", "b/Модели.bsl" },
                fine.Modules.Select(m => m.RelativePath).OrderBy(p => p, StringComparer.Ordinal));
            Assert.Equal(
                new[] { "a/Модели.tbsl", "b/Модели.tbsl" },
                fine.Modules.Select(m => m.SourcePath!).OrderBy(p => p, StringComparer.Ordinal));

            // Вне каталога манифеста — оба в `Модели.bsl` в корне вывода: ошибка.
            // Манифест — в отдельном каталоге: загрузчик ищет в каталоге именно
            // `typedbsl.json` (второй манифест рядом с первым не читается).
            var proj2 = Path.Combine(root, "proj2");
            Directory.CreateDirectory(proj2);
            var bad = Path.Combine(proj2, "typedbsl.json");
            File.WriteAllText(bad, """
            { "version": 1, "modules": [
                { "file": "../src1/Модели.tbsl", "name": "МоделиОдин", "kind": "server-common" },
                { "file": "../src2/Модели.tbsl", "name": "МоделиДва", "kind": "server-common" }
            ] }
            """);
            var result = new ProjectPipeline().Run(bad);

            Assert.True(result.HasErrors);
            var error = Assert.Single(result.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
            Assert.Contains("один файл вывода 'Модели.bsl'", error.Message);
            Assert.Contains("'МоделиОдин' (../src1/Модели.tbsl)", error.Message);
            Assert.Contains("'МоделиДва' (../src2/Модели.tbsl)", error.Message);
            Assert.Contains("Исходники вне каталога манифеста выводятся плоско", error.Message);
            Assert.Equal("../src2/Модели.tbsl", error.File);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }
}
