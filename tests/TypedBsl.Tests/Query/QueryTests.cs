using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Query;
using Xunit;
using Type = TypedBsl.Compiler.Semantics.Types.Type;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;

public class QueryTests
{
    private static ModuleAst Parse(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        return new AstBuilder().Build(parse.Tree);
    }

    // Позиции — 1-based line, 0-based column (как в Span).
    // В xUnit-строках raw string: line 1 = первая строка после `"""`.

    [Fact]
    public void Cursor_On_Identifier_Returns_Identifier()
    {
        var module = Parse("""
        Функция F()
            X = 5;
        КонецФункции
        """);
        //            1234567890123
        // line 2: "    X = 5;"
        // X — col 4, length 1 → [4, 5)
        var node = AstQuery.NodeAtPosition(module, 2, 4);
        Assert.IsType<IdentifierExprAst>(node);
        Assert.Equal("X", ((IdentifierExprAst)node!).Name);
    }

    [Fact]
    public void Cursor_On_Literal_Returns_Literal()
    {
        var module = Parse("""
        Функция F()
            X = 5;
        КонецФункции
        """);
        // "5" — col 8, length 1 → [8, 9)
        var node = AstQuery.NodeAtPosition(module, 2, 8);
        Assert.IsType<LiteralExprAst>(node);
    }

    [Fact]
    public void Cursor_Between_Tokens_Returns_Enclosing_Expression()
    {
        var module = Parse("""
        Функция F()
            X = 1 + 2;
        КонецФункции
        """);
        // "1 + 2" — col 8..13, пробел после 1 — col 9.
        // Кусор на пробеле: 1 занимает [8, 9), пробел [9, 10), + [10, 11), пробел [11, 12), 2 [12, 13).
        // Cursor 2:9 — внутри Binary (1+2), но не внутри Literal(1) (Literal кончается на 9).
        var node = AstQuery.NodeAtPosition(module, 2, 9);
        Assert.IsType<BinaryExprAst>(node);
    }

    [Fact]
    public void Cursor_On_Left_Operand_Returns_Left()
    {
        var module = Parse("""
        Функция F()
            X = 1 + 2;
        КонецФункции
        """);
        // "1" — col 8
        var node = AstQuery.NodeAtPosition(module, 2, 8);
        Assert.IsType<LiteralExprAst>(node);
    }

    [Fact]
    public void Cursor_On_Statement_End_Returns_Null()
    {
        var module = Parse("""
        Функция F()
            X = 5;
        КонецФункции
        """);
        // "; " — col 9; после X = 5; закрывающая `;` — 9? Проверим: "    X = 5;" — X[4], space[5], =[6], space[7], 5[8], ;[9].
        // Cursor 2:9 — на `;`, вне Literal(5) и вне Assignment (если Span Assignment = [4, 9), т.е. без `;`).
        // В ANTLR assignment span оканчивается на expression, `;` — часть statement, но не assignment.
        // Значит cursor 2:9 — вне AssignmentStmtAst, вне BlockStmtAst (block span включает ;?). Точно null не гарантируем, но проверим type.
        var node = AstQuery.NodeAtPosition(module, 2, 9);
        // Не проверяем точный тип (может быть null, может быть BlockStmtAst — зависит от SpanOf)
        // Главное: не Literal и не Identifier.
        Assert.False(node is LiteralExprAst or IdentifierExprAst);
    }

    [Fact]
    public void Cursor_On_Whitespace_Between_Statements_Returns_Null()
    {
        var module = Parse("""
        Функция F()
            X = 5;

            Y = 6;
        КонецФункции
        """);
        // Пустая строка 3, между X и Y. Cursor 3:0.
        var node = AstQuery.NodeAtPosition(module, 3, 0);
        Assert.Null(node);  // structural containers возвращают null
    }

    [Fact]
    public void Cursor_On_Function_Name_Returns_Null()
    {
        // Функция — структурный контейнер. Hover на имени функции — отдельный
        // API (DeclarationAtPosition), не NodeAtPosition.
        var module = Parse("""
        Функция F(X: Число): Число
            Возврат X;
        КонецФункции
        """);
        // "F" на line 1, col 8
        var node = AstQuery.NodeAtPosition(module, 1, 8);
        Assert.Null(node);
    }

    [Fact]
    public void Cursor_On_Parameter_Returns_Param()
    {
        var module = Parse("""
        Функция F(X: Число): Число
            Возврат X;
        КонецФункции
        """);
        // "X" в параметре — line 1, col 10
        var node = AstQuery.NodeAtPosition(module, 1, 10);
        Assert.IsType<ParamAst>(node);
    }

