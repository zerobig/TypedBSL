using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// P2-15h: именованный производный Record — <c>Рекорд Полный = Расширить&lt;Point, {Цвет: Строка}&gt;</c>.
///
/// Один раз расширили (сузили) — присвоили имя и используете везде: поля
/// берутся из выражения типа, а сам <c>Полный</c> — новый номинальный Record
/// (как обычный: <c>Новый Полный(...)</c>, <c>ТаблицаЗначений&lt;Полный&gt;</c>,
/// <c>ЭтоТипЗнч(v, Полный)</c>, <c>Экспорт</c>, методы).
/// </summary>
public class RecordAliasTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    private static (string Code, IReadOnlyList<Diagnostic> Diags) Compile(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault().Run(module, isStrict: true);
        if (pipeline.HasErrors)
            return ("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(
            pipeline.FinalModule, emitDirectives: true);
        return (cg.Code, pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    /// <summary>Два поля разных типов: схема результата видна по типам полей.</summary>
    private const string Point = "Рекорд Point(А: Число, Б: Строка) КонецРекорда";

    // ───────────── Объявление и использование ─────────────

    [Fact]
    public void Alias_Extend_Adds_Field_And_Keeps_Base_Fields()
    {
        var diags = Analyze(Point + """

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>;

        Процедура Тест(ТЗ: ТаблицаЗначений<Полный>)
            Стр = ТЗ.Добавить();
            А: Число = Стр.А;
            Б: Строка = Стр.Б;
            Цвет: Строка = Стр.Цвет;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Alias_Narrowing_Removes_Field()
    {
        var diags = Analyze(Point + """

        Рекорд Краткий = ТолькоПоля<Point, "А">;

        Процедура Тест(ТЗ: ТаблицаЗначений<Краткий>)
            Стр = ТЗ.Добавить();
            А: Число = Стр.А;
            Б: Строка = Стр.Б;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Record 'Краткий' не имеет поля 'Б'", diag.Message);
    }

    [Fact]
    public void Alias_Has_Constructor_With_Fields_In_Order()
    {
        // `Новый Полный(...)` — аргументы как у обычного Record'а: сначала
        // поля базового (А, Б), затем добавленные (Цвет).
        var diags = Analyze(Point + """

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>;

        Процедура Тест()
            П: Полный = Новый Полный(1, "ок", "красный");
            Цвет: Строка = П.Цвет;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Alias_Constructor_Argument_Types_Are_Checked()
    {
        var diags = Analyze(Point + """

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>;

        Процедура Тест()
            П = Новый Полный(1, "ок", 42);
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Number", diag.Message);
    }

    [Fact]
    public void Alias_Is_Nominal_Not_Compatible_With_Base()
    {
        var diags = Analyze(Point + """

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>;

        Процедура Тест(ТЗ: ТаблицаЗначений<Полный>)
            База: ТаблицаЗначений<Point> = ТЗ;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("ТаблицаЗначений<Point>", diag.Message);
    }

    [Fact]
    public void Alias_Is_Not_Compatible_With_Inline_Derivation()
    {
        // `Полный` — своё имя типа: с `Расширить<Point, {Цвет: Строка}>` не
        // совместим (Record'ы номинальны). Совместимость даёт одно и то же имя.
        var diags = Analyze(Point + """

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>;

        Функция Данные(): Расширить<Point, {Цвет: Строка}>
            Возврат Новый Полный(1, "ок", "красный");
        КонецФункции
        """);
        Assert.NotEmpty(diags);
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
    }

    [Fact]
    public void Alias_Right_Side_Must_Be_A_Record()
    {
        var diags = Analyze("""

        Рекорд Плохой = Число;
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Правая часть объявления Record'а 'Плохой' должна быть Record'ом", diag.Message);
        Assert.Contains("'Number'", diag.Message);
    }

    [Fact]
    public void Alias_Right_Side_NonRecord_NonStrict_Is_Warning()
    {
        var diags = Analyze("""

        Рекорд Плохой = Число;
        """, strict: false);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
    }

    [Fact]
    public void Alias_Base_May_Be_Declared_Below()
    {
        // Фаза A.2 идёт после обычных Record'ов: базовый Record виден, даже
        // если объявлен ниже по тексту.
        var diags = Analyze("""

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>;

        Рекорд Point(А: Число) КонецРекорда;

        Процедура Тест(ТЗ: ТаблицаЗначений<Полный>)
            Стр = ТЗ.Добавить();
            Цвет: Строка = Стр.Цвет;
            А: Число = Стр.А;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Alias_Chain_Adds_Fields_Of_Both()
    {
        var diags = Analyze(Point + """

        Рекорд СВесом = Расширить<Point, {Вес: Число}>;
        Рекорд СЦветом = Расширить<СВесом, {Цвет: Строка}>;

        Процедура Тест(ТЗ: ТаблицаЗначений<СЦветом>)
            Стр = ТЗ.Добавить();
            Вес: Число = Стр.Вес;
            Цвет: Строка = Стр.Цвет;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Alias_Plain_Record_Copy_Is_New_Nominal_Type()
    {
        // Правая часть может быть просто именем Record'а: та же схема, но
        // своё имя (пригодится как короткий синоним / для переименования).
        var diags = Analyze(Point + """

        Рекорд Копия = Point;

        Процедура Тест()
            П: Копия = Новый Копия(1, "ок");
            А: Число = П.А;
            Б: Булево = ЭтоТипЗнч(П, Копия);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Alias_With_Methods()
    {
        var diags = Analyze(Point + """

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>
            Функция ЭтоКрасный(): Булево
                Возврат this.Цвет = "красный";
            КонецФункции
        КонецРекорда;

        Процедура Тест()
            П = Новый Полный(1, "ок", "красный");
            Б: Булево = П.ЭтоКрасный();
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Alias_Method_Name_Clashing_With_Field_Is_Error()
    {
        // Поля алиаса известны семантике (фаза A.2), поэтому проверка
        // «имя — и поле, и метод» работает как у обычного Record'а.
        var diags = Analyze(Point + """

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>
            Функция Цвет(): Булево
                Возврат Истина;
            КонецФункции
        КонецРекорда;
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("занято и полем, и методом", diag.Message);
    }

    [Fact]
    public void Alias_EtoTipZnch_And_Export_Are_Available()
    {
        var diags = Analyze(Point + """

        Рекорд Полный = Расширить<Point, {Цвет: Строка}> Экспорт;

        Процедура Тест()
            П = Новый Полный(1, "ок", "красный");
            Б: Булево = ЭтоТипЗнч(П, Полный);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Кодогенерация ─────────────

    [Fact]
    public void Alias_Emits_Helper_With_All_Fields()
    {
        var (code, diags) = Compile(Point + """

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>;

        &НаСервере
        Функция Тест(): Полный
            Возврат Новый Полный(1, "ок", "красный");
        КонецФункции
        """);
        Assert.Empty(diags);
        // Хелпер-конструктор: поля базового + добавленные, маркер — имя алиаса.
        Assert.Contains("Функция __typedbsl_record_Полный(А, Б, Цвет)", code);
        Assert.Contains(
            "Возврат Новый Структура(\"__typedbsl_type, А, Б, Цвет\", \"Полный\", А, Б, Цвет);",
            code);
        Assert.Contains("__typedbsl_record_Полный(1, \"ок\", \"красный\")", code);
    }

    [Fact]
    public void Alias_Method_Helper_Is_Emitted()
    {
        var (code, diags) = Compile(Point + """

        Рекорд Полный = Расширить<Point, {Цвет: Строка}>
            Функция ЭтоКрасный(): Булево
                Возврат this.Цвет = "красный";
            КонецФункции
        КонецРекорда;

        &НаСервере
        Функция Тест(): Булево
            Возврат Новый Полный(1, "ок", "красный").ЭтоКрасный();
        КонецФункции
        """);
        Assert.Empty(diags);
        Assert.Contains("Функция __typedbsl_record_Полный_ЭтоКрасный(__this)", code);
        Assert.Contains("__typedbsl_record_Полный_ЭтоКрасный(", code);
    }
}

/// <summary>
/// P2-15h через границу модуля: экспортный именованный производный Record
/// (<c>Рекорд Полный = Расширить&lt;Точка, {Цвет: Строка}&gt; Экспорт</c>) —
/// аннотации <c>A.Полный</c>, <c>Новый A.Полный(...)</c>, поля схемы и
/// цепочка алиасов в обратном порядке модулей манифеста.
/// </summary>
public class RecordAliasCrossModuleTests
{
    private static ProjectContext MakeProject((string Name, string Source)[] modules)
    {
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        foreach (var m in modules)
        {
            var parse = new BslParserService().Parse(m.Source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = m.Name };
            ctx.AddModule(new ModuleInfo(
                m.Name, "/tmp/" + m.Name, ModuleKind.ServerCommon, ast));
        }
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));
        return ctx;
    }

    private static IReadOnlyList<Diagnostic> AnalyzeModule(ProjectContext ctx, string moduleName)
        => CompilationPipeline.CreateDefault()
            .Run(ctx.ByName[moduleName].Ast, isStrict: true, project: ctx)
            .Diagnostics;

    private const string DataModule = """
        Рекорд Точка(А: Число) Экспорт КонецРекорда

        Рекорд Полный = Расширить<Точка, {Цвет: Строка}> Экспорт;

        Рекорд ТолькоА = ТолькоПоля<Полный, "А"> Экспорт;
        """;

    [Fact]
    public void CrossModule_Alias_Schema_And_Constructor_Work()
    {
        var ctx = MakeProject(new[]
        {
            ("A", DataModule),
            ("B", """
            Процедура Тест(ТЗ: ТаблицаЗначений<A.Полный>)
                Стр = ТЗ.Добавить();
                А: Число = Стр.А;
                Цвет: Строка = Стр.Цвет;
                П: A.Полный = Новый A.Полный(1, "красный");
            КонецПроцедуры
            """),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void CrossModule_Alias_Removed_Field_Is_Error()
    {
        var ctx = MakeProject(new[]
        {
            ("A", DataModule),
            ("B", """
            Процедура Тест(ТЗ: ТаблицаЗначений<A.ТолькоА>)
                Стр = ТЗ.Добавить();
                Стр.Цвет = "красный";
            КонецПроцедуры
            """),
        });

        var diag = Assert.Single(AnalyzeModule(ctx, "B"));
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Record 'A.ТолькоА' не имеет поля 'Цвет'", diag.Message);
    }

    [Fact]
    public void CrossModule_Alias_Chain_Resolves_Regardless_Of_Module_Order()
    {
        // Манифест: C → B → A. `C.Расширенный` ссылается на `B.СВесом`,
        // `B.СВесом` — на `A.Полный`: поля собираются до сходимости.
        var ctx = MakeProject(new[]
        {
            ("C", """
            Рекорд Расширенный = Расширить<B.СВесом, {Метка: Строка}> Экспорт;
            """),
            ("B", """
            Рекорд СВесом = Расширить<A.Полный, {Вес: Число}> Экспорт;
            """),
            ("A", DataModule),
        });

        var diags = CompilationPipeline.CreateDefault()
            .Run(ctx.ByName["C"].Ast, isStrict: true, project: ctx).Diagnostics;
        Assert.Empty(diags);

        // В соседнем модуле схема приходит целиком: поля всех трёх уровней.
        ctx.AddModule(new ModuleInfo("D", "/tmp/D", ModuleKind.ServerCommon,
            new AstBuilder().Build(new BslParserService().Parse("""
            Процедура Тест(ТЗ: ТаблицаЗначений<C.Расширенный>)
                Стр = ТЗ.Добавить();
                А: Число = Стр.А;
                Цвет: Строка = Стр.Цвет;
                Вес: Число = Стр.Вес;
                Метка: Строка = Стр.Метка;
            КонецПроцедуры
            """).Tree) with { ModuleName = "D" }));
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));
        Assert.Empty(AnalyzeModule(ctx, "D"));
    }

    [Fact]
    public void CrossModule_Alias_New_Emits_Qualified_Helper()
    {
        var ctx = MakeProject(new[]
        {
            ("A", DataModule),
            ("B", """
            &НаСервере
            Функция Тест(): A.Полный
                Возврат Новый A.Полный(1, "красный");
            КонецФункции
            """),
        });

        var pipeline = CompilationPipeline.CreateDefault()
            .Run(ctx.ByName["B"].Ast, isStrict: true, project: ctx);
        Assert.False(pipeline.HasErrors, string.Join("; ", pipeline.Diagnostics));
        var code = new BslCodeGenerator().Generate(
            pipeline.FinalModule, emitDirectives: true).Code;
        Assert.Contains("A.__typedbsl_record_Полный(1, \"красный\")", code);
    }
}
