using TypedBsl.Cli;
using TypedBsl.Compiler;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using Xunit;

/// <summary>
/// P5-2: карта строк «сгенерированный BSL → исходник TypedBSL».
///
/// Контракт: строки BSL, порождённые оператором/объявлением, ссылаются на
/// строку своего узла; вложенный оператор перекрывает объемлющий (`КонецЕсли;`
/// остаётся за `Если`); сгенерированные строки без узла (разделитель, `#Область`,
/// шапка) в карту не попадают. Формат файла — <c>Модуль.bsl.map</c> (JSON,
/// версия 1).
/// </summary>
public class SourceMapTests
{
    // Прогон через полный пайплайн (semantics → lowering → codegen).
    private static CodegenResult Generate(string source, bool strict = true)
    {
        var parse = new BslParserService().Parse(source);
        Assert.True(parse.Success, string.Join("; ", parse.Errors));
        var module = new AstBuilder().Build(parse.Tree);

        var pipeline = CompilationPipeline.CreateDefault().Run(module, isStrict: strict);
        if (pipeline.HasErrors)
            throw new Xunit.Sdk.XunitException(
                "Ошибки компиляции: " + string.Join("; ", pipeline.Diagnostics));

        return new BslCodeGenerator().Generate(pipeline.FinalModule);
    }

    /// <summary>1-based номер первой строки текста, содержащей фрагмент.</summary>
    private static int LineOf(string text, string fragment)
    {
        var lines = text.Replace("\r\n", "\n").Split('\n');
        for (var i = 0; i < lines.Length; i++)
            if (lines[i].Contains(fragment, StringComparison.Ordinal))
                return i + 1;
        throw new Xunit.Sdk.XunitException($"Фрагмент '{fragment}' не найден в тексте:\n{text}");
    }

    private static SourceMap MapOf(CodegenResult r)
    {
        Assert.NotNull(r.Map);
        return r.Map!;
    }

    [Fact]
    public void Statement_Lines_Map_To_Source_Lines()
    {
        const string source = """
            // Документация функции.
            Функция Удвоить(Х: Число): Число Экспорт
                Возврат Х * 2;
            КонецФункции
            """;
        var r = Generate(source);
        var map = MapOf(r);

        Assert.Equal(
            LineOf(source, "Возврат Х * 2;"),
            map.SourceLineOf(LineOf(r.Code, "Возврат Х * 2;")));
        // Заголовок функции (и bsldoc над ним) — строка объявления.
        Assert.Equal(
            LineOf(source, "Функция Удвоить"),
            map.SourceLineOf(LineOf(r.Code, "Функция Удвоить(Х)")));
        // `КонецФункции` относится к объявлению, а не к телу.
        Assert.Equal(
            LineOf(source, "Функция Удвоить"),
            map.SourceLineOf(LineOf(r.Code, "КонецФункции")));
        // Строка без узла (bsldoc, собранный по аннотациям) — та же функция.
        Assert.Equal(
            LineOf(source, "Функция Удвоить"),
            map.SourceLineOf(LineOf(r.Code, "// Параметры:")));
    }

    [Fact]
    public void Nested_Statement_Overrides_Parent()
    {
        const string source = """
            Функция Ф(Х: Число): Число Экспорт
                Если Х > 0 Тогда
                    Возврат 1;
                Иначе
                    Возврат 2;
                КонецЕсли;
            КонецФункции
            """;
        var r = Generate(source);
        var map = MapOf(r);

        var ifLine = LineOf(source, "Если Х > 0 Тогда");
        Assert.Equal(ifLine, map.SourceLineOf(LineOf(r.Code, "Если Х > 0 Тогда")));
        Assert.Equal(ifLine, map.SourceLineOf(LineOf(r.Code, "Иначе")));
        Assert.Equal(ifLine, map.SourceLineOf(LineOf(r.Code, "КонецЕсли;")));
        // Тело `Если` — строки своих операторов.
        Assert.Equal(
            LineOf(source, "Возврат 1;"),
            map.SourceLineOf(LineOf(r.Code, "        Возврат 1;")));
        Assert.Equal(
            LineOf(source, "Возврат 2;"),
            map.SourceLineOf(LineOf(r.Code, "        Возврат 2;")));
    }

