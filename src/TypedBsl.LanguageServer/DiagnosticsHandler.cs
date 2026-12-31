using OmniSharp.Extensions.LanguageServer.Protocol;
using OmniSharp.Extensions.LanguageServer.Protocol.Document;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using OmniSharp.Extensions.LanguageServer.Protocol.Server;
using System.Collections.Concurrent;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Query;
using BslDiagnostic = TypedBsl.Compiler.Semantics.Diagnostic;
using BslSeverity = TypedBsl.Compiler.Semantics.DiagnosticSeverity;
using BslSpan = TypedBsl.Compiler.Ast.SourceSpan;
using TypedBsl.Compiler.Semantics.Types;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Compilation.Project;

namespace TypedBsl.LanguageServer;

/// <summary>Публикация diagnostics с debounce 300ms.
/// На каждый Schedule(uri) — отменяет предыдущий таймер для того же uri,
/// запускает новый. Через 300ms — публикует diagnostics из AnalysisCache.
/// На ошибку парсинга (Ast = null) — публикует одну диагностику «parse error».
///
/// Линтер (правила 1–35, <c>typedbsl.lint</c>) — вторым заходом: сначала
/// публикуются ошибки синтаксиса и типов (основной прогон), а lint-прогон
/// уходит в отдельный поток и публикуется поверх (объединённый список) —
/// редактор не ждёт линтер. Результат устаревшей версии документа не
/// публикуется.</summary>
public sealed class DiagnosticsHandler : IDisposable
{
    private const int DebounceMs = 300;

    private readonly DocumentStore _store;
    private readonly AnalysisCache _cache;
    private readonly ILanguageServerFacade _server;
    private readonly ProjectLoader _loader;
    private readonly TypedBslSettings _settings;
    private readonly ConcurrentDictionary<Uri, CancellationTokenSource> _pending = new();
    // Подпись последнего опубликованного набора ошибок загрузки по манифесту:
    // PublishDiagnostics идёт на каждое нажатие клавиши в любом открытом
    // модуле проекта, а один и тот же набор ошибок манифеста повторять незачем.
    private readonly ConcurrentDictionary<string, string> _manifestReported = new();
    // Линтер — по одному фоновому прогону на документ: повторный Schedule лишь
    // помечает, что нужен ещё один круг (догоняем последнюю версию документа).
    private readonly ConcurrentDictionary<Uri, byte> _lintRunning = new();
    private readonly ConcurrentDictionary<Uri, byte> _lintDirty = new();

    public DiagnosticsHandler(
        DocumentStore store, AnalysisCache cache, ILanguageServerFacade server,
        ProjectLoader loader, TypedBslSettings settings)
    {
        _store = store;
        _cache = cache;
        _server = server;
        _loader = loader;
        _settings = settings;
        // Манифест может измениться и без didSave по .tbsl (правка typedbsl.json,
        // `typedbsl --init` в терминале, git checkout): ProjectLoader перечитал
        // проект — значит TypeInfoProvider'ы (в них зашит старый ProjectContext)
        // и diagnostics открытых модулей устарели.
        _loader.ProjectReloaded += OnProjectReloaded;
        _settings.LintChanged += OnLintChanged;
    }

    private void OnProjectReloaded()
    {
        _cache.InvalidateAll();
        ScheduleAll();
    }

    /// <summary>Переключили <c>typedbsl.lint</c>: lint-кэш устарел, diagnostics
    /// всех открытых модулей переопубликовываются (с линтером или без).</summary>
    private void OnLintChanged()
    {
        _cache.InvalidateLintAll();
        ScheduleAll();
    }

    public void Schedule(Uri uri)
    {
        // Идущему фоновому lint-прогону — сигнал пересчитать документ после
        // текущего круга (второй параллельный анализ не запускаем).
        _lintDirty[uri] = 0;

        var newCts = new CancellationTokenSource();
        if (_pending.TryGetValue(uri, out var old))
        {
            old.Cancel();
            old.Dispose();
        }
        _pending[uri] = newCts;
        _ = RunAfterDebounceAsync(uri, newCts.Token);
    }

    /// <summary>Переопубликовать diagnostics для всех открытых документов.
    /// Вызывается на didSave — ProjectContext мог измениться, cross-module
    /// диагностики у всех модулей могли поменяться.</summary>
    public void ScheduleAll()
    {
        foreach (var uri in _store.AllUris())
            Schedule(uri);
    }

