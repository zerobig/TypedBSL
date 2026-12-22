using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class RecordTests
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
    public void Record_Declaration_Parses()
    {
        var m = new AstBuilder().Build(
            new BslParserService().Parse("Record Point(X: Число, Y: Число);").Tree);
        Assert.Single(m.RecordsOrEmpty);
        Assert.Equal("Point", m.RecordsOrEmpty[0].Name);
        Assert.Equal(2, m.RecordsOrEmpty[0].Fields.Count);
    }

    [Fact]
    public void Empty_Record_Parses()
    {
        var m = new AstBuilder().Build(
            new BslParserService().Parse("Record Empty();").Tree);
        Assert.Single(m.RecordsOrEmpty);
        Assert.Empty(m.RecordsOrEmpty[0].Fields);
    }

    [Fact]
    public void Record_With_EndRecord_Keyword_Parses()
    {
        var m = new AstBuilder().Build(
            new BslParserService().Parse("""
            Record Point(X: Число, Y: Число)
                Функция Sum(): Число
                    Возврат this.X + this.Y;
                КонецФункции
            EndRecord
            """).Tree);
        Assert.Single(m.RecordsOrEmpty);
        Assert.Equal("Point", m.RecordsOrEmpty[0].Name);
        Assert.NotNull(m.RecordsOrEmpty[0].Methods);
        Assert.Single(m.RecordsOrEmpty[0].Methods!);
    }

    [Fact]
    public void Record_With_Рекорд_КонецРекорда_Parses()
    {
        var m = new AstBuilder().Build(
            new BslParserService().Parse("""
            Рекорд Point(X: Число, Y: Число)
                Функция Sum(): Число
                    Возврат this.X + this.Y;
                КонецФункции
            КонецРекорда
            """).Tree);
        Assert.Single(m.RecordsOrEmpty);
        Assert.Equal("Point", m.RecordsOrEmpty[0].Name);
        Assert.NotNull(m.RecordsOrEmpty[0].Methods);
        Assert.Single(m.RecordsOrEmpty[0].Methods!);
    }

    // ───────────── Codegen ─────────────

    [Fact]
    public void New_Record_Generates_Helper_Call()
    {
        var r = RunCode("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            P = Новый Point(1, 2);
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("P = __typedbsl_record_Point(1, 2);", r.Code);
        Assert.Contains("Функция __typedbsl_record_Point(X, Y)", r.Code);
        Assert.Contains("Возврат Новый Структура(\"__typedbsl_type, X, Y\", \"Point\", X, Y);", r.Code);
    }

    [Fact]
    public void Empty_Record_Helper()
    {
        var r = RunCode("""
        Record Empty();
        Процедура Тест()
            E = Новый Empty();
        КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("E = __typedbsl_record_Empty();", r.Code);
        Assert.Contains("Возврат Новый Структура(\"__typedbsl_type\", \"Empty\");", r.Code);
    }

    // ───────────── Type checking ─────────────

    [Fact]
    public void Record_Field_Has_Correct_Type()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            P = Новый Point(1, 2);
            N: Число = P.X + P.Y;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Record_Constructor_Wrong_Arg_Type_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            P = Новый Point(1, "два");
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Аргумент 2"));
    }

    [Fact]
    public void Record_Field_Access_Unknown_Field_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            P = Новый Point(1, 2);
            Z: Число = P.Z;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("не имеет поля 'Z'"));
    }

    [Fact]
    public void Record_Field_Assign_Wrong_Type_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            P = Новый Point(1, 2);
            P.X = "не число";
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Calling_Record_As_Function_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            P = Point(1, 2);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Message.Contains("создаётся только через 'Новый"));
    }

    // ───────────── Nominal identity ─────────────

    [Fact]
    public void Two_Records_With_Same_Shape_Are_Not_Compatible()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Record Coord(X: Число, Y: Число);

        Функция F(P: Point)
        КонецФункции

        Процедура Тест()
            C = Новый Coord(1, 2);
            F(C);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Аргумент 1"));
    }

    [Fact]
    public void Record_Compatible_With_Itself()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Функция F(P: Point)
        КонецФункции

        Процедура Тест()
            P = Новый Point(1, 2);
            F(P);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Record_Compatible_With_Structura()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Функция F(S: Структура)
        КонецФункции

        Процедура Тест()
            P = Новый Point(1, 2);
            F(P);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Record in annotations ─────────────

    [Fact]
    public void Record_As_Param_Type_Works()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Функция Distance(A: Point, B: Point): Число
            DX = A.X - B.X;
            DY = A.Y - B.Y;
            Возврат DX * DX + DY * DY;
        КонецФункции

        Процедура Тест()
            A = Новый Point(0, 0);
            B = Новый Point(3, 4);
            D: Число = Distance(A, B);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Record_As_Return_Type_Works()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Функция Origin(): Point
            Возврат Новый Point(0, 0);
        КонецФункции

        Процедура Тест()
            P: Point = Origin();
            N: Число = P.X;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Record_As_Field_Of_Another_Record()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);
        Record Line(Start: Point, End: Point);

        Процедура Тест()
            L = Новый Line(Новый Point(0, 0), Новый Point(1, 1));
            X: Число = L.Start.X;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Errors ─────────────

    [Fact]
    public void Field_Without_Type_Is_Error()
    {
        var diags = Analyze("Record Bad(X, Y);");
        Assert.Contains(diags, d => d.Message.Contains("должно иметь явный тип"));
    }

    [Fact]
    public void Duplicate_Record_Name_Is_Error()
    {
        var diags = Analyze("""
        Record Point(X: Число);
        Record Point(X: Число);
        """);
        Assert.Contains(diags, d => d.Message.Contains("Дублирующийся Record 'Point'"));
    }

    [Fact]
    public void Record_As_Local_Var_Type_Works()
    {
        var diags = Analyze("""
        Record Point(X: Число, Y: Число);

        Процедура Тест()
            Перем P: Point;
            P = Новый Point(1, 2);
            N: Число = P.X;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── P2-17: Record в функциональном типе ─────────────

    [Fact]
    public void Record_In_Function_Type_Annotation_Is_Resolved()
    {
        // Раньше `(Заказ) => Число` резолвился через TypeConversion.FromRef →
        // NamedType("Заказ"), а не RecordType: вызов обработчика с Record'ом
        // ругался «ожидается 'Заказ', получено 'Заказ{…}'».
        var diags = Analyze("""
        Record Заказ(Номер: Строка, Сумма: Число);

        Функция Применить(Обработчик: (Заказ) => Число, З: Заказ): Число
            Возврат Обработчик(З);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Record_In_Function_Type_Annotation_Wrong_Arg_Is_Error()
    {
        var diags = Analyze("""
        Record Заказ(Номер: Строка, Сумма: Число);

        Функция Применить(Обработчик: (Заказ) => Число): Число
            Возврат Обработчик(42);
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("Заказ"));
    }

    // ───────────── P1-3b: самоссылающийся Record ─────────────

    [Fact]
    public void Self_Recursive_Record_Is_Ok()
    {
        var diags = Analyze("""
        Record Узел(Значение: Число, Следующий: Узел);

        Функция Длина(У: Узел): Число
            Если У.Следующий = Неопределено Тогда
                Возврат 1;
            КонецЕсли;
            Возврат 1 + Длина(У.Следующий);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Self_Recursive_Record_With_Optional_Field_Is_Ok()
    {
        var diags = Analyze("""
        Record Узел(Значение: Число, Следующий: Узел?);

        Процедура Тест()
            У2 = Новый Узел(2, Неопределено);
            У1 = Новый Узел(1, У2);
            С = У1.Следующий;
            Если С <> Неопределено Тогда
                N: Число = С.Значение;
            КонецЕсли;
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Self_Recursive_Record_Wrong_Field_Arg_Is_Error()
    {
        var diags = Analyze("""
        Record Узел(Значение: Число, Следующий: Узел?);

        Процедура Тест()
            У = Новый Узел(1, "нет");
        КонецПроцедуры
        """);
        // Текст типа обрывает рекурсию именем: `Следующий: Узел | Неопределено`
        // (иначе поле разворачивалось бы на глубину fixpoint'а, P1-3b).
        Assert.Contains(diags, d =>
            d.Message.Contains("Узел{Значение: Число, Следующий: Узел | Неопределено}"));
    }

    [Fact]
    public void Self_Recursive_Record_Field_Chain_Stops_At_Field_Count()
    {
        // Поля печатаются один раз — а не `records.Count + 2` вложенных
        // снапшотов из fixpoint'а.
        var diags = Analyze("""
        Record Узел(Значение: Число, Следующий: Узел?);

        Процедура Тест()
            У = Новый Узел(1, 2);
        КонецПроцедуры
        """);
        var msg = diags.Single().Message;
        Assert.Contains("Узел{Значение: Число, Следующий: Узел | Неопределено}", msg);
        Assert.DoesNotContain("Узел{Значение: Число, Следующий: Узел{", msg);
    }
}