    [Fact]
    public void Record_Method_Helper_Maps_To_Method_Source()
    {
        const string source = """
            Record Точка(X: Число, Y: Число)
                // Сумма координат.
                Функция Сумма(): Число
                    Возврат this.X + this.Y;
                КонецФункции
            КонецРекорда
            """;
        var r = Generate(source);
        var map = MapOf(r);

        Assert.Equal(
            LineOf(source, "Функция Сумма()"),
            map.SourceLineOf(LineOf(r.Code, "Функция __typedbsl_record_Точка_Сумма(__this)")));
        Assert.Equal(
            LineOf(source, "Возврат this.X + this.Y;"),
            map.SourceLineOf(LineOf(r.Code, "Возврат __this.X + __this.Y;")));
    }

    [Fact]
    public void Generated_Separator_Lines_Are_Unmapped()
    {
        const string source = """
            Функция Ф(): Число Экспорт
                Г = (Х: Число) => Х + 1;
                Возврат Г(1);
            КонецФункции
            """;
        var r = Generate(source);
        var map = MapOf(r);

        // Разделитель блока помощников — не из исходника.
        Assert.Null(map.SourceLineOf(LineOf(r.Code, "// Сгенерированные помощники")));
        Assert.Null(map.SourceLineOf(LineOf(r.Code, "#Область СлужебныеПроцедурыИФункции")));
        // Лямбда материализуется в helper — он всё ещё ссылается на свою строку.
        var lambdaLine = LineOf(source, "Г = (Х: Число) => Х + 1;");
        Assert.Contains(map.Lines, e => e.SourceLine == lambdaLine);
    }

    [Fact]
    public void Module_Without_Statements_Has_Empty_Map()
    {
        // Только переменные модуля: ни одного оператора — сопоставлять нечего.
        var r = Generate("Перем Счётчик: Число;");
        Assert.True(MapOf(r).IsEmpty);
    }

    [Fact]
    public void Reverse_Lookup_Finds_Generated_Line()
    {
        const string source = """
            Функция Ф(): Число Экспорт
                Возврат 42;
            КонецФункции
            """;
        var r = Generate(source);
        var map = MapOf(r);

        var sourceLine = LineOf(source, "Возврат 42;");
        Assert.Equal(LineOf(r.Code, "Возврат 42;"), map.GeneratedLineOf(sourceLine));
        // Строки, которой нет в карте, нет и в обратном направлении.
        Assert.Null(map.GeneratedLineOf(999));
        Assert.Null(map.SourceLineOf(999));
    }
}

/// <summary>
/// P5-2: файл карты (<c>Модуль.bsl.map</c>) — формат, разбор, запись рядом с
/// <c>.bsl</c> и попадание карты в результат сборки проекта.
/// </summary>
public class SourceMapFileTests
{
    private sealed class TempDir : IDisposable
    {
        public string Root { get; } = Path.Combine(
            Path.GetTempPath(), "typedbsl-map-" + Guid.NewGuid().ToString("N"));

        public TempDir() => Directory.CreateDirectory(Root);

        public void Dispose()
        {
            try { Directory.Delete(Root, recursive: true); } catch { }
        }
    }

    [Fact]
    public void Json_Roundtrips()
    {
        var map = new SourceMap(new[] { new SourceMapEntry(2, 7), new SourceMapEntry(3, 8) });
        var json = SourceMapFile.ToJson(map, source: "Модуль.tbsl", generated: "Модуль.bsl");

        Assert.Contains("\"version\": 1", json);
        Assert.Contains("\"mappings\": [[2, 7], [3, 8]]", json);
        // Кириллица в путях — как есть (карту читает человек), файл кончается
        // переводом строки; BOM не пишется (см. Write).
        Assert.Contains("Модуль.tbsl", json);
        Assert.DoesNotContain("\\u", json);
        Assert.EndsWith("\n", json);

        var parsed = SourceMapFile.Parse(json);
        Assert.NotNull(parsed);
        Assert.Equal(map.Lines, parsed!.Lines);
    }

    [Fact]
    public void Paths_Are_Omitted_When_Null()
    {
        var json = SourceMapFile.ToJson(SourceMap.Empty);
        Assert.DoesNotContain("\"source\"", json);
        Assert.DoesNotContain("\"generated\"", json);
        Assert.Contains("\"mappings\": []", json);
    }

    [Fact]
    public void Parse_Rejects_Foreign_Version_And_Garbage()
    {
        Assert.Null(SourceMapFile.Parse("не json"));
        Assert.Null(SourceMapFile.Parse("{ \"version\": 2, \"mappings\": [[1, 1]] }"));
        Assert.Null(SourceMapFile.Parse("{ \"version\": 1 }"));   // нет mappings
    }

