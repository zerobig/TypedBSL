using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;
using Type = TypedBsl.Compiler.Semantics.Types.Type;

public class CrossModuleSemanticTests
{
    private static (ProjectContext Ctx, Dictionary<string, ModuleAst> Asts) MakeProject(
        (string Name, string Source)[] modules, bool strict = true, bool inferReturnTypes = false)
    {
        var ctx = new ProjectContext(strict, "/tmp/irrelevant");
        var asts = new Dictionary<string, ModuleAst>(StringComparer.OrdinalIgnoreCase);

        foreach (var m in modules)
        {
            var parse = new BslParserService().Parse(m.Source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = m.Name };
            var info = new ModuleInfo(
                Name: m.Name,
                FilePath: "/tmp/" + m.Name + ".tbsl",
                Kind: ModuleKind.Server,
                Ast: ast);
            ctx.AddModule(info);
            asts[m.Name] = ast;
        }

        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));
        // P4-24a: тихий fixpoint вывода типов возврата Экспорт-функций без
        // аннотации — тот же шаг, что делает InferProjectReturnTypesPass.
        if (inferReturnTypes) ctx.Symbols!.InferReturnTypes(ctx);
        return (ctx, asts);
    }

    private static IReadOnlyList<Diagnostic> Analyze(
        ProjectContext ctx, ModuleAst ast, bool strict = true)
        => new SemanticAnalyzer(strict, ctx).Analyze(ast);

    // ───────────── Positive ─────────────

    [Fact]
    public void Cross_Module_Qualified_Call_Resolves()
    {
        // Импортов в языке нет: модуль из манифеста виден сразу.
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", "Функция Удвоить(X: Число): Число Экспорт Возврат X * 2; КонецФункции"),
            ("B", """
            Функция Тест(): Число
                Перем R: Число;
                R = A.Удвоить(5);
                Возврат R;
            КонецФункции
            """),
        });

        Assert.Empty(Analyze(ctx, asts["B"]));
    }

    [Fact]
    public void Cross_Module_Unqualified_Call_Does_Not_Resolve()
    {
        // Неквалифицированно чужой экспорт не виден: в 1С вызов общего модуля
        // всегда идёт через имя модуля (`A.Удвоить(...)`), импортов нет.
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", "Функция Удвоить(X: Число): Число Экспорт Возврат X * 2; КонецФункции"),
            ("B", """
            Функция Тест(): Число
                Перем R: Число;
                R = Удвоить(5);
                Возврат R;
            КонецФункции
            """),
        });

        var diags = Analyze(ctx, asts["B"]);
        Assert.Contains(diags, d => d.Message.Contains("'Удвоить' не найдена"));
    }

    [Fact]
    public void Cross_Module_Type_Is_Checked()
    {
        // A.Удвоить ожидает Число, передаём Строку — должно ловиться
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", "Функция Удвоить(X: Число): Число Экспорт Возврат X * 2; КонецФункции"),
            ("B", """
            Функция Тест(): Число
                Перем R: Число;
                R = A.Удвоить("hi");
                Возврат R;
            КонецФункции
            """),
        });

        Assert.Contains(Analyze(ctx, asts["B"]),
            d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Cross_Module_Generic_Return_Is_Inferred()
    {
        // Коллекции.Первый<T>(Arr: Массив<T>): T
        var (ctx, asts) = MakeProject(new[]
        {
            ("Коллекции", """
            Функция Первый<T>(Arr: Массив<T>): T Экспорт
                Возврат Arr[0];
            КонецФункции
            """),
            ("Тест", """
            Функция Т(): Число
                Перем R: Число;
                R = Коллекции.Первый([1, 2, 3]);
                Возврат R;
            КонецФункции
            """),
        });

        Assert.Empty(Analyze(ctx, asts["Тест"]));
    }

    // ───────────── Negative ─────────────

    [Fact]
    public void Cross_Module_NonExported_Is_Error()
    {
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", "Функция Секрет(): Число Возврат 42; КонецФункции"),
            ("B", """
            Функция Тест(): Число
                Перем R: Число;
                R = A.Секрет();
                Возврат R;
            КонецФункции
            """),
        });

        Assert.Contains(Analyze(ctx, asts["B"]),
            d => d.Message.Contains("не экспортная"));
    }

    [Fact]
    public void Cross_Module_HoF_With_Lambda_Is_Error()
    {
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", """
            Функция Применить(Ф: (Число) => Число, X: Число): Число Экспорт
                Возврат Ф(X);
            КонецФункции
            """),
            ("B", """
            Функция Тест(): Число
                Перем R: Число;
                R = A.Применить(x => x * 2, 5);
                Возврат R;
            КонецФункции
            """),
        });

        Assert.Contains(Analyze(ctx, asts["B"]),
            d => d.Message.Contains("Межмодульная функция высшего порядка"));
    }

    [Fact]
    public void Qualified_Call_To_Module_Unknown_In_Project_Reports_Undefined_Variable()
    {
        // Имя, которого нет среди модулей проекта, — «Переменная не определена»
        // (опечатка в имени модуля).
        var (ctx, asts) = MakeProject(new[]
        {
            ("B", """
            Функция Тест(): Число
                Возврат ОпечаткаВИмениМодуля.Удвоить(5);
            КонецФункции
            """),
        });

        var diags = Analyze(ctx, asts["B"], strict: false);
        Assert.Contains(diags, d => d.Message.Contains("Переменная 'ОпечаткаВИмениМодуля' не определена"));
    }

    // ───────────── Shadowing ─────────────

    [Fact]
    public void Local_Function_Is_Used_For_Unqualified_Call()
    {
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", "Функция F(): Число Экспорт Возврат 1; КонецФункции"),
            ("B", """
            Функция F(): Число
                Возврат 99;
            КонецФункции
            Функция Тест(): Число
                Перем R: Число;
                R = F();
                Возврат R;
            КонецФункции
            """),
        });

        Assert.Empty(Analyze(ctx, asts["B"]));
    }

    [Fact]
    public void Local_Var_Shadows_Module_Name()
    {
        // Перем Коллекции — переменная, а не модуль. Резолвинг не должен её тронуть.
        // NamedType("Структура") — динамика, компилятор не проверяет методы.
        // Проверяем только то, что call НЕ ушёл в cross-module ветку.
        var (ctx, asts) = MakeProject(new[]
        {
            ("Коллекции", "Функция Первый(): Число Экспорт Возврат 1; КонецФункции"),
            ("B", """
            Функция Тест(): Число
                Перем Коллекции: Структура;
                Перем R: Число;
                R = Коллекции.Первый();
                Возврат R;
            КонецФункции
            """),
        });

        var diags = Analyze(ctx, asts["B"]);
        // Не пошло в cross-module ветку
        Assert.DoesNotContain(diags, d => d.Message.Contains("не экспортная"));
    }

    [Fact]
    public void Local_Inline_Struct_Var_Shadows_Module_Name()
    {
        // Инлайн-структурный тип → StructType{X: Число}, у которого нет поля Первый
        var (ctx, asts) = MakeProject(new[]
        {
            ("Коллекции", "Функция Первый(): Число Экспорт Возврат 1; КонецФункции"),
            ("B", """
            Функция Тест(): Число
                Перем Коллекции: {X: Число};
                Перем R: Число;
                R = Коллекции.Первый();
                Возврат R;
            КонецФункции
            """),
        });

        var diags = Analyze(ctx, asts["B"]);
        Assert.Contains(diags, d => d.Message.Contains("не имеет метода 'Первый'"));
        Assert.DoesNotContain(diags, d => d.Message.Contains("не экспортная"));
    }

    // ───────────── Trailing dot (P4-21a) ─────────────

    [Fact]
    public void Trailing_Dot_After_Module_Name_No_False_NotFound()
    {
        // `A.` — недописанное обращение (incompleteAccess), а не вызов функции
        // `A()`. До фикса P2-13 давал ложное «Функция или процедура 'A' не
        // найдена»: имени модуля в scope нет (оно не переменная). Вместо этого —
        // честная ошибка «Незавершённое обращение» (Error в любом режиме).
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", "Функция Удвоить(X: Число): Число Экспорт Возврат X * 2; КонецФункции"),
            ("B", """
            Функция Тест() Экспорт
                A.
            КонецФункции
            """),
        });

        foreach (var strict in new[] { false, true })
        {
            var diags = Analyze(ctx, asts["B"], strict: strict);
            Assert.DoesNotContain(diags, d => d.Message.Contains("не найдена"));
            var diag = Assert.Single(diags);
            Assert.Equal(DiagnosticSeverity.Error, diag.Severity);
            Assert.Contains("Незавершённое обращение", diag.Message);
        }
    }

    [Fact]
    public void Trailing_Dot_After_Member_Access_No_False_NotFound()
    {
        // `A.Удвоить.` — цепочка с точкой в конце: тоже недописанное обращение.
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", "Функция Удвоить(X: Число): Число Экспорт Возврат X * 2; КонецФункции"),
            ("B", """
            Функция Тест() Экспорт
                A.Удвоить.
            КонецФункции
            """),
        });

        Assert.DoesNotContain(Analyze(ctx, asts["B"], strict: false),
            d => d.Message.Contains("не найдена"));
    }

    [Fact]
    public void Unknown_Function_Call_Still_Warns()
    {
        // Обратная сторона фикса: настоящий вызов несуществующей функции
        // по-прежнему диагностируется (incompleteAccess не при чём).
        var (ctx, asts) = MakeProject(new[]
        {
            ("B", """
            Функция Тест() Экспорт
                НесуществующаяПроцедура();
            КонецФункции
            """),
        });

        var diags = Analyze(ctx, asts["B"], strict: false);
        Assert.Contains(diags, d => d.Message.Contains("'НесуществующаяПроцедура' не найдена"));
    }

    // ───────────── Модуль не загрузился (ошибка разбора) ─────────────

    [Fact]
    public void Known_Module_Without_Ast_No_Undefined_Variable()
    {
        // Модуль объявлен в манифесте, но не разобрался (ошибка в нём):
        // его имя всё равно не переменная — «Переменная '...' не определена»
        // в потребителе не выводится (раньше выводилась).
        var ctx = new ProjectContext(true, "/tmp/irrelevant");
        ctx.RegisterModuleName("УправлениеКонтактнойИнформацией");
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));

        var parse = new BslParserService().Parse("""
        Процедура Тест() Экспорт
            Б = УправлениеКонтактнойИнформацией.ДанныеСтраныМира();
        КонецПроцедуры
        """);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = "Main" };

        foreach (var strict in new[] { false, true })
        {
            var diags = new SemanticAnalyzer(strict, ctx).Analyze(ast);
            Assert.DoesNotContain(diags, d => d.Message.Contains("не определена"));
            // «Не экспортная» для незагруженного модуля — тоже неуместна:
            // символов модуля нет вовсе.
            Assert.DoesNotContain(diags, d => d.Message.Contains("не экспортная"));
        }
    }

    [Fact]
    public void LoadProjectPass_Registers_Module_Name_On_Parse_Error()
    {
        // `LoadProjectPass` пропускает модуль с ошибкой разбора, но имя из
        // манифеста запоминает: иначе потребители получают ложное «Переменная
        // не определена» (P2-13).
        var dir = Path.Combine(Path.GetTempPath(), "tbsl_known_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "typedbsl.json"), """
            { "version": 1, "modules": [
                { "file": "Broken.tbsl", "name": "Broken", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(dir, "Broken.tbsl"), "Функция Х( КонецФункции");

            var ctx = new ProjectContext(false, dir);
            var result = new LoadProjectPass().Run(ctx);

            Assert.Contains(result.Diagnostics, d => d.Message.Contains("Ошибка разбора"));
            Assert.Empty(ctx.Modules);
            Assert.True(ctx.IsKnownModuleName("Broken"));
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    // ───────────── P4-24a: вывод типа возврата через границу модуля ─────────────

    [Fact]
    public void Cross_Module_Exported_Return_Type_Is_Inferred()
    {
        // `A.Пять()` без аннотации возврата: тип выводится из `Возврат 5`
        // и виден в другом модуле — присваивание в Строку обязано ругаться.
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", """
            Функция Пять() Экспорт
                Возврат 5;
            КонецФункции
            """),
            ("B", """
            Функция Тест()
                Б: Строка = A.Пять();
            КонецФункции
            """),
        }, inferReturnTypes: true);

        Assert.Equal(Type.Number, ctx.Symbols!.ResolveFunction("A", "Пять")!.Return);
        Assert.Contains(Analyze(ctx, asts["B"]), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Cross_Module_Exported_Return_Type_Matches_Number()
    {
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", """
            Функция Пять() Экспорт
                Возврат 5;
            КонецФункции
            """),
            ("B", """
            Функция Тест(): Число
                Возврат A.Пять();
            КонецФункции
            """),
        }, inferReturnTypes: true);

        Assert.Empty(Analyze(ctx, asts["B"]));
    }

    [Fact]
    public void Cross_Module_Return_Type_Without_Annotation_Stays_Unknown_Without_Fixpoint()
    {
        // Контроль: без шага вывода (P4-24a) таблица хранит Unknown — именно
        // это и было ограничением.
        var (ctx, _) = MakeProject(new[]
        {
            ("A", """
            Функция Пять() Экспорт
                Возврат 5;
            КонецФункции
            """),
        });

        Assert.IsType<UnknownType>(ctx.Symbols!.ResolveFunction("A", "Пять")!.Return);
    }

    [Fact]
    public void Cross_Module_Chain_Infers_Through_Two_Modules()
    {
        // Цепочка A → B → C: тип `A.Ф()` выводится только после того, как
        // выведен тип `B.Г()` (fixpoint, а не один проход).
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", """
            Функция Ф() Экспорт
                Возврат 5;
            КонецФункции
            """),
            ("B", """
            Функция Г() Экспорт
                Возврат A.Ф();
            КонецФункции
            """),
            ("C", """
            Функция Тест()
                Б: Булево = B.Г();
            КонецФункции
            """),
        }, inferReturnTypes: true);

        Assert.Equal(Type.Number, ctx.Symbols!.ResolveFunction("B", "Г")!.Return);
        Assert.Contains(Analyze(ctx, asts["C"]), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Cross_Module_Mutual_Recursion_Converges()
    {
        // Взаимная рекурсия через границу модулей: fixpoint обязан сойтись, а
        // тип — вывестись по `Возврат 0`.
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", """
            Функция Ф(Н: Число) Экспорт
                Если Н > 0 Тогда
                    Возврат B.Г(Н - 1);
                КонецЕсли;
                Возврат 0;
            КонецФункции
            """),
            ("B", """
            Функция Г(Н: Число) Экспорт
                Если Н > 0 Тогда
                    Возврат A.Ф(Н - 1);
                КонецЕсли;
                Возврат 0;
            КонецФункции
            """),
            ("C", """
            Функция Тест()
                Б: Строка = A.Ф(1);
            КонецФункции
            """),
        }, inferReturnTypes: true);

        Assert.Equal(Type.Number, ctx.Symbols!.ResolveFunction("A", "Ф")!.Return);
        Assert.Contains(Analyze(ctx, asts["C"]), d => d.Severity == DiagnosticSeverity.Error);
    }

    [Fact]
    public void Cross_Module_Inferred_Return_Keeps_Optional_Params()
    {
        // Подстановка выведенного типа в таблицу не должна терять счётчик
        // optional-параметров: вызов из другого модуля их по-прежнему пропускает.
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", """
            Функция Помощник(А: Число, Б: Число = 2) Экспорт
                Возврат А + Б;
            КонецФункции
            """),
            ("B", """
            Функция Тест(): Число
                Возврат A.Помощник(1, );
            КонецФункции
            """),
        }, inferReturnTypes: true);

        var fn = ctx.Symbols!.ResolveFunction("A", "Помощник")!;
        Assert.Equal(1, fn.OptionalCount);
        Assert.Equal(Type.Number, fn.Return);
        Assert.Empty(Analyze(ctx, asts["B"]));
    }

    [Fact]
    public void Cross_Module_Inference_Does_Not_Add_Diagnostics()
    {
        // Тихий проход не должен «протаскивать» диагностики чужого модуля:
        // ошибка в теле A не мешает B и не всплывает при анализе B.
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", """
            Функция Ф() Экспорт
                Х: Число = "строка";
                Возврат Х;
            КонецФункции
            """),
            ("B", """
            Функция Тест(): Число
                Возврат A.Ф();
            КонецФункции
            """),
        }, inferReturnTypes: true);

        Assert.Equal(Type.Number, ctx.Symbols!.ResolveFunction("A", "Ф")!.Return);
        Assert.Empty(Analyze(ctx, asts["B"]));
    }

    [Fact]
    public void Cross_Module_Unknown_Return_Stays_Unknown()
    {
        // Выводить нечего (возврат непонятного выражения) — тип остаётся
        // Unknown: присваивание в любой тип допустимо, ложных ошибок нет.
        var (ctx, asts) = MakeProject(new[]
        {
            ("A", """
            Функция Ф() Экспорт
                Возврат НеизвестноеВыражение();
            КонецФункции
            """),
            ("B", """
            Функция Тест()
                Б: Строка = A.Ф();
            КонецФункции
            """),
        }, inferReturnTypes: true);

        Assert.IsType<UnknownType>(ctx.Symbols!.ResolveFunction("A", "Ф")!.Return);
        Assert.DoesNotContain(Analyze(ctx, asts["B"]), d => d.Message.Contains("Нельзя присвоить"));
    }
}
