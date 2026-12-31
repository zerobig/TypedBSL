using System.Diagnostics;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Lowering;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Compilation;

public sealed class CompilationPipeline
{
    private readonly IReadOnlyList<IAstPass> _passes;

    public CompilationPipeline(IEnumerable<IAstPass> passes)
        => _passes = passes.ToList();

    /// <summary>
    /// Пайплайн по умолчанию. <c>SemanticRecheckPass</c> намеренно НЕ включён:
    /// lowering-проходы по дизайну теряют типовую информацию (литералы → вызовы
    /// helper'ов с <c>Unknown</c>, generic → специализации без <c>TypeVar</c>),
    /// и повторная семантика на lowered AST даёт ложные срабатывания.
    /// Recheck доступен через <see cref="CreateWithRecheck"/> для отладки самого
    /// компилятора.
    /// </summary>
    public static CompilationPipeline CreateDefault() => new(BuildPasses(lint: false));

    /// <summary>
    /// Пайплайн с lint-проверками корректности (P4-14): неиспользуемый
    /// generic-параметр, функция без аннотации возврата, объявленный тип
    /// возврата без <c>Возврат</c>. Опционально — не в <see cref="CreateDefault"/>,
    /// чтобы не ломать существующий (пермиссивный) код.
    /// </summary>
    public static CompilationPipeline CreateWithLint() => new(BuildPasses(lint: true));

    /// <summary>
    /// Debug-вариант: добавляет <c>SemanticRecheckPass</c> в конец. Диагностики
    /// будут содержать ложные срабатывания на generic и на lowering-выхлопе —
    /// включать только осознанно, при разработке lowering-проходов.
    /// </summary>
    public static CompilationPipeline CreateWithRecheck()
        => new(BuildPasses(lint: false).Append(new SemanticRecheckPass()).ToArray());

    /// <summary>
    /// P4-16: единый список per-module проходов для однофайлового и проектного
    /// (<see cref="ProjectPipeline"/>) режимов — раньше списки были двумя
    /// копиями и разошлись.
    ///
    /// Режимы различаются только окружением, а не составом проходов:
    ///   - <see cref="ProjectContext"/> (символы проекта, метаданные) лежит в
    ///     <see cref="PassContext.Project"/>, поэтому <see cref="SemanticAnalyzePass"/>
    ///     один и тот же;
    ///   - control comments (<c>//@module-name</c>, <c>//@module-type</c>) в
    ///     проектном режиме не применяются (<c>controlComments: false</c>):
    ///     тип модуля задан манифестом, а имя уже проставил
    ///     <c>LoadProjectPass</c> (см. P4-15) — иначе они бы дублировались.
    /// </summary>
    internal static IAstPass[] BuildPasses(bool lint, bool controlComments = true)
    {
        var passes = new List<IAstPass>
        {
            new CommentCapturePass(),
        };
        if (controlComments)
            passes.Add(new ControlCommentApplyPass());
        // BSL-совместимость экспортного API: функция-значение в сигнатуре
        // экспортной функции из обычного BSL не вызывается (R1) — предупреждаем
        // автора библиотеки. Идёт всегда, не только с --lint.
        passes.Add(new BslApiLintPass());
        // P4-14g: правило 33 (bsldoc экспортных методов) — до RecordDesugarPass:
        // методы Рекорда ещё лежат в Records, а не развёрнуты в helper-функции.
        if (lint)
            passes.Add(new BsldocLintPass());
        passes.AddRange(new IAstPass[]
        {
            new LetDesugarPass(),
            new UfcsDesugarPass(),
            // P-6: Self-тип Record'а (`ЭтотТип`) → имя самого Record'а. До
            // RecordDesugarPass: helper метода получает уже подставленные типы.
            new SelfTypeSubstitutePass(),
            new RecordDesugarPass(),
            new ResolveModuleContextPass(),
            new SemanticAnalyzePass(lint: lint),
            new RecordAliasMaterializePass(),
            new MatchDesugarPass(),
            new RecordResolvePass(),
            new ContextValidatePass(),
            new RecordMethodCallDesugarPass(),
            new EscapeAnalysisPass(),
            new InlineArrayDesugarPass(),
            new InlineStructDesugarPass(),
            // P3-21: `А ?? Б` и `Х?.Член` → `?(... <> Неопределено, ..., ...)`
            // (сложная левая часть — один раз через пролог-переменную).
            new NullSafeDesugarPass(),
            new FunctionReferencePass(),
            new DefunctionalizePass(),
            new LambdaMaterializerPass(),
            new RewriteHoFBodiesPass(),
            // Последним: диспетчеры собираются по арностям, а они известны только
            // после RewriteHoFBodies (и RecordMethodCallDesugar до него).
            new DispatcherEmitPass(),
        });
        return passes.ToArray();
    }

    /// <param name="timings">P3-19: куда складывать замеры времени по проходам.
    /// <c>null</c> — не мерить (обычный путь).</param>
    /// <param name="declarationsOnly">модуль — только объявления (<c>.d.tbsl</c>):
    /// lint применяет правила уровня сигнатур и bsldoc, но не правила про тела.</param>
    public PipelineResult Run(
        ModuleAst module,
        bool isStrict = false,
        ModuleKind moduleKind = ModuleKind.Server,
        string? sourceText = null,
        ProjectContext? project = null,
        string? dispatcherModuleName = null,
        PipelineTimings? timings = null,
        bool declarationsOnly = false)
    {
        var ctx = new PassContext(
            isStrict, moduleKind, sourceText, project, dispatcherModuleName, declarationsOnly);
        var allDiagnostics = new List<Diagnostic>();
        var current = module;

        foreach (var pass in _passes)
        {
            // Ф2: если уже есть Error и это lowering-пасс — пропускаем.
            // Семантические ошибки собраны, lowering бесполезен (AST в
            // промежуточном состоянии, даст false positives или упадёт).
            if (allDiagnostics.Any(d => d.Severity == DiagnosticSeverity.Error)
                && pass is ILoweringPass)
                continue;

            PassResult result;
            var sw = timings is null ? null : Stopwatch.StartNew();
            try
            {
                result = pass.Run(current, ctx);
            }
            catch (Exception ex)
            {
                allDiagnostics.Add(new Diagnostic(
                    SourceSpan.None,
                    $"[internal] Pass '{pass.Name}' threw {ex.GetType().Name}: {ex.Message}",
                    DiagnosticSeverity.Error, DiagnosticCodes.InternalError));
                // Не break: продолжаем остальные pass'ы (lowering пропустится
                // из-за Error, но семантические — соберут больше diagnostics).
                continue;
            }
            finally
            {
                if (sw is not null) timings!.Add(pass.Name, sw.ElapsedMilliseconds);
            }

            allDiagnostics.AddRange(result.Diagnostics);
            current = result.Module;
            // Ф2: НЕ break на Error. Все non-lowering pass'ы прогоняются,
            // чтобы накопить все diagnostics за один прогон.
        }

        return new PipelineResult(
            current,
            allDiagnostics,
            ctx.ModuleKind,
            ctx.Get<CommentAttachments>() ?? CommentAttachments.Empty);
    }
}