    [Fact]
    public void FileName_Is_Bsl_Plus_Map()
    {
        Assert.Equal("Модуль.bsl.map", SourceMapFile.FileNameFor("Модуль.bsl"));
        Assert.Equal(
            Path.Combine("out", "Модуль.bsl.map"),
            SourceMapFile.FileNameFor(Path.Combine("out", "Модуль.bsl")));
    }

    [Fact]
    public void HintPath_Is_Relative_To_Map_Directory()
    {
        // Однофайловый режим: --out лежит в каталоге вывода, исходник — в дереве
        // проекта. Подсказка в карте — путь от карты, со слэшами вперёд: карта
        // переносима и не палит абсолютный путь машины.
        var root = Path.Combine(Path.GetTempPath(), "typedbsl-hint");
        var outDir = Path.Combine(root, "generated");

        Assert.Equal(
            "../src/common/Модели.tbsl",
            SourceMapWriter.HintPath(outDir, Path.Combine(root, "src", "common", "Модели.tbsl")));
        Assert.Equal(
            "Модели.bsl",
            SourceMapWriter.HintPath(outDir, Path.Combine(outDir, "Модели.bsl")));
    }

    [Fact]
    public void Writer_Writes_Map_Next_To_Bsl_And_Skips_Empty()
    {
        using var dir = new TempDir();
        var bsl = Path.Combine(dir.Root, "Модуль.bsl");
        File.WriteAllText(bsl, "Процедура Тест() КонецПроцедуры");

        var map = new SourceMap(new[] { new SourceMapEntry(1, 1) });
        var path = SourceMapWriter.Write(bsl, map, "Модуль.tbsl", "Модуль.bsl");

        Assert.Equal(bsl + ".map", path);
        Assert.True(File.Exists(path));
        Assert.NotNull(SourceMapFile.Parse(File.ReadAllText(path!)));
        // Без BOM: файл читают люди и инструменты, а не только .NET.
        Assert.Equal((byte)'{', File.ReadAllBytes(path!)[0]);

        // Пустая карта и её отсутствие файла не создают.
        File.Delete(path!);
        Assert.Null(SourceMapWriter.Write(bsl, SourceMap.Empty));
        Assert.Null(SourceMapWriter.Write(bsl, null));
        Assert.False(File.Exists(path!));
    }

    [Fact]
    public void Project_Pipeline_Attaches_Map_To_User_Modules_Only()
    {
        using var dir = new TempDir();
        var manifest = Path.Combine(dir.Root, "typedbsl.json");
        File.WriteAllText(manifest, """
        { "version": 1, "name": "app", "modules": [
            { "file": "Модуль.tbsl", "name": "Модуль", "kind": "server-common" }
        ] }
        """);
        // Лямбда в переменной — чтобы проект получил и runtime-модуль (диспетчер).
        File.WriteAllText(Path.Combine(dir.Root, "Модуль.tbsl"), """
        Функция Удвоить(Х: Число): Число Экспорт
            Возврат Х * 2;
        КонецФункции

        Функция Сдвинуть(Значения: Массив<Число>): Массив<Число> Экспорт
            Ф = Х => Х + 1;
            Возврат Значения.Преобразовать(Ф);
        КонецФункции
        """);

        var result = new ProjectPipeline().Run(manifest);
        Assert.False(result.HasErrors, string.Join("; ", result.Diagnostics));

        var module = result.Modules.Single(m => m.Name == "Модуль");
        Assert.NotNull(module.Map);
        Assert.False(module.Map!.IsEmpty);
        Assert.Equal("Модуль.tbsl", module.SourcePath);
        // Строка `Возврат Х * 2;` сгенерирована из своей строки исходника.
        var line = Array.FindIndex(
            module.Code.Split('\n'),
            l => l.Contains("Возврат Х * 2;", StringComparison.Ordinal)) + 1;
        Assert.Equal(2, module.Map.SourceLineOf(line));

        // Runtime-модуль целиком сгенерирован — карты у него нет.
        var runtime = result.Modules.Single(m => m.Name.StartsWith("__typedbsl_runtime_"));
        Assert.True(runtime.Map is null || runtime.Map.IsEmpty);
        Assert.Null(runtime.SourcePath);
    }
}
