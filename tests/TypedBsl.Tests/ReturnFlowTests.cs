using TypedBsl.Compiler;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// Control-flow возврата (P4-14b, P4-24c, P4-24d):
///   • <c>AllPathsReturn</c> — «не все ветки возвращают» только когда путь
///     действительно может провалиться в конец функции;
///   • <c>Возврат;</c> в функции — ошибка (в 1С это синтаксическая ошибка
///     «Ожидается выражение»), в процедуре — норма;
///   • выведенный тип возврата включает <c>Неопределено</c>, если не все пути
///     завершаются <c>Возврат</c>/<c>ВызватьИсключение</c>.
/// </summary>
public class ReturnFlowTests
{
    private static IReadOnlyList<Diagnostic> Analyze(
        string source, bool strict = false, bool lint = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = lint
            ? CompilationPipeline.CreateWithLint()
            : CompilationPipeline.CreateDefault();
        return pipeline.Run(module, isStrict: strict).Diagnostics;
    }

    private const string MissingBranch = "не все ветки выполнения завершаются 'Возврат'";

    // ───────────── AllPathsReturn: ветвление ─────────────

    [Fact]
    public void If_Without_Else_Cannot_Fall_Through_Is_Error()
    {
        var diags = Analyze("""
        Функция F(X: Булево): Число
            Если X Тогда
                Возврат 1;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains(MissingBranch));
    }

    [Fact]
    public void If_Else_Both_Return_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(X: Булево): Число
            Если X Тогда
                Возврат 1;
            Иначе
                Возврат 2;
            КонецЕсли;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains(MissingBranch));
    }

    [Fact]
    public void ElseIf_Chain_With_Final_Else_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(X: Число): Число
            Если X = 1 Тогда
                Возврат 10;
            ИначеЕсли X = 2 Тогда
                Возврат 20;
            Иначе
                Возврат 0;
            КонецЕсли;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains(MissingBranch));
    }

    [Fact]
    public void ElseIf_Chain_Without_Final_Else_Is_Error()
    {
        var diags = Analyze("""
        Функция F(X: Число): Число
            Если X = 1 Тогда
                Возврат 10;
            ИначеЕсли X = 2 Тогда
                Возврат 20;
            КонецЕсли;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains(MissingBranch));
    }

    [Fact]
    public void Raise_In_Else_Counts_As_Terminator()
    {
        var diags = Analyze("""
        Функция F(X: Булево): Число
            Если X Тогда
                Возврат 1;
            Иначе
                ВызватьИсключение "нечего вернуть";
            КонецЕсли;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains(MissingBranch));
    }

    [Fact]
    public void Return_After_If_Else_Both_Return_Is_Unreachable()
    {
        // Обе ветки — терминаторы, поэтому `Возврат 3` после них недостижим.
        var diags = Analyze("""
        Функция F(X: Булево): Число
            Если X Тогда
                Возврат 1;
            Иначе
                Возврат 2;
            КонецЕсли;
            Возврат 3;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains(MissingBranch));
        Assert.Contains(diags, d => d.Message.Contains("Недостижимый код"));
    }

    // ───────────── AllPathsReturn: Попытка/Исключение ─────────────

    [Fact]
    public void Try_Except_Both_Return_Is_Ok()
    {
        var diags = Analyze("""
        Функция F(): Число
            Попытка
                Возврат 1;
            Исключение
                Возврат 0;
            КонецПопытки;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains(MissingBranch));
    }

    [Fact]
    public void Try_Without_Return_In_Except_Is_Error()
    {
        var diags = Analyze("""
        Функция F(): Число
            Попытка
                Возврат 1;
            Исключение
                Сообщить("ой");
            КонецПопытки;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains(MissingBranch));
    }

    [Fact]
    public void Raise_In_Except_Is_Terminator()
    {
        var diags = Analyze("""
        Функция F(): Число
            Попытка
                Возврат 1;
            Исключение
                ВызватьИсключение;
            КонецПопытки;
        КонецФункции
        """);
        Assert.DoesNotContain(diags, d => d.Message.Contains(MissingBranch));
    }

    // ───────────── AllPathsReturn: цикл не терминатор ─────────────

