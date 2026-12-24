using TypedBsl.Compiler;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class CommentTests
{
    private static string Compile(string source, bool strict = false)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict, sourceText: source);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        return new BslCodeGenerator().Generate(
            result.FinalModule, comments: result.Comments).Code.Replace("\r\n", "\n");
    }

    [Fact]
    public void HeaderComment_Preserved()
    {
        var code = Compile("""
        // Copyright (c) 2024 Example Inc.
        // SPDX-License-Identifier: MIT

        Функция F(): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.Contains("// Copyright (c) 2024 Example Inc.", code);
        Assert.Contains("// SPDX-License-Identifier: MIT", code);
    }

    [Fact]
    public void DocComment_BeforeFunction_Preserved()
    {
        var code = Compile("""
        // Возвращает число 42.
        Функция F(): Число
            Возврат 42;
        КонецФункции
        """);
        Assert.Contains("// Возвращает число 42.", code);
    }

    [Fact]
    public void LeadingStatement_InBody_Preserved()
    {
        var code = Compile("""
        Процедура Тест()
            // --- Инициализация ---
            X: Число = 5;
            // --- Обработка ---
            Y: Число = X * 2;
        КонецПроцедуры
        """);
        Assert.Contains("// --- Инициализация ---", code);
        Assert.Contains("// --- Обработка ---", code);
    }

    [Fact]
    public void TrailingComment_OnStatement_Preserved()
    {
        var code = Compile("""
        Процедура Тест()
            X: Число = 5;  // счётчик
        КонецПроцедуры
        """);
        Assert.Contains("// счётчик", code);
    }

    [Fact]
    public void ControlComment_NotEmitted()
    {
        var code = Compile("""
        // typedbsl --module-type=server-common

        Функция F(): Число
            Возврат 1;
        КонецФункции
        """);
        Assert.DoesNotContain("typedbsl --module-type", code);
    }

    [Fact]
    public void CommentBeforeRecord_Preserved()
    {
        var code = Compile("""
        // Точка на плоскости.
        Record Point(X: Число, Y: Число) Экспорт;

        Процедура Тест()
            P = Новый Point(1, 2);
        КонецПроцедуры
        """);
        Assert.Contains("// Точка на плоскости.", code);
    }

    [Fact]
    public void CommentBeforeAlias_Attached_Without_SeparatedWarning()
    {
        // Z2: `Псевдоним` не входил в список узлов для CommentCapturePass —
        // комментарий над ним искал следующий узел (рекорд ниже) через пустую
        // строку и падал с предупреждением «отделён пустой строкой … и отброшен».
        var source = """
        // Правило схемы — функциональное значение.
        Псевдоним Правило = (Любое) => Любое Экспорт;

        // Общие поля схемы любого вида.
        Record ОсноваСхемы(Поле: Строка) Экспорт
        КонецРекорда
        """;
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true, sourceText: source);

        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        Assert.DoesNotContain(result.Diagnostics,
            d => d.Message.Contains("отделён пустой строкой"));
        // Комментарий прикреплён к самому алиасу (leading), а не к рекорду.
        var aliasSpan = result.FinalModule.AliasesOrEmpty[0].Span;
        Assert.Contains(result.Comments.At(aliasSpan),
            c => c.Text.Contains("Правило схемы"));
        Assert.Contains(result.Comments.At(result.FinalModule.RecordsOrEmpty[0].Span),
            c => c.Text.Contains("Общие поля схемы"));
    }

    [Fact]
    public void CommentBeforeModuleVar_Preserved()
    {
        var code = Compile("""
        // Глобальный счётчик
        Перем Counter: Число;

        Процедура Тест()
            Counter = 0;
        КонецПроцедуры
        """);
        Assert.Contains("// Глобальный счётчик", code);
    }

    [Fact]
    public void CommentInsideLambdaBody_Preserved()
    {
        var code = Compile("""
        Процедура Тест()
            Items = [1, 2, 3];
            Items.ДляКаждого(x => {
                // Логируем каждое значение
                Сообщить(x);
            });
        КонецПроцедуры
        """);
        Assert.Contains("// Логируем каждое значение", code);
    }

    [Fact]
    public void NoComments_SourceTextNull_Works()
    {
        var parse = new BslParserService().Parse("Функция F(): Число Возврат 1; КонецФункции");
        var module = new AstBuilder().Build(parse.Tree);
        var result = CompilationPipeline.CreateDefault().Run(module);
        Assert.False(result.HasErrors);
    }

    [Fact]
    public void MultipleLeadingComments_PreserveOrder()
    {
        var code = Compile("""
        // Первая строка
        // Вторая строка
        // Третья строка
        Функция F(): Число
            Возврат 1;
        КонецФункции
        """);
        var idx1 = code.IndexOf("// Первая строка");
        var idx2 = code.IndexOf("// Вторая строка");
        var idx3 = code.IndexOf("// Третья строка");
        Assert.True(idx1 < idx2 && idx2 < idx3);
    }

    [Fact]
    public void Comment_With_Region_Coexist()
    {
        var code = Compile("""
        #Область Утилиты

        // Вычисляет 42.
        Функция F(): Число
            Возврат 42;
        КонецФункции

        #КонецОбласти
        """);
        Assert.Contains("#Область Утилиты", code);
        Assert.Contains("// Вычисляет 42.", code);
        Assert.Contains("#КонецОбласти", code);
    }
}
