using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Query;
using Xunit;

/// <summary>Тесты semantic tokens (P5-5): контекстно-зависимая подсветка.</summary>
public class SemanticTokensTests
{
    private static IReadOnlyList<SemanticTokenSpan> Tokens(string source)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return new TypeInfoProvider(module).GetSemanticTokens();
    }

    private static SemanticTokenSpan? At(IReadOnlyList<SemanticTokenSpan> tokens, int line0, int char0)
        => tokens.FirstOrDefault(t => t.Line == line0 && t.StartChar == char0);

    [Fact]
    public void Type_In_Annotation_Is_Type_Token()
    {
        var tokens = Tokens("""
        Функция А(П: Число)
            Возврат П;
        КонецФункции
        """);

        // line 0 (первая строка): "Функция А(П: Число)"
        //   Число — col 13 (0-based) → type
        var t = At(tokens, 0, 13);
        Assert.NotNull(t);
        Assert.Equal(SemanticTokens.Type, t!.TokenType);
        Assert.Equal("Число".Length, t.Length);
    }

    [Fact]
    public void Function_And_Param_Names_Are_Classified()
    {
        var tokens = Tokens("""
        Функция А(П: Число)
            Возврат П;
        КонецФункции
        """);

        // "Функция А(...)" — А на col 8 → function
        var fn = At(tokens, 0, 8);
        Assert.NotNull(fn);
        Assert.Equal(SemanticTokens.Function, fn!.TokenType);

        // П на col 10 → parameter
        var prm = At(tokens, 0, 10);
        Assert.NotNull(prm);
        Assert.Equal(SemanticTokens.Parameter, prm!.TokenType);
    }

    [Fact]
    public void New_Type_And_Variable_Are_Distinguished()
    {
        var tokens = Tokens("""
        Функция А()
            Запрос = Новый Запрос;
        КонецФункции
        """);

        // line 1: "    Запрос = Новый Запрос;"
        //   Запрос (переменная) на col 4 → variable
        var variable = At(tokens, 1, 4);
        Assert.NotNull(variable);
        Assert.Equal(SemanticTokens.Variable, variable!.TokenType);

        //   Запрос (тип после `Новый`) на col 19 → type
        var type = At(tokens, 1, 19);
        Assert.NotNull(type);
        Assert.Equal(SemanticTokens.Type, type!.TokenType);
    }

    [Fact]
    public void Member_Access_Is_Property_Token()
    {
        var tokens = Tokens("""
        Функция А(З: Запрос)
            З.Текст = "x";
        КонецФункции
        """);

        // line 1: "    З.Текст = "x";"
        //   З на col 4 → parameter
        var target = At(tokens, 1, 4);
        Assert.NotNull(target);
        Assert.Equal(SemanticTokens.Parameter, target!.TokenType);

        //   Текст на col 6 → property
        var member = At(tokens, 1, 6);
        Assert.NotNull(member);
        Assert.Equal(SemanticTokens.Property, member!.TokenType);
    }

    [Fact]
    public void Method_Call_Member_Is_Property_At_Exact_Name()
    {
        var tokens = Tokens("""
        Функция А()
            Запрос = Новый Запрос;
            РезультатЗапроса = Запрос.Выполнить();
        КонецФункции
        """);

        // line 2: "    РезультатЗапроса = Запрос.Выполнить();"
        //   Выполнить начинается на col 30 → property, длина 9 (без «();»).
        var member = At(tokens, 2, 30);
        Assert.NotNull(member);
        Assert.Equal(SemanticTokens.Property, member!.TokenType);
        Assert.Equal("Выполнить".Length, member.Length);

        // Токен не должен начинаться в середине имени («полнить()» — старый баг).
        Assert.DoesNotContain(tokens, t => t.Line == 2 && t.StartChar == 32);
    }

    [Fact]
    public void Record_Name_Is_Struct_Token()
    {
        var tokens = Tokens("""
        Record Point(X: Число, Y: Число);

        Функция А()
            П = Новый Point(1, 2);
        КонецФункции
        """);

        // line 0: "Record Point(X: Число, Y: Число);"
        //   Point на col 7 → struct
        var record = At(tokens, 0, 7);
        Assert.NotNull(record);
        Assert.Equal(SemanticTokens.Struct, record!.TokenType);

        // line 3: "    П = Новый Point(1, 2);"
        //   Point на col 14 → type (NewExprAst)
        var type = At(tokens, 3, 14);
        Assert.NotNull(type);
        Assert.Equal(SemanticTokens.Type, type!.TokenType);
    }

    [Fact]
    public void Type_Arg_In_Generic_New_Is_Type_Token()
    {
        // P3-16: `Новый ТаблицаЗначений<Данные>()` — и имя контейнера, и
        // аргумент типа подсвечиваются как type.
        var tokens = Tokens("""
        Рекорд Данные(X: Число) КонецРекорда

        Процедура Тест()
            ТЗ = Новый ТаблицаЗначений<Данные>();
        КонецПроцедуры
        """);

        // line 3: "    ТЗ = Новый ТаблицаЗначений<Данные>();"
        //   ТаблицаЗначений на col 15, Данные на col 31 → type
        var table = At(tokens, 3, 15);
        Assert.NotNull(table);
        Assert.Equal(SemanticTokens.Type, table!.TokenType);

        var arg = At(tokens, 3, 31);
        Assert.NotNull(arg);
        Assert.Equal(SemanticTokens.Type, arg!.TokenType);
        Assert.Equal("Данные".Length, arg.Length);
    }

    [Fact]
    public void Alias_Name_And_Union_Alternatives_Are_Classified()
    {
        // P-2 (zod): `Псевдоним Тело = A | B;` — имя типа как у Record'а
        // (struct), а Record'ы в правой части — type. Раньше AliasDeclAst
        // в обходе не было, и вся строка оставалась обычными идентификаторами
        // (ChildrenOf аннотации типов не обходит).
        var tokens = Tokens("""
        Рекорд A(X: Число) КонецРекорда
        Рекорд B(X: Число) КонецРекорда

        Псевдоним Тело = A | B;
        """);

        // line 3: "Псевдоним Тело = A | B;"
        //   Тело — col 10, A — col 17, B — col 21
        var alias = At(tokens, 3, 10);
        Assert.NotNull(alias);
        Assert.Equal(SemanticTokens.Struct, alias!.TokenType);
        Assert.Equal("Тело".Length, alias.Length);

        var a = At(tokens, 3, 17);
        Assert.NotNull(a);
        Assert.Equal(SemanticTokens.Type, a!.TokenType);
        Assert.Equal("A".Length, a.Length);

        var b = At(tokens, 3, 21);
        Assert.NotNull(b);
        Assert.Equal(SemanticTokens.Type, b!.TokenType);
    }

    [Fact]
    public void Typed_Declaration_Does_Not_Swallow_Type_Annotation()
    {
        // `X: Тип = ...;` — это letStatement: LetDesugar разворачивает его в
        // `Перем X: Тип;` + `X = ...`. Присваиванию раньше доставался span
        // всего оператора, и токен variable длиной в строку перекрывал токены
        // типов аннотации (LSP-клиент перекрытые токены отбрасывает — типы
        // в объявлении оставались нераскрашенными).
        var tokens = Tokens("""
        Функция Ф(С: Число): Соответствие<Строка, Любое> Экспорт
            Копия: Соответствие<Строка, Любое> = Новый Соответствие<Строка, Любое>();
            Текущая: Соответствие<Строка, Любое> | Неопределено = С.Основа.Мета;
            Возврат Копия;
        КонецФункции
        """);

        // line 1: "    Копия: Соответствие<Строка, Любое> = Новый ..." — Копия на col 4.
        var copy = At(tokens, 1, 4);
        Assert.NotNull(copy);
        Assert.Equal(SemanticTokens.Variable, copy!.TokenType);
        Assert.Equal("Копия".Length, copy.Length);

        // line 2: "    Текущая: Соответствие<Строка, Любое> | Неопределено = ..."
        var current = At(tokens, 2, 4);
        Assert.NotNull(current);
        Assert.Equal(SemanticTokens.Variable, current!.TokenType);
        Assert.Equal("Текущая".Length, current.Length);

        // Типы аннотации — type и ни одним токеном не перекрыты.
        foreach (var (col, text) in new[] { (13, "Соответствие<Строка, Любое>"), (43, "Неопределено") })
        {
            var t = At(tokens, 2, col);
            Assert.NotNull(t);
            Assert.Equal(SemanticTokens.Type, t!.TokenType);
            Assert.Equal(text.Length, t.Length);
        }
        Assert.DoesNotContain(tokens, t => t.Line == 2 && t.Length > "Соответствие<Строка, Любое>".Length);
    }

    [Fact]
    public void Identifier_Token_Covers_Name_Not_Whole_Expression()
    {
        // `Сообщить(Запрос)` — AstBuilder даёт идентификатору span всего вызова.
        // Токен должен покрывать имя, иначе он перекрывает аргументы.
        var tokens = Tokens("""
        Функция Ф()
            Запрос = Новый Запрос;
            Сообщить(Запрос);
        КонецФункции
        """);

        // line 2: "    Сообщить(Запрос);" — Сообщить на col 4, Запрос на col 13.
        var call = At(tokens, 2, 4);
        Assert.NotNull(call);
        Assert.Equal("Сообщить".Length, call!.Length);

        var arg = At(tokens, 2, 13);
        Assert.NotNull(arg);
        Assert.Equal(SemanticTokens.Variable, arg!.TokenType);
        Assert.Equal("Запрос".Length, arg.Length);
    }
}
