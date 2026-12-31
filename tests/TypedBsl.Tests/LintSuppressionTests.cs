using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using Xunit;

/// <summary>
/// P4-14d: управляющие комментарии линтера
/// (<c>// typedbsl-lint-disable[-line|-next-line]</c>, <c>…-enable</c>).
/// </summary>
public class LintSuppressionTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = false)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateWithLint()
            .Run(module, isStrict: strict, sourceText: source).Diagnostics;
    }

    private static string GenerateBsl(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateWithLint().Run(module, sourceText: source);
        return new BslCodeGenerator().Generate(result.FinalModule).Code;
    }

    private static int Count(IReadOnlyList<Diagnostic> diags, string code)
        => diags.Count(d => string.Equals(d.Code, code, StringComparison.OrdinalIgnoreCase));

    // ───────────── коды правил ─────────────

    [Fact]
    public void Lint_Diagnostics_Carry_Rule_Code()
    {
        var diags = Analyze("""
        Процедура П()
            Х = 1;
            Х = Х;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Code == LintRuleCodes.SelfAssign && d.Message.Contains("самой себе"));
    }

    // ───────────── disable-next-line / disable-line ─────────────

    [Fact]
    public void Disable_Next_Line_Suppresses_Self_Assign()
    {
        var diags = Analyze("""
        Процедура П()
            Х = 1;
            // typedbsl-lint-disable-next-line self-assign
            Х = Х;
        КонецПроцедуры
        """);
        Assert.Equal(0, Count(diags, LintRuleCodes.SelfAssign));
    }

    [Fact]
    public void Disable_Next_Line_Applies_Only_To_Next_Line()
    {
        var diags = Analyze("""
        Процедура П()
            Х = 1;
            // typedbsl-lint-disable-next-line self-assign
            Х = Х;
            Х = Х;
        КонецПроцедуры
        """);
        Assert.Equal(1, Count(diags, LintRuleCodes.SelfAssign));
    }

    [Fact]
    public void Disable_Line_Trailing_Suppresses_Same_Line()
    {
        var diags = Analyze("""
        Процедура П()
            Х = 1;
            Х = Х; // typedbsl-lint-disable-line self-assign
        КонецПроцедуры
        """);
        Assert.Equal(0, Count(diags, LintRuleCodes.SelfAssign));
    }

    [Fact]
    public void Disable_Next_Line_For_Other_Rule_Keeps_Diagnostic()
    {
        var diags = Analyze("""
        Процедура П()
            Х = 1;
            // typedbsl-lint-disable-next-line constant-condition
            Х = Х;
        КонецПроцедуры
        """);
        Assert.Equal(1, Count(diags, LintRuleCodes.SelfAssign));
    }

    // ───────────── disable / enable ─────────────

    [Fact]
    public void Disable_Enable_Range_Suppresses_Only_Inside()
    {
        var diags = Analyze("""
        Процедура П()
            Х = 1;
            // typedbsl-lint-disable self-assign
            Х = Х;
            Х = Х;
            // typedbsl-lint-enable self-assign
            Х = Х;
        КонецПроцедуры
        """);
        Assert.Equal(1, Count(diags, LintRuleCodes.SelfAssign));
    }

    [Fact]
    public void Disable_Without_Rules_Suppresses_All_Lint_Rules()
    {
        var diags = Analyze("""
        Процедура П()
            // typedbsl-lint-disable
            Если Истина Тогда
                Х = 1;
            КонецЕсли;
            // typedbsl-lint-enable
        КонецПроцедуры
        """);
        Assert.Equal(0, Count(diags, LintRuleCodes.ConstantCondition));
    }

    [Fact]
    public void Disable_Suppresses_Error_Severity_Lint_Rule()
    {
        var diags = Analyze("""
        // typedbsl-lint-disable-next-line missing-return
        Функция Ф(): Число
        КонецФункции
        """);
        Assert.Equal(0, Count(diags, LintRuleCodes.MissingReturn));
    }

    // ───────────── границы подавления ─────────────

    [Fact]
    public void Semantic_Errors_Are_Not_Suppressed()
    {
        // Семантические ошибки не подавляются даже «глухим»
        // `// typedbsl-lint-disable` без списка правил: подавляются только
        // правила линтера (P4-30: у семантической ошибки свой код, но он
        // не правило линтера).
        var diags = Analyze("""
        Процедура П()
            // typedbsl-lint-disable
            Х: Число = "строка";
            // typedbsl-lint-enable
        КонецПроцедуры
        """, strict: true);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Code == DiagnosticCodes.TypeMismatch &&
            !LintRuleCodes.IsKnown(d.Code));
    }

    [Fact]
    public void Unknown_Rule_Name_Is_Warning_And_Not_Suppressed()
    {
        var diags = Analyze("""
        Процедура П()
            Х = 1;
            // typedbsl-lint-disable-next-line self-asign
            Х = Х;
        КонецПроцедуры
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Warning &&
            d.Message.Contains("Неизвестное правило линтера 'self-asign'"));
        Assert.Equal(1, Count(diags, LintRuleCodes.SelfAssign));
    }

    [Fact]
    public void Unknown_Rule_Name_Reported_Once()
    {
        // Предупреждения разбора управляющих комментариев выдаёт только
        // SemanticAnalyzePass (Apply); проходы со своими lint-диагностиками
        // (BsldocLintPass) фильтруют через Filter и их не дублируют.
        var diags = Analyze("""
        Процедура П()
            Х = 1;
            // typedbsl-lint-disable-next-line self-asign
            Х = Х;
        КонецПроцедуры
        """);
        Assert.Equal(1, diags.Count(d => d.Message.Contains("Неизвестное правило линтера")));
    }

    // ───────────── интеграция с остальным конвейером ─────────────

    [Fact]
    public void Suppression_Comment_Is_Not_Copied_To_Bsl()
    {
        var bsl = GenerateBsl("""
        Процедура П()
            Х = 1;
            // typedbsl-lint-disable-next-line self-assign
            Х = Х;
        КонецПроцедуры
        """);
        Assert.DoesNotContain("typedbsl-lint", bsl);
    }

    [Fact]
    public void Lint_Comment_At_File_Start_Is_Not_A_Control_Comment()
    {
        var diags = Analyze("""
        // typedbsl-lint-disable-next-line missing-return-annotation
        Функция Ф()
            Возврат 1;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains("управляющего комментария"));
        Assert.Equal(0, Count(diags, LintRuleCodes.MissingReturnAnnotation));
    }

    // ───────────── разбор (unit) ─────────────

    [Fact]
    public void Multiple_Rules_And_Reason_Are_Parsed()
    {
        var s = LintSuppressions.Parse(
            "// typedbsl-lint-disable-next-line self-assign, self-compare -- так задумано\nХ = 1;\n");
        Assert.True(s.IsSuppressed(2, LintRuleCodes.SelfAssign));
        Assert.True(s.IsSuppressed(2, LintRuleCodes.SelfCompare));
        Assert.False(s.IsSuppressed(2, LintRuleCodes.ConstantCondition));
        Assert.False(s.IsSuppressed(3, LintRuleCodes.SelfAssign));
        Assert.Empty(s.CommentDiagnostics);
    }

    [Fact]
    public void Rule_Names_Are_Case_Insensitive_And_Star_Means_All()
    {
        var byName = LintSuppressions.Parse("// typedbsl-lint-disable-next-line Self-Assign\n");
        Assert.True(byName.IsSuppressed(2, LintRuleCodes.SelfAssign));

        var byStar = LintSuppressions.Parse("// typedbsl-lint-disable-next-line *\n");
        Assert.True(byStar.IsSuppressed(2, LintRuleCodes.SelfAssign));
        Assert.True(byStar.IsSuppressed(2, LintRuleCodes.ConstantCondition));
    }

    // ───────────── коды новых правил (14–18) ─────────────

    [Fact]
    public void Disable_Next_Line_Suppresses_Str_Template_Args()
    {
        var diags = Analyze("""
        Процедура П()
            // typedbsl-lint-disable-next-line str-template-args
            Сообщить(СтрШаблон("%1 %2", "а"));
        КонецПроцедуры
        """);
        Assert.Equal(0, Count(diags, LintRuleCodes.StrTemplateArgs));
    }

    // ───────────── коды новых правил (35) ─────────────

    [Fact]
    public void Disable_Next_Line_Suppresses_Explicit_Any()
    {
        var diags = Analyze("""
        // typedbsl-lint-disable-next-line explicit-any
        Функция Ф(З: Любое): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Equal(0, Count(diags, LintRuleCodes.ExplicitAny));
    }

    [Fact]
    public void Disable_Line_Suppresses_Explicit_Any_Only_On_That_Line()
    {
        var diags = Analyze("""
        Функция Ф(З: Любое): Число   // typedbsl-lint-disable-line explicit-any
            Перем Х: Любое;
            Возврат 1;
        КонецФункции
        """);
        Assert.Equal(1, Count(diags, LintRuleCodes.ExplicitAny));
    }

    // ───────────── T-10: управляющий комментарий не разрывает bsldoc ─────────────

    // T-10: `// typedbsl-lint-disable-next-line` пишут прямо над функцией, то есть
    // между блоком bsldoc и объявлением. Раньше такой комментарий разрывал
    // «описание → функция» и bsldoc считался отсутствующим.
    [Fact]
    public void Disable_Next_Line_Comment_Does_Not_Break_Bsldoc_Block()
    {
        var diags = Analyze("""
        // Удваивает значение.
        //
        // Параметры:
        //  * Х - Число - аргумент.
        //
        // Возвращаемое значение:
        //  * Число - результат.
        // typedbsl-lint-disable-next-line missing-return-annotation
        Функция Двойное(Х: Число) Экспорт
            Возврат Х * 2;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d =>
            d.Code == LintRuleCodes.MissingBsldoc || d.Code == LintRuleCodes.InvalidBsldoc);
        Assert.Equal(0, Count(diags, LintRuleCodes.MissingReturnAnnotation));
    }
}
