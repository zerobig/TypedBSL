using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Compiler.Semantics;
using Xunit;
using BslDiagnostic = TypedBsl.Compiler.Semantics.Diagnostic;
using BslSeverity = TypedBsl.Compiler.Semantics.DiagnosticSeverity;
using Location = OmniSharp.Extensions.LanguageServer.Protocol.Models.Location;

namespace TypedBsl.LanguageServer.Tests;

/// <summary>
/// Сценарии записи демо-гифок (`docs/demo/*.tbsl`, пункт P3-18) как тесты
/// LSP-слоя: проверяется ровно то, что обещает `docs/demo/README.md` — hover,
/// completion, диагностика ошибок типов, навигация и переименование через
/// границу модуля. Файлы берутся настоящие, из репозитория: если поведение
/// сервера разойдётся с текстом сценария, тест упадёт раньше, чем это заметят
/// на записи экрана. Сами GIF остаются ручной работой (ScreenToGif/OBS).
///
/// Строгий режим — как в расширении VS Code по умолчанию
/// (`typedbsl.strict: true`): ошибка типа — Error (красное), а не Warning.
/// </summary>
public class DemoScenarioTests
{
    private static string DemoDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "docs", "demo", "01-typed-value-table.tbsl")))
                return Path.Combine(dir.FullName, "docs", "demo");
            dir = dir.Parent;
        }
        throw new InvalidOperationException(
            $"Каталог docs/demo не найден от '{AppContext.BaseDirectory}'.");
    }

    private static LspTestHarness OpenDemo(string fileName, int version = 1)
    {
        var path = Path.GetFullPath(Path.Combine(DemoDir(), fileName));
        var h = new LspTestHarness(uri: new Uri(path));
        OpenInStore(h, File.ReadAllText(path), version);
        return h;
    }

    /// <summary>
    /// Положить текст в DocumentStore так же, как это делает
    /// <c>TextDocumentSyncHandler</c>: с именем модуля из манифеста проекта
    /// (без него cross-module навигация не находит символы текущего модуля).
    /// </summary>
    private static void OpenInStore(LspTestHarness h, string source, int version)
        => h.Open(source, version, h.Loader.GetModuleName(h.Uri));

    /// <summary>Diagnostics документа — как их публикует <c>DiagnosticsHandler</c>.</summary>
    private static IReadOnlyList<BslDiagnostic> Diagnostics(LspTestHarness h)
    {
        var doc = h.Store.Get(h.Uri)!;
        var provider = h.Cache.GetOrCreate(h.Uri, doc, h.Loader.GetProject(h.Uri));
        return DiagnosticsHandler.MergeDiagnostics(doc, provider);
    }

    private static IReadOnlyList<string> Labels(CompletionList list)
        => list.Items!.Select(i => i.Label).ToList();

    private static string? DetailOf(CompletionList list, string label)
        => list.Items!.FirstOrDefault(i => i.Label == label)?.Detail;

    /// <summary>Заменить строку (0-based) на новый текст.</summary>
    private static string ReplaceLine(string source, int lspLine, string newText)
    {
        var lines = source.Split('\n');
        lines[lspLine] = newText;
        return string.Join('\n', lines);
    }

    private static IReadOnlyList<Location> Locations(LocationOrLocationLinks? links)
        => links is null
            ? Array.Empty<Location>()
            : links.Where(l => l.IsLocation).Select(l => l.Location!).ToList();

    // ───────────── Сценарий 1: ТаблицаЗначений<Record> ─────────────

    [Fact]
    public async Task Scenario1_Hover_On_Record_Declaration_Shows_Header()
    {
        var h = OpenDemo("01-typed-value-table.tbsl");
        // Строка 10: `Рекорд ДанныеОСтранахМира(` — имя Record'а.
        // Подсказка на объявлении — сам заголовок объявления (`Рекорд Имя`),
        // как quick info TS/C# на `interface`; поля показывает completion.
        var text = (await h.HoverAtAsync(9, 10)).Markdown();
        Assert.NotNull(text);
        Assert.Contains("Рекорд ДанныеОСтранахМира", text);
        Assert.DoesNotContain("Население: Число", text);
    }

    [Fact]
    public async Task Scenario1_Hover_On_Table_Shows_Schema_With_Record()
    {
        var h = OpenDemo("01-typed-value-table.tbsl");
        // Строка 17: `    ТЗ = Новый ТаблицаЗначений<ДанныеОСтранахМира>();`
        Assert.Contains("ТаблицаЗначений<ДанныеОСтранахМира>",
            (await h.HoverAtAsync(16, 5)).Markdown());       // переменная `ТЗ`
        Assert.Contains("ТаблицаЗначений<ДанныеОСтранахМира>",
            (await h.HoverAtAsync(16, 25)).Markdown());      // `ТаблицаЗначений` в `Новый`
    }

    [Fact]
    public async Task Scenario1_Hover_On_Function_Declaration_Shows_Signature()
    {
        var h = OpenDemo("01-typed-value-table.tbsl");
        // Строка 16: `Функция СобратьСтраны(): ТаблицаЗначений<ДанныеОСтранахМира> Экспорт`
        Assert.Equal("```typedbsl\nСобратьСтраны(): ТаблицаЗначений<ДанныеОСтранахМира>\n```",
            (await h.HoverAtAsync(15, 10)).Markdown());
    }

    [Fact]
    public async Task Scenario1_Completion_On_Row_Shows_Columns_With_Russian_Types()
    {
        var h = OpenDemo("01-typed-value-table.tbsl");
        // Строка 34: `    Стр.Население = "много";` — курсор сразу после `Стр.`.
        var list = await h.CompletionAtAsync(33, 8);
        var labels = Labels(list);
        Assert.Contains("Наименование", labels);
        Assert.Contains("Столица", labels);
        Assert.Contains("Население", labels);
        Assert.Contains("Площадь", labels);
        Assert.Equal("Строка", DetailOf(list, "Наименование"));
        Assert.Equal("Строка", DetailOf(list, "Столица"));
        Assert.Equal("Число", DetailOf(list, "Население"));
        Assert.Equal("Число", DetailOf(list, "Площадь"));
    }

    [Fact]
    public async Task Scenario1_Hover_On_Assigned_Column_Shows_Its_Type()
    {
        var h = OpenDemo("01-typed-value-table.tbsl");
        // Строка 34: hover на `Население` в `Стр.Население = "много";`.
        Assert.Equal("```typedbsl\nЧисло\n```", (await h.HoverAtAsync(33, 9)).Markdown());
    }

    [Fact]
    public void Scenario1_Column_Type_Mismatch_Is_Error()
    {
        var h = OpenDemo("01-typed-value-table.tbsl");
        var diag = Assert.Single(Diagnostics(h));
        Assert.Equal(BslSeverity.Error, diag.Severity);
        Assert.Equal(
            "Нельзя присвоить '\"много\"' в поле 'Население' типа 'Число'",
            diag.Message);
        Assert.Equal(34, diag.Span.Line);
    }

    [Fact]
    public void Scenario1_Fixed_Value_Removes_Error()
    {
        var h = OpenDemo("01-typed-value-table.tbsl");
        var fixedSource = File.ReadAllText(h.Uri.LocalPath)
            .Replace("Стр.Население = \"много\";", "Стр.Население = 123000000;");
        OpenInStore(h, fixedSource, version: 2);
        Assert.Empty(Diagnostics(h));
    }

    // ───────────── Сценарий 2: Выбор + исчерпывающая проверка ─────────────

    [Fact]
    public async Task Scenario2_Hover_On_Union_Parameter_Shows_Alternatives()
    {
        var h = OpenDemo("02-pattern-matching.tbsl");
        // Строка 11: `Функция Описание(Результат: Успех | Ошибка | Ожидание): Строка Экспорт`
        // Альтернативы — по именам Record'ов (как union в TS), без разворота полей.
        var text = (await h.HoverAtAsync(10, 20)).Markdown();
        Assert.NotNull(text);
        Assert.Contains("Успех | Ошибка | Ожидание", text);
        Assert.DoesNotContain("Ошибка{Код: Число, Текст: Строка}", text);
    }

    [Fact]
    public async Task Scenario2_Completion_In_Branch_Is_Narrowed_To_Branch_Record()
    {
        var h = OpenDemo("02-pattern-matching.tbsl");
        // Строка 14: `        Когда Ошибка => "Ошибка " + Строка(Результат.Код) + ...` —
        // курсор сразу после `Результат.` (внутри ветки `Когда Ошибка`).
        var line = File.ReadAllLines(h.Uri.LocalPath)[13];
        var dot = line.IndexOf("Результат.", StringComparison.Ordinal)
                + "Результат.".Length;
        Assert.Equal(53, dot);

        var list = await h.CompletionAtAsync(13, dot);
        var labels = Labels(list);
        Assert.Equal(new[] { "Код", "Текст" }, labels.OrderBy(l => l).ToArray());
        Assert.Equal("Число", DetailOf(list, "Код"));
        Assert.Equal("Строка", DetailOf(list, "Текст"));
    }

    [Fact]
    public void Scenario2_Removed_Branch_Breaks_Exhaustiveness()
    {
        var h = OpenDemo("02-pattern-matching.tbsl");
        Assert.Empty(Diagnostics(h));

        // Удалили строку `Когда Ожидание => …` (строка 15).
        var lines = File.ReadAllLines(h.Uri.LocalPath).ToList();
        lines.RemoveAt(14);
        OpenInStore(h, string.Join('\n', lines), version: 2);

        var diag = Assert.Single(Diagnostics(h));
        Assert.Equal(BslSeverity.Error, diag.Severity);
        Assert.Equal(
            "Выбор без Иначе: не покрыты Ожидание{Секунд: Число}. Добавьте ветки или Иначе.",
            diag.Message);

        // Вернули строку (Ctrl+Z) — всё чисто.
        OpenInStore(h, File.ReadAllText(h.Uri.LocalPath), version: 3);
        Assert.Empty(Diagnostics(h));
    }

    // ───────────── Сценарий 3: навигация и рефакторинг через модули ─────────────

    private static LspTestHarness OpenNavModule(string fileName)
        => OpenDemo(Path.Combine("03-navigation", fileName));

    [Fact]
    public void Scenario3_Field_Typo_Is_Error_In_Other_Module()
    {
        var h = OpenNavModule("Report.tbsl");
        var diag = Assert.Single(Diagnostics(h));
        Assert.Equal(BslSeverity.Error, diag.Severity);
        Assert.Equal(
            "Record 'Типы.ДанныеОСтранахМира' не имеет поля 'Плошадь'.",
            diag.Message);
    }

    [Fact]
    public async Task Scenario3_Definition_On_Cross_Module_Record_Jumps_To_Types()
    {
        var h = OpenNavModule("Report.tbsl");
        // Строка 2: `Функция ОписаниеСтраны(Страна: Типы.ДанныеОСтранахМира): Строка Экспорт`
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(1, 40)));
        Assert.Equal("Types.tbsl", Path.GetFileName(location.Uri.ToUri().LocalPath));
        Assert.Equal(6, location.Range.Start.Line);      // строка 7: `Рекорд ДанныеОСтранахМира(`
    }

    [Fact]
    public async Task Scenario3_Definition_On_Field_Jumps_To_Field_Not_Function()
    {
        var h = OpenNavModule("Types.tbsl");
        // Строка 14: `    Возврат Страна.Столица;` — поле, а не функция `Типы.Столица`.
        var location = Assert.Single(Locations(await h.DefinitionAtAsync(13, 20)));
        Assert.Equal("Types.tbsl", Path.GetFileName(location.Uri.ToUri().LocalPath));
        Assert.Equal(8, location.Range.Start.Line);      // строка 9: `    Столица: Строка,`
        Assert.Equal(4, location.Range.Start.Character);
    }

    [Fact]
    public async Task Scenario3_Rename_Of_Exported_Record_Edits_Both_Modules()
    {
        var h = OpenNavModule("Types.tbsl");
        // Строка 7: `Рекорд ДанныеОСтранахМира(` — имя Record'а.
        var edit = await h.RenameAtAsync(6, 10, "СтраныМира");
        Assert.NotNull(edit);
        Assert.Equal(2, edit!.Changes!.Count);
        Assert.Contains(edit.Changes!, c =>
            Path.GetFileName(c.Key.ToUri().LocalPath) == "Types.tbsl");
        Assert.Contains(edit.Changes!, c =>
            Path.GetFileName(c.Key.ToUri().LocalPath) == "Report.tbsl");
    }

    [Fact]
    public async Task Scenario3_Rename_Of_Field_Edits_Declaration_And_Usage()
    {
        var h = OpenNavModule("Types.tbsl");
        // Строка 14: `    Возврат Страна.Столица;` — F2 на использовании поля.
        var edit = await h.RenameAtAsync(13, 20, "СтолицаГосударства");
        Assert.NotNull(edit);
        var types = Assert.Single(edit!.Changes!);
        Assert.Equal("Types.tbsl", Path.GetFileName(types.Key.ToUri().LocalPath));
        Assert.Equal(2, types.Value.Count());   // объявление поля + использование
        // В `Report.tbsl` поле не упоминается — там только функция `Типы.Столица`.
    }

    [Fact]
    public async Task Scenario3_CodeLens_Counts_Usages_In_Current_Module()
    {
        var types = OpenNavModule("Types.tbsl");
        var lenses = (await types.CodeLensAsync())!.ToList();
        // Record `ДанныеОСтранахМира` в этом модуле используется один раз —
        // в аннотации `Функция Столица(Страна: ДанныеОСтранахМира)`.
        var recordLens = Assert.Single(lenses, l => l.Range.Start.Line == 6);
        Assert.Equal("1 использование", recordLens.Command!.Title);
        // `Функция Столица` внутри модуля не вызывается (вызов из `Report.tbsl`
        // в счёт CodeLens не входит — он считает использования текущего модуля).
        Assert.DoesNotContain(lenses, l => l.Range.Start.Line == 12);

        // В `Report.tbsl` — линза над `Функция ОписаниеСтраны` (вызов в `Сообщить(...)`).
        var report = OpenNavModule("Report.tbsl");
        var reportLenses = (await report.CodeLensAsync())!.ToList();
        var fnLens = Assert.Single(reportLenses, l => l.Range.Start.Line == 1);
        Assert.Equal("1 использование", fnLens.Command!.Title);
    }

    [Fact]
    public async Task Scenario3_References_On_Exported_Function_Include_Declaration()
    {
        var h = OpenNavModule("Report.tbsl");
        // Строка 3: `    Возврат Типы.Столица(Страна);` — Shift+F12 на `Столица`.
        var refs = await h.ReferencesAtAsync(2, 18);
        Assert.NotNull(refs);
        var locations = refs!.ToList();
        Assert.Contains(locations, l =>
            Path.GetFileName(l.Uri.ToUri().LocalPath) == "Types.tbsl"
            && l.Range.Start.Line == 12);               // строка 13: `Функция Столица(...)`
        Assert.Contains(locations, l =>
            Path.GetFileName(l.Uri.ToUri().LocalPath) == "Report.tbsl"
            && l.Range.Start.Line == 2);                // строка 3: вызов
        Assert.Contains(locations, l =>
            Path.GetFileName(l.Uri.ToUri().LocalPath) == "Report.tbsl"
            && l.Range.Start.Line == 8);                // строка 9: второй вызов

        // Вхождений в `Report.tbsl` именно два: клиент (VS Code) при ответе
        // ровно из двух локаций («объявление + одно использование»)
        // переспрашивает сервер без декларации и показывает только одну
        // ссылку — врезка References на демо-сценарии не открылась бы.
        Assert.Equal(2, locations.Count(l =>
            Path.GetFileName(l.Uri.ToUri().LocalPath) == "Report.tbsl"));
    }

    // ───────────── Сценарий 4: Test Explorer ─────────────

    /// <summary>
    /// Набор в редакторе чист: <c>Тесты.Набор/Кейс</c> и <c>Утверждения.Равно</c>
    /// резолвятся модулями фреймворка, которые загрузчик проекта подключает к
    /// проекту с наборами (как <c>typedbsl test</c>). Без них каждая строка
    /// набора была бы красной — и «Go to test» из дерева вело бы в файл с
    /// ошибками.
    /// </summary>
    [Fact]
    public void Scenario4_Suite_Resolves_Framework_Modules()
    {
        var h = OpenDemo(Path.Combine("04-test-explorer", "ТестыСкидки.tbsl"));
        var project = h.Loader.GetProject(h.Uri);
        Assert.NotNull(project);
        Assert.Contains(project!.Modules, m => m.Name == "Тесты");
        Assert.Contains(project.Modules, m => m.Name == "Утверждения");
        Assert.Empty(Diagnostics(h));
    }

    /// <summary>Модуль под тестом — обычный модуль проекта: ошибок нет и у него.</summary>
    [Fact]
    public void Scenario4_Module_Under_Test_Has_No_Diagnostics()
    {
        var h = OpenDemo(Path.Combine("04-test-explorer", "Скидки.tbsl"));
        Assert.Empty(Diagnostics(h));
    }

    // ───────────── Сценарий 5: Quick Fix и bsldoc в подсказке ─────────────

    /// <summary>Замечания линтера документа — как их видит лампочка Quick Fix.</summary>
    private static IReadOnlyList<BslDiagnostic> Lint(LspTestHarness h)
    {
        var doc = h.Store.Get(h.Uri)!;
        return h.Cache.GetLintDiagnostics(h.Uri, doc, h.Loader.GetProject(h.Uri));
    }

    [Fact]
    public async Task Scenario5_Hover_Shows_Bsldoc_Of_Exported_Function()
    {
        var h = OpenDemo("05-quick-fix.tbsl");
        // Строка 16: `Функция СкидкаПоСумме(Сумма: Число, Порог: Число): Число Экспорт`
        var text = (await h.HoverAtAsync(15, 10)).Markdown();
        Assert.Contains("Считает скидку по сумме заказа.", text);
        Assert.Contains("**Параметры:**", text);
        Assert.Contains("`Сумма` (`Число`) — сумма заказа", text);
        Assert.Contains("**Возвращает:**", text);
    }

    [Fact]
    public void Scenario5_Three_Lint_Warnings_Are_The_Quick_Fix_Targets()
    {
        var h = OpenDemo("05-quick-fix.tbsl");
        var lint = Lint(h);
        Assert.Equal(3, lint.Count);
        Assert.All(lint, d => Assert.Equal(BslSeverity.Warning, d.Severity));
        Assert.Contains(lint, d => d.Code == "yoda-conditions" && d.Span.Line == 20);
        Assert.Contains(lint, d => d.Code == "compare-with-boolean" && d.Span.Line == 20);
        Assert.Contains(lint, d => d.Code == "self-assign" && d.Span.Line == 19);
    }

    [Fact]
    public async Task Scenario5_Quick_Fix_Swaps_Yoda_Condition_Operands()
    {
        var h = OpenDemo("05-quick-fix.tbsl");
        // Строка 20: `    Если 5 < Сумма И СкидкаЕсть = Истина Тогда` — курсор на `5`.
        var actions = await h.CodeActionsAtAsync(19, 9);
        var fix = Assert.Single(actions, a => a.Title == "Поменять операнды местами");
        var textEdit = Assert.Single(Assert.Single(fix.Edit!.Changes!).Value);
        Assert.Equal("Сумма > 5", textEdit.NewText);
    }

    // ───────────── Сценарий 6: панель «Проект» и сгенерированный BSL ─────────────

    [Fact]
    public async Task Scenario6_Project_Panel_Lists_Modules_And_Record()
    {
        var h = OpenDemo(Path.Combine("06-generated-bsl", "Страны.tbsl"));
        var manifest = Path.Combine(h.Loader.GetProject(h.Uri)!.ManifestDirectory, "typedbsl.json");
        var handler = new ProjectsListHandler(new ProjectLoader(), new WorkspaceState());

        var result = await handler.Handle(
            new ProjectsListParams { Manifests = new List<string> { manifest } }, CancellationToken.None);

        Assert.Empty(result.Errors);
        var project = Assert.Single(result.Projects);
        Assert.Equal("Страны", project.Name);
        Assert.Equal(2, project.Modules.Count);
        var module = Assert.Single(project.Modules, m => m.Name == "Страны");
        Assert.Equal("server-common", module.Kind);
        Assert.Equal("Страна", Assert.Single(module.Records).Name);
    }

    [Fact]
    public async Task Scenario6_Generated_Bsl_Contains_Lambda_Helpers()
    {
        var h = OpenDemo(Path.Combine("06-generated-bsl", "Страны.tbsl"));
        var result = await new CompileHandler(h.Loader, h.Store).Handle(
            new CompileParams { Uri = h.DocumentUri.ToString() }, CancellationToken.None);

        Assert.Empty(result.Errors);
        Assert.Equal("Страны", result.Module);
        Assert.True(result.FromProject);
        Assert.Contains("Возврат __typedbsl_map_0(__typedbsl_filter_1(Список));", result.Code);
        Assert.Contains("Функция __typedbsl_record_Страна(", result.Code);
    }
}
