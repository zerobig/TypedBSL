using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// R2: проекции типов. <c>Внутри&lt;Обёртка&lt;T&gt;&gt;</c> → <c>T</c>;
/// <c>ПоляВ&lt;Обёртка, Record&gt;</c> → Record с полями <c>Обёртка&lt;T&gt;</c>
/// (вложенные Record'ы — рекурсивно, с остановкой на цикле).
/// </summary>
public class TypeProjectionTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    private static IReadOnlyList<Diagnostic> Errors(string source)
        => Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

    /// <summary>Обёртка с одним параметром типа.</summary>
    private const string Wrapper = "Рекорд Необязательно<T>(Значение: T) КонецРекорда\n";

    private const string Records =
        "Рекорд Адрес(Город: Строка, Индекс: Число) КонецРекорда\n" +
        "Рекорд Товар(Имя: Строка, Цена: Число, Адрес: Адрес) КонецРекорда\n";

    // ───────────── Внутри<Обёртка<T>> ─────────────

    [Fact]
    public void Inner_Of_Wrapper_Is_Type_Argument()
    {
        var diags = Analyze(Wrapper + """

        Функция Тест(Х: Внутри<Необязательно<Число>>): Число
            Возврат Х;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Inner_Of_Array_Is_Element_Type()
    {
        var diags = Analyze("""
        Функция Тест(Х: Внутри<Массив<Строка>>): Строка
            Возврат Х;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Inner_Of_Wrong_Type_Is_Error()
    {
        var diags = Errors("""
        Функция Тест(Х: Внутри<Число>): Число
            Возврат Х;
        КонецФункции
        """);
        var diag = Assert.Single(diags);
        Assert.Contains("'Внутри' применимо к типу с одним параметром типа", diag.Message);
    }

    [Fact]
    public void Inner_Of_Type_With_Two_Parameters_Is_Error()
    {
        var diags = Errors("""
        Рекорд Пара<T, U>(Первый: T, Второй: U) КонецРекорда

        Функция Тест(Х: Внутри<Пара<Число, Строка>>): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("одним параметром типа"));
    }

    [Fact]
    public void Inner_Without_Arguments_Is_Error()
    {
        var diags = Errors("""
        Функция Тест(Х: Внутри): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("ровно один аргумент"));
    }

    // ───────────── ПоляВ<Обёртка, Record> ─────────────

    [Fact]
    public void FieldsIn_Wraps_Every_Field()
    {
        var diags = Analyze(Wrapper + Records + """

        Функция Тест(П: ПоляВ<Необязательно, Адрес>): Строка
            Г: Необязательно<Строка> = П.Город;
            Ин: Необязательно<Число> = П.Индекс;
            Возврат П.Город.Значение;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void FieldsIn_Field_Has_Wrapper_Type_Not_Inner_Type()
    {
        var diags = Errors(Wrapper + Records + """

        Функция Тест(П: ПоляВ<Необязательно, Адрес>): Число
            Возврат П.Город;
        КонецФункции
        """);
        // Тип поля — Необязательно<Строка>, а не Строка.
        Assert.Contains(diags, d =>
            d.Message.Contains("Необязательно<Строка>") && d.Message.Contains("Number"));
    }

    [Fact]
    public void FieldsIn_Recurses_Into_Nested_Record()
    {
        var diags = Analyze(Wrapper + Records + """

        Функция Тест(П: ПоляВ<Необязательно, Товар>): Строка
            А: Необязательно<ПоляВ<Необязательно, Адрес>> = П.Адрес;
            Г: Необязательно<Строка> = П.Адрес.Значение.Город;
            Возврат Г.Значение;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void FieldsIn_Stops_Recursion_On_Self_Referencing_Record()
    {
        // `Узел` ссылается на себя через union: поле заворачивается целиком,
        // разворачивать нечего — бесконечной рекурсии нет.
        var diags = Analyze(Wrapper + """

        Рекорд Узел(Значение: Число, Следующий: Узел | Неопределено) КонецРекорда

        Функция Тест(П: ПоляВ<Необязательно, Узел>): Необязательно<Число>
            Возврат П.Значение;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void FieldsIn_Incompatible_With_Source_Record()
    {
        // Проекция — отдельный номинальный Record: с исходным несовместима.
        var diags = Errors(Wrapper + Records + """

        Функция Сделать(): ПоляВ<Необязательно, Адрес>
            Возврат Новый Адрес("Москва", 1);
        КонецФункции
        """);
        Assert.NotEmpty(diags);
    }

    [Fact]
    public void FieldsIn_Wrapper_Must_Have_One_Type_Parameter()
    {
        var diags = Errors(Records + """

        Функция Тест(П: ПоляВ<Адрес, Адрес>): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("имя обёртки с одним параметром типа"));
    }

    [Fact]
    public void FieldsIn_Second_Argument_Must_Be_Record()
    {
        var diags = Errors(Wrapper + """

        Функция Тест(П: ПоляВ<Необязательно, Число>): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("применимо только к Record'у"));
    }

    [Fact]
    public void FieldsIn_Requires_Two_Arguments()
    {
        var diags = Errors(Wrapper + """

        Функция Тест(П: ПоляВ<Необязательно>): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains(diags, d => d.Message.Contains("ровно два аргумента"));
    }

    [Fact]
    public void FieldsIn_Text_Is_Canonical_Name_Without_Fields()
    {
        var diags = Errors(Wrapper + Records + """

        Функция Тест(П: ПоляВ<Необязательно, Адрес>): Строка
            Возврат П;
        КонецФункции
        """);
        var diag = Assert.Single(diags);
        Assert.Contains("'ПоляВ<Необязательно, Адрес>'", diag.Message);
    }

    [Fact]
    public void FieldsIn_Result_Is_Usable_As_Table_Schema()
    {
        // Результат проекции — обычный RecordType: годится в схему ТЗ.
        var diags = Analyze(Wrapper + Records + """

        Процедура Тест(ТЗ: ТаблицаЗначений<ПоляВ<Необязательно, Адрес>>)
            Стр = ТЗ.Добавить();
            Г: Необязательно<Строка> = Стр.Город;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }
}


/// <summary>
/// R2 через границу модуля: проекция от чужого Record'а
/// (<c>ПоляВ&lt;A.Необязательно, A.Адрес&gt;</c>) — резолвится тем же
/// <c>TypeRefResolver</c>, что и локальная (включая <c>ProjectSymbolTable</c>).
/// </summary>
public class TypeProjectionsCrossModuleTests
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

    private const string TypesModule = """
        Рекорд Необязательно<T>(Значение: T) Экспорт КонецРекорда
        Рекорд Адрес(Город: Строка, Индекс: Число) Экспорт КонецРекорда

        Функция Город(П: ПоляВ<Необязательно, Адрес>): Необязательно<Строка> Экспорт
            Возврат П.Город;
        КонецФункции
        """;

    [Fact]
    public void CrossModule_Projection_In_Parameter_Is_Resolved()
    {
        var ctx = MakeProject(new[]
        {
            ("A", TypesModule),
            ("B", """
            Процедура Тест(П: ПоляВ<A.Необязательно, A.Адрес>)
                Г: A.Необязательно<Строка> = П.Город;
            КонецПроцедуры
            """),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void CrossModule_Projection_Inner_Is_Resolved()
    {
        var ctx = MakeProject(new[]
        {
            ("A", TypesModule),
            ("B", """
            Функция Тест(Х: Внутри<A.Необязательно<Число>>): Число
                Возврат Х;
            КонецФункции
            """),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void CrossModule_Projection_Exported_Signature_Keeps_Projection()
    {
        // Сигнатура экспортной функции модуля A резолвится ProjectSymbolTable'ом:
        // вызов с проекцией того же вида сходится по типу.
        var ctx = MakeProject(new[]
        {
            ("A", TypesModule),
            ("B", """
            Функция Тест(П: ПоляВ<A.Необязательно, A.Адрес>): A.Необязательно<Строка>
                Возврат A.Город(П);
            КонецФункции
            """),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }
}
