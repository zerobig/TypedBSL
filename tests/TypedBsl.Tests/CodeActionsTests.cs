using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Query;
using Xunit;

/// <summary>
/// Quick fix'ы линтера (<see cref="CodeActions"/>): по диагностикам модуля
/// строятся текстовые правки. Проверяем, что правка привязана к диагностике,
/// а её применение к исходнику даёт ожидаемый текст.
/// </summary>
public class CodeActionsTests
{
    private static (ModuleAst Module, IReadOnlyList<Diagnostic> Diagnostics) Analyze(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var diags = CompilationPipeline.CreateWithLint()
            .Run(module, isStrict: false, sourceText: source).Diagnostics;
        return (module, diags);
    }

    private static IReadOnlyList<CodeActionFix> Fixes(string source)
    {
        var (module, diags) = Analyze(source);
        return CodeActions.Compute(module, source, diags);
    }

    private static CodeActionFix Fix(string source, string code, string titlePart)
        => Assert.Single(Fixes(source),
            f => f.Code == code && f.Title.Contains(titlePart, StringComparison.Ordinal));

    /// <summary>Применить правки к исходнику (диапазоны — в координатах
    /// исходного текста, поэтому правим с конца).</summary>
    private static string Apply(string source, IReadOnlyList<CodeActionEdit> edits)
    {
        var text = source;
        foreach (var edit in edits
            .OrderByDescending(e => e.Span.Line)
            .ThenByDescending(e => e.Span.Column))
        {
            var start = OffsetOf(text, edit.Span.Line, edit.Span.Column);
            var end = OffsetOf(text, edit.Span.EndLine, edit.Span.EndColumn);
            text = text[..start] + edit.NewText + text[end..];
        }
        return text;
    }

    private static int OffsetOf(string text, int line, int column)
    {
        var offset = 0;
        for (var l = 1; l < line; l++)
        {
            var nl = text.IndexOf('\n', offset);
            if (nl < 0) return text.Length;
            offset = nl + 1;
        }
        return Math.Min(offset + Math.Max(column, 0), text.Length);
    }

    // ───────────── привязка к диагностике ─────────────

    [Fact]
    public void No_Diagnostics_No_Fixes()
    {
        const string source = """
            Процедура П()
                Сообщить("а");
            КонецПроцедуры
            """;
        Assert.Empty(Fixes(source));
    }

    [Fact]
    public void Fix_Only_For_Reported_Diagnostics()
    {
        // Х = Х; — есть правило self-assign → правки есть (диагностика на строке 3).
        // Х = 1; — диагностики нет → для него правок нет.
        const string source = """
            Процедура П()
                Х = 1;
                Х = Х;
            КонецПроцедуры
            """;
        var fixes = Fixes(source);
        Assert.NotEmpty(fixes);
        Assert.All(fixes, f => Assert.Equal(3, f.DiagnosticSpan.Line));
    }

    // ───────────── удаление операторов ─────────────

    [Fact]
    public void Self_Assign_Fix_Deletes_Whole_Line()
    {
        const string source = """
            Процедура П()
                Х = 1;
                Х = Х;
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.SelfAssign, "Удалить присваивание");
        Assert.True(fix.IsPreferred);

        Assert.Equal("""
            Процедура П()
                Х = 1;
            КонецПроцедуры
            """, Apply(source, fix.Edits));
    }

    [Fact]
    public void Self_Assign_Fix_In_One_Liner_Deletes_Only_Statement()
    {
        // Оператор в одной строке с другими — удаляем только его, соседний код цел.
        const string source = """
            Процедура П(Х: Число)
                Если Истина Тогда Х = Х; КонецЕсли;
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.SelfAssign, "Удалить присваивание");

