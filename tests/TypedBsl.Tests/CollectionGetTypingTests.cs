using TypedBsl.Compiler;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using Xunit;
using TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// A2: <c>Получить(...)</c> типизирован у всех видов коллекций, а не только у
/// <c>Массив&lt;T&gt;</c>.
///
///   • generic-контейнеры — подстановка type-переменных контейнера
///     (<c>Массив&lt;T&gt;.Получить(i) → T</c>, <c>Соответствие&lt;K, V&gt;.Получить(k) → V</c>);
///   • <c>ТаблицаЗначений&lt;Record&gt;</c> — схема строки (P2-15a);
///   • платформенные коллекции (ДанныеФормыКоллекция, СтрокиДинамическогоСписка,
///     КоллекцияЗначенийXDTO, ...) — конкретный тип элемента из
///     <c>platform-types.json</c>, поэтому присвоение в несовместимый тип — ошибка.
/// </summary>
public class CollectionGetTypingTests
{
    private static IReadOnlyList<Diagnostic> Analyze(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);
        return CompilationPipeline.CreateDefault().Run(module, isStrict: strict).Diagnostics;
    }

    // ───────────── Generic-контейнеры ─────────────

    [Fact]
    public void Array_Get_Returns_Element_Type()
    {
        var diags = Analyze("""
        Функция F(A: Массив<Число>): Число
            Возврат A.Получить(0);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Map_Get_Returns_Value_Type()
    {
        var diags = Analyze("""
        Функция F(M: Соответствие<Строка, Число>): Число
            Возврат M.Получить("ключ");
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void ValueTable_Get_Returns_Row_Schema()
    {
        var diags = Analyze("""
        Record Row(X: Число);
        Функция F(ТЗ: ТаблицаЗначений<Row>): Число
            Возврат ТЗ.Получить(0).X;
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Untyped_Array_Get_Stays_Permissive()
    {
        // `Массив` без параметра — динамика: ошибок быть не должно
        // (плейсхолдер `$Element` не должен утекать в диагностику).
        var diags = Analyze("""
        Процедура Тест(A: Массив)
            N: Число = A.Получить(0);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Untyped_Map_Get_Stays_Permissive()
    {
        var diags = Analyze("""
        Процедура Тест(M: Соответствие)
            N: Число = M.Получить("ключ");
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Prose_Return_Type_Of_Get_Is_Any()
    {
        // `СписокXDTO.Получить` в справке возвращает «Тип: Произвольный» —
        // словесное описание, а не имя типа → Любое, присвоение разрешено.
        var diags = Analyze("""
        Процедура Тест(C: СписокXDTO)
            N: Число = C.Получить(0);
        КонецПроцедуры
        """);
        Assert.Empty(diags);
    }

    // ───────────── Платформенные коллекции (platform-types.json) ─────────────

    [Fact]
    public void FormDataCollection_Get_Returns_Element()
    {
        var diags = Analyze("""
        Функция F(К: ДанныеФормыКоллекция): ДанныеФормыЭлементКоллекции
            Возврат К.Получить(0);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void DynamicListRows_Get_Returns_Row()
    {
        var diags = Analyze("""
        Функция F(С: СтрокиДинамическогоСписка): СтрокаДинамическогоСписка
            Возврат С.Получить(0);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void XDTO_Values_Get_Returns_Value()
    {
        var diags = Analyze("""
        Функция F(К: КоллекцияЗначенийXDTO): ЗначениеXDTO
            Возврат К.Получить(0);
        КонецФункции
        """);
        Assert.Empty(diags);
    }

    [Fact]
    public void Platform_Collection_Get_Is_Not_Dynamic()
    {
        // Тип элемента конкретный → несовместимое присвоение ловится.
        var diags = Analyze("""
        Процедура Тест(К: ДанныеФормыКоллекция)
            N: Число = К.Получить(0);
        КонецПроцедуры
        """);
        Assert.Contains(diags, d => d.Severity == DiagnosticSeverity.Error);
    }
}