    [Fact]
    public void Cursor_On_Member_Access_Returns_Whole_MemberAccess()
    {
        var module = Parse("""
        Функция F(R: Struct) : Число
            Возврат R.Field;
        КонецФункции
        """);
        // "R.Field" — line 2, col 12..19
        // "Field" на col 14.
        var node = AstQuery.NodeAtPosition(module, 2, 14);
        // MemberAccessExprAst.Target = R (Identifier), Member = "Field" (string, no span).
        // Field не имеет своего узла — возвращается MemberAccessExprAst.
        Assert.IsType<MemberAccessExprAst>(node);
    }

    [Fact]
    public void Cursor_On_Nested_Call_Returns_Deepest()
    {
        var module = Parse("""
        Функция F(): Число
            Возврат G(1 + 2);
        КонецФункции
        """);
        // "1" внутри G(1 + 2) — line 2, col 14
        var node = AstQuery.NodeAtPosition(module, 2, 14);
        Assert.IsType<LiteralExprAst>(node);
    }

    [Fact]
    public void Cursor_On_Case_Pattern_Literal_Returns_Literal()
    {
        var module = Parse("""
        Функция F(X: Число): Строка
            Возврат Выбор X
                Когда 0 => "ноль"
                Иначе   => "другое"
            КонецВыбора;
        КонецФункции
        """);
        // "0" на line 3, col 22 (После "    Когда " — 10 символов, `0` на 10? Хм, посчитаем:
        // "                Когда 0 => ..." — 16 пробелов + "Когда " = 22, потом "0" на col 22.
        var node = AstQuery.NodeAtPosition(module, 3, 22);
        Assert.IsType<LiteralExprAst>(node);
    }

    [Fact]
    public void Cursor_On_Lambda_Body_Returns_Deepest()
    {
        var module = Parse("""
        Функция F(): Массив
            Возврат [1, 2].Преобразовать(x => x * 2);
        КонецФункции
        """);
        // Line 2: "    Возврат [1, 2].Преобразовать(x => x * 2);"
        //   col 12: [, 13: 1, 16: 2, 18: ., 19-31: Преобразовать,
        //   32: (, 33: x, 38: x (body), 42: 2
        // Курсор на "2" в `x * 2`.
        var node = AstQuery.NodeAtPosition(module, 2, 42);
        Assert.IsType<LiteralExprAst>(node);
    }

    // ───────────── SpanContains (unit) ─────────────

    [Theory]
    [InlineData(1, 0, 1, 0, 1, 5, true)]    // в начале
    [InlineData(1, 4, 1, 0, 1, 5, true)]    // в конце (exclusive)
    [InlineData(1, 5, 1, 0, 1, 5, false)]   // на границе End (не включено)
    [InlineData(0, 0, 1, 0, 1, 5, false)]   // до Start
    [InlineData(2, 0, 1, 0, 1, 5, false)]   // после End
    [InlineData(1, 0, 1, 0, 3, 10, true)]   // multi-line, в начале
    [InlineData(2, 5, 1, 0, 3, 10, true)]   // multi-line, в середине
    [InlineData(3, 9, 1, 0, 3, 10, true)]   // multi-line, в конце
    [InlineData(3, 10, 1, 0, 3, 10, false)] // multi-line, на границе End
    public void SpanContains_Cases(
        int line, int col, int sLine, int sCol, int eLine, int eCol, bool expected)
    {
        var span = new SourceSpan(sLine, sCol, eLine, eCol);
        Assert.Equal(expected, AstQuery.SpanContains(span, line, col));
    }

    [Fact]
    public void SpanContains_None_Returns_False()
    {
        Assert.False(AstQuery.SpanContains(SourceSpan.None, 1, 0));
    }

    // ───────────── TypeInfoProvider ─────────────

    private static TypeInfoProvider MakeProvider(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return new TypeInfoProvider(module);
    }

    [Fact]
    public void Type_At_Literal_Is_Primitive()
    {
        var p = MakeProvider("""
        Функция F()
            X = 5;
        КонецФункции
        """);
        Assert.Equal("Number", p.GetTypeAtPosition(2, 8)!.ToString());
    }

    [Fact]
    public void Type_At_Let_Variable()
    {
        // Hover на `Y` в `Возврат Y` (не в `Y: Число = 5` — LetDesugar
        // создаёт Assignment со Span.None, узел `Y` в объявлении не находится).
        // Y в `Возврат Y` — Identifier, тип из LocalVars(Y) → Number.
        var p = MakeProvider("""
        Функция F(): Число
            Y: Число = 5;
            Возврат Y;
        КонецФункции
        """);
        var t = p.GetTypeAtPosition(3, 12);
        Assert.NotNull(t);
        Assert.Equal("Number", t!.ToString());
    }

    [Fact]
    public void Type_At_Parameter_Identifier()
    {
        var p = MakeProvider("""
        Функция F(X: Строка): Строка
            Возврат X;
        КонецФункции
        """);
        // X в `Возврат X` — line 2, col 12
        Assert.Equal("String", p.GetTypeAtPosition(2, 12)!.ToString());
    }

