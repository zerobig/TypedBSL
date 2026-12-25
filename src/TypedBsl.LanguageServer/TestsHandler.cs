using MediatR;
using OmniSharp.Extensions.JsonRpc;
using OmniSharp.Extensions.LanguageServer.Protocol.Models;
using TypedBsl.Testing;
using Range = OmniSharp.Extensions.LanguageServer.Protocol.Models.Range;

namespace TypedBsl.LanguageServer;

// ───────────── DTO кастомных запросов typedbsl/tests/* ─────────────
//
// Test Explorer в VS Code не умеет запускать BSL сам: расширение спрашивает
// у сервера список тестов и просит прогнать выбранное. Оба запроса — обычные
// JSON-RPC (Newtonsoft, поля в camelCase), не входящие в LSP-стандарт.

/// <summary>Параметры <c>typedbsl/tests/list</c>.</summary>
[Method("typedbsl/tests/list")]
public sealed class TestsListParams : IRequest<TestsListResult>
{
    /// <summary>
    /// Манифесты проектов (абсолютные пути к <c>typedbsl.json</c>). Пусто —
    /// берутся корни рабочей области, узнанные сервером из открытых документов.
    /// </summary>
    public List<string>? Manifests { get; set; }
}

/// <summary>Ответ <c>typedbsl/tests/list</c>: наборы с кейсами и позициями в исходнике.</summary>
public sealed class TestsListResult
{
    public List<TestSuiteDto> Suites { get; set; } = new();
    public List<string> Errors { get; set; } = new();
}

/// <summary>Набор кейсов — один <c>Тесты.Набор("...")</c> модуля-набора.</summary>
public sealed class TestSuiteDto
{
    public string Name { get; set; } = "";
    public string Module { get; set; } = "";
    public string File { get; set; } = "";
    /// <summary>Имя проекта (поле <c>name</c> манифеста, иначе имя каталога) — группа в дереве Test Explorer.</summary>
    public string Project { get; set; } = "";
    /// <summary>Манифест проекта (<c>typedbsl.json</c>) — параметр <c>typedbsl/tests/run</c>.</summary>
    public string Manifest { get; set; } = "";
    public Range Range { get; set; } = new(new Position(0, 0), new Position(0, 0));
    public List<TestCaseDto> Cases { get; set; } = new();
}

/// <summary>Кейс: имя и позиция вызова <c>Тесты.Кейс("...", …)</c>.</summary>
public sealed class TestCaseDto
{
    public string Name { get; set; } = "";
    public Range Range { get; set; } = new(new Position(0, 0), new Position(0, 0));
}

/// <summary>Параметры <c>typedbsl/tests/run</c>: что прогнать.</summary>
[Method("typedbsl/tests/run")]
public sealed class TestsRunParams : IRequest<TestsRunResult>
{
    /// <summary>Манифест проекта (абсолютный путь к <c>typedbsl.json</c>).</summary>
    public string Manifest { get; set; } = "";

    /// <summary>Имя набора (<c>Тесты.Набор("...")</c>); <c>null</c> — все наборы.</summary>
    public string? Suite { get; set; }

    /// <summary>Имя кейса; <c>null</c> — все кейсы набора.</summary>
    public string? Case { get; set; }
}

/// <summary>Ответ <c>typedbsl/tests/run</c>.</summary>
public sealed class TestsRunResult
{
    /// <summary><c>ok</c> | <c>testFailure</c> | <c>compileError</c> | <c>runError</c>.</summary>
    public string Status { get; set; } = "ok";
    public List<TestRunCaseDto> Cases { get; set; } = new();
    public List<string> Errors { get; set; } = new();
    public List<string> Output { get; set; } = new();
    public List<TestRunDiagnosticDto> Diagnostics { get; set; } = new();
}

/// <summary>Результат одного кейса.</summary>
public sealed class TestRunCaseDto
{
    public string Suite { get; set; } = "";
    public string Case { get; set; } = "";
    public bool Passed { get; set; }

    /// <summary>
    /// Кейс пропущен (<c>Тесты.Пропустить</c>): в Test Explorer он помечается
    /// серым, а не красным. <see cref="Passed"/> при этом <c>false</c>.
    /// </summary>
    public bool Skipped { get; set; }

    /// <summary>Текст провала или причина пропуска.</summary>
    public string Message { get; set; } = "";
}

/// <summary>Диагностика компилятора, помешавшая прогону.</summary>
public sealed class TestRunDiagnosticDto
{
    public int Line { get; set; }
    public int Column { get; set; }
    public string Severity { get; set; } = "error";
    public string Message { get; set; } = "";
}

// ───────────── Хендлеры ─────────────

/// <summary>
/// <c>typedbsl/tests/list</c>: статический список наборов и кейсов проекта —
/// по AST, без компиляции и запуска. Позиции — для «Go to test» в Test Explorer.
/// </summary>
public sealed class TestsListHandler : IJsonRpcRequestHandler<TestsListParams, TestsListResult>
{
    private readonly ProjectLoader _loader;
    private readonly WorkspaceState _workspace;

