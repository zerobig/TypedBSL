using TypedBsl.Compiler;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class ProjectPipelineTests
{
    private sealed class TempProject : IDisposable
    {
        public string Root { get; }
        public string ManifestPath { get; }

        public TempProject(string manifest)
        {
            Root = Path.Combine(Path.GetTempPath(), "typedbsl-proj-" + Guid.NewGuid().ToString("N"));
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
        #Использовать "_JSON"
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
        #Использовать "_JSON"
        Функция Разобрать(): Число Экспорт
            Возврат _JSON.ИзСтроки("{}");
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath, isStrict: true);
        Assert.True(result.HasErrors);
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
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("empty body"));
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
        #Использовать "A"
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
        #Использовать "A"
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
    public void Missing_Using_Is_Error()
    {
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
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("uses 'Nope'"));
    }

    [Fact]
    public void Circular_Dependency_Is_Error()
    {
        using var p = new TempProject("""
        { "version": 1, "modules": [
            { "file": "A.tbsl", "name": "A" },
            { "file": "B.tbsl", "name": "B" }
        ] }
        """);
        p.Write("A.tbsl", """
        #Использовать "B"
        Функция T(): Число Экспорт Возврат 1; КонецФункции
        """);
        p.Write("B.tbsl", """
        #Использовать "A"
        Функция U(): Число Экспорт Возврат 2; КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Circular"));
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
        #Использовать "A"
        Функция Тест(): Число Экспорт
            Перем R: Число;
            R = A.Применить(x => x * 2, 5);
            Возврат R;
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Cross-module HoF"));
    }

    [Fact]
    public void Manifest_Not_Found_Is_Error()
    {
        var result = new ProjectPipeline().Run("/tmp/nonexistent-manifest-xxx/typedbsl.json");
        Assert.True(result.HasErrors);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("Manifest not found"));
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
    #Использовать "A"
    Функция Тест(): Число Экспорт
        Перем R: Число;
        R = A.Применить(x => x * 2, 5);
        Возврат R;
    КонецФункции
    """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        // Runtime-модуль сгенерирован и знает про B
        var runtime = result.Modules.Single(m => m.Name == GeneratedNames.ServerRuntimeModuleName);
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
        Assert.Contains("__typedbsl_runtime_server.__typedbsl_invoke(Ф, X)", a.Code);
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
            .Where(m => m.Name == GeneratedNames.ServerRuntimeModuleName)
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
        Assert.DoesNotContain(result.Modules,
            m => m.Name == GeneratedNames.ServerRuntimeModuleName);
        Assert.DoesNotContain(result.Modules,
            m => m.Name == GeneratedNames.ClientRuntimeModuleName);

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
            d.Message.Contains("reserved for the runtime"));
    }

    [Fact]
    public void Using_Runtime_Module_Is_Warning()
    {
        using var p = new TempProject("""
    { "version": 1, "modules": [
        { "file": "A.tbsl", "name": "A" }
    ] }
    """);
        p.Write("A.tbsl", """
    #Использовать "__typedbsl_runtime_server"
    Функция F(): Число Экспорт
        Возврат 1;
    КонецФункции
    """);

        var result = new ProjectPipeline().Run(p.ManifestPath);
        // Не ошибка — warning, компиляция продолжается
        Assert.False(result.HasErrors);
        Assert.Contains(result.Diagnostics, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("attached automatically"));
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
    #Использовать "A"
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
}
