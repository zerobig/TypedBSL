using System.Text;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Lowering;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class BlockLambdaTests
{
    private static ModuleAst Parse(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        return new AstBuilder().Build(parse.Tree);
    }

    private static LambdaExprAst FirstLambda(ModuleAst m)
    {
        var f = m.Declarations.Single();
        var assign = (AssignmentStmtAst)f.Body.Statements[0];
        return (LambdaExprAst)assign.Value;
    }

    [Fact]
    public void Expression_Lambda_Still_Parses()
    {
        var m = Parse("Функция Т() Ф = x => x * 2; КонецФункции");
        var lam = FirstLambda(m);
        Assert.False(lam.IsBlockBody);
        Assert.Null(lam.BlockBody);
    }

    [Fact]
    public void Block_Lambda_With_Return_Parses()
    {
        var m = Parse("""
        Функция Т()
            Ф = x => {
                y = x * 2;
                Возврат y;
            };
        КонецФункции
        """);
        var lam = FirstLambda(m);
        Assert.True(lam.IsBlockBody);
        Assert.NotNull(lam.BlockBody);
        Assert.Equal(2, lam.BlockBody!.Statements.Count);
        // Effective body — то, что в последнем Возврат
        Assert.IsType<IdentifierExprAst>(lam.Body);
    }

    [Fact]
    public void Block_Lambda_Without_Return_Is_Void()
    {
        var m = Parse("""
        Функция Т()
            Ф = x => {
                Сообщить(x);
            };
        КонецФункции
        """);
        var lam = FirstLambda(m);
        Assert.True(lam.IsBlockBody);
        var lit = Assert.IsType<LiteralExprAst>(lam.Body);
        Assert.Equal(LiteralKind.Undefined, lit.Kind);
    }

    [Fact]
    public void Block_Lambda_With_Multiple_Statements_Parses()
    {
        var m = Parse("""
        Функция Т()
            Ф = x => {
                a = x + 1;
                Если a > 10 Тогда
                    Возврат a;
                КонецЕсли;
                Возврат x;
            };
        КонецФункции
        """);
        var lam = FirstLambda(m);
        Assert.True(lam.IsBlockBody);
        Assert.Equal(3, lam.BlockBody!.Statements.Count);
    }

    [Fact]
    public void Multi_Param_Block_Lambda()
    {
        var m = Parse("""
        Функция Т()
            Ф = (a, b) => {
                Возврат a + b;
            };
        КонецФункции
        """);
        var lam = FirstLambda(m);
        Assert.True(lam.IsBlockBody);
        Assert.Equal(2, lam.Params.Count);
    }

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

    [Fact]
    public void BlockLambda_In_Intrinsic_Compiles()
    {
        var r = RunCode("""
    Функция Т(): Массив
        Возврат Преобразовать([1, 2, 3], x => {
            Возврат x * 2;
        });
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Block-лямбда материализована, интринсик ушёл в runtime-helper
        Assert.Contains("__typedbsl_make_lambda_0", r.Code);
        Assert.Contains("__typedbsl_map_rt_0", r.Code);
        // Тело материализованной лямбды содержит весь блок
        Assert.Contains("Функция __typedbsl_lambda_0(__a_0)", r.Code);
        Assert.Contains("Возврат __a_0 * 2;", r.Code);
    }

    [Fact]
    public void BlockLambda_As_HoF_Argument_Compiles()
    {
        var r = RunCode("""
    Функция Применить(Ф: (Число) => Число, X: Число): Число
        Возврат Ф(X);
    КонецФункции

    Функция Тест(): Число
        Возврат Применить(x => {
            Возврат x * 2;
        }, 5);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Pass-through: специализация не создана
        Assert.DoesNotContain("__typedbsl_spec_Применить", r.Code);
        // Лямбда материализована, invoke в теле Применить
        Assert.Contains("__typedbsl_make_lambda_0", r.Code);
        Assert.Contains("Возврат __typedbsl_invoke_1(Ф, X);", r.Code);
        Assert.Contains("Применить(__typedbsl_make_lambda_0(), 5)", r.Code);
    }

    [Fact]
    public void VoidBlockLambda_Compiles()
    {
        var r = RunCode("""
    Функция Т()
        Ф = x => {
            Сообщить(x);
        };
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_make_lambda_0", r.Code);
        // Void block-лямбда — процедура, не функция.
        // Диспетчер вызывает её без Возврат, потом возвращает Неопределено.
        Assert.Contains("Процедура __typedbsl_lambda_0(__a_0)", r.Code);
        Assert.Contains("__typedbsl_lambda_0(__a_0);", r.Code);
        Assert.Contains("Возврат Неопределено;", r.Code);
    }

    [Fact]
    public void BlockLambda_With_Undefined_Return_Is_Function_Not_Procedure()
    {
        // B-2: лямбда с `Возврат Неопределено;` возвращает значение, поэтому
        // helper — Функция. Раньше «Процедура или Функция» выводилось из
        // «эффективного возврата» (литерал Неопределено), и получалась
        // Процедура с `Возврат Неопределено;` внутри — 1С такое не компилирует.
        var r = RunCode("""
    Функция Т()
        Ф = x => {
            Если x = 0 Тогда
                Возврат Неопределено;
            КонецЕсли;
            Возврат Неопределено;
        };
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция __typedbsl_lambda_0(__a_0)", r.Code);
        Assert.DoesNotContain("Процедура __typedbsl_lambda_0", r.Code);
        // Диспетчер вызывает её как функцию — со `Возврат`.
        Assert.Contains("Возврат __typedbsl_lambda_0(__a_0);", r.Code);
    }

    [Fact]
    public void BlockLambda_With_Return_Only_Inside_If_Is_Function()
    {
        // `Возврат <значение>` во вложенной ветке — тоже признак Функции
        // (рекурсивный обход тела, а не «последний оператор блока»).
        var r = RunCode("""
    Функция Т()
        Ф = x => {
            Если x > 0 Тогда
                Возврат x;
            КонецЕсли;
        };
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция __typedbsl_lambda_0(__a_0)", r.Code);
        Assert.DoesNotContain("Процедура __typedbsl_lambda_0", r.Code);
    }

    [Fact]
    public void BlockLambda_Void_Stays_Procedure_When_Nested_Lambda_Returns_Value()
    {
        // `Возврат` вложенной лямбды относится к ней самой: внешняя лямбда
        // остаётся void-процедурой, функция — только вложенная.
        var r = RunCode("""
    Функция Т(): Массив
        Ф = x => {
            Сообщить(Преобразовать([1], y => {
                Возврат y * 2;
            }));
        };
        Возврат [1];
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Процедура __typedbsl_lambda_0(__a_0)", r.Code);
        Assert.Contains("Функция __typedbsl_lambda_1(__a_0)", r.Code);
    }

    [Fact]
    public void BlockLambda_Body_Contains_Full_Block()
    {
        var r = RunCode("""
    Функция Т(): Массив
        Возврат Преобразовать([1, 2, 3], x => {
            y = x * 2;
            Возврат y;
        });
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Body-функция содержит полный блок с промежуточной переменной
        Assert.Contains("Функция __typedbsl_lambda_0(__a_0)", r.Code);
        Assert.Contains("y = __a_0 * 2;", r.Code);
        Assert.Contains("Возврат y;", r.Code);
    }

    [Fact]
    public void BlockLambda_With_Param_Capture_Both_Replaced()
    {
        var r = RunCode("""
    Функция Т(K: Число): Массив
        Возврат Преобразовать([1, 2, 3], x => {
            Возврат x * K;
        });
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Параметр → __a_0, захват → __cap_0
        Assert.Contains("Функция __typedbsl_lambda_0(__cap_0, __a_0)", r.Code);
        Assert.Contains("Возврат __a_0 * __cap_0;", r.Code);
        Assert.Contains("__typedbsl_make_lambda_0(K)", r.Code);
    }

    [Fact]
    public void BlockLambda_With_Let_Inside_Compiles()
    {
        var r = RunCode("""
    Функция Т(): Массив
        Возврат Преобразовать([1, 2, 3], x => {
            Y: Число = x * 2;
            Возврат Y;
        });
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // let в block-лямбде hoisted в LocalVars body-функции
        var code = r.Code.Replace("\r\n", "\n");
        Assert.Contains("Перем Y;", code);
        Assert.Contains("Y = __a_0 * 2;", code);
        Assert.Contains("Возврат Y;", code);
    }

    [Fact]
    public void BlockLambda_With_Array_Literal_Inside()
    {
        var r = RunCode("""
    Функция Т(): Массив
        Возврат Преобразовать([1, 2], x => {
            Доп = [10, 20];
            Возврат x + Доп[0];
        });
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // InlineArrayDesugar обошёл BlockBody
        Assert.Contains("__typedbsl_array_2(10, 20)", r.Code);
    }

    [Fact]
    public void VoidBlockLambda_With_Message_Compiles()
    {
        var r = RunCode("""
    Функция Т()
        Ф = x => {
            Сообщить("значение: " + x);
        };
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Сообщить(\"значение: \" + __a_0);", r.Code);
    }

    [Fact]
    public void BlockLambda_In_Intrinsic_Is_Classified_As_Escape()
    {
        var parse = new BslParserService().Parse("""
    Функция Т(): Массив
        Возврат Преобразовать([1, 2, 3], x => {
            Возврат x * 2;
        });
    КонецФункции
    """);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);

        var ctx = new PassContext();
        var result = new EscapeAnalysisPass().Run(module, ctx);
        Assert.Empty(result.Diagnostics);

        var cls = ctx.Get<LambdaClassification>()!;
        Assert.Single(cls.Modes);
        Assert.Equal(LambdaMode.Escape, cls.Modes.Values.Single());
    }
}