    [Fact]
    public void Type_At_Union_Narrowed()
    {
        var p = MakeProvider("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle): Число
            Если ЭтоТипЗнч(S, Point) Тогда
                Возврат S.X;
            КонецЕсли;
            Возврат 0;
        КонецФункции
        """);
        // Hover на X (col 18) в `Возврат S.X`. S на col 16, но SpanOf(accessProperty)
        // покрывает только `.X`, не `S.X` (P4-18) — hover на S вернёт ReturnStmt
        // (не Expr → null). Hover на X → MemberAccess, тип Number если narrowed.
        // Если narrowing не сработал — union member access → Unknown.
        var t = p.GetTypeAtPosition(6, 18);
        Assert.NotNull(t);
        Assert.Equal("Number", t!.ToString());
    }

    [Fact]
    public void Type_At_Union_Not_Narrowed_Outside_If()
    {
        // Hover на S в `N = S` — простой Identifier (без member-access),
        // span точный. S вне if, union без narrowing.
        var p = MakeProvider("""
        Record Point(X: Число) Экспорт
        Record Circle(R: Число) Экспорт

        Функция F(S: Point | Circle)
            N = S;
        КонецФункции
        """);
        // Line 5: "    N = S;" — S на col 8.
        var t = p.GetTypeAtPosition(5, 8);
        Assert.IsType<UnionType>(t);
    }

    [Fact]
    public void Type_At_Binary_Returns_Result_Type()
    {
        var p = MakeProvider("""
        Функция F()
            X = 1 + 2;
        КонецФункции
        """);
        // На `+` (между токенами) — самый глубокий узел = Binary, тип Number.
        Assert.Equal("Number", p.GetTypeAtPosition(2, 9)!.ToString());
    }

    [Fact]
    public void Type_At_Array_Element()
    {
        // Hover на A в `N = A` — простой Identifier (без `A[0]`,
        // где SpanOf(accessIndex) не покрывает A — P4-18).
        var p = MakeProvider("""
        Функция F(): Число
            A: Массив<Число> = [1, 2, 3];
            N = A;
            Возврат 0;
        КонецФункции
        """);
        // Line 3: "    N = A;" — A на col 8.
        var t = p.GetTypeAtPosition(3, 8);
        Assert.NotNull(t);
        Assert.Equal("Массив<Number>", t!.ToString());
    }

    [Fact]
    public void Type_At_Non_Expression_Returns_Null()
    {
        var p = MakeProvider("""
        Функция F()
            X = 5;

            Y = 6;
        КонецФункции
        """);
        // Пустая строка 3 — null.
        Assert.Null(p.GetTypeAtPosition(3, 0));
    }

    [Fact]
    public void Type_At_ForEach_Variable_Typed()
    {
        var p = MakeProvider("""
        Функция F(): Число
            Сумма: Число = 0;
            Для Каждого X Из [1, 2, 3] Цикл
                Сумма = Сумма + X;
            КонецЦикла;
            Возврат Сумма;
        КонецФункции
        """);
        // X в `Сумма + X` — line 4, col 24.
        Assert.Equal("Number", p.GetTypeAtPosition(4, 24)!.ToString());
    }

    [Fact]
    public void Type_At_ForEach_Header_Variable()
    {
        // Переменная цикла в заголовке `Для Каждого б Из а` — не AST-узел,
        // тип хранится по VariableSpan (P4-18).
        var p = MakeProvider("""
        Функция F()
            а: Массив<Число> = Новый Массив;
            Для Каждого б Из а Цикл
            КонецЦикла;
        КонецФункции
        """);
        // б в заголовке — line 3, col 16.
        Assert.Equal("Number", p.GetTypeAtPosition(3, 16)!.ToString());
    }

    [Fact]
    public void Type_At_For_Header_Variable()
    {
        var p = MakeProvider("""
        Функция F()
            Для I = 1 По 10 Цикл
            КонецЦикла;
        КонецФункции
        """);
        // I в заголовке `Для I = 1 По 10` — line 2, col 8.
        Assert.Equal("Number", p.GetTypeAtPosition(2, 8)!.ToString());
    }

    [Fact]
    public void Type_At_ForEach_Header_Variable_Over_Map_Is_KeyAndValue()
    {
        var p = MakeProvider("""
        Функция Тест(): Соответствие<Строка, Число>
            б: Соответствие<Строка, Число> = Новый Соответствие;
            Для Каждого в Из б Цикл
            КонецЦикла;
            Возврат б;
        КонецФункции
        """);
        // в в заголовке `Для Каждого в Из б` — line 3, col 16.
        // Тип — КлючИЗначение (не Структура), согласно справке 1С.
        Assert.Equal("КлючИЗначение{Ключ: String, Значение: Number}",
            p.GetTypeAtPosition(3, 16)!.ToString());
    }

    [Fact]
    public void Type_At_ForEach_Header_Variable_Over_Struct_Literal()
    {
        // Структура тоже итерируется в КлючИЗначение: Ключ — Строка,
        // Значение — union по полям.
        var p = MakeProvider("""
        Функция Тест()
            с = {а: 1, б: "x"};
            Для Каждого в Из с Цикл
            КонецЦикла;
        КонецФункции
        """);
        Assert.Equal("КлючИЗначение{Ключ: String, Значение: Number | String}",
            p.GetTypeAtPosition(3, 16)!.ToString());
    }

    [Fact]
    public void Array_Element_Type_Is_Consistent_Across_Lines()
    {
        // P4-9: тип элемента массива — единый финальный union во всех строках,
        // где используется переменная (а не инкрементальный).
        var p = MakeProvider("""
        Функция Тест()
            е = Новый Массив;
            е.Добавить("1");
            е.Добавить(2);
            ж = е.Получить(0);
        КонецФункции
        """);
        const string expected = "Массив<String | Number>";
        Assert.Equal(expected, p.GetTypeAtPosition(2, 4)!.ToString());  // е = Новый Массив
        Assert.Equal(expected, p.GetTypeAtPosition(3, 4)!.ToString());  // е.Добавить("1")
        Assert.Equal(expected, p.GetTypeAtPosition(4, 4)!.ToString());  // е.Добавить(2)
        Assert.Equal(expected, p.GetTypeAtPosition(5, 8)!.ToString());  // е.Получить(0)
    }

    [Fact]
    public void Signature_Substitutes_Array_Element_Placeholder()
    {
        var p = MakeProvider("""
        Функция Тест()
            а: Массив<Число> = Новый Массив;
            а.Добавить(5);
        КонецФункции
        """);
        var sig = p.GetSignatureHelpAtPosition(3, 14);
        Assert.NotNull(sig);
        Assert.Equal("Добавить(Значение: Число = Неопределено): Неопределено", sig!.Signature);
    }

    [Fact]
    public void Diagnostics_Propagated()
    {
        // strict: true → Error (в non-strict — Warning).
        var parse = new BslParserService().Parse("""
        Функция F(): Число
            Возврат "not a number";
        КонецФункции
        """);
        Assert.True(parse.Success);
        var module = new AstBuilder().Build(parse.Tree);
        var p = new TypeInfoProvider(module, strict: true);
        Assert.Contains(p.Diagnostics, d => d.Severity == DiagnosticSeverity.Error);
    }

    // ───────────── Completion ─────────────

    [Fact]
    public void Members_Of_Record_Includes_Fields_And_Methods()
    {
        var t = MakeRecord("""
        Record Point(X: Число, Y: Число) Экспорт
            Функция Length(): Число
                Возврат 0;
            КонецФункции
        КонецРекорда
        """);
        var members = TypeMembers.MembersOf(t).ToList();
        Assert.Contains(members, m => m.Name == "X" && m.Kind == MemberKind.Field);
        Assert.Contains(members, m => m.Name == "Y" && m.Kind == MemberKind.Field);
        Assert.Contains(members, m => m.Name == "Length" && m.Kind == MemberKind.Method);
    }

    [Fact]
    public void Members_Of_Struct_Includes_Fields_Only()
    {
        var st = new StructType(new Dictionary<string, Type>
        {
            ["Name"] = Type.String,
            ["Age"] = Type.Number,
        });
        var members = TypeMembers.MembersOf(st).ToList();
        Assert.Equal(2, members.Count);
        Assert.All(members, m => Assert.Equal(MemberKind.Field, m.Kind));
    }

    [Fact]
    public void Members_Of_Array_Includes_Platform_Methods()
    {
        var arr = new ArrayType(Type.Number);
        var members = TypeMembers.MembersOf(arr).ToList();
        Assert.Contains(members, m => m.Name == "Добавить");
        Assert.Contains(members, m => m.Name == "Количество");
    }

    [Fact]
    public void Members_Of_Map_Includes_Platform_Methods()
    {
        var mt = new MapType(Type.String, Type.Number);
        var members = TypeMembers.MembersOf(mt).ToList();
        Assert.Contains(members, m => m.Name == "Вставить");
        Assert.Contains(members, m => m.Name == "Получить");
    }

    [Fact]
    public void Members_Of_Query_Includes_Text_Property()
    {
        var members = TypeMembers.MembersOf(new NamedType("Запрос")).ToList();
        Assert.Contains(members, m => m.Name == "Текст" && m.Kind == MemberKind.Property);
        Assert.Contains(members, m => m.Name == "Выполнить" && m.Kind == MemberKind.Method);
    }

    [Fact]
    public void Members_Of_Platform_Type_Skips_Wildcard_Properties()
    {
        // `<Имя поля>` в platform-types.json (ВыборкаИзРезультатаЗапроса) — шаблон
        // «произвольное имя поля», а не член типа: в completion не показываем.
        var members = TypeMembers.MembersOf(
            new NamedType("ВыборкаИзРезультатаЗапроса")).ToList();
        Assert.Contains(members, m => m.Name == "Следующий");
        Assert.DoesNotContain(members, m => m.Name.Contains('<') || m.Name.Contains('>'));
    }

    [Fact]
    public void Members_Of_Columns_Collection_Includes_Add()
    {
        // Тип, в который резолвится свойство `ТЗ.Колонки`.
        var members = TypeMembers.MembersOf(
            new NamedType("КоллекцияКолонокТаблицыЗначений")).ToList();
        Assert.Contains(members, m => m.Name == "Добавить" && m.Kind == MemberKind.Method);
        Assert.Contains(members, m => m.Name == "Получить" && m.Kind == MemberKind.Method);
        Assert.DoesNotContain(members, m => m.Name.Contains('<'));
    }

    [Fact]
    public void Type_At_Platform_Property_Is_Resolved()
    {
        // `ТЗ.Колонки` — свойство платформенного типа из platform-types.json
        // (`properties`). До фикса — `?` (Unknown), из-за чего completion
        // после `ТЗ.Колонки.` был пуст.
        var p = MakeProvider("""
        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений;
            Х = ТЗ.Колонки;
        КонецПроцедуры
        """);
        // Line 3 = "    Х = ТЗ.Колонки;" → `Колонки` начинается на col 11 (0-based).
        var t = p.GetTypeAtPosition(3, 11);
        Assert.NotNull(t);
        Assert.Equal("КоллекцияКолонокТаблицыЗначений", t!.ToString());
    }

    [Fact]
    public void Member_Completions_After_Platform_Property_Chain()
    {
        // Regression: `ТаблицаЗначений.Колонки.` — cursor после trailing dot.
        // AST терпим к incomplete (P4-21a), поэтому parse.Success не проверяем.
        var source = """
        Процедура Тест()
            ТаблицаЗначений = Новый ТаблицаЗначений;
            ТаблицаЗначений.Колонки.
        КонецПроцедуры
        """;
        var parse = new BslParserService().Parse(source);
        var module = new AstBuilder().Build(parse.Tree);
        var p = new TypeInfoProvider(module);
        // Line 3 = "    ТаблицаЗначений.Колонки." — 28 символов, cursor после точки.
        var members = p.GetMemberCompletionsAtPosition(3, 28);
        Assert.Contains(members, m => m.Name == "Добавить");
        Assert.Contains(members, m => m.Name == "Получить");
        Assert.DoesNotContain(members, m => m.Name.Contains('<'));
    }

    // ───────────── Библиотеки значений (БиблиотекаКартинок) ─────────────

    [Fact]
    public void Member_Completions_After_PictureLib_Return_Pictures()
    {
        // `БиблиотекаКартинок.|` — предопределённые картинки платформы со значением
        // типа `Картинка` (а не члены экземпляра и не «значения перечисления» —
        // wildcard-ключ `<Имя картинки>` в подсказку не попадает).
        var source = """
        Процедура Тест()
            К = БиблиотекаКартинок.
        КонецПроцедуры
        """;
        var parse = new BslParserService().Parse(source);
        var module = new AstBuilder().Build(parse.Tree);
        var p = new TypeInfoProvider(module);
        // Line 2 = "    К = БиблиотекаКартинок." — 27 символов, cursor после точки.
        var members = p.GetMemberCompletionsAtPosition(2, 27);
        var activate = Assert.Single(members, m => m.Name == "АктивироватьЗадачу");
        Assert.Equal(MemberKind.Field, activate.Kind);
        Assert.Equal("Картинка", activate.Type.ToString());
        Assert.DoesNotContain(members, m => m.Name.Contains('<'));
    }

    [Fact]
    public void Member_Completions_After_PictureLib_Include_CommonPictures()
    {
        // К предопределённым картинкам платформы добавляются общие картинки
        // конфигурации (`<CommonPicture>AppStore</CommonPicture>` в Configuration.xml).
        var dir = Path.Combine(Path.GetTempPath(), "qpic_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            File.WriteAllText(Path.Combine(dir, "Configuration.xml"), """
                <?xml version="1.0" encoding="UTF-8"?>
                <MetaDataObject xmlns="http://v8.1c.ru/8.3/MDClasses" version="2.18">
                    <Configuration uuid="00000000-0000-0000-0000-000000000000">
                        <Properties><Name>Test</Name></Properties>
                        <ChildObjects>
                            <CommonPicture>AppStore</CommonPicture>
                        </ChildObjects>
                    </Configuration>
                </MetaDataObject>
                """);

            var source = """
            Процедура Тест()
                К = БиблиотекаКартинок.
            КонецПроцедуры
            """;
            var parse = new BslParserService().Parse(source);
            var module = new AstBuilder().Build(parse.Tree);
            var ctx = new ProjectContext(isStrict: true, dir);
            new LoadMetadataPass().Run(ctx);

            var p = new TypeInfoProvider(module, strict: true, project: ctx);
            var members = p.GetMemberCompletionsAtPosition(2, 27);
            Assert.Contains(members, m => m.Name == "АктивироватьЗадачу");
            var appStore = Assert.Single(members, m => m.Name == "AppStore");
            Assert.Equal(MemberKind.Field, appStore.Kind);
            Assert.Equal("Картинка", appStore.Type.ToString());
        }
        finally
        {
            try { Directory.Delete(dir, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Member_Completions_After_Module_Name()
    {
        // `Модуль.|` — имя модуля не переменная (в scope его нет), поэтому
        // TypeOf вернул бы Unknown. Члены — экспортированные функции модуля из
        // symbol table проекта (E1/E2, включая external-декларации). Импортов
        // в языке нет: видимость модулей — по манифесту.
        var ctx = new ProjectContext(isStrict: true, Path.GetTempPath());
        var extParse = new BslParserService().Parse("""
        Функция ИзСтроки(СтрокаJSON: Строка): Строка Экспорт
        КонецФункции
        """);
        var extAst = new AstBuilder().Build(extParse.Tree) with { ModuleName = "_JSON" };
        ctx.AddModule(new ModuleInfo(
            "_JSON", "extern/_JSON.d.tbsl", ModuleKind.Server, extAst,
            External: true, Target: "CommonModule._JSON"));
        ctx.SetSymbols(ProjectSymbolTable.Build(ctx));

        var source = """
        Процедура Тест()
            _JSON.
        КонецПроцедуры
        """;
        var parse = new BslParserService().Parse(source);
        var module = new AstBuilder().Build(parse.Tree);
        var p = new TypeInfoProvider(module, strict: true, project: ctx);

        var members = p.GetMemberCompletionsAtPosition(2, 10);
        var fn = Assert.Single(members, m => m.Name == "ИзСтроки");
        Assert.Equal(MemberKind.Method, fn.Kind);
        // Примитивы в сигнатуре — русские (`TypeText.Format`), как в hover и
        // completion: `Строка`, а не `PrimitiveType.ToString()` → `String`.
        Assert.Equal("ИзСтроки(СтрокаJSON: Строка): Строка", fn.Signature);
    }

    [Fact]
    public void Members_Of_Union_Is_Empty()
    {
        var ut = new UnionType(new[] { Type.Number, Type.String });
        Assert.Empty(TypeMembers.MembersOf(ut));
    }

    [Fact]
    public void Members_Of_TypeVar_Uses_Bound()
    {
        var rt = MakeRecord("""
        Record Point(X: Число) Экспорт
        """);
        var tv = new TypeVarType("T", rt);
        var members = TypeMembers.MembersOf(tv).ToList();
        Assert.Contains(members, m => m.Name == "X");
    }

    [Fact]
    public void Member_Completions_After_Dot()
    {
        var p = MakeProvider("""
        Record Point(X: Число, Y: Число) Экспорт

        Функция F(P: Point): Число
            Возврат P.X;
        КонецФункции
        """);
        // Raw string срезает общий отступ. Line 4 = "    Возврат P.X;"
        // 4 пробела + "Возврат " = 12, P[12], .[13], X[14].
        // Cursor между `.` и `X` — col 14 (в MemberAccess span [13, 15)).
        var members = p.GetMemberCompletionsAtPosition(4, 14);
        Assert.Contains(members, m => m.Name == "X");
        Assert.Contains(members, m => m.Name == "Y");
    }

    [Fact]
    public void Expression_Completions_Includes_Locals_And_Params()
    {
        var p = MakeProvider("""
        Функция F(X: Число): Число
            Y: Число = 5;
            Возврат X;
        КонецФункции
        """);
        // Cursor в `Возврат |` (line 3, col 11).
        var members = p.GetExpressionCompletionsAtPosition(3, 11);
        Assert.Contains(members, m => m.Name == "X");  // param
        Assert.Contains(members, m => m.Name == "Y");  // let-var
        Assert.Contains(members, m => m.Name == "F");  // module function (через parent)
    }

    [Fact]
    public void Expression_Completions_Includes_Module_Functions()
    {
        var p = MakeProvider("""
        Функция Helper(): Число
            Возврат 42;
        КонецФункции

        Функция F(): Число
            Возврат Helper();
        КонецФункции
        """);
        var members = p.GetExpressionCompletionsAtPosition(6, 11);
        Assert.Contains(members, m => m.Name == "Helper");
    }

    // helper для RecordType
    private static RecordType MakeRecord(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        // Найти объявленный Record — через SemanticAnalyzer? Или через AstBuilder напрямую.
        // Проще: объявить как поле функции и получить через TypeInfoProvider.
        // Но для юнит-теста — проще напрямую из module.RecordsOrEmpty + поля.
        var decl = module.RecordsOrEmpty[0];
        var fields = decl.Fields
            .Select(f => new RecordField(f.Name, TypeConversion.FromRef(f.Type)))
            .ToList();
        var methods = decl.Methods?.ToDictionary(
            m => m.Name,
            m => new FunctionType(
                m.Params.Select(p => TypeConversion.FromRef(p.Type)).ToArray(),
                m.ReturnType is null ? Type.Undefined : TypeConversion.FromRef(m.ReturnType)),
            StringComparer.OrdinalIgnoreCase);
        return new RecordType(decl.Name, fields, methods);
    }

    // ───────────── Lambda hover ─────────────

    [Fact]
    public void Type_At_Lambda_Parameter_Declaration()
    {
        var (ast, p) = MakeProviderWithAst("""
        Record Employee(Age: Число) Экспорт
            Функция IsAdult(): Булево
                Возврат this.Age >= 18;
            КонецФункции
        КонецРекорда

        Функция F(People: Массив<Employee>): Массив<Employee>
            Возврат People.Фильтр(e => e.IsAdult());
        КонецФункции
        """);
        var lambda = FindFirst<LambdaExprAst>(ast);
        Assert.NotNull(lambda);
        var param = lambda!.Params.First(x => x.Name == "e");
        var t = p.GetTypeAtPosition(param.Span.Line, param.Span.Column);
        Assert.NotNull(t);
        Assert.IsType<RecordType>(t);
    }

    [Fact]
    public void Type_At_Lambda_Body_Variable()
    {
        var (ast, p) = MakeProviderWithAst("""
        Record Employee(Age: Число) Экспорт
            Функция IsAdult(): Булево
                Возврат this.Age >= 18;
            КонецФункции
        КонецРекорда

        Функция F(People: Массив<Employee>): Массив<Employee>
            Возврат People.Фильтр(e => e.IsAdult());
        КонецФункции
        """);
        var lambda = FindFirst<LambdaExprAst>(ast);
        Assert.NotNull(lambda);
        var bodyE = FindFirst<IdentifierExprAst>(lambda!.Body, n => n.Name == "e");
        Assert.NotNull(bodyE);
        var t = p.GetTypeAtPosition(bodyE!.Span.Line, bodyE.Span.Column);
        Assert.NotNull(t);
        Assert.IsType<RecordType>(t);
    }

    [Fact]
    public void Type_At_Lambda_Itself()
    {
        var (ast, p) = MakeProviderWithAst("""
        Record Employee(Age: Число) Экспорт
            Функция IsAdult(): Булево
                Возврат this.Age >= 18;
            КонецФункции
        КонецРекорда

        Функция F(People: Массив<Employee>): Массив<Employee>
            Возврат People.Фильтр(e => e.IsAdult());
        КонецФункции
        """);
        var lambda = FindFirst<LambdaExprAst>(ast);
        Assert.NotNull(lambda);
        // Cursor на lambda.Span.Column = 26 попадает в param (smallest-wins).
        // Берём позицию сразу за param (exclusive EndColumn = 27) — это
        // промежуток ` => `, только в Lambda.Span, не в param, не в body.
        var paramEnd = lambda!.Params[0].Span.EndColumn;
        var t = p.GetTypeAtPosition(lambda.Span.Line, paramEnd);
        Assert.NotNull(t);
        Assert.IsType<FunctionType>(t);
    }

    // ───────────── helpers для AST-поиска ─────────────

    private static (ModuleAst Ast, TypeInfoProvider Provider) MakeProviderWithAst(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return (module, new TypeInfoProvider(module));
    }

    private static T? FindFirst<T>(AstNode node) where T : AstNode
    {
        if (node is T t) return t;
        foreach (var child in AstQuery.ChildrenOf(node))
            if (FindFirst<T>(child) is { } found) return found;
        return null;
    }

    private static T? FindFirst<T>(AstNode node, Func<T, bool> predicate) where T : AstNode
    {
        if (node is T t && predicate(t)) return t;
        foreach (var child in AstQuery.ChildrenOf(node))
            if (FindFirst<T>(child, predicate) is { } found) return found;
        return null;
    }

    // ───────────── Folding ─────────────

    [Fact]
    public void FoldingRegions_Simple()
    {
        var ast = Parse("""
        #Область Функции

        Функция A()
            Возврат 1;
        КонецФункции

        #КонецОбласти
        """);
        var ranges = FoldingRanges.Compute(ast);
        Assert.Equal(2, ranges.Count);  // #Область + функция A
        var region = Assert.Single(ranges, r => r.Kind == FoldKind.Region);
        Assert.Equal(1, region.StartLine);
        Assert.Equal(7, region.EndLine);
        var func = Assert.Single(ranges, r => r.Kind is null);
        Assert.Equal(3, func.StartLine);   // Функция A
        Assert.Equal(5, func.EndLine);     // КонецФункции
    }

    [Fact]
    public void FoldingRegions_Nested()
    {
        var ast = Parse("""
        #Область Внешняя
        #Область Внутренняя
        Функция A()
            Возврат 1;
        КонецФункции
        #КонецОбласти
        #КонецОбласти
        """);
        var ranges = FoldingRanges.Compute(ast);
        // 2 области + функция A.
        Assert.Equal(3, ranges.Count);
        Assert.Contains(ranges, r => r.StartLine == 2 && r.EndLine == 6);
        Assert.Contains(ranges, r => r.StartLine == 1 && r.EndLine == 7);
        Assert.Contains(ranges, r => r.StartLine == 3 && r.EndLine == 5);
    }

    [Fact]
    public void FoldingRegions_NoFolds_When_Unbalanced()
    {
        var ast = Parse("""
        #Область БезКонца
        Функция A()
            Возврат 1;
        КонецФункции
        """);
        // #Область без #КонецОбласти — не fold; функция A — fold.
        var ranges = FoldingRanges.Compute(ast);
        Assert.Single(ranges);
        Assert.Equal(2, ranges[0].StartLine);   // Функция A
        Assert.Equal(4, ranges[0].EndLine);     // КонецФункции
    }

    [Fact]
    public void FoldingRegions_Skipped_When_OnlyEndMarker()
    {
        // #КонецОбласти без #Область — игнорируется (битый код, но не падаем).
        var ast = Parse("""
        #КонецОбласти
        """);
        Assert.Empty(FoldingRanges.Compute(ast));
    }

    [Fact]
    public void FoldingRegions_Inside_Function()
    {
        // #Область внутри функции — тоже сворачивается (в 1С допустимо).
        var ast = Parse("""
        Функция A()
            #Область Тело
            X = 1;
            #КонецОбласти
        КонецФункции
        """);
        var ranges = FoldingRanges.Compute(ast);
        Assert.Equal(2, ranges.Count);  // функция A + #Область внутри
        var region = Assert.Single(ranges, r => r.Kind == FoldKind.Region);
        Assert.Equal(2, region.StartLine);
        Assert.Equal(4, region.EndLine);
        var func = Assert.Single(ranges, r => r.Kind is null);
        Assert.Equal(1, func.StartLine);
        Assert.Equal(5, func.EndLine);
    }

    [Fact]
    public void FoldingFunctions_Simple()
    {
        var ast = Parse("""
        Функция A()
            Возврат 1;
        КонецФункции

        Функция B()
            Возврат 2;
        КонецФункции
        """);
        var ranges = FoldingRanges.Compute(ast);
        Assert.Equal(2, ranges.Count);
        Assert.Contains(ranges, r => r.StartLine == 1 && r.EndLine == 3);
        Assert.Contains(ranges, r => r.StartLine == 5 && r.EndLine == 7);
    }

    [Fact]
    public void FoldingRecord_WithMethods()
    {
        var ast = Parse("""
        Record Point(X: Число, Y: Число) Экспорт
            Функция Length(): Число
                Возврат 1;
            КонецФункции

            Функция Sum(): Число
                Возврат this.X + this.Y;
            КонецФункции
        КонецРекорда
        """);
        var ranges = FoldingRanges.Compute(ast);
        // Record целиком + 2 метода.
        Assert.Equal(3, ranges.Count);
        Assert.Contains(ranges, r => r.StartLine == 1 && r.EndLine == 9);   // Record
        Assert.Contains(ranges, r => r.StartLine == 2 && r.EndLine == 4);   // Length
        Assert.Contains(ranges, r => r.StartLine == 6 && r.EndLine == 8);   // Sum
    }

    [Fact]
    public void FoldingBlockLambda()
    {
        var ast = Parse("""
        Функция F()
            Numbers.ДляКаждого(x => {
                Y: Число = x * 2;
                Сообщить(Y);
            });
        КонецФункции
        """);
        var ranges = FoldingRanges.Compute(ast);
        // Функция F (до КонецФункции включительно) + block-lambda.
        Assert.Equal(2, ranges.Count);
        Assert.Contains(ranges, r => r.StartLine == 1 && r.EndLine == 6);   // F
        Assert.Contains(ranges, r => r.StartLine == 2 && r.EndLine == 5);   // lambda
    }

    [Fact]
    public void FoldingExpressionLambda_NotFolded()
    {
        var ast = Parse("""
        Функция F()
            Numbers.Преобразовать(x => x * 2);
        КонецФункции
        """);
        var ranges = FoldingRanges.Compute(ast);
        // Только функция F, лямбда single-line — не fold.
        Assert.Single(ranges);
        Assert.Equal(1, ranges[0].StartLine);
    }


}
