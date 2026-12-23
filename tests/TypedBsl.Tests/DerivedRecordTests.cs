using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// P2-15g: производные Record'ы — <c>БезПолей&lt;Point, "А"&gt;</c> (аналог
/// <c>Omit</c>), <c>ТолькоПоля&lt;Point, "А"&gt;</c> (<c>Pick</c>),
/// <c>Расширить&lt;Point, {...}&gt;</c> / <c>Расширить&lt;Point, Размер&gt;</c>
/// (Extend/Merge). Производный Record — обычный <see cref="RecordType"/> с
/// каноническим именем, поэтому годится в схему <c>ТаблицаЗначений&lt;...&gt;</c>,
/// а совместим только с точно так же построенной производной (номинальность).
/// </summary>
public class DerivedRecordTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    /// <summary>Три поля разных типов: сужение видно по типам.</summary>
    private const string Point = "Рекорд Point(А: Число, Б: Строка, В: Дата) КонецРекорда";

    // ───────────── БезПолей (Omit) ─────────────

    [Fact]
    public void WithoutFields_Table_Row_Has_Remaining_Fields()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, "А">>)
            Стр = ТЗ.Добавить();
            Б: Строка = Стр.Б;
            В: Дата = Стр.В;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void WithoutFields_Removed_Field_Is_Error()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, "А">>)
            Стр = ТЗ.Добавить();
            Стр.А = 1;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Record 'БезПолей<Point, \"А\">' не имеет поля 'А'", diag.Message);
    }

    [Fact]
    public void WithoutFields_Multiple_Fields_Are_Removed()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, "А", "В">>)
            Стр = ТЗ.Добавить();
            Стр.А = 1;
            Стр.В = '20250101';
            Стр.Б = "ок";
        КонецПроцедуры
        """);
        Assert.Equal(2, diags.Count);
        Assert.All(diags, d => Assert.Equal(DiagnosticSeverity.Error, d.Severity));
        Assert.Contains(diags, d => d.Message.Contains("не имеет поля 'А'"));
        Assert.Contains(diags, d => d.Message.Contains("не имеет поля 'В'"));
    }

    [Fact]
    public void WithoutFields_Unknown_Field_Is_Error()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, "Нет">>)
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Record 'Point' не имеет поля 'Нет'", diag.Message);
    }

    [Fact]
    public void WithoutFields_Unknown_Field_NonStrict_Is_Warning()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, "Нет">>)
        КонецПроцедуры
        """, strict: false);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Warning, diag.Severity);
    }

    [Fact]
    public void WithoutFields_No_Field_Names_Is_Error()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point>>)
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("хотя бы одно имя поля", diag.Message);
    }

    [Fact]
    public void WithoutFields_Field_Argument_Must_Be_String_Literal()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, Point>>)
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("имя поля строковым литералом", diag.Message);
    }

    // ───────────── ТолькоПоля (Pick) ─────────────

    [Fact]
    public void OnlyFields_Table_Row_Has_Only_Listed_Fields()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<ТолькоПоля<Point, "А">>)
            Стр = ТЗ.Добавить();
            А: Число = Стр.А;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void OnlyFields_Not_Listed_Field_Is_Error()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<ТолькоПоля<Point, "А", "Б">>)
            Стр = ТЗ.Добавить();
            Стр.В = '20250101';
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Record 'ТолькоПоля<Point, \"А\", \"Б\">' не имеет поля 'В'", diag.Message);
    }

    [Fact]
    public void OnlyFields_Unknown_Field_Is_Error()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<ТолькоПоля<Point, "Нет">>)
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Record 'Point' не имеет поля 'Нет'", diag.Message);
    }

    // ───────────── Расширить (Extend / Merge) ─────────────

    [Fact]
    public void Extend_With_Inline_Struct_Adds_Typed_Field()
    {
        // Второй Рекорд объявлять не нужно: `{Цвет: Строка}` — inline-структура.
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<Расширить<Point, {Цвет: Строка}>>)
            Стр = ТЗ.Добавить();
            Цвет: Строка = Стр.Цвет;
            А: Число = Стр.А;
            Стр.Цвет = "красный";
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Extend_With_Inline_Struct_Field_Has_Declared_Type()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<Расширить<Point, {Цвет: Строка}>>)
            Стр = ТЗ.Добавить();
            Стр.Цвет = 1;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("в поле 'Цвет' типа 'String'", diag.Message);
    }

    [Fact]
    public void Extend_With_Record_Merges_Fields()
    {
        var diags = Analyze(Point + """

        Рекорд Размер(Вес: Число) КонецРекорда

        Процедура Тест(ТЗ: ТаблицаЗначений<Расширить<Point, Размер>>)
            Стр = ТЗ.Добавить();
            Вес: Число = Стр.Вес;
            Б: Строка = Стр.Б;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Extend_With_Multiple_Arguments_Adds_All_Fields()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<Расширить<Point, {Цвет: Строка}, {Вес: Число}>>)
            Стр = ТЗ.Добавить();
            Цвет: Строка = Стр.Цвет;
            Вес: Число = Стр.Вес;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Extend_Duplicate_Field_Is_Error()
    {
        // Расширить только добавляет: то же имя поля — ошибка, а не замена.
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<Расширить<Point, {А: Строка}>>)
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Поле 'А' уже есть в 'Point'", diag.Message);
    }

    [Fact]
    public void Override_Field_Type_Via_WithoutFields_And_Extend()
    {
        // Аналог `Omit<Point, 'А'> & { А: Строка }` из TypeScript.
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<Расширить<БезПолей<Point, "А">, {А: Строка}>>)
            Стр = ТЗ.Добавить();
            А: Строка = Стр.А;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Override_Field_Type_Old_Type_Is_Rejected()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<Расширить<БезПолей<Point, "А">, {А: Строка}>>)
            Стр = ТЗ.Добавить();
            А: Число = Стр.А;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Нельзя присвоить 'String' в 'Number'", diag.Message);
    }

    [Fact]
    public void Extend_With_NonRecord_Second_Argument_Is_Error()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<Расширить<Point, Число>>)
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("должен быть Record'ом или структурой", diag.Message);
    }

    [Fact]
    public void Extend_Without_Second_Argument_Is_Error()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<Расширить<Point>>)
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Расширить", diag.Message);
    }


    // ───────────── Ошибки в первом аргументе ─────────────

    [Theory]
    [InlineData("БезПолей", "Число, \"А\"")]
    [InlineData("ТолькоПоля", "Число, \"А\"")]
    [InlineData("Расширить", "Число, {Цвет: Строка}")]
    public void NonRecord_Source_Is_Error(string ctor, string args)
    {
        var diags = Analyze($"""

        Процедура Тест(ТЗ: ТаблицаЗначений<{ctor}<{args}>>)
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains($"Первый аргумент '{ctor}' должен быть Record'ом", diag.Message);
        Assert.Contains("'Number'", diag.Message);
    }

    // ───────────── Идентичность и совместимость ─────────────

    [Fact]
    public void Field_Order_And_Case_Do_Not_Affect_Identity()
    {
        // Каноническое имя: поля в порядке исходного Record'а и в его написании.
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, "Б", "А">>)
            Копия: ТаблицаЗначений<БезПолей<Point, "а", "б">> = ТЗ;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Different_Derivations_Are_Incompatible()
    {
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, "А">>)
            Другая: ТаблицаЗначений<БезПолей<Point, "Б">> = ТЗ;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("ТаблицаЗначений<БезПолей<Point, \"А\">>", diag.Message);
        Assert.Contains("ТаблицаЗначений<БезПолей<Point, \"Б\">>", diag.Message);
    }

    [Fact]
    public void Derived_Record_Is_Not_Compatible_With_Base()
    {
        // Record'ы номинальны: производная — отдельный тип, а не подтип Point.
        var diags = Analyze(Point + """

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Point, "А">>)
            База: ТаблицаЗначений<Point> = ТЗ;
        КонецПроцедуры
        """);
        var diag = Assert.Single(diags);
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("ТаблицаЗначений<Point>", diag.Message);
    }

    [Fact]
    public void Derived_Record_Text_Does_Not_Repeat_Fields()
    {
        // Схема производного Record'а уже целиком в имени, поэтому `ToString`
        // не дописывает список полей — иначе подсказка LSP печатает их дважды.
        var derived = new RecordType(
            "Расширить<Point, {Цвет: Строка}>",
            new[]
            {
                new RecordField("А", TypedBsl.Compiler.Semantics.Types.Type.Number),
                new RecordField("Цвет", TypedBsl.Compiler.Semantics.Types.Type.String),
            },
            null);
        Assert.Equal("Расширить<Point, {Цвет: Строка}>", derived.ToString());

        // Обычный Record по-прежнему показывает поля — и по-русски.
        var plain = new RecordType(
            "Point",
            new[] { new RecordField("А", TypedBsl.Compiler.Semantics.Types.Type.Number) },
            null);
        Assert.Equal("Point{А: Число}", plain.ToString());

        // Тот же текст — для показа человеку (подсказка LSP), но с учётом union.
        var union = UnionType.Normalize(new TypedBsl.Compiler.Semantics.Types.Type[]
        {
            derived, TypedBsl.Compiler.Semantics.Types.Type.Undefined,
        });
        Assert.Equal("Расширить<Point, {Цвет: Строка}> | Неопределено", TypeText.Format(union));
    }

    // ───────────── Gradual (Любое / generic) ─────────────

    [Fact]
    public void Any_Source_Is_Dynamic()
    {
        // Схема по «Любое» не выводится — молча динамика, как ТаблицаЗначений<Любое>.
        var diags = Analyze("""

        Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<Любое, "А">>)
            Стр = ТЗ.Добавить();
            Стр.ЧегоУгодно = 1;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Generic_Parameter_Source_Is_Dynamic()
    {
        var diags = Analyze("""

        Процедура Тест<T>(ТЗ: ТаблицаЗначений<Расширить<T, {Цвет: Строка}>>)
            Стр = ТЗ.Добавить();
            Стр.ЧегоУгодно = 1;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Прочие позиции типа ─────────────

    [Fact]
    public void String_Literal_As_Type_Is_Literal_Type()
    {
        // R7: строковый литерал в позиции типа — литеральный тип (`"А"`), а не
        // ошибка: значение-литерал подходит, произвольная строка — нет.
        var diags = Analyze("""

        Процедура Тест(Х: "А")
            Принять(Х);
        КонецПроцедуры

        Процедура Принять(Х: "А")
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Derived_Record_In_Array_Element_Is_Typed()
    {
        // Производный Record — обычный тип: работает и в Массив<T>, и в возврате.
        var diags = Analyze(Point + """

        Функция Список(): Массив<БезПолей<Point, "А">>
            Возврат Новый Массив;
        КонецФункции

        Процедура Тест()
            Б: Строка = Список().Получить(0).Б;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }
}


/// <summary>
/// P2-15g через границу модуля: производный Record от чужого Record'а
/// (<c>БезПолей&lt;A.Point, "А"&gt;</c>) и в аннотации параметра, и в сигнатуре
/// экспортной функции (её резолвит <c>ProjectSymbolTable.Build.Resolve</c>).
/// </summary>
public class DerivedRecordsCrossModuleTests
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
    {
        var module = ctx.ByName[moduleName].Ast;
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true, project: ctx)
            .Diagnostics;
    }

    private const string PointsModule = """
        Рекорд Point(А: Число, Б: Строка) Экспорт КонецРекорда

        Функция ДанныеБезА(): ТаблицаЗначений<БезПолей<Point, "А">> Экспорт
            Возврат Новый ТаблицаЗначений;
        КонецФункции
        """;

    [Fact]
    public void CrossModule_Derived_Record_In_Parameter_Is_Resolved()
    {
        var ctx = MakeProject(new[]
        {
            ("A", PointsModule),
            ("B", """
            Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<A.Point, "А">>)
                Стр = ТЗ.Добавить();
                Б: Строка = Стр.Б;
            КонецПроцедуры
            """),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void CrossModule_Derived_Record_Removed_Field_Is_Error()
    {
        var ctx = MakeProject(new[]
        {
            ("A", PointsModule),
            ("B", """
            Процедура Тест(ТЗ: ТаблицаЗначений<БезПолей<A.Point, "А">>)
                Стр = ТЗ.Добавить();
                Стр.А = 1;
            КонецПроцедуры
            """),
        });

        var diag = Assert.Single(AnalyzeModule(ctx, "B"));
        Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
        Assert.Contains("Record 'БезПолей<A.Point, \"А\">' не имеет поля 'А'", diag.Message);
    }

    [Fact]
    public void CrossModule_Exported_Function_With_Derived_Schema_Keeps_Schema()
    {
        // Схема возврата через ProjectSymbolTable: имя производного Record'а
        // (A.Point) совпадает с именем в самом модуле A — совместимость есть.
        var ctx = MakeProject(new[]
        {
            ("A", PointsModule),
            ("B", """
            Процедура Тест()
                Стр = A.ДанныеБезА().Добавить();
                Б: Строка = Стр.Б;
            КонецПроцедуры
            """),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }
}