        Assert.Equal("""
            Процедура П(Х: Число)
                Если Истина Тогда  КонецЕсли;
            КонецПроцедуры
            """, Apply(source, fix.Edits));
    }

    [Fact]
    public void Useless_Return_Fix_Deletes_Line()
    {
        const string source = """
            Процедура П()
                Сообщить("а");
                Возврат;
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.UselessReturn, "Удалить лишний 'Возврат'");

        Assert.Equal("""
            Процедура П()
                Сообщить("а");
            КонецПроцедуры
            """, Apply(source, fix.Edits));
    }

    // ───────────── замена выражения ─────────────

    [Fact]
    public void Redundant_Object_Access_Fix_Drops_Prefix()
    {
        const string source = """
            Процедура Метод()
            КонецПроцедуры

            Процедура П()
                ЭтотОбъект.Метод();
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.RedundantObjectAccess, "Убрать 'ЭтотОбъект.'");

        Assert.Equal("""
            Процедура Метод()
            КонецПроцедуры

            Процедура П()
                Метод();
            КонецПроцедуры
            """, Apply(source, fix.Edits));
    }

    [Fact]
    public void Compare_With_Boolean_Fix_Keeps_Other_Operand()
    {
        const string source = """
            Процедура П(Флаг: Булево)
                Если Флаг = Истина Тогда
                    Сообщить("да");
                КонецЕсли;
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.CompareWithBoolean, "Упростить сравнение");

        Assert.Equal("""
            Процедура П(Флаг: Булево)
                Если Флаг Тогда
                    Сообщить("да");
                КонецЕсли;
            КонецПроцедуры
            """, Apply(source, fix.Edits));
    }

    [Fact]
    public void Compare_With_False_Fix_Negates_Operand()
    {
        const string source = """
            Процедура П(Флаг: Булево)
                Если Флаг = Ложь Тогда
                    Сообщить("нет");
                КонецЕсли;
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.CompareWithBoolean, "Упростить сравнение");

        Assert.Equal("""
            Процедура П(Флаг: Булево)
                Если Не Флаг Тогда
                    Сообщить("нет");
                КонецЕсли;
            КонецПроцедуры
            """, Apply(source, fix.Edits));
    }

    [Fact]
    public void Yoda_Condition_Fix_Swaps_Operands_And_Flips_Op()
    {
        const string source = """
            Процедура П(Х: Число)
                Если 5 < Х Тогда
                    Сообщить("больше");
                КонецЕсли;
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.YodaConditions, "Поменять операнды");

        Assert.Equal("""
            Процедура П(Х: Число)
                Если Х > 5 Тогда
                    Сообщить("больше");
                КонецЕсли;
            КонецПроцедуры
            """, Apply(source, fix.Edits));
    }

    [Fact]
    public void Useless_Ternary_Fix_Replaces_With_Condition()
    {
        const string source = """
            Процедура П(У: Булево)
                Х = ?(У, Истина, Ложь);
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.UselessTernary, "Заменить на условие");

        Assert.Equal("""
            Процедура П(У: Булево)
                Х = У;
            КонецПроцедуры
            """, Apply(source, fix.Edits));
    }

    [Fact]
    public void Useless_Ternary_Fix_Parenthesizes_Compound_Condition()
    {
        // Условие — составное выражение: без скобок приоритеты поменялись бы.
        const string source = """
            Процедура П(A: Булево, B: Булево)
                Х = ?(A И B, Истина, Ложь);
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.UselessTernary, "Заменить на условие");

        Assert.Equal("""
            Процедура П(A: Булево, B: Булево)
                Х = (A И B);
            КонецПроцедуры
            """, Apply(source, fix.Edits));
    }

    // ───────────── подавление правила ─────────────

    [Fact]
    public void Suppression_Fix_Inserts_Comment_And_Silences_Diagnostic()
    {
        const string source = """
            Процедура П()
                Х = 1;
                Х = Х;
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.SelfAssign, "Отключить правило");

        var patched = Apply(source, fix.Edits);
        Assert.Equal("""
            Процедура П()
                Х = 1;
                // typedbsl-lint-disable-next-line self-assign
                Х = Х;
            КонецПроцедуры
            """, patched);

        // После вставки комментария правило молчит.
        var (_, diags) = Analyze(patched);
        Assert.DoesNotContain(diags, d => d.Code == LintRuleCodes.SelfAssign);
    }

    // ───────────── неиспользуемый параметр лямбды ─────────────

    [Fact]
    public void Unused_Lambda_Param_Fix_Renames_With_Underscore()
    {
        const string source = """
            Процедура П()
                Ф = (X, Y) => X + 1;
            КонецПроцедуры
            """;
        var fix = Fix(source, LintRuleCodes.UnusedLambdaParam, "Переименовать 'Y'");

        var patched = Apply(source, fix.Edits);
        Assert.Equal("""
            Процедура П()
                Ф = (X, _Y) => X + 1;
            КонецПроцедуры
            """, patched);

        // Игнорируемый параметр (с '_') правило больше не задевает.
        var (_, diags2) = Analyze(patched);
        Assert.DoesNotContain(diags2, d => d.Code == LintRuleCodes.UnusedLambdaParam);
    }

    // ───────────── правила без структурной правки ─────────────

    [Fact]
    public void Diagnostic_Without_Structural_Fix_Still_Has_Suppression()
    {
        const string source = """
            Процедура П()
                Попытка
                    Сообщить("а");
                Исключение
                КонецПопытки;
            КонецПроцедуры
            """;
        var fixes = Fixes(source);
        Assert.Contains(fixes, f => f.Code == LintRuleCodes.EmptyExcept
            && f.Title.Contains("Отключить правило", StringComparison.Ordinal));
    }

    // ───────────── P5-46: правки по семантическим диагностикам ─────────────

    [Fact]
    public void CaseExhaustive_Adds_Missing_Branches()
    {
        const string source = """
            Функция Ф(Х: Число | Строка): Число
                Возврат Выбор Х
                    Когда Число => 1
                КонецВыбора;
            КонецФункции
            """;
        var fix = Assert.Single(Fixes(source),
            f => f.Title.Contains("Добавить ветки для", StringComparison.Ordinal));
        Assert.Null(fix.Code);   // семантическая диагностика — без кода правила
        Assert.Contains("Строка", fix.Title);

        var patched = Apply(source, fix.Edits);

        Assert.Contains("Когда Строка => Неопределено", patched);
        var (_, diags2) = Analyze(patched);
        Assert.DoesNotContain(diags2, d => d.Message.Contains("Выбор без Иначе"));
    }

    [Fact]
    public void MissingReturnAnnotation_Adds_Inferred_Type()
    {
        const string source = """
            Функция Ф(Х: Число)
                Возврат Х;
            КонецФункции
            """;
        var fix = Fix(source, LintRuleCodes.MissingReturnAnnotation, "Указать тип возврата");
        Assert.Contains("Число", fix.Title);

        var patched = Apply(source, fix.Edits);

        Assert.Contains("Функция Ф(Х: Число): Число", patched);
        var (_, diags2) = Analyze(patched);
        Assert.DoesNotContain(diags2, d => d.Code == LintRuleCodes.MissingReturnAnnotation);
    }

    [Fact]
    public void MissingReturn_Adds_Throw_At_End()
    {
        const string source = """
            Функция Ф(У: Булево): Число
                Если У Тогда
                    Возврат 1;
                КонецЕсли;
            КонецФункции
            """;
        var fix = Fix(source, LintRuleCodes.MissingReturn, "в конец функции");

        var patched = Apply(source, fix.Edits);

        // Вставка — перед `КонецФункции`, отступ на 4 глубже него.
        var lines = patched.Replace("\r\n", "\n").Split('\n');
        var throwLine = Array.FindIndex(lines, l =>
            l.Contains("ВызватьИсключение(\"Не реализовано\");", StringComparison.Ordinal));
        Assert.True(throwLine > 0);
        // `КонецФункции` в этом исходнике без отступа — вставка на 4 глубже него.
        Assert.Equal("    ВызватьИсключение(\"Не реализовано\");", lines[throwLine]);
        Assert.Equal("КонецФункции", lines[throwLine + 1]);
    }

    [Fact]
    public void ReturnNullable_Adds_Undefined_Guard()
    {
        const string source = """
            Функция Ф(Х: Число | Неопределено): Число
                Возврат Х;
            КонецФункции
            """;
        var fix = Assert.Single(Fixes(source),
            f => f.Title.Contains("Проверить 'Х' на Неопределено", StringComparison.Ordinal));
        Assert.Null(fix.Code);

        var patched = Apply(source, fix.Edits);

        Assert.Contains("Если Х = Неопределено Тогда", patched);
        Assert.Contains("Возврат Х;", patched);
        // После проверки Х сужается до Число — несовместимости больше нет.
        var (_, diags2) = Analyze(patched);
        Assert.DoesNotContain(diags2, d => d.Message.Contains("несовместим"));
    }

    [Fact]
    public void ReturnNullable_No_Fix_For_Unrelated_Type()
    {
        // Возврат строки из функции с типом Число — правки «проверить на
        // Неопределено» быть не должно (Неопределено тут ни при чём).
        const string source = """
            Функция Ф(): Число
                Возврат "нет";
            КонецФункции
            """;
        Assert.DoesNotContain(Fixes(source),
            f => f.Title.Contains("на Неопределено", StringComparison.Ordinal));
    }
}
