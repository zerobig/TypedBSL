using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class CrossModuleRecordsTests
{
    private static ProjectContext MakeProject(
        (string Name, string Source, string[] Usings)[] modules,
        ModuleKind kind = ModuleKind.ServerCommon)
    {
        var ctx = new ProjectContext(isStrict: true, "/tmp/irrelevant");
        foreach (var m in modules)
        {
            var parse = new BslParserService().Parse(m.Source);
            Assert.True(parse.Success, string.Join("; ", parse.Errors));
            var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = m.Name };
            ctx.AddModule(new ModuleInfo(m.Name, "/tmp/" + m.Name, kind, ast, m.Usings));
        }
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));
        return ctx;
    }

    private static IReadOnlyList<Diagnostic> AnalyzeModule(
        ProjectContext ctx, string moduleName, string dispatcher = null!)
    {
        var module = ctx.ByName[moduleName].Ast;
        var pipeline = CompilationPipeline.CreateDefault().Run(
            module, isStrict: true, project: ctx,
            dispatcherModuleName: dispatcher);
        return pipeline.Diagnostics;
    }

    private static string RunCode(
        ProjectContext ctx, string moduleName, string dispatcher = null!)
    {
        var module = ctx.ByName[moduleName].Ast;
        var pipeline = CompilationPipeline.CreateDefault().Run(
            module, isStrict: true, project: ctx,
            dispatcherModuleName: dispatcher);
        Assert.False(pipeline.HasErrors, string.Join("; ", pipeline.Diagnostics));
        return new BslCodeGenerator().Generate(
            pipeline.FinalModule,
            emitDirectives: false,
            dispatcherModuleName: dispatcher).Code;
    }

    // ───────────── Type checking ─────────────

    [Fact]
    public void NewExpr_CrossModuleRecord_Resolves()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число, Y: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            Процедура Тест()
                P = Новый Point(1, 2);
                N: Число = P.X + P.Y;
            КонецПроцедуры
            """, new[] { "A" }),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void Field_Narrowing_CrossModuleRecord()
    {
        var ctx = MakeProject(new[]
        {
            ("A", """
            Record ПараметрыПолученияФайла(ИдентификаторФормы: УникальныйИдентификатор | Неопределено) Экспорт
            Record ПараметрыДанныхФайла(ПараметрыПолученияФайла: ПараметрыПолученияФайла | Неопределено) Экспорт
            """, Array.Empty<string>()),
            ("B", """
            Функция ДанныеФайла(ДополнительныеПараметры: A.ПараметрыДанныхФайла | Неопределено): УникальныйИдентификатор | Неопределено
                Если ДополнительныеПараметры <> Неопределено И ДополнительныеПараметры.ПараметрыПолученияФайла <> Неопределено Тогда
                    Возврат ДополнительныеПараметры.ПараметрыПолученияФайла.ИдентификаторФормы;
                КонецЕсли;
                Возврат Неопределено;
            КонецФункции
            """, Array.Empty<string>()),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void Field_Narrowing_CrossModuleRecord_NonExport_FieldType()
    {
        // `ПараметрыПолученияФайла` не Экспорт — тип поля Экспорт-рекорда.
        var ctx = MakeProject(new[]
        {
            ("A", """
            Record ПараметрыПолученияФайла(ИдентификаторФормы: УникальныйИдентификатор | Неопределено)
            Record ПараметрыДанныхФайла(ПараметрыПолученияФайла: ПараметрыПолученияФайла | Неопределено) Экспорт
            """, Array.Empty<string>()),
            ("B", """
            Функция ДанныеФайла(ДополнительныеПараметры: A.ПараметрыДанныхФайла | Неопределено): УникальныйИдентификатор | Неопределено
                Если ДополнительныеПараметры <> Неопределено И ДополнительныеПараметры.ПараметрыПолученияФайла <> Неопределено Тогда
                    Возврат ДополнительныеПараметры.ПараметрыПолученияФайла.ИдентификаторФормы;
                КонецЕсли;
                Возврат Неопределено;
            КонецФункции
            """, Array.Empty<string>()),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void NewExpr_CrossModuleRecord_Wrong_Field_Type_Is_Error()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число, Y: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            Процедура Тест()
                P = Новый Point(1, "два");
            КонецПроцедуры
            """, new[] { "A" }),
        });

        Assert.Contains(AnalyzeModule(ctx, "B"), d =>
            d.Severity == DiagnosticSeverity.Error && d.Message.Contains("Argument 2"));
    }

    [Fact]
    public void Var_Annotation_CrossModuleRecord()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число, Y: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            Процедура Тест()
                P: Point = Новый Point(1, 2);
                N: Число = P.X;
            КонецПроцедуры
            """, new[] { "A" }),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void NonExported_Record_Not_Visible()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число);", Array.Empty<string>()),  // без Экспорт
            ("B", """
            #Использовать "A"
            Процедура Тест()
                P = Новый Point(1);
            КонецПроцедуры
            """, new[] { "A" }),
        });

        // Не виден → Не Новый → NamedType("Point"), runtime fallback
        // Type checker не знает про record, ошибки нет
        Assert.DoesNotContain(AnalyzeModule(ctx, "B"),
            d => d.Message.Contains("Argument"));
    }

    [Fact]
    public void Without_Using_Record_Not_Resolved()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            Процедура Тест()
                P = Новый Point(1);
            КонецПроцедуры
            """, Array.Empty<string>()),
        });

        // Без #Использовать — Point не Record, NamedType("Point"), код эмитится как Новый Point(...)
        var diags = AnalyzeModule(ctx, "B");
        // Проверки аргументов нет, но и ошибки нет
        Assert.DoesNotContain(diags, d => d.Message.Contains("Argument"));
    }

    [Fact]
    public void MethodCall_CrossModuleRecord_CheckedAndGeneratesQualifiedCall()
    {
        var ctx = MakeProject(new[]
        {
            ("A", """
            Record Point(X: Число, Y: Число) Экспорт
                Функция Sum(): Число
                    Возврат this.X + this.Y;
                КонецФункции
            КонецРекорда
            """, Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            Функция Тест(): Число
                P = Новый Point(1, 2);
                Возврат P.Sum();
            КонецФункции
            """, new[] { "A" }),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
        var code = RunCode(ctx, "B");
        // Cross-module вызов метода — через A.__typedbsl_record_Point_Sum
        Assert.Contains("A.__typedbsl_record_Point(1, 2)", code);
        Assert.Contains("A.__typedbsl_record_Point_Sum(P)", code);
    }

    [Fact]
    public void EtoTipZnch_CrossModuleIdentifier_Resolves_To_Qualified_Literal()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            Функция Тест(): Булево
                P = Новый Point(1);
                Возврат ЭтоТипЗнч(P, Point);
            КонецФункции
            """, new[] { "A" }),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
        var code = RunCode(ctx, "B");
        Assert.Contains("__typedbsl_eto_tip_znch(P, \"A.Point\")", code);
    }

    [Fact]
    public void LocalRecord_InB_Still_ShortName()
    {
        var ctx = MakeProject(new[]
        {
            ("B", """
            Record Point(X: Число) Экспорт;

            Процедура Тест()
                P = Новый Point(1);
                N: Число = P.X;
            КонецПроцедуры
            """, Array.Empty<string>()),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
        var code = RunCode(ctx, "B");
        Assert.Contains("__typedbsl_record_Point(1)", code);
        Assert.DoesNotContain("B.__typedbsl_record_Point", code);
    }

    // ───────────── P1-5: qualified type names ─────────────

    [Fact]
    public void Qualified_Type_Annotation_Resolves_To_RecordType()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число, Y: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            Функция Тест(P: A.Point): Число
                Возврат P.X;
            КонецФункции
            """, new[] { "A" }),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void Qualified_Type_Annotation_Wrong_Field_Is_Error()
    {
        // Ключевой тест: если P: A.Point → RecordType, то P.NonExistent даёт ошибку.
        // Если P: A.Point → NamedType("A.Point"), то P.NonExistent → Unknown, ошибки нет.
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число, Y: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            Функция Тест(P: A.Point): Число
                Возврат P.NonExistent;
            КонецФункции
            """, new[] { "A" }),
        });

        Assert.Contains(AnalyzeModule(ctx, "B"), d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("NonExistent"));
    }

    [Fact]
    public void Qualified_Type_Annotation_In_Union()
    {
        // Cross-module union — самая ценная комбинация.
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число) Экспорт;", Array.Empty<string>()),
            ("C", "Record Circle(R: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            #Использовать "C"
            Функция Описать(S: A.Point | C.Circle): Строка
                Если ЭтоТипЗнч(S, Point) Тогда
                    Возврат "Точка " + S.X;
                Иначе
                    Возврат "Круг " + S.R;
                КонецЕсли;
            КонецФункции
            """, new[] { "A", "C" }),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    // ───────────── P1-3: self-recursive методы ─────────────

    [Fact]
    public void SelfRecursive_Method_Chain_Works()
    {
        // A.M().M() — второй .M() требует, чтобы return type первого M()
        // содержал методы A. Проверяем.
        var ctx = MakeProject(new[]
        {
            ("B", """
            Record A(X: Число) Экспорт
                Функция WithRaise(): A
                    Возврат this;
                КонецФункции

                Функция Value(): Число
                    Возврат this.X;
                КонецФункции
            КонецРекорда

            Функция Тест(): Число
                A1 = Новый A(5);
                Возврат A1.WithRaise().Value();
            КонецФункции
            """, Array.Empty<string>()),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    // ───────────── P1-4: cross-module Record в поле Record ─────────────

    [Fact]
    public void CrossModule_Record_As_Field_Type_Resolves()
    {
        // Record Container(Inner: Point) в B, Point — из A.
        // Если поле резолвится в RecordType(A.Point), то Container.Inner.X — валидно.
        // Если в NamedType("Point") — Container.Inner.X → Unknown, ошибки нет (не различит).
        // Ключевой тест: Container.Inner.NonExistent должен дать ошибку.
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            Record Container(Inner: Point) Экспорт

            Функция Тест(C: Container): Число
                Возврат C.Inner.NonExistent;
            КонецФункции
            """, new[] { "A" }),
        });

        Assert.Contains(AnalyzeModule(ctx, "B"), d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("NonExistent"));
    }

    // ───────────── Case с cross-module Records ─────────────

    [Fact]
    public void Case_CrossModule_Record_Resolves()
    {
        var ctx = MakeProject(new[]
        {
            ("A", """
            Record Ok(Value: Число) Экспорт
            Record Err(Message: Строка) Экспорт
            """, Array.Empty<string>()),
            ("B", """
            #Использовать "A"

            Функция F(R: Ok | Err): Число
                Возврат Выбор R
                    Когда Ok  => R.Value
                    Когда Err => 0
                КонецВыбора;
            КонецФункции
            """, new[] { "A" }),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
        var code = RunCode(ctx, "B");
        // Cross-module pattern — "A.Ok"/"A.Err" (литералы), не identifier
        Assert.Contains("\"A.Ok\"", code);
        //Assert.True(false, code);
        Assert.Contains("\"A.Err\"", code);
    }

    [Fact]
    public void Case_CrossModule_Qualified_Pattern()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число) Экспорт;", Array.Empty<string>()),
            ("C", "Record Circle(R: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            #Использовать "C"

            Функция F(S: A.Point | C.Circle): Число
                Возврат Выбор S
                    Когда A.Point  => S.X
                    Когда C.Circle => S.R
                КонецВыбора;
            КонецФункции
            """, new[] { "A", "C" }),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void Qualified_Guard_Narrows()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число) Экспорт;", Array.Empty<string>()),
            ("C", "Record Circle(R: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"
            #Использовать "C"

            Функция F(S: A.Point | C.Circle): Число
                Если ЭтоТипЗнч(S, A.Point) Тогда
                    Возврат S.X;
                КонецЕсли;
                Возврат 0;
            КонецФункции
            """, new[] { "A", "C" }),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    // ───────────── Map с cross-module Records ─────────────

    [Fact]
    public void Map_CrossModule_Record_As_Value()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"

            Функция F(M: Соответствие<Строка, Point>): Число
                Для Каждого Пара Из M Цикл
                    Возврат Пара.Значение.X;
                КонецЦикла;
                Возврат 0;
            КонецФункции
            """, new[] { "A" }),
        });

        Assert.Empty(AnalyzeModule(ctx, "B"));
    }

    [Fact]
    public void Map_Qualified_Record_As_Value_Resolves_To_RecordType()
    {
        // Ключевой тест: если A.Point внутри Соответствие → RecordType(A.Point),
        // то Пара.Значение.NonExistent даёт ошибку «no field».
        // Если NamedType("A.Point") → Unknown, ошибки нет.
        var ctx = MakeProject(new[]
        {
            ("A", "Record Point(X: Число) Экспорт;", Array.Empty<string>()),
            ("B", """
            #Использовать "A"

            Функция F(M: Соответствие<Строка, A.Point>): Число
                Для Каждого Пара Из M Цикл
                    Возврат Пара.Значение.NonExistent;
                КонецЦикла;
                Возврат 0;
            КонецФункции
            """, new[] { "A" }),
        });

        Assert.Contains(AnalyzeModule(ctx, "B"), d =>
            d.Severity == DiagnosticSeverity.Error &&
            d.Message.Contains("NonExistent"));
    }

    [Fact]
    public void TrailingDot_FieldAccess_NoIsNotFunction()
    {
        // Trailing dot `X.Поле.` (incomplete) — member access, не вызов: не должно
        // быть ложной «Record field … is not a function».
        var ctx = MakeProject(new[]
        {
            ("а", """
            Рекорд ПараметрыПолученияФайла(АдресВРодительскомСеансе: Строка | ХранилищеЗначения,
                    АдресТекущейВерсииВРодительскомСеансе: Строка | ХранилищеЗначения,
                    ПроверятьНаличиеФайлаВАрхиве: Булево,
                    ФайлВАрхиве: Булево)
            КонецРекорда

            Рекорд ПараметрыДанныхФайла(ИдентификаторФормы: УникальныйИдентификатор | Неопределено,
                    ДляРедактирования: Булево,
                    ПолучатьСсылкуНаДвоичныеДанные: Булево,
                    ВызыватьИсключение: Булево,
                    ПараметрыПолученияФайла: ПараметрыПолученияФайла | Неопределено
                ) Экспорт
            КонецРекорда
            """, Array.Empty<string>()),
        });
        var parse = new BslParserService().Parse("""
        Функция ДанныеФайла(Знач ДополнительныеПараметры: а.ПараметрыДанныхФайла | Неопределено = Неопределено): Структура | Неопределено Экспорт
            Если ДополнительныеПараметры <> Неопределено И ДополнительныеПараметры.ПараметрыПолученияФайла <> Неопределено Тогда
                ДополнительныеПараметры.ПараметрыПолученияФайла.
            КонецЕсли;
        КонецФункции
        """);
        var ast = new AstBuilder().Build(parse.Tree) with { ModuleName = "б" };
        var diags = CompilationPipeline.CreateDefault()
            .Run(ast, isStrict: true, project: ctx).Diagnostics;
        Assert.DoesNotContain(diags, d => d.Message.Contains("is not a function"));
    }

    [Fact]
    public void ResolveCrossModuleSignature_Returns_FunctionType_And_Names()
    {
        var ctx = MakeProject(new[]
        {
            ("A", """
            Функция Сложить(А: Число, Б: Число): Число Экспорт
                Возврат А + Б;
            КонецФункции
            """, Array.Empty<string>()),
            ("B", "Процедура П() КонецПроцедуры", Array.Empty<string>()),
        });

        var analyzer = new SemanticAnalyzer(strict: true, projectContext: ctx);
        var sig = analyzer.ResolveCrossModuleSignature("A", "Сложить");
        Assert.NotNull(sig);
        Assert.Equal(2, sig!.Value.Type.Parameters.Count);
        Assert.Equal(new[] { "А", "Б" }, sig.Value.ParamNames!);
    }

    [Fact]
    public void ResolveCrossModuleSignature_NotExported_ReturnsNull()
    {
        var ctx = MakeProject(new[]
        {
            ("A", "Функция Скрытая(): Число Возврат 0; КонецФункции", Array.Empty<string>()),
            ("B", "Процедура П() КонецПроцедуры", Array.Empty<string>()),
        });

        var analyzer = new SemanticAnalyzer(strict: true, projectContext: ctx);
        Assert.Null(analyzer.ResolveCrossModuleSignature("A", "Скрытая"));
    }
}
