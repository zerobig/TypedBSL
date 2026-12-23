using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class MethodContextCodegenTests
{
    // MethodContextCodegenTests
    private static CodegenResult RunCode(
        string source,
        ModuleKind moduleKind = ModuleKind.Server,
        bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var pipeline = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict, moduleKind: moduleKind);
        if (pipeline.HasErrors)
            return new CodegenResult("", pipeline.Diagnostics);
        var cg = new BslCodeGenerator().Generate(
            pipeline.FinalModule,
            emitDirectives: moduleKind.EmitsDirectives());
        var all = pipeline.Diagnostics.Concat(cg.Diagnostics).ToList();
        return new CodegenResult(cg.Code, all);
    }

    // Кодогенератор использует AppendLine → \r\n на Windows, \n на Linux/macOS.
    // Нормализуем, чтобы assert'ы были платформо-независимы.
    private static string N(string s) => s.Replace("\r\n", "\n");

    [Fact]
    public void Client_Intrinsic_Helper_Gets_AtClient()
    {
        var r = RunCode("""
        &НаКлиенте
        Функция Тест(): Массив
            Возврат Преобразовать([1, 2, 3], x => x * 2);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_map_0", code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_array_3_client", code);
    }

    [Fact]
    public void Server_Intrinsic_Helper_Has_No_Client_Directive()
    {
        var r = RunCode("""
        &НаСервере
        Функция Тест(): Массив
            Возврат Преобразовать([1, 2, 3], x => x * 2);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаСервере\nФункция __typedbsl_map_0", code);
        Assert.Contains("&НаСервере\nФункция __typedbsl_array_3", code);
        Assert.DoesNotContain("__typedbsl_array_3_client", code);
        Assert.DoesNotContain("__typedbsl_array_3_server_nocontext", code);
    }

    [Fact]
    public void ServerNoContext_Helper_Gets_AtServerNoContext()
    {
        var r = RunCode("""
        &НаСервереБезКонтекста
        Функция Тест(): Массив
            Возврат Преобразовать([1, 2, 3], x => x * 2);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаСервереБезКонтекста\nФункция __typedbsl_map_0", code);
        Assert.Contains("&НаСервереБезКонтекста\nФункция __typedbsl_array_3_server_nocontext", code);
    }

    [Fact]
    public void Mixed_Module_Same_Array_Literal_Different_Contexts_Two_Helpers()
    {
        var r = RunCode("""
        &НаКлиенте
        Функция К(): Массив
            Возврат [1, 2, 3];
        КонецФункции

        &НаСервере
        Функция С(): Массив
            Возврат [1, 2, 3];
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_array_3_client", code);
        Assert.Contains("&НаСервере\nФункция __typedbsl_array_3", code);
        Assert.DoesNotContain("__typedbsl_array_3_server(", code);
    }

    [Fact]
    public void Client_HoF_Specialization_Gets_AtClient()
    {
        var r = RunCode("""
        &НаКлиенте
        Функция Применить(Ф: (Число) => Число, X: Число): Число
            Возврат Ф(X);
        КонецФункции

        &НаКлиенте
        Функция Тест(): Число
            Возврат Применить(x => x * 2, 5);
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nФункция Применить(Ф, X)", code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_spec_Применить_0(X)", code);
    }

    [Fact]
    public void NonContext_Directives_Still_Emitted()
    {
        var r = RunCode("""
        &НаСервере
        &Перед("Метод")
        Процедура Тест() КонецПроцедуры
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        Assert.Contains("&НаСервере", r.Code);
        Assert.Contains("&Перед(\"Метод\")", r.Code);
    }

    [Fact]
    public void Undecorated_In_Client_Module_Gets_AtClient()
    {
        var r = RunCode("""
        Функция Тест(): Массив
            Возврат [1, 2, 3];
        КонецФункции
        """, moduleKind: ModuleKind.Client);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nФункция Тест()", code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_array_3_client", code);
    }

    [Fact]
    public void Top_Level_Statements_Use_Module_Default_Context()
    {
        var r = RunCode("X = Преобразовать([1, 2, 3], x => x * 2);",
            moduleKind: ModuleKind.Client);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_map_0", code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_array_3_client", code);
    }

    [Fact]
    public void Nested_Array_In_Client_And_Server_Two_Helpers_Per_Context()
    {
        var r = RunCode("""
        &НаКлиенте
        Функция К(): Массив
            Возврат [[1, 2], [3]];
        КонецФункции

        &НаСервере
        Функция С(): Массив
            Возврат [[4, 5], [6]];
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_array_2_client", code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_array_1_client", code);
        Assert.Contains("&НаСервере\nФункция __typedbsl_array_2", code);
        Assert.Contains("&НаСервере\nФункция __typedbsl_array_1", code);
        Assert.DoesNotContain("__typedbsl_array_2_server(", code);
    }

    [Fact]
    public void Client_Struct_Spread_Helper_Gets_AtClient()
    {
        var r = RunCode("""
        &НаКлиенте
        Функция Тест(): Структура
            База = {a: 1};
            Возврат {...База, b: 2};
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nПроцедура __typedbsl_struct_set_client", code);
        Assert.Contains("__typedbsl_struct_set_client(__struct_0,", code);
    }

    [Fact]
    public void ServerNoContext_Struct_Spread_Helper_Gets_AtServerNoContext()
    {
        var r = RunCode("""
        &НаСервереБезКонтекста
        Функция Тест(): Структура
            База = {a: 1};
            Возврат {...База, b: 2};
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаСервереБезКонтекста\nПроцедура __typedbsl_struct_set_server_nocontext", code);
        Assert.Contains("__typedbsl_struct_set_server_nocontext(__struct_0,", code);
    }

    [Fact]
    public void Mixed_Struct_Spread_Same_Key_Two_Helpers()
    {
        var r = RunCode("""
        &НаКлиенте
        Функция К(): Структура
            Б = {a: 1};
            Возврат {...Б, b: 2};
        КонецФункции

        &НаСервере
        Функция С(): Структура
            Б = {a: 1};
            Возврат {...Б, b: 2};
        КонецФункции
        """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nПроцедура __typedbsl_struct_set_client", code);
        Assert.Contains("&НаСервере\nПроцедура __typedbsl_struct_set", code);
        Assert.DoesNotContain("__typedbsl_struct_set_server(", code);
    }

    [Fact]
    public void Client_Escape_Lambda_Uses_Client_Dispatcher()
    {
        var r = RunCode("""
    &НаКлиенте
    Функция Тест(X: Число): Число
        Ф = y => y * 2;
        Возврат Ф(X);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_make_lambda_0()", code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_lambda_0(__a_0)", code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_invoke_1_client", code);
        Assert.Contains("Возврат __typedbsl_invoke_1_client(Ф, X);", code);
        Assert.DoesNotContain("&НаСервере\nФункция __typedbsl_invoke", code);
    }

    [Fact]
    public void Server_Escape_Lambda_Uses_Default_Dispatcher()
    {
        var r = RunCode("""
    &НаСервере
    Функция Тест(X: Число): Число
        Ф = y => y * 2;
        Возврат Ф(X);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаСервере\nФункция __typedbsl_make_lambda_0()", code);
        Assert.Contains("&НаСервере\nФункция __typedbsl_lambda_0(__a_0)", code);
        Assert.Contains("&НаСервере\nФункция __typedbsl_invoke_1(__lambda", code);
        Assert.Contains("Возврат __typedbsl_invoke_1(Ф, X);", code);
        Assert.DoesNotContain("__typedbsl_invoke_1_client", code);
    }

    [Fact]
    public void Mixed_Client_And_Server_Escape_Lambdas_Two_Dispatchers()
    {
        var r = RunCode("""
    &НаКлиенте
    Функция Клиент(X: Число): Число
        Ф = y => y * 2;
        Возврат Ф(X);
    КонецФункции

    &НаСервере
    Функция Сервер(X: Число): Число
        Ф = y => y + 1;
        Возврат Ф(X);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_invoke_1_client", code);
        Assert.Contains("&НаСервере\nФункция __typedbsl_invoke_1(__lambda", code);
        Assert.Contains("__typedbsl_invoke_1_client(Ф, X)", code);
        Assert.Contains("__typedbsl_invoke_1(Ф, X)", code);
        // Разные лямбды — разные id, разные body-функции
        Assert.Contains("__typedbsl_make_lambda_0()", code);
        Assert.Contains("__typedbsl_make_lambda_1()", code);
    }

    [Fact]
    public void ServerNoContext_Escape_Lambda_Uses_ServerNoContext_Dispatcher()
    {
        var r = RunCode("""
    &НаСервереБезКонтекста
    Функция Тест(X: Число): Число
        Ф = y => y + 1;
        Возврат Ф(X);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        Assert.Contains("&НаСервереБезКонтекста\nФункция __typedbsl_invoke_1_server_nocontext", code);
        Assert.Contains("__typedbsl_invoke_1_server_nocontext(Ф, X)", code);
    }

    [Fact]
    public void HoF_Body_In_Client_Uses_Client_Dispatcher()
    {
        var r = RunCode("""
    &НаКлиенте
    Функция Применить(Ф: (Число) => Число, X: Число): Число
        Возврат Ф(X);
    КонецФункции

    &НаКлиенте
    Функция Тест(): Число
        Возврат Применить(x => x * 2, 5);
    КонецФункции
    """);
        Assert.True(r.Success, string.Join("; ", r.Diagnostics));
        var code = N(r.Code);
        // Шаблон Применить теперь зовёт клиентский диспетчер
        Assert.Contains("Возврат __typedbsl_invoke_1_client(Ф, X);", code);
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_invoke_1_client", code);
        // Специализация тоже клиентская (передаётся из шага 2a)
        Assert.Contains("&НаКлиенте\nФункция __typedbsl_spec_Применить_0(X)", code);
        // Никаких серверных invoke
        Assert.DoesNotContain("__typedbsl_invoke_1(Ф, X)", code);
    }
}
