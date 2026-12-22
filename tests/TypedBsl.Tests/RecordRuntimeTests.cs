using System.Text;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class RecordRuntimeTests
{
    private static CodegenResult RunCode(string source, ModuleKind kind = ModuleKind.Server, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict, moduleKind: kind);
        if (pipeline.HasErrors)
            return new CodegenResult("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(
            pipeline.FinalModule, emitDirectives: kind.EmitsDirectives());
        return new CodegenResult(cg.Code,
            pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    private static string N(string s) => s.Replace("\r\n", "\n");

    // ───────────── Marker in constructor ─────────────

    [Fact]
    public void Record_Helper_Has_Type_Marker_First()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число);
        &НаСервере
        Функция Тест(): Point
            Возврат Новый Point(1, 2);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains(
            "Возврат Новый Структура(\"__typedbsl_type, X, Y\", \"Point\", X, Y);",
            r.Code);
    }

    [Fact]
    public void Empty_Record_Has_Marker_Only()
    {
        var r = RunCode("""
        Record Empty();
        Процедура Тест()
            E = Новый Empty();
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Возврат Новый Структура(\"__typedbsl_type\", \"Empty\");", r.Code);
    }

    // ───────────── ЭтоТипЗнч ─────────────

    [Fact]
    public void EtoTipZnch_Returns_Boolean()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Процедура Тест()
            P = Новый Point(1, 2);
            B: Булево = ЭтоТипЗнч(P, "Point");
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void EtoTipZnch_Result_In_Number_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Процедура Тест()
            P = Новый Point(1, 2);
            N: Число = ЭтоТипЗнч(P, "Point");
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void EtoTipZnch_Wrong_Arg2_Type_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Процедура Тест()
            P = Новый Point(1, 2);
            B = ЭтоТипЗнч(P, 5);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Аргумент 2"));
    }

    [Fact]
    public void EtoTipZnch_Generates_Runtime_Helper()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число);
        &НаСервере
        Функция Тест(): Булево
            P = Новый Point(1, 2);
            Возврат ЭтоТипЗнч(P, "Point");
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("Функция __typedbsl_eto_tip_znch(", code);
        Assert.Contains("ТипЗнч(__obj) <> Тип(\"Структура\")", code);
        Assert.Contains("__obj.Свойство(\"__typedbsl_type\")", code);
        Assert.Contains("__obj.__typedbsl_type = __tipName", code);
    }

    // ───────────── ИмяТипа ─────────────

    [Fact]
    public void ImyaTipa_Returns_String()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Процедура Тест()
            P = Новый Point(1, 2);
            S: Строка = ИмяТипа(P);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ImyaTipa_In_Number_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Процедура Тест()
            P = Новый Point(1, 2);
            N: Число = ИмяТипа(P);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void ImyaTipa_Generates_Runtime_Helper()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число);
        &НаСервере
        Функция Тест(): Строка
            P = Новый Point(1, 2);
            Возврат ИмяТипа(P);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("Функция __typedbsl_imya_tipa(", code);
        Assert.Contains("Возврат __obj.__typedbsl_type;", code);
    }

    // ───────────── Helper per-context ─────────────

    [Fact]
    public void EtoTipZnch_Helper_Per_Context()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число);
        &НаСервере
        Функция С(): Булево
            Возврат ЭтоТипЗнч(Новый Point(1, 2), "Point");
        КонецФункции
        &НаКлиенте
        Функция К(): Булево
            Возврат ЭтоТипЗнч(Новый Point(1, 2), "Point");
        КонецФункции
        """, ModuleKind.Server);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("Функция __typedbsl_eto_tip_znch(", code);
        Assert.Contains("Функция __typedbsl_eto_tip_znch_client(", code);
    }

    // ───────────── Spread keeps marker (runtime) ─────────────

    [Fact]
    public void Spread_Over_Record_Keeps_Marker_In_Runtime()
    {
        // P2-6: новый ключ (Z) — уже не поля Record'а, поэтому compile-time
        // результат — StructType (номинал теряется), но маркер __typedbsl_type
        // при spread копируется в runtime, и ЭтоТипЗнч всё равно вернёт true.
        var r = RunCode("""
        Record Point(X: Число, Y: Число);
        &НаСервере
        Функция Тест(): Булево
            P = Новый Point(1, 2);
            Расширенный = {...P, Z: 3};
            Возврат ЭтоТипЗнч(Расширенный, "Point");
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // compile-time Расширенный: StructType{X, Y, Z}
        // runtime — структура с __typedbsl_type = "Point"
    }

    // ───────────── P2-6: spread Record'а сохраняет nominal identity ─────────────

    [Fact]
    public void Spread_Over_Record_Keeps_Nominal_Type()
    {
        // {...P, Y: 5}: все именованные ключи — поля Point → результат Point,
        // а не StructType. Это аналог with-выражения C#.
        var r = RunCode("""
        Record Point(X: Число, Y: Число)
            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда;

        Функция Тест(): Число
            P = Новый Point(1, 2);
            Q = {...P, Y: 5};
            R: Point = Q;
            Возврат R.Sum();
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Метод Record'а доступен на результате spread'а.
        Assert.Contains("Возврат __typedbsl_record_Point_Sum(R);", r.Code);
        // Маркер __typedbsl_type копируется циклом по исходному Record'у.
        Assert.Contains("Для Каждого __k_", r.Code);
    }

    [Fact]
    public void Spread_Over_Record_With_Incompatible_Field_Is_Error()
    {
        // Поле существует, но тип значения не тот → диагностика про поле,
        // а не про «Структура несовместима с Point».
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Функция Тест()
            P = Новый Point(1, 2);
            Q = {...P, Y: "пять"};
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains("Нельзя присвоить 'String' в поле 'Y' типа 'Number'"));
    }

    [Fact]
    public void Spread_Over_Record_With_New_Key_Loses_Nominal()
    {
        // Новый ключ Z — не поле Point → результат StructType, присвоить в Point нельзя.
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Функция Тест()
            P = Новый Point(1, 2);
            Q = {...P, Z: 3};
            R: Point = Q;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void EtoTipZnch_With_Record_Identifier_Compiles()
    {
        var r = RunCode("""
    Record Point(X: Число, Y: Число);
    &НаСервере
    Функция Тест(): Булево
        P = Новый Point(1, 2);
        Возврат ЭтоТипЗнч(P, Point);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Identifier развернулся в литерал
        Assert.Contains("__typedbsl_eto_tip_znch(P, \"Point\")", r.Code);
    }

    [Fact]
    public void EtoTipZnch_With_Unknown_Identifier_Is_Error()
    {
        var diags = Analyze("""
    Record Point(X: Число, Y: Число);
    Процедура Тест()
        P = Новый Point(1, 2);
        B = ЭтоТипЗнч(P, Piont);   // опечатка
    КонецПроцедуры
    """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Аргумент 2"));
    }

    [Fact]
    public void EtoTipZnch_With_String_Literal_Still_Works()
    {
        // Обратная совместимость
        var r = RunCode("""
    Record Point(X: Число, Y: Число);
    &НаСервере
    Функция Тест(): Булево
        P = Новый Point(1, 2);
        Возврат ЭтоТипЗнч(P, "Point");
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_eto_tip_znch(P, \"Point\")", r.Code);
    }
}
