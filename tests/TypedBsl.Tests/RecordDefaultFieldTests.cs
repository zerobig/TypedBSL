using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// P3-7: значения по умолчанию у полей Record — <c>Record Point(X: Число, Y: Число = 0)</c>.
///
/// Конструктор Record'а позиционный, поэтому значение по умолчанию допустимо
/// только у хвостовых полей; пропускать в <c>Новый X(...)</c> можно ровно их.
/// В BSL значение подставляет сама платформа: ctor-helper получает
/// <c>Функция __typedbsl_record_Point(X, Y = 0)</c>.
/// </summary>
public class RecordDefaultFieldTests
{
    private static CodegenResult RunCode(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault().Run(module, isStrict: strict);
        if (pipeline.HasErrors)
            return new CodegenResult("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(pipeline.FinalModule);
        return new CodegenResult(cg.Code,
            pipeline.Diagnostics.Concat(cg.Diagnostics).ToList());
    }

    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault().Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Parsing ─────────────

    [Fact]
    public void Field_Default_Is_Kept_In_Ast()
    {
        var m = new AstBuilder().Build(
            new BslParserService().Parse(
                "Record Point(X: Число, Y: Число = 0);").Tree);
        var fields = m.RecordsOrEmpty.Single().Fields;
        Assert.Null(fields[0].DefaultValue);
        Assert.NotNull(fields[1].DefaultValue);
    }

    // ───────────── Codegen ─────────────

    [Fact]
    public void Helper_Signature_Carries_Default_Value()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число = 0);
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция __typedbsl_record_Point(X, Y = 0)", r.Code);
        Assert.Contains("Новый Структура(\"__typedbsl_type, X, Y\", \"Point\", X, Y)", r.Code);
    }

    [Fact]
    public void Construction_Omits_Trailing_Field()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число = 0);

        Процедура Тест()
            P = Новый Point(1);
            Q = Новый Point(1, 2);
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("P = __typedbsl_record_Point(1);", r.Code);
        Assert.Contains("Q = __typedbsl_record_Point(1, 2);", r.Code);
    }

    [Fact]
    public void All_Fields_Defaulted_Allows_Empty_Ctor()
    {
        var r = RunCode("""
        Record Options(Depth: Число = 0, Verbose: Булево = Ложь);

        Процедура Тест()
            O = Новый Options();
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция __typedbsl_record_Options(Depth = 0, Verbose = Ложь)", r.Code);
        Assert.Contains("O = __typedbsl_record_Options();", r.Code);
    }

    // ───────────── Type checking ─────────────

    [Fact]
    public void Omitting_Field_Without_Default_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            P = Новый Point(1);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Недостаточно аргументов для Record 'Point'"));
    }

    [Fact]
    public void Omitting_Field_Before_Defaulted_Is_Error()
    {
        // Пропущен обязательный X (позиция 1), передан только Y — тоже недобор.
        var diags = Analyze("""
        Record Point(X: Число, Y: Число = 0);

        Процедура Тест()
            P = Новый Point(, 2);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не может быть пропущен"));
    }

    [Fact]
    public void Default_Value_Type_Mismatch_Is_Error()
    {
        var diags = Analyze("""
        Record Bad(X: Число = "нет");
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("несовместимо с типом поля"));
        Assert.DoesNotContain(diags, d =>
            d.Message.Contains("пока не поддерживаются"));
    }

    [Fact]
    public void Default_Value_Of_Wrong_Type_At_Callsite_Is_Still_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число = 0);

        Процедура Тест()
            P = Новый Point(1, "не число");
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Аргумент 2"));
    }

    // ───────────── Errors in declaration ─────────────

    [Fact]
    public void Non_Trailing_Default_Is_Error()
    {
        var diags = Analyze("""
        Record Bad(X: Число = 0, Y: Число);
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("не может идти после поля со значением по умолчанию"));
    }

    // ───────────── Derived records ─────────────

    [Fact]
    public void Derived_Record_Does_Not_Inherit_Defaults()
    {
        // ctor-helper производного Record'а генерируется без значений по
        // умолчанию (RecordAliasMaterializePass), поэтому пропускать поля нельзя —
        // лучше ошибка компиляции, чем «Недостаточно параметров» в рантайме 1С.
        var diags = Analyze("""
        Рекорд Point(X: Число, Y: Число = 0);
        Рекорд Full = Расширить<Point, {Z: Строка}>;

        Процедура Тест()
            F = Новый Full(1, 2, "a");
            G = Новый Full(1, 2);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Недостаточно аргументов для Record"));
        Assert.DoesNotContain(diags, d => d.Message.Contains("Аргумент"));
    }
}
