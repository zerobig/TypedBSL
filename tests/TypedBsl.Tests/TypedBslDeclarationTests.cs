using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Extern;
using TypedBsl.Compiler.Semantics;
using Xunit;

/// <summary>
/// P-7: декларация <c>.d.tbsl</c> из TypedBSL-модуля. В отличие от
/// <c>--gen-extern</c> по скомпилированному BSL (там типы — из bsldoc), здесь
/// типы уже в AST: Record'ы, union-алиасы, обобщения, функциональные типы,
/// Self-тип <c>ЭтотТип</c>.
/// </summary>
public class TypedBslDeclarationTests
{
    private static string Declare(string source, string moduleName = "Схемы") =>
        new TypedBslDeclarationGenerator().Generate(source, moduleName).Declaration;

    private static ProjectContext MakeProject((string Name, string Source, bool External)[] modules)
    {
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        foreach (var m in modules)
        {
            var parse = new BslParserService().Parse(m.Source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = m.Name };
            ctx.AddModule(new ModuleInfo(m.Name, "/tmp/" + m.Name, ModuleKind.ServerCommon,
                ast, SourceText: m.Source, External: m.External));
        }
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));
        return ctx;
    }

    private static IReadOnlyList<Diagnostic> AnalyzeModule(ProjectContext ctx, string moduleName)
    {
        var module = ctx.ByName[moduleName].Ast;
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: true, project: ctx).Diagnostics;
    }

    // ───────────── Что попадает в декларацию ─────────────

    [Fact]
    public void Exported_Records_Aliases_And_Functions_Are_Emitted()
    {
        var decl = Declare("""
        Рекорд Zod_Объект(Поля: Соответствие<Строка, Схема>) Экспорт;
        Рекорд Zod_Массив(Элемент: Схема) Экспорт;

        Псевдоним Схема = Zod_Объект | Zod_Массив Экспорт;

        Функция Проверить(С: Схема, Строго: Булево = Истина): Массив<Строка> Экспорт
            Возврат [""];
        КонецФункции

        Функция Внутренняя(): Число
            Возврат 1;
        КонецФункции
        """);

        Assert.Contains("Рекорд Zod_Объект(Поля: Соответствие<Строка, Схема>) Экспорт;", decl);
        Assert.Contains("Рекорд Zod_Массив(Элемент: Схема) Экспорт;", decl);
        Assert.Contains("Псевдоним Схема = Zod_Объект | Zod_Массив Экспорт;", decl);
        Assert.Contains(
            "Функция Проверить(С: Схема, Строго: Булево = Истина): Массив<Строка> Экспорт",
            decl);
        Assert.Contains("КонецФункции", decl);
        Assert.DoesNotContain("Внутренняя", decl);
        Assert.DoesNotContain("Возврат", decl);
    }

    [Fact]
    public void Exported_Generic_Alias_Keeps_Type_Params()
    {
        // P3-12: `Псевдоним X<T: Число> = T | Неопределено Экспорт;` —
        // потребитель декларации должен увидеть параметры типа и bounds.
        var decl = Declare("""
        Псевдоним X<T: Число> = T | Неопределено Экспорт;
        """);

        Assert.Contains("Псевдоним X<T: Число> = T | Неопределено Экспорт;", decl);
    }

    [Fact]
    public void Record_Methods_Keep_Signatures_Without_Bodies()
    {
        var decl = Declare("""
        Рекорд Точка(X: Число, Y: Число) Экспорт
            Функция Сдвиг(DX: Число): ЭтотТип
                Возврат Новый ЭтотТип(this.X + DX, this.Y);
            КонецФункции
            Процедура Сдвинуть(DX: Число)
                this.X = this.X + DX;
            КонецПроцедуры
        КонецРекорда
        """);

        Assert.Contains("Рекорд Точка(X: Число, Y: Число) Экспорт", decl);
        Assert.Contains("    Функция Сдвиг(DX: Число): ЭтотТип", decl);
        Assert.Contains("    Процедура Сдвинуть(DX: Число)", decl);
        Assert.Contains("КонецРекорда", decl);
        Assert.DoesNotContain("Возврат", decl);
        Assert.DoesNotContain("this.X = this.X", decl);
    }

    [Fact]
    public void NonExported_Types_Referenced_By_Signature_Are_Emitted()
    {
        // Потребитель не увидит сигнатуру функции, если Record из неё не описан
        // в декларации, поэтому замыкание по типам обязательно.
        var decl = Declare("""
        Рекорд Деталь(Код: Число);          // не Экспорт, но в сигнатуре Экспорт-функции
        Рекорд Лишняя(Поле: Число);         // не Экспорт и нигде не нужна

        Функция Собрать(): Деталь Экспорт
            Возврат Новый Деталь(1);
        КонецФункции
        """);

        Assert.Contains("Рекорд Деталь(Код: Число);", decl);
        Assert.DoesNotContain("Лишняя", decl);
    }

    [Fact]
    public void Generics_Bounds_And_Function_Types_Survive()
    {
        var decl = Declare("""
        Рекорд Пара<T>(Первый: T, Второй: T) Экспорт;

        Рекорд NumPair<T: Число>(А: T, Б: T) Экспорт
            Функция Сумма(): Число
                Возврат this.А + this.Б;
            КонецФункции
        КонецРекорда

        Функция Преобразовать<T>(Ф: (T) => T, Значение: T): T Экспорт
            Возврат Ф(Значение);
        КонецФункции

        Функция Правило(): (Строка) => Булево Экспорт
            Возврат (С) => С <> "";
        КонецФункции
        """);

        Assert.Contains("Рекорд Пара<T>(Первый: T, Второй: T) Экспорт;", decl);
        Assert.Contains("Рекорд NumPair<T: Число>(А: T, Б: T) Экспорт", decl);
        Assert.Contains("    Функция Сумма(): Число", decl);
        Assert.Contains("Функция Преобразовать<T>(Ф: (T) => T, Значение: T): T Экспорт", decl);
        Assert.Contains("Функция Правило(): (Строка) => Булево Экспорт", decl);
    }

    [Fact]
    public void Derived_Record_Alias_Is_Emitted_As_Declaration()
    {
        var decl = Declare("""
        Рекорд Базовый(X: Число, Y: Число) Экспорт;

        Рекорд ТочкаЦвет = Расширить<Базовый, {Цвет: Строка}> Экспорт
            Функция Клон(): ЭтотТип
                Возврат Новый ЭтотТип(this.X, this.Y, this.Цвет);
            КонецФункции
        КонецРекорда
        """);

        Assert.Contains(
            "Рекорд ТочкаЦвет = Расширить<Базовый, {Цвет: Строка}> Экспорт", decl);
        Assert.Contains("    Функция Клон(): ЭтотТип", decl);
    }

    [Fact]
    public void Literal_And_Tuple_Types_Survive()
    {
        var decl = Declare("""
        Рекорд Заказ(Вид: "pickup" | "delivery", Позиций: Кортеж<Число, Строка>) Экспорт;
        """);

        Assert.Contains(
            "Рекорд Заказ(Вид: \"pickup\" | \"delivery\", Позиций: Кортеж<Число, Строка>) Экспорт;",
            decl);
    }

    // ───────────── Декларация проверяется потребителем ─────────────

    [Fact]
    public void Generated_Declaration_TypeChecks_In_Consumer_Project()
    {
        var declaration = Declare("""
        Рекорд Точка(X: Число, Y: Число) Экспорт
            Функция Сдвиг(DX: Число): ЭтотТип
                Возврат Новый ЭтотТип(this.X + DX, this.Y);
            КонецФункции
        КонецРекорда

        Псевдоним ТочкаИлиНет = Точка | Неопределено Экспорт;

        Функция Создать(X: Число): Точка Экспорт
            Возврат Новый Точка(X, 0);
        КонецФункции
        """);

        var ctx = MakeProject(new[]
        {
            ("Схемы", declaration, true),
            ("Приложение", """
            Процедура Тест()
                Т: Схемы.Точка = Схемы.Создать(1);
                С: Схемы.Точка = Т.Сдвиг(2);
                М: Схемы.ТочкаИлиНет = С;
            КонецПроцедуры
            """, false),
        });

        Assert.Empty(AnalyzeModule(ctx, "Приложение"));
    }

    [Fact]
    public void Consumer_Sees_Wrong_Type_Against_Declaration()
    {
        // Декларация — не «Любое»: несовместимый тип в потребителе ловится.
        var declaration = Declare("""
        Рекорд Точка(X: Число, Y: Число) Экспорт;
        """);

        var ctx = MakeProject(new[]
        {
            ("Схемы", declaration, true),
            ("Приложение", """
            Процедура Тест()
                Т: Схемы.Точка = Новый Схемы.Точка(1, 2);
                Ч: Число = Т;   // Точка — не Число
            КонецПроцедуры
            """, false),
        });

        var diags = AnalyzeModule(ctx, "Приложение");
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Declaration_Is_Stable_Under_Second_Generation()
    {
        // Вывод парсится собственным парсером и даёт ту же декларацию — значит,
        // синтаксис эмиссии корректен для любого потребителя.
        var source = """
        Рекорд Точка(X: Число, Y: Число) Экспорт
            Функция Сдвиг(DX: Число): ЭтотТип
                Возврат Новый ЭтотТип(this.X + DX, this.Y);
            КонецФункции
        КонецРекорда

        Псевдоним Линия = Точка | Неопределено Экспорт;

        Функция Создать(X: Число): Точка Экспорт
            Возврат Новый Точка(X, 0);
        КонецФункции
        """;

        var first = Declare(source);
        var second = Declare(first);

        Assert.Equal(first, second);
    }

    [Fact]
    public void Parse_Error_Is_Reported_As_Invalid_Operation()
    {
        Assert.Throws<InvalidOperationException>(() =>
            new TypedBslDeclarationGenerator().Generate("Рекорд (", "Схемы"));
    }
}