    [Fact]
    public void While_True_Loop_Is_Not_A_Terminator()
    {
        // Осознанная консервативность: цикл считается «может не выполниться».
        var diags = Analyze("""
        Функция F(): Число
            Пока Истина Цикл
                Возврат 1;
            КонецЦикла;
        КонецФункции
        """);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains(MissingBranch));
    }

    // ───────────── P4-24c: `Возврат;` в функции ─────────────

    [Fact]
    public void Bare_Return_In_Function_Is_Error()
    {
        // Ошибка семантики, а не lint: платформа 1С требует выражение после `Возврат`.
        var diags = Analyze("""
        Функция F(): Число
            Возврат;
        КонецФункции
        """, lint: false);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'Возврат' без значения недопустим в функции"));
    }

    [Fact]
    public void Bare_Return_In_Function_With_Undefined_Annotation_Is_Error()
    {
        // Даже при объявленном `: Неопределено` — синтаксис 1С не допускает.
        var diags = Analyze("""
        Функция F(): Неопределено
            Возврат;
        КонецФункции
        """, lint: false);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'Возврат' без значения недопустим в функции"));
    }

    [Fact]
    public void Bare_Return_In_Procedure_Is_Ok()
    {
        var diags = Analyze("""
        Процедура П(X: Число)
            Если X > 0 Тогда
                Возврат;
            КонецЕсли;
            Сообщить(X);
        КонецПроцедуры
        """, lint: false);
        Assert.Empty(diags);
    }

    // ───────────── P4-24d: `Неопределено` в выведенном типе ─────────────

    [Fact]
    public void Inferred_Return_Includes_Undefined_When_Branch_May_Fall_Through()
    {
        // `Если` без `Иначе` → возможен путь в конец функции → Неопределено
        // попадает в выведенный тип, поэтому присвоить результат в `Число` нельзя.
        var diags = Analyze("""
        Функция А(Флаг: Булево)
            Если Флаг Тогда
                Возврат 1;
            КонецЕсли;
        КонецФункции

        Б: Число = А(Истина);
        """, strict: true, lint: false);
        // Имена типов в диагностиках печатаются как в системе типов (Number/Undefined).
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Number | Undefined"));
    }

    [Fact]
    public void Inferred_Return_With_Undefined_Fits_Nullable_Annotation()
    {
        var diags = Analyze("""
        Функция А(Флаг: Булево)
            Если Флаг Тогда
                Возврат 1;
            КонецЕсли;
        КонецФункции

        Б: Число | Неопределено = А(Истина);
        """, strict: true, lint: false);
        Assert.Empty(diags);
    }

    [Fact]
    public void Inferred_Return_Without_Fall_Through_Has_No_Undefined()
    {
        // Все ветки возвращают → `Неопределено` в выведенный тип не добавляется,
        // поэтому присвоение в `Число` корректно.
        var diags = Analyze("""
        Функция А(Флаг: Булево)
            Если Флаг Тогда
                Возврат 1;
            Иначе
                Возврат 2;
            КонецЕсли;
        КонецФункции

        Б: Число = А(Истина);
        """, strict: true, lint: false);
        Assert.Empty(diags);
    }

    // ───────────── P4-24e: `Возврат X;` в процедуре ─────────────

    [Fact]
    public void Value_Return_In_Procedure_Is_Error()
    {
        // В 1С `Возврат <выражение>;` в процедуре — синтаксическая ошибка,
        // а не «вернуть Неопределено» (раньше проходило молча).
        var diags = Analyze("""
        Процедура П()
            Возврат 1;
        КонецПроцедуры
        """, lint: false);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'Возврат' со значением недопустим в процедуре"));
    }

    [Fact]
    public void Value_Return_In_Block_Lambda_Inside_Procedure_Is_Ok()
    {
        // Block-лямбда разворачивается в helper-функцию, поэтому `Возврат X;`
        // в ней законен, хотя она объявлена внутри процедуры (для этого
        // отдельный флаг `_returnValueAllowed`, а не `_isFunctionBody`).
        var diags = Analyze("""
        Процедура П(М: Массив)
            Ф = () => {
                Возврат 1;
            };
            М.Добавить(Ф);
        КонецПроцедуры
        """, strict: true, lint: false);
        Assert.Empty(diags);
    }

    // ───────────── B-2: `Возврат;` в block-лямбде ─────────────

    [Fact]
    public void Bare_Return_In_Value_Lambda_Inside_Procedure_Is_Error()
    {
        // Лямбда с `Возврат <значение>` разворачивается в helper-функцию,
        // поэтому голый `Возврат;` в ней — такая же ошибка, как в функции:
        // 1С не примет «Ожидается выражение» в сгенерированной Функции.
        var diags = Analyze("""
        Процедура П(М: Массив)
            Ф = (А, _Б) => {
                Возврат 1;
                Возврат;
            };
            М.Добавить(Ф);
        КонецПроцедуры
        """, strict: true, lint: false);
        Assert.Contains(diags, d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("'Возврат' без значения недопустим в функции"));
    }

    [Fact]
    public void Bare_Return_In_Void_Lambda_Inside_Function_Is_Ok()
    {
        // Обратная сторона того же критерия: void-лямбда разворачивается в
        // helper-процедуру, поэтому `Возврат;` в ней законен, хотя сама она
        // объявлена внутри функции.
        var diags = Analyze("""
        Функция Ф(М: Массив): Массив
            Ф1 = (А, _Б) => {
                Возврат;
            };
            Возврат М;
        КонецФункции
        """, strict: true, lint: false);
        Assert.Empty(diags);
    }
}