    public TestsListHandler(ProjectLoader loader, WorkspaceState workspace)
    {
        _loader = loader;
        _workspace = workspace;
    }

    public Task<TestsListResult> Handle(TestsListParams request, CancellationToken cancellationToken)
    {
        var result = new TestsListResult();
        foreach (var manifest in Manifests(request))
        {
            var context = _loader.GetProjectByManifest(manifest);
            if (context is null)
            {
                result.Errors.Add($"Проект не загрузился: {manifest}");
                continue;
            }

            foreach (var suite in TestDiscovery.FindSuites(context))
            {
                var dto = new TestSuiteDto
                {
                    Name = suite.Suite,
                    Module = suite.Module,
                    File = Path.GetFullPath(suite.FilePath),
                    Project = context.ProjectName,
                    Manifest = Path.GetFullPath(manifest),
                    Range = LspNavigation.ToRange(suite.Span),
                };
                foreach (var testCase in suite.Cases)
                {
                    dto.Cases.Add(new TestCaseDto
                    {
                        Name = testCase.Case,
                        Range = LspNavigation.ToRange(testCase.Span),
                    });
                }
                result.Suites.Add(dto);
            }
        }
        return Task.FromResult(result);
    }

    private IEnumerable<string> Manifests(TestsListParams request)
    {
        if (request.Manifests is { Count: > 0 })
            return request.Manifests.Where(m => !string.IsNullOrWhiteSpace(m));

        // Явного списка нет — все проекты окна, о которых знает сервер
        // (initializationOptions.projects от клиента + открытые документы +
        // события watcher'а по typedbsl.json).
        return _workspace.Manifests;
    }
}

/// <summary>
/// <c>typedbsl/tests/run</c>: компиляция проекта с тестовым фреймворком и прогон
/// сценариев OneScript — тот же конвейер, что у <c>typedbsl test</c>
/// (<see cref="TestProjectRunner"/>). Прогон долгий, поэтому уходит с потока
/// обработки запроса; отмена запроса убивает процесс <c>oscript</c>.
/// </summary>
public sealed class TestsRunHandler : IJsonRpcRequestHandler<TestsRunParams, TestsRunResult>
{
    private readonly TypedBslSettings _settings;

    public TestsRunHandler(TypedBslSettings settings)
    {
        _settings = settings;
    }

    public async Task<TestsRunResult> Handle(TestsRunParams request, CancellationToken cancellationToken)
    {
        var options = new TestRunSettings
        {
            // Те же режимы, что у диагностик редактора: тесты проверяют тот же
            // BSL, что и подсветка ошибок в файле.
            Strict = _settings.Strict,
            Lint = _settings.Lint,
            OscriptPath = _settings.OscriptPath,
            FilterSuite = string.IsNullOrEmpty(request.Suite) ? null : request.Suite,
            FilterCase = string.IsNullOrEmpty(request.Case) ? null : request.Case,
            Timeout = TimeSpan.FromMinutes(5),
        };

        TestProjectRun run;
        try
        {
            run = await Task.Run(
                () => TestProjectRunner.Run(request.Manifest, options, cancellationToken),
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return new TestsRunResult
            {
                Status = "runError",
                Errors = { "Прогон отменён." },
            };
        }

        return ToResult(run);
    }

    private static TestsRunResult ToResult(TestProjectRun run)
    {
        var result = new TestsRunResult
        {
            Status = run.Status switch
            {
                TestProjectRunStatus.Ok => "ok",
                TestProjectRunStatus.TestFailure => "testFailure",
                TestProjectRunStatus.CompileError => "compileError",
                _ => "runError",
            },
        };

        result.Errors.AddRange(run.Errors);
        foreach (var d in run.Diagnostics)
        {
            // Предупреждения (lint, bsldoc) прогону не мешают и в дерево тестов
            // не выводятся — в ответ идут только ошибки.
            if (d.Severity != TypedBsl.Compiler.Semantics.DiagnosticSeverity.Error) continue;
            result.Diagnostics.Add(new TestRunDiagnosticDto
            {
                Line = d.Span.Line,
                Column = d.Span.Column,
                Severity = d.Severity.ToString().ToLowerInvariant(),
                Message = d.Message,
            });
        }

        foreach (var script in run.Scripts)
        {
            result.Output.AddRange(script.Output);
            foreach (var outcome in script.Report.Cases)
            {
                result.Cases.Add(new TestRunCaseDto
                {
                    Suite = outcome.Suite,
                    Case = outcome.Case,
                    Passed = outcome.Status == TestCaseStatus.Passed,
                    Skipped = outcome.Status == TestCaseStatus.Skipped,
                    Message = outcome.Message,
                });
            }
            if (!script.Passed && !script.Report.Completed)
            {
                // Сценарий умер до итоговой строки (ошибка компиляции уже
                // разобрана выше, остаётся — исключение в коде теста или таймаут).
                result.Errors.Add(script.TimedOut
                    ? $"{script.ScriptName}: превышено время ожидания ({script.ExitCode})."
                    : $"{script.ScriptName}: сценарий завершился с кодом {script.ExitCode} без итога.");
            }
        }

        return result;
    }
}
