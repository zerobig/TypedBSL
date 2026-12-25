using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Query;
using TypedBsl.Testing;
using Xunit;

/// <summary>
/// P-6: Self-тип Record'а — <c>ЭтотТип</c> в объявлении Record'а означает сам
/// этот Record (ориентир — <c>this</c>-тип TypeScript, <c>Self</c> в Rust).
///
/// Реализовано подстановкой в AST до семантики (<c>SelfTypeSubstitutePass</c>):
/// <c>ЭтотТип</c> — синоним имени Record'а в его же объявлении, поэтому работает
/// в полях, сигнатурах и телах методов. Вне Record'а — ошибка.
/// </summary>
public class SelfTypeTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        // sourceText: как в CLI/проектном режиме — проход видит текст модуля и
        // срабатывает его быстрый путь «`ЭтотТип` в тексте не встречается».
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict, sourceText: source).Diagnostics;
    }

    private static (string Code, IReadOnlyList<Diagnostic> Diags) Compile(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault().Run(module, isStrict: true);
        if (pipeline.HasErrors)
            return ("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(pipeline.FinalModule);
        return (cg.Code, pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    private static ProjectContext MakeProject((string Name, string Source)[] modules)
    {
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        foreach (var m in modules)
        {
            var parse = new BslParserService().Parse(m.Source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = m.Name };
            ctx.AddModule(new ModuleInfo(m.Name, "/tmp/" + m.Name, ModuleKind.ServerCommon, ast));
        }
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));
        return ctx;
    }

    private static IReadOnlyList<Diagnostic> AnalyzeModule(ProjectContext ctx, string moduleName)
    {
        var module = ctx.ByName[moduleName].Ast;
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true, project: ctx).Diagnostics;
    }

    // ───────────── Возврат метода ─────────────

    [Fact]
    public void Return_Self_Type_Is_The_Record()
    {
        var diags = Analyze("""
        Рекорд Точка(X: Число, Y: Число)
            Функция Сдвиг(DX: Число): ЭтотТип
                Возврат Новый ЭтотТип(this.X + DX, this.Y);
            КонецФункции
        КонецРекорда

        Процедура Тест()
            Т = Новый Точка(1, 2);
            С: Точка = Т.Сдвиг(3);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Return_Self_Type_Is_Not_Another_Record()
    {
        // Record'ы номинальны: `ЭтотТип` в Точке — это Точка, а не совместимая
        // по полям ДругаяТочка.
        var diags = Analyze("""
        Рекорд Точка(X: Число, Y: Число)
            Функция Сдвиг(DX: Число): ЭтотТип
                Возврат Новый ЭтотТип(this.X + DX, this.Y);
            КонецФункции
        КонецРекорда

        Рекорд ДругаяТочка(X: Число, Y: Число) КонецРекорда

        Процедура Тест()
            Т = Новый Точка(1, 2);
            С: ДругаяТочка = Т.Сдвиг(3);
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Точка", diag.Message);
        Assert.Contains("ДругаяТочка", diag.Message);
    }

    [Fact]
    public void Self_Type_As_Method_Parameter()
    {
        var ok = Analyze("""
        Рекорд Точка(X: Число, Y: Число)
            Функция Равна(Другая: ЭтотТип): Булево
                Возврат this.X = Другая.X И this.Y = Другая.Y;
            КонецФункции
        КонецРекорда

        Процедура Тест()
            А = Новый Точка(1, 2);
            В = Новый Точка(1, 2);
            Б: Булево = А.Равна(В);
        КонецПроцедуры
        """);
        Assert.Empty(ok);

        var bad = Analyze("""
        Рекорд Точка(X: Число, Y: Число)
            Функция Равна(Другая: ЭтотТип): Булево
                Возврат this.X = Другая.X;
            КонецФункции
        КонецРекорда

        Процедура Тест()
            А = Новый Точка(1, 2);
            Б: Булево = А.Равна(5);
        КонецПроцедуры
        """);
        Assert.Contains(bad, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Поля ─────────────

    [Fact]
    public void Self_Type_As_Field_Gives_Recursive_Record()
    {
        var diags = Analyze("""
        Рекорд Узел(Значение: Число, Следующий: ЭтотТип | Неопределено) КонецРекорда

        Процедура Тест()
            У = Новый Узел(1, Новый Узел(2, Неопределено));
            С: Узел | Неопределено = У.Следующий;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Self_Type_Field_Is_Not_Undefined_Without_Narrowing()
    {
        // Без сужения union `Узел | Неопределено` в поле `Узел` не положить —
        // значит, поле действительно получило тип Record'а, а не «Любое».
        var diags = Analyze("""
        Рекорд Узел(Значение: Число, Следующий: ЭтотТип | Неопределено) КонецРекорда

        Процедура Тест()
            У = Новый Узел(1, Неопределено);
            С: Узел = У.Следующий;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("Узел", diag.Message);
    }

    // ───────────── Именованный производный Record ─────────────

    [Fact]
    public void Self_Type_In_Derived_Record_Is_The_Derived_Record()
    {
        var diags = Analyze("""
        Рекорд Базовый(X: Число, Y: Число) КонецРекорда

        Рекорд ТочкаЦвет = Расширить<Базовый, {Цвет: Строка}>
            Функция Клон(): ЭтотТип
                Возврат Новый ЭтотТип(this.X, this.Y, this.Цвет);
            КонецФункции
        КонецРекорда

        Процедура Тест()
            Т = Новый ТочкаЦвет(1, 2, "красный");
            К: ТочкаЦвет = Т.Клон();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Self_Type_In_Derived_Record_Is_Not_Base_Record()
    {
        var diags = Analyze("""
        Рекорд Базовый(X: Число, Y: Число) КонецРекорда

        Рекорд ТочкаЦвет = Расширить<Базовый, {Цвет: Строка}>
            Функция Клон(): ЭтотТип
                Возврат Новый ЭтотТип(this.X, this.Y, this.Цвет);
            КонецФункции
        КонецРекорда

        Процедура Тест()
            Т = Новый ТочкаЦвет(1, 2, "красный");
            К: Базовый = Т.Клон();
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags, d => d.Severity == DiagnosticSeverity.Error);
        Assert.Contains("ТочкаЦвет", diag.Message);
        Assert.Contains("Базовый", diag.Message);
    }

    // ───────────── Кодогенерация ─────────────

    [Fact]
    public void New_Self_Type_Generates_Record_Constructor()
    {
        var r = Compile("""
        Рекорд Точка(X: Число, Y: Число)
            Функция Клон(): ЭтотТип
                Возврат Новый ЭтотТип(this.X, this.Y);
            КонецФункции
        КонецРекорда
        """);
        Assert.All(r.Diags, d => Assert.NotEqual(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains("Новый Структура(\"__typedbsl_type, X, Y\", \"Точка\"", r.Code);
        Assert.DoesNotContain("ЭтотТип", r.Code);
    }

    // ───────────── Прочие позиции внутри Record'а ─────────────

    [Fact]
    public void EtoTipZnch_With_Self_Type_Compiles_To_Record_Marker_Check()
    {
        var r = Compile("""
        Рекорд Точка(X: Число)
            Функция Проверить(З: Любое): Булево
                Возврат ЭтоТипЗнч(З, ЭтотТип);
            КонецФункции
        КонецРекорда
        """);
        Assert.All(r.Diags, d => Assert.NotEqual(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains("\"Точка\"", r.Code);
    }

    [Fact]
    public void Case_Pattern_With_Self_Type_Closes_Union()
    {
        // Паттерн `Когда ЭтотТип =>` — это `Когда A =>`: без подстановки Выбор
        // не был бы полным (не покрыта альтернатива A).
        var diags = Analyze("""
        Рекорд A(X: Число)
            Функция Имя(З: A | B): Строка
                Возврат Выбор З Когда ЭтотТип => "A" Когда B => "B" КонецВыбора;
            КонецФункции
        КонецРекорда

        Рекорд B(Y: Строка) КонецРекорда
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Value_Table_Of_Self_Type_In_Method_Signature()
    {
        var diags = Analyze("""
        Рекорд Точка(X: Число, Y: Число)
            Функция Сколько(ТЗ: ТаблицаЗначений<ЭтотТип>): Число
                Возврат ТЗ.Количество();
            КонецФункции
            Функция Таблица(): ТаблицаЗначений<ЭтотТип>
                Возврат Новый ТаблицаЗначений<ЭтотТип>();
            КонецФункции
        КонецРекорда

        Процедура Тест()
            Т = Новый Точка(1, 2);
            ТЗ = Т.Таблица();
            Н: Число = Т.Сколько(ТЗ);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Вне Record'а ─────────────

    [Fact]
    public void Self_Type_Outside_Record_In_Function_Signature_Is_Error()
    {
        var diags = Analyze("""
        Функция Ф(X: ЭтотТип): Число
            Возврат 1;
        КонецФункции
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("допустим только внутри Record'а", diag.Message);
    }

    [Fact]
    public void Self_Type_Outside_Record_In_Body_Is_Error()
    {
        var diags = Analyze("""
        Рекорд Точка(X: Число) КонецРекорда

        Функция Ф(): Число
            Возврат Новый ЭтотТип(1).X;
        КонецФункции
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("допустим только внутри Record'а", diag.Message);
    }

    [Fact]
    public void Self_Type_Outside_Record_In_Module_Variable_Is_Error()
    {
        var diags = Analyze("""
        Перем Г: ЭтотТип;
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("допустим только внутри Record'а"));
    }

    [Fact]
    public void Self_Type_In_Generic_Record_Is_Instantiated()
    {
        // P2-10: в generic-Record'е `ЭтотТип` — инстанс схемы (`Пара<T>`), а не
        // несвязанное имя. Метод `Необязательное(): ЭтотТип | Неопределено`
        // возвращает `Схема<T | Неопределено>`; у вызванного на `Схема<Число>`
        // это `Схема<Число | Неопределено>`.
        var diags = Analyze("""
        Рекорд Схема<T>(Значение: T)
            Функция Необязательное(): ЭтотТип | Неопределено
                Возврат Неопределено;
            КонецФункции
        КонецРекорда

        Процедура Тест()
            С = Новый Схема<Число>(5);
            Н = С.Необязательное();
            Если Н <> Неопределено Тогда
                Ч: Число = Н.Значение;
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Self_Type_In_Generic_Record_Field_Is_Instantiated()
    {
        // `Копия: ЭтотТип` в `Пара<T>` — поле типа `Пара<T>` (тот же параметр T):
        // присваивание `Пара<Число>` в него проходит, `Пара<Строка>` — нет.
        var ok = Analyze("""
        Рекорд Пара<T>(Первый: T, Копия: ЭтотТип | Неопределено) КонецРекорда

        Процедура Тест()
            П = Новый Пара<Число>(1, Неопределено);
            П.Копия = Новый Пара<Число>(2, Неопределено);
        КонецПроцедуры
        """);
        Assert.Empty(ok);

        var errors = Analyze("""
        Рекорд Пара<T>(Первый: T, Копия: ЭтотТип | Неопределено) КонецРекорда

        Процедура Тест()
            П = Новый Пара<Число>(1, Неопределено);
            П.Копия = Новый Пара<Строка>("а", Неопределено);
        КонецПроцедуры
        """).Where(d => d.Severity == DiagnosticSeverity.Error);
        Assert.Single(errors);
    }

    [Fact]
    public void Record_Named_Self_Type_Is_Reserved()
    {
        var diags = Analyze("""
        Рекорд ЭтотТип(X: Число) КонецРекорда
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("зарезервировано"));
    }

    // ───────────── Через границу модулей ─────────────

    [Fact]
    public void Self_Type_Works_Across_Module_Boundary()
    {
        // Схема экспортного Record'а едет в другой модуль из «сырого» AST —
        // Self-тип в поле и в сигнатуре метода должен подставляться и там.
        var ctx = MakeProject(new[]
        {
            ("Ядро", """
            Рекорд Узел(Значение: Число, Следующий: ЭтотТип | Неопределено) Экспорт
                Функция Клон(): ЭтотТип
                    Возврат Новый ЭтотТип(this.Значение, this.Следующий);
                КонецФункции
            КонецРекорда
            """),
            ("Приложение", """
            Процедура Тест()
                У = Новый Ядро.Узел(1, Неопределено);
                К: Ядро.Узел = У.Клон();
                С: Ядро.Узел | Неопределено = У.Следующий;
                Если С <> Неопределено Тогда
                    З: Число = С.Значение;
                КонецЕсли;
            КонецПроцедуры
            """),
        });

        Assert.Empty(AnalyzeModule(ctx, "Приложение"));
    }

    // ───────────── LSP (мини-pipeline без RecordDesugar) ─────────────

    [Fact]
    public void TypeInfoProvider_Sees_Self_Type()
    {
        var parse = new BslParserService().Parse("""
        Рекорд Узел(Значение: Число, Следующий: ЭтотТип | Неопределено) КонецРекорда
        """);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);

        var provider = new TypeInfoProvider(module, strict: true);

        Assert.Empty(provider.Diagnostics);
    }

    // ───────────── Сквозной прогон (нужен OneScript) ─────────────

    [Fact]
    public void Self_Type_Works_At_Runtime()
    {
        var oscript = OscriptLocator.Find();
        if (oscript is null) return;

        var parse = new BslParserService().Parse("""
        Рекорд Точка(X: Число, Y: Число)
            Функция Сдвиг(DX: Число): ЭтотТип
                Возврат Новый ЭтотТип(this.X + DX, this.Y);
            КонецФункции
        КонецРекорда

        Функция Тест(): Число Экспорт
            Т = Новый Точка(1, 2);
            С = Т.Сдвиг(10);
            Возврат С.X + С.Y;
        КонецФункции
        """);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault().Run(
            module, isStrict: true, moduleKind: ModuleKind.ServerCommon);
        Assert.False(pipeline.HasErrors, string.Join("; ", pipeline.Diagnostics));
        var code = new BslCodeGenerator().Generate(pipeline.FinalModule).Code;

        var run = Path.Combine(Path.GetTempPath(),
            "typedbsl-selftype-" + Guid.NewGuid().ToString("N"));
        var libraryDir = Path.Combine(run, OneScriptTestLayout.LibraryDirectoryName);
        Directory.CreateDirectory(libraryDir);
        try
        {
            File.WriteAllText(
                Path.Combine(libraryDir, OneScriptTestLayout.ModuleFileName("Модуль")), code);
            var script = Path.Combine(run, "run.os");
            File.WriteAllText(script, """
                #Использовать "./lib"
                Сообщить(Модуль.Тест());
                """);

            var (exit, stdout, stderr) = RunOscript(oscript, script, run);

            Assert.Equal(0, exit);
            Assert.Equal("13", stdout.Trim());   // (1 + 10) + 2
            Assert.Empty(stderr.Trim());
        }
        finally
        {
            try { Directory.Delete(run, recursive: true); } catch { }
        }
    }

    private static (int ExitCode, string StdOut, string StdErr) RunOscript(
        string oscriptPath, string scriptPath, string runDir)
    {
        var psi = new System.Diagnostics.ProcessStartInfo(oscriptPath)
        {
            WorkingDirectory = runDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            StandardOutputEncoding = System.Text.Encoding.UTF8,
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        psi.ArgumentList.Add(scriptPath);

        using var process = System.Diagnostics.Process.Start(psi)!;
        var stdout = process.StandardOutput.ReadToEnd();
        var stderr = process.StandardError.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, stdout, stderr);
    }
}
