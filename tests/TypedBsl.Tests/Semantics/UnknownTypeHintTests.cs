using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// «Неизвестный тип» с подсказкой: имя объявлено в другом модуле проекта
/// (<c>Рекорд</c>/<c>Псевдоним</c>). Импортов в языке нет, поэтому без подсказки
/// «Неизвестный тип 'Схема'» не говорит, что делать: указать модуль или
/// добавить <c>Экспорт</c>.
/// </summary>
public class UnknownTypeHintTests
{
    private static IReadOnlyList<Diagnostic> Analyze(
        (string Name, string Source)[] modules, string moduleName)
    {
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        foreach (var m in modules)
        {
            var parse = new BslParserService().Parse(m.Source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = m.Name };
            ctx.AddModule(new ModuleInfo(m.Name, "/tmp/" + m.Name, ModuleKind.ServerCommon, ast));
        }
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));
        return CompilationPipeline.CreateDefault()
            .Run(ctx.ByName[moduleName].Ast, isStrict: true, project: ctx).Diagnostics;
    }

    private static string ErrorWith(IReadOnlyList<Diagnostic> diags, string fragment)
    {
        var d = Assert.Single(diags, d => d.Severity == DiagnosticSeverity.Error
            && d.Message.Contains(fragment));
        return d.Message;
    }

    [Fact]
    public void Exported_Alias_Used_Unqualified_Gets_Module_Hint()
    {
        var diags = Analyze(new[]
        {
            ("A", "Псевдоним Схема = Число | Строка Экспорт;"),
            ("B", """
            Функция Ф(Х: Схема): Число
                Возврат 1;
            КонецФункции
            """),
        }, "B");

        var msg = ErrorWith(diags, "Схема");
        Assert.Contains("Неизвестный тип 'Схема'", msg);
        Assert.Contains("объявлен в модуле 'A'", msg);
        Assert.Contains("обращайтесь как 'A.Схема'", msg);
    }

    [Fact]
    public void NonExported_Alias_Used_Unqualified_Gets_Export_Hint()
    {
        var diags = Analyze(new[]
        {
            ("A", "Псевдоним Схема = Число | Строка;"),
            ("B", """
            Функция Ф(Х: Схема): Число
                Возврат 1;
            КонецФункции
            """),
        }, "B");

        var msg = ErrorWith(diags, "Схема");
        Assert.Contains("Неизвестный тип 'Схема'", msg);
        Assert.Contains("объявлен в модуле 'A', но не экспортирован", msg);
        Assert.Contains("добавьте 'Экспорт'", msg);
        Assert.Contains("обращайтесь как 'A.Схема'", msg);
    }

    [Fact]
    public void Exported_Record_Used_Unqualified_Gets_Module_Hint()
    {
        var diags = Analyze(new[]
        {
            ("A", "Рекорд Изделие(Код: Строка) Экспорт\nКонецРекорда"),
            ("B", """
            Функция Ф(Х: Изделие): Число
                Возврат 1;
            КонецФункции
            """),
        }, "B");

        var msg = ErrorWith(diags, "Изделие");
        Assert.Contains("обращайтесь как 'A.Изделие'", msg);
    }

    [Fact]
    public void Qualified_Alias_Without_Export_Gets_Export_Hint()
    {
        var diags = Analyze(new[]
        {
            ("A", "Псевдоним Схема = Число | Строка;"),
            ("B", """
            Функция Ф(Х: A.Схема): Число
                Возврат 1;
            КонецФункции
            """),
        }, "B");

        var msg = ErrorWith(diags, "A.Схема");
        Assert.Contains("Тип 'Схема' в модуле 'A' не экспортирован", msg);
        Assert.DoesNotContain("обращайтесь как", msg);
    }

    [Fact]
    public void Typo_Has_No_Hint()
    {
        var diags = Analyze(new[]
        {
            ("A", "Псевдоним Схема = Число | Строка Экспорт;"),
            ("B", """
            Функция Ф(Х: Абракадабра): Число
                Возврат 1;
            КонецФункции
            """),
        }, "B");

        Assert.Equal("Неизвестный тип 'Абракадабра'.", ErrorWith(diags, "Абракадабра"));
    }

    [Fact]
    public void Foreign_Module_Without_Type_Has_No_Hint()
    {
        var diags = Analyze(new[]
        {
            ("A", "Псевдоним Схема = Число | Строка Экспорт;"),
            ("B", """
            Функция Ф(Х: A.Изделие): Число
                Возврат 1;
            КонецФункции
            """),
        }, "B");

        Assert.Equal("Неизвестный тип 'A.Изделие'.", ErrorWith(diags, "A.Изделие"));
    }

    [Fact]
    public void Own_Module_Type_Shadow_Has_No_Hint()
    {
        // Тип своего модуля уже резолвится (не «неизвестный») — подсказки нет,
        // ошибка только про второе имя, которого нет нигде.
        var diags = Analyze(new[]
        {
            ("A", "Псевдоним Схема = Число | Строка;"),
            ("B", """
            Псевдоним Моя = Число;
            Функция Ф(Х: Моя, У: Моя2): Число
                Возврат 1;
            КонецФункции
            """),
        }, "B");

        Assert.DoesNotContain(diags, d => d.Message.Contains("'Моя'"));
        Assert.Equal("Неизвестный тип 'Моя2'.", ErrorWith(diags, "Моя2"));
    }
}
