using System.Globalization;
using System.Text;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class BslCodeGeneratorTests
{
    // Прогон через полный пайплайн (semantics → defunctionalize → codegen).
    // Прямой вызов BslCodeGenerator.Generate допустим только для тестов,
    // которые проверяют именно кодогенератор в изоляции — таких сейчас нет.
    private static CodegenResult Generate(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);

        var pipeline = CompilationPipeline.CreateDefault().Run(module, isStrict: strict);
        if (pipeline.HasErrors)
            return new CodegenResult("", pipeline.Diagnostics);

        var cg = new BslCodeGenerator().Generate(pipeline.FinalModule);
        var allDiagnostics = pipeline.Diagnostics.Concat(cg.Diagnostics).ToList();
        return new CodegenResult(cg.Code, allDiagnostics);
    }

    private static void AssertContainsAll(string code, params string[] fragments)
    {
        foreach (var f in fragments)
            Assert.Contains(f, code);
    }

    // ───────────── erasure of types ─────────────

    [Fact]
    public void Drops_Module_Var_Types()
    {
        var r = Generate("Перем X: Число, Y: Строка;");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code, "Перем X, Y;");
        Assert.DoesNotContain(": Число", r.Code);
        Assert.DoesNotContain(": Строка", r.Code);
    }

    [Fact]
    public void Drops_Function_Return_And_Param_Types()
    {
        var r = Generate("Функция F(A: Число): Число Возврат A; КонецФункции");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code, "Функция F(A)", "Возврат A;", "КонецФункции");
        Assert.DoesNotContain(": Число", r.Code);
    }

    [Fact]
    public void Number_Literals_Use_Dot_Regardless_Of_Current_Culture()
    {
        // Найдено прогоном сгенерированного BSL в OneScript: ToString() без
        // культуры печатал 0.05 как «0,05» в ru-RU, и BSL переставал
        // разбираться (запятая — разделитель аргументов).
        var culture = Thread.CurrentThread.CurrentCulture;
        try
        {
            Thread.CurrentThread.CurrentCulture = new CultureInfo("ru-RU");
            var r = Generate("Функция F(): Число Возврат 0.05; КонецФункции");
            Assert.True(r.Success, string.Join("; ", r.Diagnostics));
            AssertContainsAll(r.Code, "Возврат 0.05;");
            Assert.DoesNotContain("0,05", r.Code);
        }
        finally
        {
            Thread.CurrentThread.CurrentCulture = culture;
        }
    }

    [Fact]
    public void Preserves_Export_And_Directives()
    {
        var r = Generate("&НаСервере\nФункция F(): Число Экспорт Возврат 1; КонецФункции");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code, "&НаСервере", "Функция F()", "Экспорт");
    }

    // ───────────── intrinsics ─────────────

    [Fact]
    public void Map_Generates_Helper_And_Replaces_Call()
    {
        var r = Generate("Перем А; Р = Преобразовать(А, x => x * 2);");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code,
            "Р = __typedbsl_map_0(А);",
            "Функция __typedbsl_map_0(__arr)",
            "__res.Добавить(__el * 2);");
    }

    [Fact]
    public void Filter_Generates_Helper_With_If()
    {
        var r = Generate("Перем А; Р = Фильтр(А, x => x > 0);");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code,
            "Р = __typedbsl_filter_0(А);",
            "Функция __typedbsl_filter_0(__arr)",
            "Если __el > 0 Тогда");
    }

    [Fact]
    public void Reduce_Generates_Helper_With_Accumulator()
    {
        var r = Generate("Перем А; Р = Свернуть(А, (acc, x) => acc + x, 0);");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code,
            "Р = __typedbsl_reduce_0(А, 0);",
            "Функция __typedbsl_reduce_0(__arr, __acc)",
            "__acc = __acc + __el;");
    }

    [Fact]
    public void Nested_Intrinsic_Generates_Two_Helpers()
    {
        var r = Generate("Перем А; Р = Преобразовать(А, x => Преобразовать(x, y => y + 1));");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code,
            "__typedbsl_map_1(__el)",
            "__typedbsl_map_0(А)");
    }

    [Fact]
    public void Closure_Over_Local_Variable_Generates_Capture_Param()
    {
        var r = Generate("""
        Перем А;
        Функция Тест()
            К = 5;
            Р = Преобразовать(А, x => x * К);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code,
            "__typedbsl_map_0(А, К)",
            "Функция __typedbsl_map_0(__arr, __cap_0)",
            "__res.Добавить(__el * __cap_0);");
    }

    [Fact]
    public void Closure_Over_Function_Parameter_Works()
    {
        var r = Generate("""
        Перем А;
        Функция Тест(К: Число)
            Р = Преобразовать(А, x => x + К);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_map_0(А, К)", r.Code);
    }

    [Fact]
    public void Multiple_Closures_Order_Preserved()
    {
        var r = Generate("""
        Функция Тест(А, К, М)
            Р = Преобразовать(А, x => x * К + М);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code,
            "__typedbsl_map_0(А, К, М)",
            "Функция __typedbsl_map_0(__arr, __cap_0, __cap_1)",
            "__el * __cap_0 + __cap_1");
    }

    [Fact]
    public void Nested_Lambda_Propagates_Capture_Through_Outer()
    {
        var r = Generate("""
        Перем А;
        Функция Тест()
            К = 5;
            Б = [1];
            Р = Преобразовать(А, x => Преобразовать(Б, y => y + x + К));
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Внешняя лямбда захватывает Б (массив для внутреннего Преобразовать) и К (свободна в теле).
        // Внутренняя захватывает x (параметр внешней, идёт через __el) и К (из внешнего скоупа).
        AssertContainsAll(r.Code,
            "Функция __typedbsl_map_0(__arr, __cap_0, __cap_1)",
            "Функция __typedbsl_map_1(__arr, __cap_0, __cap_1)",
            "__typedbsl_map_1(__cap_0, __el, __cap_1)");
    }

    [Fact]
    public void Global_Capture_Inside_Lambda_Is_Allowed()
    {
        var r = Generate("""
            Перем К, А;
            Р = Преобразовать(А, x => x * К);
            """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code, "__el * К");
    }

    [Fact]
    public void Method_Call_On_Variable_Is_Preserved()
    {
        var r = Generate("Перем Исходные; Процедура Тест() Исходные.Добавить(1); КонецПроцедуры");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Исходные.Добавить(1);", r.Code);
    }

    // ───────────── user-defined HoF — специализация ─────────────

    [Fact]
    public void User_Higher_Order_Function_Works()
    {
        var r = Generate("""
        Функция Применить(Ф: (Число) => Число, X: Число): Число
            Возврат Ф(X);
        КонецФункции
        Р = Применить(x => x * 2, 5);
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // HoF-шаблон исчез, появилась специализация с инлайн-телом лямбды.
        AssertContainsAll(r.Code,
            "Р = __typedbsl_spec_Применить_0(5);",
            "Функция __typedbsl_spec_Применить_0(X)",
            "Возврат X * 2;");
        // Никакого ОписаниеОповещения / ВыполнитьОбработкуОповещения / Вычислить.
        Assert.DoesNotContain("ОписаниеОповещения", r.Code);
        Assert.DoesNotContain("ВыполнитьОбработкуОповещения", r.Code);
        Assert.DoesNotContain("Вычислить", r.Code);
    }

    [Fact]
    public void Closure_In_User_HoF_Works()
    {
        var r = Generate("""
        Функция Применить(Ф: (Число) => Число, X: Число): Число
            Возврат Ф(X);
        КонецФункции

        Функция Тест()
            К = 5;
            Р = Применить(x => x + К, 5);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Захват К уходит в __cap_0_0 и передаётся аргументом в специализацию.
        AssertContainsAll(r.Code,
            "Р = __typedbsl_spec_Применить_0(5, К);",
            "Функция __typedbsl_spec_Применить_0(X, __cap_0_0)",
            "Возврат X + __cap_0_0;");
    }

    [Fact]
    public void Lambda_In_Variable_Works()
    {
        var r = Generate("Перем Ф: (Число) => Число; Ф = x => x * 2;");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code,
            "Ф = __typedbsl_make_lambda_0()",
            "Функция __typedbsl_make_lambda_0()",
            "Функция __typedbsl_lambda_0(__a_0)",
            "Возврат __a_0 * 2;",
            "Функция __typedbsl_invoke");
        // Никакого ОписаниеОповещения.
        Assert.DoesNotContain("ОписаниеОповещения", r.Code);
    }

    [Fact]
    public void Lambda_As_Return_Works()
    {
        var r = Generate("""
    Функция СделатьУдвоитель(): (Число) => Число
        Возврат x => x * 2;
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Возврат __typedbsl_make_lambda_0()", r.Code);
        Assert.Contains("Функция __typedbsl_lambda_0(__a_0)", r.Code);
    }

    [Fact]
    public void Lambda_With_Six_Params_Is_Supported()
    {
        // Раньше был потолок 5 параметров (у диспетчера 5 слотов); теперь
        // диспетчер специализирован по арности — лимита нет.
        var r = Generate("""
    Перем Ф: (Число, Число, Число, Число, Число, Число) => Число;
    Ф = (a, b, c, d, e, f) => a;
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция __typedbsl_lambda_0(__a_0, __a_1, __a_2, __a_3, __a_4, __a_5)", r.Code);
        Assert.Contains("Функция __typedbsl_invoke_6(", r.Code);
    }

    [Fact]
    public void Escape_Lambda_With_Capture_Emits_Cap_Param()
    {
        var r = Generate("""
    Функция Тест(Y: Число)
        Ф = x => x + Y;
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));

        // make-функция принимает захват
        Assert.Contains("Функция __typedbsl_make_lambda_0(__cap_0)", r.Code);
        // ключ в структуре — имя и Cap0 (с кавычками — теперь валидный BSL)
        Assert.Contains("\"Name, Cap0\"", r.Code);
        // имя body-функции — строковый литерал
        Assert.Contains("\"__typedbsl_lambda_0\"", r.Code);
        // body-функция принимает __cap_0 и __a_0
        Assert.Contains("Функция __typedbsl_lambda_0(__cap_0, __a_0)", r.Code);
        Assert.Contains("Возврат __a_0 + __cap_0;", r.Code);
        // диспетчер читает Cap0 из структуры
        Assert.Contains("__lambda.Cap0", r.Code);
    }

    [Fact]
    public void Two_Escape_Lambdas_Two_Dispatcher_Branches()
    {
        var r = Generate("""
    Функция Тест()
        Ф1 = x => x + 1;
        Ф2 = y => y * 2;
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_make_lambda_0()", r.Code);
        Assert.Contains("__typedbsl_make_lambda_1()", r.Code);

        var invokeStart = r.Code.IndexOf("Функция __typedbsl_invoke", StringComparison.Ordinal);
        Assert.True(invokeStart >= 0, "Функция-диспетчер не найдена в выводе.");
        var invokeBlock = r.Code.Substring(invokeStart);

        // Каждая лямбда — отдельная ветка диспетчера
        Assert.Contains("\"__typedbsl_lambda_0\"", invokeBlock);
        Assert.Contains("\"__typedbsl_lambda_1\"", invokeBlock);
        Assert.Contains("Если __lambda.Name", invokeBlock);
        Assert.Contains("Тогда", invokeBlock);
    }

    [Fact]
    public void Function_Param_Call_Works()
    {
        var r = Generate("""
    Функция Тест(Ф: (Число) => Число, X: Число): Число
        Возврат Ф(X);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Возврат __typedbsl_invoke_1(Ф, X);", r.Code);
        Assert.Contains("Функция __typedbsl_invoke", r.Code);
    }

    [Fact]
    public void Runtime_Template_Included_Only_When_Needed()
    {
        var without = Generate("Перем X: Число; X = 5;");
        Assert.True(without.Success, string.Join("; ", without.Diagnostics));
        Assert.DoesNotContain("__typedbsl_invoke", without.Code);

        var withRuntime = Generate("""
    Функция Тест(Ф: (Число) => Число, X: Число): Число
        Возврат Ф(X);
    КонецФункции
    """);
        Assert.True(withRuntime.Success, string.Join("; ", withRuntime.Diagnostics));
        Assert.Contains("Функция __typedbsl_invoke", withRuntime.Code);
    }

    [Fact]
    public void Module_Functional_Var_Is_Invoked_Through_Dispatcher()
    {
        var r = Generate("""
    Перем Ф: (Число) => Число;
    Ф = x => x * 2;
    Р = Ф(5);
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Вызов Ф(5) → __typedbsl_invoke_1(Ф, 5)
        Assert.Contains("Р = __typedbsl_invoke_1(Ф, 5);", r.Code);
        // Материализация лямбды
        Assert.Contains("Ф = __typedbsl_make_lambda_0()", r.Code);
    }

    [Fact]
    public void MultiArg_Functional_Param_Is_Invoked_Correctly()
    {
        var r = Generate("""
    Функция Тест(Ф: (Число, Число) => Число, A: Число, B: Число): Число
        Возврат Ф(A, B);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Возврат __typedbsl_invoke_2(Ф, A, B);", r.Code);
    }

    [Fact]
    public void Six_Args_To_Functional_Param_Are_Supported()
    {
        // См. Lambda_With_Six_Params_Is_Supported: лимит в 5 аргументов снят.
        var r = Generate("""
    Функция Тест(Ф: (Число, Число, Число, Число, Число, Число) => Число, A: Число): Число
        Возврат Ф(A, A, A, A, A, A);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Возврат __typedbsl_invoke_6(Ф, A, A, A, A, A, A);", r.Code);
    }

    [Fact]
    public void HoF_Declaration_Is_Kept_In_Output()
    {
        var r = Generate("""
    Функция Применить(Ф: (Число) => Число, X: Число): Число
        Возврат Ф(X);
    КонецФункции
    Р = Применить(x => x * 2, 5);
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // HoF-шаблон остаётся, тело переписано через __typedbsl_invoke
        AssertContainsAll(r.Code,
            "Функция Применить(Ф, X)",
            "Возврат __typedbsl_invoke_1(Ф, X);");
        // Специализация тоже присутствует
        Assert.Contains("__typedbsl_spec_Применить_0(5)", r.Code);
    }

    [Fact]
    public void Exported_HoF_Is_Allowed()
    {
        // Раньше была ошибка «экспортная функция с функциональными параметрами».
        // Теперь: HoF-шаблон валиден, вызовы извне модуля пойдут в runtime-версию.
        var r = Generate("""
    Функция Применить(Ф: (Число) => Число, X: Число): Число Экспорт
        Возврат Ф(X);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция Применить(Ф, X) Экспорт", r.Code);
    }

    [Fact]
    public void Runtime_Lambda_Passed_Through_HoF_Works()
    {
        // F — функциональный параметр Test, передаётся в Применить (pass-through).
        // Defunctionalizer оставляет вызов как есть; RewriteHoFBodies переписывает
        // Ф(X) внутри Применить в __typedbsl_invoke. На входе Применить получает
        // уже материализованную структуру — runtime всё разрешает.
        var r = Generate("""
    Функция Применить(Ф: (Число) => Число, X: Число): Число
        Возврат Ф(X);
    КонецФункции

    Функция Test(F: (Число) => Число)
        Р = Применить(F, 5);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // В теле Применить — invoke вместо прямого Ф(X)
        Assert.Contains("Возврат __typedbsl_invoke_1(Ф, X);", r.Code);
        // В Test — прямой вызов Применить с F (pass-through), никакой специализации
        Assert.Contains("Применить(F, 5)", r.Code);
        Assert.DoesNotContain("__typedbsl_spec_Применить", r.Code);
        // Диспетчер сгенерирован: есть HoF-декларация
        Assert.Contains("Функция __typedbsl_invoke", r.Code);
    }

    [Fact]
    public void String_Literal_Is_Emitted_With_Quotes()
    {
        var r = Generate("Процедура Тест() Сообщить(\"Привет\"); КонецПроцедуры");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Сообщить(\"Привет\")", r.Code);
    }

    [Fact]
    public void Local_Escape_Lambda_Variable_Is_Invoked_Through_Dispatcher()
    {
        var r = Generate("""
    Функция ПрименитьУдвоитель(X: Число): Число
        Ф = y => y * 2;
        Возврат Ф(X);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));

        // Лямбда материализована
        Assert.Contains("Ф = __typedbsl_make_lambda_0();", r.Code);
        // Вызов Ф(X) переписан в диспетчер
        Assert.Contains("Возврат __typedbsl_invoke_1(Ф, X);", r.Code);
        // Никакого вызова несуществующей функции Ф
        Assert.DoesNotContain("Возврат Ф(X);", r.Code);
    }

    [Fact]
    public void Dispatcher_Params_Use_Same_Names_As_Lambda_Body()
    {
        var r = Generate("""
    Перем Ф: (Число) => Число;
    Ф = x => x * 2;
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));

        // Body-функция лямбды: параметр __a_0
        Assert.Contains("Функция __typedbsl_lambda_0(__a_0)", r.Code);
        // Диспетчер: параметры __a_0..__a_4 и передача __a_0 в body
        Assert.Contains("__a_0 = Неопределено", r.Code);
        Assert.Contains("__typedbsl_lambda_0(__a_0)", r.Code);
        // Никаких __a0 (без подчёркивания)
        Assert.DoesNotContain("__a0", r.Code);
        Assert.DoesNotContain("__a1", r.Code);
    }

    [Fact]
    public void Default_Param_Values_Are_Preserved()
    {
        var r = Generate("Функция F(X: Число = 5): Число Возврат X; КонецФункции");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Функция F(X = 5)", r.Code);
    }

    [Fact]
    public void Ufcs_Desugars_Intrinsic_On_Variable()
    {
        var r = Generate("""
    Функция Тест(Исходные: Массив)
        Удвоенные = Исходные.Преобразовать(x => x * 2);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Развёрнуто в вызов интринсика, дальше работает EmitIntrinsicCall
        Assert.Contains("Удвоенные = __typedbsl_map_0(Исходные);", r.Code);
        Assert.DoesNotContain(".Преобразовать(", r.Code);
    }

    [Fact]
    public void Ufcs_Does_Not_Desugar_User_Function_Call()
    {
        // UFCS ограничен интринсиками: `Х.Удвоить()` остаётся member access'ом,
        // потому что в 1С `Х.Удвоить()` — вызов метода объекта Х, а не вызов
        // функции Удвоить. Разворачивать нельзя — сломает семантику.
        var r = Generate("""
    Перем X: Число;
    Функция Удвоить(Value: Число): Число
        Возврат Value * 2;
    КонецФункции
    X = 5;
    Р = X.Удвоить();
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // UFCS не сработал — вызов остался member-ом
        Assert.Contains("X.Удвоить()", r.Code);
        Assert.DoesNotContain("Удвоить(X)", r.Code);
    }

    [Fact]
    public void Ufcs_Does_Not_Affect_Platform_Method_Call()
    {
        // Добавить — не модульная функция и не интринсик → member access остаётся
        var r = Generate("Перем Исходные; Процедура Тест() Исходные.Добавить(1); КонецПроцедуры");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Исходные.Добавить(1);", r.Code);
    }

    [Fact]
    public void Ufcs_Does_Not_Hijack_Record_Method_Named_As_Intrinsic()
    {
        // `Преобразовать` — имя интринсика (Map), но `B.Преобразовать(f)` здесь
        // вызов метода Record'а: UFCS не должен разворачивать его в интринсик
        // (`Преобразовать(B, f)` вернул бы Массив<...> вместо R).
        var r = Generate("""
    Рекорд Box<T>(Value: T)
        Функция Преобразовать<R>(Ф: (T) => R): R
            Возврат Ф(this.Value);
        КонецФункции
    КонецРекорда

    Функция Тест(): Число
        B = Новый Box<Число>(5);
        Возврат B.Преобразовать((Х: Число) => Х + 1);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Вызов ушёл в helper метода (лямбда-аргумент специализирован), а не в интринсик.
        Assert.Contains("Функция __typedbsl_record_Box_Преобразовать(__this, Ф)", r.Code);
        Assert.Contains("Возврат __typedbsl_spec___typedbsl_record_Box_Преобразовать_0(B);", r.Code);
        Assert.DoesNotContain("__typedbsl_map", r.Code);
    }

    [Fact]
    public void Ufcs_Still_Desugars_Intrinsic_On_Array_Beside_Record_Method()
    {
        // Тот же модуль: у Record'а метод `Преобразовать`, но у массива это
        // по-прежнему интринсик — получатель заведомо не Record (аннотация
        // `Массив`, `Новый Массив`, цепочка интринсиков).
        var r = Generate("""
    Рекорд Box<T>(Value: T)
        Функция Преобразовать<R>(Ф: (T) => R): R
            Возврат Ф(this.Value);
        КонецФункции
    КонецРекорда

    Функция Тест(Исходные: Массив): Число
        Удвоенные = Исходные.Преобразовать(x => x * 2);
        ИзНового = Новый Массив(1, 2).Преобразовать(x => x + 1);
        B = Новый Box<Число>(5);
        Возврат B.Преобразовать((Х: Число) => Х + 1);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Удвоенные = __typedbsl_map", r.Code);
        Assert.Contains("ИзНового = __typedbsl_map", r.Code);
        Assert.Contains("record_Box_Преобразовать", r.Code);
    }

    [Fact]
    public void Ufcs_Does_Not_Affect_Property_Access()
    {
        // Обращение к полю без вызова — не CallExprAst, UFCS не применяется
        var r = Generate("Перем Стр; Процедура Тест() А = Стр.Длина; КонецПроцедуры");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("А = Стр.Длина;", r.Code);
    }

    [Fact]
    public void Empty_Call_Parens_Produce_No_Args()
    {
        // Никаких ", " в вызове без аргументов
        var r = Generate("Процедура Тест() Сообщить(\"\"); КонецПроцедуры");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.DoesNotContain(", )", r.Code);
    }

    [Fact]
    public void Trailing_Comma_In_Call_Is_Stripped()
    {
        var r = Generate("Процедура Тест() Сообщить(\"hi\", ); КонецПроцедуры");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Сообщить(\"hi\");", r.Code);
        Assert.DoesNotContain(", )", r.Code);
    }

    [Fact]
    public void Empty_Array_Literal_Is_New_Massiv()
    {
        var r = Generate("Перем X; X = [];");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // [] — прямой Новый Массив, без helper'а
        Assert.Contains("X = Новый Массив;", r.Code);
        Assert.DoesNotContain("__typedbsl_array_0", r.Code);
    }

    [Fact]
    public void Empty_Array_In_Return_Is_New_Massiv()
    {
        // Реальный кейс из playground: Возврат [] в функции
        var r = Generate("""
    Функция Пустой(): Массив
        Возврат [];
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("Возврат Новый Массив;", r.Code);
        Assert.DoesNotContain("__typedbsl_array_0", r.Code);
    }

    [Fact]
    public void Simple_Array_Literal_Is_Desugared()
    {
        var r = Generate("Перем X; X = [1, 2, 3];");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("X = __typedbsl_array_3(1, 2, 3);", r.Code);
        Assert.Contains("Функция __typedbsl_array_3(__e0, __e1, __e2)", r.Code);
        Assert.Contains("__r.Добавить(__e0);", r.Code);
        Assert.Contains("__r.Добавить(__e2);", r.Code);
        Assert.DoesNotContain("[1, 2, 3]", r.Code);
    }

    [Fact]
    public void Array_Literals_Of_Same_Length_Share_One_Helper()
    {
        var r = Generate("""
    Перем A, B;
    A = [1, 2, 3];
    B = [4, 5, 6];
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Ровно один хелпер длины 3 — не два
        var helperCount = System.Text.RegularExpressions.Regex
            .Matches(r.Code, @"Функция __typedbsl_array_3\(")
            .Count;
        Assert.Equal(1, helperCount);
        Assert.Contains("A = __typedbsl_array_3(1, 2, 3);", r.Code);
        Assert.Contains("B = __typedbsl_array_3(4, 5, 6);", r.Code);
    }

    [Fact]
    public void Nested_Array_Literal_Is_Desugared()
    {
        var r = Generate("Перем X; X = [[1, 2], [3]];");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains(
            "X = __typedbsl_array_2(__typedbsl_array_2(1, 2), __typedbsl_array_1(3));",
            r.Code);
    }

    [Fact]
    public void Array_Literal_With_UFCS_Desugars_In_Correct_Order()
    {
        var r = Generate("""
    Перем X, Y;
    Y = [1, 2, 3].Преобразовать(x => x * 2);
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Сначала inline-array → __typedbsl_array_3(...), потом UFCS → Преобразовать(...)
        Assert.Contains("Y = __typedbsl_map_0(__typedbsl_array_3(1, 2, 3));", r.Code);
        Assert.Contains("Функция __typedbsl_array_3(", r.Code);
        Assert.Contains("Функция __typedbsl_map_0(", r.Code);
    }

    [Fact]
    public void Simple_Spread_Array_Desugars_To_Prologue()
    {
        var r = Generate("""
    Перем Arr, X;
    Arr = [1, 2];
    X = [0, ...Arr, 3];
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // temp + Добавить + append + Добавить
        Assert.Contains("__arr_0 = Новый Массив;", r.Code);
        Assert.Contains("__arr_0.Добавить(0);", r.Code);
        Assert.Contains("__typedbsl_append(__arr_0, Arr);", r.Code);
        Assert.Contains("__arr_0.Добавить(3);", r.Code);
        Assert.Contains("X = __arr_0;", r.Code);
        // helper сгенерирован один раз
        Assert.Contains("Процедура __typedbsl_append(__target, __source)", r.Code);
    }

    [Fact]
    public void Two_Spreads_Use_Same_Append_Helper()
    {
        var r = Generate("""
    Перем A, B, X;
    A = [1];
    B = [2];
    X = [...A, ...B];
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_append(__arr_0, A);", r.Code);
        Assert.Contains("__typedbsl_append(__arr_0, B);", r.Code);
        var helperCount = System.Text.RegularExpressions.Regex
            .Matches(r.Code, @"Процедура __typedbsl_append\(")
            .Count;
        Assert.Equal(1, helperCount);
    }

    [Fact]
    public void Spread_With_UFCS_Works()
    {
        var r = Generate("""
    Перем Arr, Y;
    Arr = [1, 2];
    Y = [0, ...Arr, 3].Преобразовать(x => x * 2);
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // InlineArrayDesugar → prologue + temp, затем UfcsDesugar → Преобразовать
        Assert.Contains("__arr_0 = Новый Массив;", r.Code);
        Assert.Contains("Y = __typedbsl_map_0(__arr_0);", r.Code);
    }

    [Fact]
    public void Spread_In_Nested_Array_Works()
    {
        var r = Generate("""
    Перем Arr, X;
    Arr = [1];
    X = [[0, ...Arr]];
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // inner литерал со spread → prologue + temp __arr_0
        Assert.Contains("__arr_0 = Новый Массив;", r.Code);
        Assert.Contains("__arr_0.Добавить(0);", r.Code);
        Assert.Contains("__typedbsl_append(__arr_0, Arr);", r.Code);
        // outer литерал без spread → fast path, элемент — temp __arr_0
        Assert.Contains("X = __typedbsl_array_1(__arr_0);", r.Code);
    }

    [Fact]
    public void Spread_In_If_Condition_Reports_Error()
    {
        var r = Generate("""
    Перем Arr;
    Arr = [1];
    Если [0, ...Arr][0] > 0 Тогда
        Сообщить("ok");
    КонецЕсли;
    """);
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("условии 'Если'"));
    }

    [Fact]
    public void Spread_In_While_Condition_Reports_Error()
    {
        var r = Generate("""
    Перем Arr, I;
    Функция Размер(Х: Массив): Число
        Возврат Х.Количество();
    КонецФункции
    Arr = [1];
    I = 0;
    Пока I < Размер([0, ...Arr]) Цикл
        I = I + 1;
    КонецЦикла;
    """);
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("условии 'Пока'"));
    }

    [Fact]
    public void Spread_In_Ternary_Branch_Reports_Error()
    {
        var r = Generate("""
    Перем Arr, X;
    Arr = [1];
    X = ?(Истина, [0, ...Arr], []);
    """);
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("тернарного оператора"));
    }

    [Fact]
    public void Empty_Struct_Literal_Is_Desugared()
    {
        var r = Generate("Перем X; X = {};");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("X = Новый Структура(\"\");", r.Code);
        Assert.DoesNotContain("{}", r.Code);
    }

    [Fact]
    public void Simple_Struct_Literal_Is_Desugared()
    {
        var r = Generate("Перем X; X = {Name: \"John\", Age: 30};");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("X = Новый Структура(\"Name, Age\", \"John\", 30);", r.Code);
    }

    [Fact]
    public void Struct_Literal_With_Quoted_Key_Works()
    {
        var r = Generate("Перем X; X = {\"First Name\": \"John\"};");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("X = Новый Структура(\"First Name\", \"John\");", r.Code);
    }

    [Fact]
    public void Duplicate_Struct_Keys_Report_Error()
    {
        var r = Generate("Перем X; X = {a: 1, a: 2};");
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("Дублирующийся ключ"));
    }

    [Fact]
    public void Struct_Spread_Desugars_To_Prologue()
    {
        var r = Generate("""
    Перем Base, X;
    Base = {a: 1};
    X = {...Base, b: 2};
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__struct_0 = Новый Структура;", r.Code);
        Assert.Contains("Для Каждого __k_1 Из Base Цикл", r.Code);
        Assert.Contains("__typedbsl_struct_set(__struct_0, __k_1.Ключ, __k_1.Значение);", r.Code);
        Assert.Contains("__typedbsl_struct_set(__struct_0, \"b\", 2);", r.Code);
        Assert.Contains("X = __struct_0;", r.Code);
        Assert.Contains("Процедура __typedbsl_struct_set(__target, __key, __value)", r.Code);
    }

    [Fact]
    public void Struct_Spread_Override_Last_Wins()
    {
        var r = Generate("""
    Перем Base, X;
    Base = {a: 1};
    X = {a: 0, ...Base, a: 2};
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // a=0, spread(base с a=1), a=2 — последнее выигрывает
        Assert.Contains("__typedbsl_struct_set(__struct_0, \"a\", 0);", r.Code);
        Assert.Contains("__typedbsl_struct_set(__struct_0, \"a\", 2);", r.Code);
    }

    [Fact]
    public void Nested_Struct_Literal_Works()
    {
        var r = Generate("Перем X; X = {Address: {City: \"Moscow\"}};");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains(
            "X = Новый Структура(\"Address\", Новый Структура(\"City\", \"Moscow\"));",
            r.Code);
    }

    [Fact]
    public void Struct_Literal_With_UFCS_Works()
    {
        var r = Generate("Перем X; X = {Name: \"John\"}.Получить(\"Name\");");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // Структура развёрнута, потом UFCS вызов .Получить остался как платформенный
        Assert.Contains("X = Новый Структура(\"Name\", \"John\").Получить(\"Name\");", r.Code);
    }

    [Fact]
    public void Struct_Spread_In_If_Condition_Reports_Error()
    {
        var r = Generate("""
    Перем Base;
    Base = {a: 1};
    Если {...Base}.Свойство("a") Тогда
        Сообщить("ok");
    КонецЕсли;
    """);
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("условии 'Если'"));
    }

    [Fact]
    public void Array_With_Nested_Struct_Spread_Works()
    {
        var r = Generate("""
    Перем Base, X;
    Base = {a: 1};
    X = [{...Base}, {b: 2}];
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        // {...Base} → prologue с __struct_0
        Assert.Contains("__struct_0 = Новый Структура;", r.Code);
        Assert.Contains("Для Каждого __k_1 Из Base Цикл", r.Code);
        // {b: 2} без spread → fast path Новый Структура("b", 2)
        // Оба элемента — Структура → ArrayType(Структура), проверка проходит
        Assert.Contains("X = __typedbsl_array_2(__struct_0, Новый Структура(\"b\", 2));", r.Code);
    }

    [Fact]
    public void Struct_Spread_With_Spread_Array_Field_Works()
    {
        // Z1: поле `Проверки` — массив со spread. Пролог массива должен попасть
        // в statement ДО литерала структуры, а в struct_set — temp (раньше
        // литерал структуры не заходил в поля, и массив молча становился
        // `Неопределено`).
        var r = Generate("""
    Record Проба(Проверки: Массив<Число>, Имя: Строка = "п") Экспорт
    КонецРекорда

    Record Контейнер(Проба: Проба) Экспорт
    КонецРекорда

    Функция Расширить(К: Контейнер, Ф: Число): Контейнер Экспорт
        Возврат Новый Контейнер({...К.Проба, Проверки: [...К.Проба.Проверки, Ф]});
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code,
            "__arr_0 = Новый Массив;",
            "__typedbsl_append(__arr_0, К.Проба.Проверки);",
            "__arr_0.Добавить(Ф);",
            "__typedbsl_struct_set(__struct_0, \"Проверки\", __arr_0);",
            "Возврат __typedbsl_record_Контейнер(__struct_0);");
        Assert.DoesNotContain("Неопределено", r.Code);
        // Порядок: пролог массива раньше литерала структуры
        Assert.True(
            r.Code.IndexOf("__arr_0 = Новый Массив;", StringComparison.Ordinal)
                < r.Code.IndexOf("__struct_0 = Новый Структура;", StringComparison.Ordinal));
    }

    [Fact]
    public void Struct_Literal_With_Array_Field_Works()
    {
        // Z1 (частный случай без spread): массив внутри литерала структуры
        // вообще не разворачивался — `Новый Структура("A", Неопределено)`.
        var r = Generate("""
    Перем X;
    X = {A: [1, 2]};
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("X = Новый Структура(\"A\", __typedbsl_array_2(1, 2));", r.Code);
        Assert.DoesNotContain("Неопределено", r.Code);
    }

    [Fact]
    public void Array_With_Struct_With_Spread_Array_Works()
    {
        // Z1: три уровня — массив → структура → массив со spread.
        var r = Generate("""
    Перем Arr, X;
    Arr = [1];
    X = [{A: [...Arr, 2]}];
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        AssertContainsAll(r.Code,
            "__arr_0 = Новый Массив;",
            "__typedbsl_append(__arr_0, Arr);",
            "__arr_0.Добавить(2);",
            "X = __typedbsl_array_1(Новый Структура(\"A\", __arr_0));");
        Assert.DoesNotContain("Неопределено", r.Code);
    }

    [Fact]
    public void Spread_Array_In_Lambda_Expression_Body_Reports_Error()
    {
        // Пролог в лямбду-выражение вставить некуда — не молчим, а просим блок.
        var r = Generate("""
    Перем Arr;
    Arr = [1];
    Ф = x => [...Arr, x];
    """);
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("лямбде-выражении"));
    }

    [Fact]
    public void Spread_Struct_In_Lambda_Expression_Body_Reports_Error()
    {
        var r = Generate("""
    Перем Base;
    Base = {a: 1};
    Ф = x => {...Base, b: x};
    """);
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("лямбде-выражении"));
    }

    [Fact]
    public void Array_Literal_Type_Is_Checked_Before_Desugar()
    {
        // Семантика видит ArrayLiteral до InlineArrayDesugar — проверяем,
        // что несовместимое присваивание ловится.
        // (Пока без ArrayType<T> ловится только "Перем X: Число; X = [1,2,3]")
        var r = Generate("""
    Перем X: Число;
    X = [1, 2, 3];
    """);
        Assert.False(r.Success);
        Assert.Contains(r.Diagnostics, d => d.Message.Contains("Нельзя присвоить"));
    }

    [Fact]
    public void Map_With_Escape_Lambda_Variable_Uses_Runtime_Helper()
    {
        var r = Generate("""
    Функция Тест(): Массив
        Ф: (Число) => Число = x => x * 2;
        Возврат Преобразовать([1, 2, 3], Ф);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_map_rt_0", r.Code);
        Assert.Contains("__res.Добавить(__typedbsl_invoke_1(__f, __el));", r.Code);
        // Inline-версии нет
        Assert.DoesNotContain("__typedbsl_map_0", r.Code);
    }

    [Fact]
    public void Filter_With_Escape_Lambda_Variable_Uses_Runtime_Helper()
    {
        var r = Generate("""
    Функция Тест(): Массив
        Ф: (Число) => Булево = x => x > 0;
        Возврат Фильтр([1, -2, 3], Ф);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_filter_rt_0", r.Code);
        Assert.Contains("Если __typedbsl_invoke_1(__f, __el) Тогда", r.Code);
    }

    [Fact]
    public void Reduce_With_Escape_Lambda_Variable_Uses_Runtime_Helper()
    {
        var r = Generate("""
    Функция Тест(): Число
        Ф: (Число, Число) => Число = (acc, x) => acc + x;
        Возврат Свернуть([1, 2, 3], Ф, 0);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_reduce_rt_0", r.Code);
        Assert.Contains("__acc = __typedbsl_invoke_2(__f, __acc, __el);", r.Code);
    }

    [Fact]
    public void Map_With_Inline_Lambda_Still_Uses_Inline_Helper()
    {
        // Обратная совместимость: литерал-лямбда идёт inline-путём
        var r = Generate("Р = Преобразовать([1, 2, 3], x => x * 2);");
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_map_0", r.Code);
        Assert.DoesNotContain("__typedbsl_map_rt", r.Code);
    }

    [Fact]
    public void Map_With_Functional_Param_Uses_Runtime_Helper()
    {
        // Параметр HoF-функции (тип FunctionTypeRef), переданный в интринсик
        var r = Generate("""
    Функция ПрименитьКВсем(Arr: Массив, F: (Число) => Число): Массив
        Возврат Преобразовать(Arr, F);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_map_rt_0", r.Code);
        // Диспетчер гарантированно есть — есть HoF-функция
        Assert.Contains("Функция __typedbsl_invoke", r.Code);
    }

    [Fact]
    public void Runtime_Helper_Only_Emits_Dispatcher_When_Needed()
    {
        // Модуль с runtime-интринсиком и без HoF-функций и без материализованных лямбд
        var r = Generate("""
    Функция Внешняя(): (Число) => Число
    КонецФункции

    Функция Тест(): Массив
        Возврат Преобразовать([1, 2, 3], Внешняя());
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_map_rt_0", r.Code);
        // Диспетчер сгенерирован детектором
        Assert.Contains("Функция __typedbsl_invoke", r.Code);
    }

    [Fact]
    public void Runtime_Helper_No_Dispatcher_When_No_Intrinsics()
    {
        var r = Generate("Перем X: Число; X = 5;");
        Assert.True(r.Success);
        Assert.DoesNotContain("__typedbsl_map_rt", r.Code);
        Assert.DoesNotContain("__typedbsl_invoke", r.Code);
    }

    [Fact]
    public void Runtime_Helper_Emits_Dispatcher_When_Intrinsic_Inside_Selection()
    {
        // P4-19: RuntimeIntrinsicDetector ходит через AstQuery.ChildrenOf —
        // вызов интринсика внутри `Выбор` (раньше собственный WalkExpr туда
        // не заходил) тоже включает диспетчер.
        var r = Generate("""
    Функция Внешняя(): (Число) => Число
    КонецФункции

    Функция Тест(Флаг: Булево): Массив
        Возврат Выбор Флаг
            Когда Истина => Преобразовать([1, 2, 3], Внешняя())
            Иначе => Преобразовать([4], Внешняя())
        КонецВыбора;
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("__typedbsl_map_rt_0", r.Code);
        Assert.Contains("Функция __typedbsl_invoke", r.Code);
    }

    [Fact]
    public void Multiline_String_Preserves_Line_Breaks()
    {
        var source = "Перем Запрос;\n" +
            "Запрос.Текст = \"\n" +
                     "|ВЫБРАТЬ ПЕРВЫЕ 1\n" +
                     "|\tПользователи.Ссылка КАК Ссылка\n" +
                     "|ИЗ\n" +
                     "|\tСправочник.Пользователи КАК Пользователи\n" +
                     "|ГДЕ\n" +
                     "|\tПользователи.Код = &Код\";";
        var r = Generate(source);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains(
            "\"\n" +
            "|ВЫБРАТЬ ПЕРВЫЕ 1\n" +
            "|\tПользователи.Ссылка КАК Ссылка\n" +
            "|ИЗ\n" +
            "|\tСправочник.Пользователи КАК Пользователи\n" +
            "|ГДЕ\n" +
            "|\tПользователи.Код = &Код\"",
            r.Code);
    }
}
