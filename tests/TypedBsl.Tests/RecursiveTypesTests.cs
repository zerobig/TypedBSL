using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Types;
using Xunit;

/// <summary>
/// P-3: взаимно и самоссылающиеся типы.
///
/// До P-3 fixpoint полей строил «снимки»: каждая итерация создавала новый
/// <see cref="RecordType"/>, поэтому поле ссылалось на Record предыдущей итерации,
/// и цепочка обращений `X.Б.А.Б.А…` упиралась в число итераций («Record 'B' не
/// имеет поля 'А'»). Теперь схема дозаполняется на месте (одна identity), и
/// глубина ограничена только самой схемой.
/// </summary>
public class RecursiveTypesTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault()
            .Run(module, isStrict: strict).Diagnostics;
    }

    private static IReadOnlyList<Diagnostic> Errors(string source)
        => Analyze(source).Where(d => d.Severity == DiagnosticSeverity.Error).ToList();

    // ───────────── Взаимная рекурсия Record'ов ─────────────

    [Fact]
    public void Mutual_Records_Allow_Deep_Member_Chain()
    {
        // 13 обращений подряд при двух объявлениях: до P-3 — «Record 'B' не имеет
        // поля 'А'» (снимков fixpoint'а хватало на ~6 уровней).
        var chain = string.Concat(Enumerable.Repeat(".Б.А", 6)) + ".Б";
        var diags = Analyze($"""
        Рекорд A(Б: B) КонецРекорда
        Рекорд B(А: A) КонецРекорда

        Функция Д(X: A): B
            Возврат X{chain};
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Mutual_Records_Allow_Very_Deep_Chain()
    {
        var chain = string.Concat(Enumerable.Repeat(".Б.А", 10));
        var diags = Analyze($"""
        Рекорд A(Б: B) КонецРекорда
        Рекорд B(А: A) КонецРекорда

        Функция Д(X: A): A
            Возврат X{chain};
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Mutual_Records_Methods_Chain()
    {
        var diags = Analyze("""
        Рекорд A(Б: B)
            Функция ПолучитьБ(): B
                Возврат this.Б;
            КонецФункции
        КонецРекорда
        Рекорд B(А: A)
            Функция ПолучитьА(): A
                Возврат this.А;
            КонецФункции
        КонецРекорда

        Функция Тест(X: A): A
            Возврат X.ПолучитьБ().ПолучитьА().ПолучитьБ().ПолучитьА();
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Mutual_Records_With_Union_Field_Are_Narrowed()
    {
        var diags = Analyze("""
        Рекорд A(Б: B | Неопределено) КонецРекорда
        Рекорд B(А: A) КонецРекорда

        Функция Тест(X: A): A | Неопределено
            Б = X.Б;
            Если ЭтоТипЗнч(Б, B) Тогда
                Возврат Б.А;
            КонецЕсли;
            Возврат Неопределено;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Рекурсия через контейнеры ─────────────

    [Fact]
    public void Self_Recursion_Through_Array_And_Map()
    {
        var diags = Analyze("""
        Рекорд A(Дети: Массив<B>, Карта: Соответствие<Строка, B>) КонецРекорда
        Рекорд B(Родитель: A) КонецРекорда

        Функция Тест(X: A): A
            Возврат X.Дети.Получить(0).Родитель.Карта.Получить("к").Родитель;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Assignment_To_Mutual_Record_Is_Checked()
    {
        var errors = Errors("""
        Рекорд A(Б: B) КонецРекорда
        Рекорд B(А: A) КонецРекорда

        Процедура Тест(Б1: B)
            А1: A = Б1;
        КонецПроцедуры
        """);
        var diag = Assert.Single(errors);
        Assert.Contains("Нельзя присвоить", diag.Message);
    }

    // ───────────── Самоссылающийся generic-Record ─────────────

    [Fact]
    public void Self_Recursive_Generic_Record_Instantiates_And_Accesses()
    {
        var diags = Analyze("""
        Рекорд Узел<T>(Значение: T, Следующий: Узел<T> | Неопределено) КонецРекорда

        Функция Тест(): Число
            У = Новый Узел<Число>(1, Неопределено);
            В: Число = У.Значение;
            Возврат В;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    // ───────────── Через границу модулей ─────────────

    [Fact]
    public void Mutual_Records_Across_Modules_Allow_Deep_Chain()
    {
        // ProjectSymbolTable тоже держит identity Record'ов (скелеты, P-3):
        // цепочка `X.Б.А…` по чужим Record'ам не упирается в глубину снимков.
        var root = Path.Combine(Path.GetTempPath(), "typedbsl-recur-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            File.WriteAllText(Path.Combine(root, "typedbsl.json"), """
            { "version": 1, "name": "recurproj", "modules": [
                { "file": "A.tbsl", "name": "A", "kind": "server-common" },
                { "file": "B.tbsl", "name": "B", "kind": "server-common" }
            ] }
            """);
            File.WriteAllText(Path.Combine(root, "A.tbsl"), """
            Рекорд A(Б: B) Экспорт
            Рекорд B(А: A) Экспорт
            """);
            File.WriteAllText(Path.Combine(root, "B.tbsl"), """
            Функция Ф(X: A.A): A.B Экспорт
                Возврат X.Б.А.Б.А.Б.А.Б;
            КонецФункции
            """);

            var result = new ProjectPipeline().Run(Path.Combine(root, "typedbsl.json"));
            Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch { }
        }
    }

    // ───────────── Печать и совместимость ─────────────

    [Fact]
    public void Recursive_Type_Prints_With_Cycle_Guard()
    {
        var parse = new BslParserService().Parse("""
        Рекорд A(Б: B) КонецРекорда
        Рекорд B(А: A) КонецРекорда
        """);
        var module = new AstBuilder().Build(parse.Tree);
        var analyzer = new SemanticAnalyzer();
        analyzer.Analyze(module);

        var text = TypeText.Format(analyzer.ModuleRecords["A"]);
        Assert.Equal("A{Б: B{А: A}}", text);
    }

    [Fact]
    public void Recursive_Record_Is_Compatible_With_Itself()
    {
        var parse = new BslParserService().Parse("""
        Рекорд A(Б: B) КонецРекорда
        Рекорд B(А: A) КонецРекорда
        """);
        var module = new AstBuilder().Build(parse.Tree);
        var analyzer = new SemanticAnalyzer();
        analyzer.Analyze(module);

        var a = analyzer.ModuleRecords["A"];
        Assert.True(TypeCompat.IsCompatible(a, a));
        // Поле указывает на тот же экземпляр (identity сохранена).
        var b = (RecordType)a.GetField("Б")!.Type;
        Assert.Same(analyzer.ModuleRecords["B"], b);
        Assert.Same(a, b.GetField("А")!.Type);
    }
}