    private async Task RunAfterDebounceAsync(Uri uri, CancellationToken ct)
    {
        try
        {
            await Task.Delay(DebounceMs, ct);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        if (!_pending.TryGetValue(uri, out var current) || current.Token != ct)
            return;

        PublishDiagnostics(uri);
    }

    private void PublishDiagnostics(Uri uri)
    {
        var doc = _store.Get(uri);
        if (doc is null)
        {
            // Документ закрыт — фоновый lint ему больше не нужен.
            _lintDirty.TryRemove(uri, out _);
            return;
        }

        var project = _loader.GetProject(uri);
        var provider = doc.Ast is not null
            ? _cache.GetOrCreate(uri, doc, project)
            : null;

        // 1. Синтаксис и типы — публикуем сразу, не дожидаясь линтера.
        Publish(uri, MergeDiagnostics(doc, provider));
        PublishManifestDiagnostics(project);

        // 2. Линтер — вторым заходом, в отдельном потоке.
        if (_settings.Lint && doc.Ast is not null)
            StartLint(uri);
        else
            _lintDirty.TryRemove(uri, out _);
    }

    /// <summary>
    /// Запустить фоновый lint-прогон документа, если он ещё не идёт. Повторные
    /// вызовы (новые версии документа) не запускают второй параллельный анализ:
    /// <see cref="RunLint"/> догоняет последнюю версию по
    /// <see cref="_lintDirty"/>.
    /// </summary>
    private void StartLint(Uri uri)
    {
        if (!_lintRunning.TryAdd(uri, 0)) return;
        _ = Task.Run(() => RunLint(uri));
    }

    /// <summary>
    /// Фоновый lint-прогон (<see cref="Task.Run(Action)"/>): считается в
    /// отдельном потоке и публикуется поверх основных diagnostics (объединённый
    /// список — <c>publishDiagnostics</c> заменяет набор для URI целиком), и
    /// только для актуальной версии документа. Если за время расчёта документ
    /// изменился — ещё один круг (результат устаревшей версии не публикуется).
    /// </summary>
    private void RunLint(Uri uri)
    {
        try
        {
            do
            {
                _lintDirty.TryRemove(uri, out _);
                var doc = _store.Get(uri);
                if (doc is null || doc.Ast is null || !_settings.Lint) return;

                IReadOnlyList<BslDiagnostic> lint;
                try
                {
                    lint = _cache.GetLintDiagnostics(uri, doc, _loader.GetProject(uri));
                }
                catch (Exception ex)
                {
                    // Фоновый линтер не должен ронять сервер.
                    LspLog.Write("DiagnosticsHandler", $"линтер: {ex.GetType().Name}: {ex.Message}");
                    return;
                }

                if (!_settings.Lint) return;
                var current = _store.Get(uri);
                if (current is null || current.Ast is null) return;

                if (current.Version == doc.Version)
                {
                    var provider = _cache.GetOrCreate(uri, current, _loader.GetProject(uri));
                    var diagnostics = new List<BslDiagnostic>(MergeDiagnostics(current, provider));
                    var parseErrorLines = current.ParseErrors.Select(e => e.Line).ToHashSet();
                    // P4-21c: lint-правила на недописанном хвосте — тоже шум.
                    var tailFrom = IncompleteTailStartLine(current.Source);
                    foreach (var d in lint)
                        if (!parseErrorLines.Contains(d.Span.Line)
                            && (tailFrom == 0 || d.Span.Line < tailFrom))
                            diagnostics.Add(d);
                    Publish(uri, diagnostics);
                }
            }
            while (_lintDirty.TryRemove(uri, out _));
        }
        finally
        {
            _lintRunning.TryRemove(uri, out _);
            // Гонка: Schedule мог прийти между проверкой условия и снятием флага —
            // тогда догоняющий прогон нужно запустить заново.
            if (_lintDirty.TryRemove(uri, out _)) StartLint(uri);
        }
    }

    private void Publish(Uri uri, IReadOnlyList<BslDiagnostic> diagnostics)
    {
        var protocolDiags = diagnostics
            .Where(d => d.Span != BslSpan.None)
            .Select(d => ToProtocolDiagnostic(d, new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
                new Position(d.Span.Line - 1, d.Span.Column),
                new Position(d.Span.EndLine - 1, d.Span.EndColumn))))
            .ToList();

        _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = DocumentUri.From(uri),
            Diagnostics = protocolDiags,
        });
    }

    /// <summary>
    /// Ошибки загрузки проекта (<see cref="ProjectContext.LoadDiagnostics"/>:
    /// битый или несовместимый <c>typedbsl.json</c>, ошибка разбора модуля) —
    /// на сам манифест. В модулях их не показать (спана нет, а модуль может
    /// быть и вовсе не открыт), и без этого молча пустой проект в редакторе
    /// неотличим от проекта без ошибок. Набор публикуется на каждое
    /// различие с предыдущим: <c>publishDiagnostics</c> для манифеста идёт не
    /// на каждое изменение открытого модуля, а исправленный манифест гасит
    /// прежние ошибки пустым списком.
    /// </summary>
    private void PublishManifestDiagnostics(ProjectContext? project)
    {
        if (project is null) return;   // single-file режим: манифеста нет
        var manifestPath = Path.GetFullPath(Path.Combine(project.ManifestDirectory, "typedbsl.json"));
        if (ShouldPublishManifest(_manifestReported, manifestPath, project.LoadDiagnostics))
            PublishDiagnosticsForPath(manifestPath, project.LoadDiagnostics);
    }

    /// <summary>
    /// Нужно ли публиковать diagnostics загрузки по манифесту: <c>true</c> — набор
    /// отличается от последнего опубликованного (или манифест был с ошибками,
    /// а теперь чист — тогда публикуется пустой список, гасящий прежние).
    /// Один и тот же набор на каждое нажатие клавиши в открытом модуле проекта не
    /// повторяется.
    /// </summary>
    public static bool ShouldPublishManifest(
        ConcurrentDictionary<string, string> reported, string manifestPath,
        IReadOnlyList<BslDiagnostic> diagnostics)
    {
        if (diagnostics.Count == 0)
            return reported.TryRemove(manifestPath, out _);

        var signature = string.Join("\n", diagnostics.Select(d => $"{d.Severity}:{d.Message}"));
        if (reported.TryGetValue(manifestPath, out var previous) && previous == signature)
            return false;

        reported[manifestPath] = signature;
        return true;
    }

    /// <summary>
    /// Манифест изменили на диске (<c>workspace/didChangeWatchedFiles</c>, см.
    /// <see cref="WatchedFilesHandler"/>): перечитать проект и показать ошибки
    /// загрузки на самом <c>typedbsl.json</c>. Нужно отдельно от
    /// <see cref="PublishManifestDiagnostics"/>, потому что в проекте может не
    /// быть ни одного открытого модуля — тогда diagnostics публиковать некому.
    /// Манифеста нет (удалён) — снимаем прежние ошибки.
    /// </summary>
    public void PublishManifestDiagnosticsFor(string manifestPath)
    {
        var full = Path.GetFullPath(manifestPath);
        var project = File.Exists(full) ? _loader.GetProjectByManifest(full) : null;
        if (project is null)
        {
            if (ShouldPublishManifest(_manifestReported, full, Array.Empty<BslDiagnostic>()))
                PublishDiagnosticsForPath(full, Array.Empty<BslDiagnostic>());
            return;
        }
        PublishManifestDiagnostics(project);
    }

    private void PublishDiagnosticsForPath(string path, IReadOnlyList<BslDiagnostic> diagnostics)
    {
        // Диагностики загрузки — без спана: подсвечиваем начало манифеста
        // (весь файл не подсвечиваем — правят-то обычно одно поле).
        var start = new OmniSharp.Extensions.LanguageServer.Protocol.Models.Range(
            new Position(0, 0), new Position(0, 1));
        _server.TextDocument.PublishDiagnostics(new PublishDiagnosticsParams
        {
            Uri = DocumentUri.From(new Uri(path)),
            Diagnostics = diagnostics.Select(d => ToProtocolDiagnostic(d, start)).ToList(),
        });
    }

    public static OmniSharp.Extensions.LanguageServer.Protocol.Models.Diagnostic ToProtocolDiagnostic(
        BslDiagnostic d, OmniSharp.Extensions.LanguageServer.Protocol.Models.Range range)
        => new()
        {
            Range = range,
            Severity = d.Severity == BslSeverity.Error
                ? OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Error
                : OmniSharp.Extensions.LanguageServer.Protocol.Models.DiagnosticSeverity.Warning,
            Message = d.Message,
            Source = "typedbsl",
            Code = d.Code is null ? (DiagnosticCode?)null : new DiagnosticCode(d.Code),
            CodeDescription = d.Code is null
                ? null
                : new CodeDescription { Href = new Uri(DiagnosticCodes.DocumentationUrlFor(d.Code)) },
        };

    /// <summary>
    /// P5-22: объединить parse errors и semantic errors. Semantic errors
    /// на строках с parse error фильтруются (артефакт recovery).
    ///
    /// P4-21c: пока документ недописан в конце (пользователь печатает),
    /// диагностики «хвоста» не публикуются — см. <see cref="IncompleteTailStartLine"/>.
    /// </summary>
    public static IReadOnlyList<BslDiagnostic> MergeDiagnostics(
        DocumentStore.Entry doc, TypeInfoProvider? provider)
    {
        var tailFrom = IncompleteTailStartLine(doc.Source);

        var result = new List<BslDiagnostic>();
        foreach (var err in doc.ParseErrors)
        {
            if (tailFrom > 0 && err.Line >= tailFrom) continue;
            result.Add(new BslDiagnostic(
                new BslSpan(err.Line, err.Column, err.Line, err.Column + 1),
                err.Message,
                BslSeverity.Error, DiagnosticCodes.SyntaxError));
        }
        if (provider is not null)
        {
            var parseErrorLines = doc.ParseErrors.Select(e => e.Line).ToHashSet();
            foreach (var d in provider.Diagnostics)
            {
                if (parseErrorLines.Contains(d.Span.Line)) continue;
                if (tailFrom > 0 && d.Span.Line >= tailFrom) continue;
                result.Add(d);
            }
        }
        return result;
    }

    /// <summary>
    /// Закрывающие конструкции: строка из них не мешает считать хвост документа
    /// недописанным (пользователь печатает строку <b>выше</b> последнего
    /// <c>КонецПроцедуры</c>, а сам он уже набран).
    /// </summary>
    private static readonly string[] ClosingKeywords =
    {
        "КонецПроцедуры", "КонецФункции", "КонецЕсли", "КонецЦикла", "КонецПопытки",
        "КонецОбласти", "КонецЗаписи", "#КонецОбласти",
        "EndProcedure", "EndFunction", "EndIf", "EndDo", "EndTry", "EndRegion",
    };

    /// <summary>
    /// P4-21c: с какой строки (1-based) начинается недописанный хвост документа;
    /// <c>0</c> — хвоста нет (последняя строка с кодом компилируется).
    ///
    /// Эвристика «неполная последняя строка»: ищем последнюю непустую строку,
    /// которая не является закрывающим ключевым словом. Если она недописана —
    /// висячая точка/скобка/запятая, оператор в конце строки или незакрытая
    /// кавычка, — всё от неё до конца документа считается «в работе»: парсер
    /// сообщает об ошибке в конце файла или на ближайшем <c>КонецПроцедуры</c>,
    /// и красная строка дёргалась бы на каждое нажатие клавиши. Такие диагностики
    /// (<see cref="MergeDiagnostics"/>) не публикуются.
    ///
    /// Ошибочный код в конце документа не прячется: <c>Х = 5 + "abc"</c> и
    /// <c>Х = НетФункции();</c> — строки законченные, диагностики как обычно.
    /// </summary>
    public static int IncompleteTailStartLine(string source)
    {
        var lines = source.Split('\n');
        var i = lines.Length - 1;
        while (i >= 0 && (IsBlankLine(lines[i]) || IsClosingLine(lines[i])))
            i--;
        if (i < 0) return 0;
        return LooksIncomplete(lines[i]) ? i + 1 : 0;
    }

    private static bool IsBlankLine(string line) => line.Trim().Length == 0;

    private static bool IsClosingLine(string line)
    {
        var t = line.Trim().TrimEnd(';').Trim();
        return ClosingKeywords.Any(k => t.Equals(k, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Строка «недописана»: выражение в ней заведомо продолжается на следующей
    /// строке. Незакрытая кавычка — считаем до начала комментария <c>//</c>
    /// (внутри строки он — её часть); оператор в конце — <c>.</c> <c>(</c> <c>,</c>
    /// <c>=</c> <c>+</c> <c>-</c> <c>*</c> <c>/</c>.
    /// </summary>
    private static bool LooksIncomplete(string line)
    {
        var t = line.TrimEnd();
        if (t.Length == 0) return false;

        var inString = false;
        for (var i = 0; i < t.Length; i++)
        {
            if (t[i] == '"') inString = !inString;
            else if (!inString && t[i] == '/' && i + 1 < t.Length && t[i + 1] == '/') break;
        }
        if (inString) return true;

        return t[^1] is '.' or '(' or ',' or '=' or '+' or '-' or '*' or '/';
    }

    public void Dispose()
    {
        _settings.LintChanged -= OnLintChanged;
        _loader.ProjectReloaded -= OnProjectReloaded;
        foreach (var cts in _pending.Values) { cts.Cancel(); cts.Dispose(); }
        _pending.Clear();
        _lintDirty.Clear();
    }
}
