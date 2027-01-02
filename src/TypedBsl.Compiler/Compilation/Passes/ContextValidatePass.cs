using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.Compiler.Compilation.Passes;

/// <summary>
/// Проверка правил контекста 1С. Покрывает те правила, которые верны
/// для всех типов модулей; не полагается на знание конкретного типа модуля.
///
/// Запрещено:
///   Server → Client, ServerNoContext → Client   (на сервере нет клиента)
///   ServerNoContext → Server                     (нет контекста формы)
///   ClientOnServerNoContext → Server, → Client   (нет ни того, ни другого)
///   Ждать в ServerNoContext / ClientOnServerNoContext
///   ЭтотОбъект в ServerNoContext / ClientOnServerNoContext
///   Переменные модуля (`Перем`) в общих модулях  (платформа их не примет:
///     общий модуль в 1С без состояния; сюда же попадает `let` верхнего уровня)
///
/// Не проверяем (не ловим):
///   Client → Server — легально в модуле формы (RPC), нелегально в
///     клиентском общем модуле. Различие — отдельная тема (знание типа
///     модуля в --module-type, которое мы пока не разворачиваем).
///   Server → ClientOnServerNoContext — по факту легально (на сервере
///     вызывается без контекста).
/// </summary>
public sealed class ContextValidatePass : IAstPass
{
    public string Name => "Context Validate";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        var result = new ContextValidator(module, context.ModuleKind, ObjectKind(context, module)).Run();
        if (result.Diagnostics.Count == 0)
            return result;
        // Подавляются только диагностики с кодом правила (сейчас это
        // `module-var-in-common-module`): ошибки контекста кода не имеют и
        // остаются как есть. Нужно общим модулям, которые исполняет не 1С, а
        // OneScript (`Тесты.tbsl` — там переменные модуля законны).
        return new PassResult(
            result.Module, LintSuppressions.Filter(result.Diagnostics, context.SourceText));
    }

    /// <summary>
    /// P-15/P-16: вид объекта метаданных — для текста диагностики («в модуле
    /// объекта справочника», «в модуле менеджера документа»). Из манифеста
    /// проекта (<c>ModuleInfo.MetadataObjectKind</c>). <c>null</c> — модуль не
    /// объектный либо вид не известен.
    /// </summary>
    private static MetadataKind? ObjectKind(PassContext context, ModuleAst module)
    {
        if (!context.ModuleKind.IsMetadataObjectModule()) return null;
        if (context.Project is null) return null;
        if (module.ModuleName is not { Length: > 0 } name) return null;
        return context.Project.ByName.TryGetValue(name, out var info)
            ? info.MetadataObjectKind
            : null;
    }
}

internal sealed class ContextValidator
{
    private readonly ModuleAst _module;
    private readonly ModuleKind _kind;
    private readonly MetadataKind? _objectKind;
    private readonly Dictionary<string, MethodContext> _funcContexts
        = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<Diagnostic> _diagnostics = new();
    private MethodContext _currentContext = MethodContext.Server;

    public ContextValidator(ModuleAst module, ModuleKind kind, MetadataKind? objectKind = null)
    {
        _module = module;
        _kind = kind;
        _objectKind = objectKind;
    }

    public PassResult Run()
    {
        var kind = _kind;

        // В общих модулях и модуле объекта обработки разрешён ровно один контекст
        // (виды без директив: &НаКлиенте/&НаСервереБезКонтекста платформа в них не примет).
        if (!kind.EmitsDirectives())
        {
            var allowed = kind.DefaultContext();
            foreach (var f in _module.Declarations)
            {
                if (!kind.IsContextAllowed(f.Context))
                {
                    Error(f.Span,
                        $"Контекст {ContextName(f.Context)} недопустим в " +
                        $"{ModuleKindName(kind)}: разрешён только {ContextName(allowed)}.",
                        DiagnosticCodes.DirectiveNotAllowed);
                }
            }
        }

        // Переменные модуля в общих модулях. Общий модуль в 1С без состояния:
        // `Перем` там не пройдёт проверку модуля на платформе — значит, и в
        // TypedBSL это ошибка компиляции. Ловим и `let` верхнего уровня: он
        // разворачивается в такую же переменную модуля (LetDesugarPass).
        // Код правила — чтобы ошибку можно было осознанно подавить там, где
        // модуль живёт не в 1С, а в OneScript (тестовый фреймворк, `Тесты.tbsl`).
        if (kind is ModuleKind.ServerCommon or ModuleKind.ClientCommon)
        {
            foreach (var v in _module.Variables)
                Error(v.Span, ModuleVarInCommonMessage(v.Name, kind),
                    LintRuleCodes.ModuleVarInCommonModule);
        }

        foreach (var f in _module.Declarations) _funcContexts[f.Name] = f.Context;

        foreach (var f in _module.Declarations)
        {
            _currentContext = f.Context;
            CheckContextRestrictions(f);
            CheckAwaitOutsideAsync(f.Body, f.IsAsync);
            CheckBlock(f.Body);
        }

        _currentContext = _module.DefaultContext;
        CheckAwaitOutsideAsync(_module.TopLevelStatements, false);
        CheckBlock(_module.TopLevelStatements);

        return new PassResult(_module, _diagnostics.ToArray());
    }

    // ───────────── context-specific restrictions ─────────────

    private void CheckContextRestrictions(FuncDeclAst f)
    {
        if (!IsNoContext(f.Context)) return;

        // Ждать в no-context — нельзя (нет асинхронного контекста выполнения).
        // Обходим тело отдельно, чтобы поймать все WaitExprAst и WaitStmtAst.
        CheckNoContextRestrictions(f.Body, f.Context);
    }

    /// <summary>
    /// P4-19: обход — через общий <see cref="AstQuery.ChildrenOf"/> (как в LSP и
    /// <c>RuntimeIntrinsicDetector</c>): своих switch'ей по видам операторов и
    /// выражений больше нет. Заодно закрылись дыры прежних обходов: вложенный
    /// <c>Ждать</c> в операнде <c>Ждать …;</c>, <c>Выбор</c> и block-лямбды.
    /// </summary>
    private void CheckNoContextRestrictions(AstNode node, MethodContext ctx)
    {
        switch (node)
        {
            case WaitStmtAst ws:
                Error(ws.Span, WaitNotSupported(ctx), DiagnosticCodes.WaitNotSupported);
                break;
            case WaitExprAst w:
                Error(w.Span, WaitNotSupported(ctx), DiagnosticCodes.WaitNotSupported);
                break;
            case IdentifierExprAst id
                when id.Name.Equals("ЭтотОбъект", StringComparison.OrdinalIgnoreCase):
                Error(id.Span,
                    $"'ЭтотОбъект' недоступен в контексте {ContextName(ctx)}: " +
                    "контекст формы отсутствует.",
                    DiagnosticCodes.ThisObjectUnavailable);
                break;
        }

        foreach (var child in AstQuery.ChildrenOf(node))
            CheckNoContextRestrictions(child, ctx);
    }

    private static string WaitNotSupported(MethodContext ctx)
        => $"'Ждать' не поддерживается в контексте {ContextName(ctx)}: " +
           "в этом контексте нет асинхронного выполнения.";

    /// <summary>
    /// P3-1: <c>Ждать</c> вне <c>Асинх</c>-метода (и в модульном коде). Лексер
    /// теперь всегда выдаёт AWAIT_KEYWORD, поэтому такой код разбирается — и
    /// получает внятную диагностику вместо прежнего «Пропущен символ ';' между
    /// операторами». Для no-context контекстов сработает ещё и
    /// <see cref="CheckNoContextRestrictions"/> — там своё, более точное сообщение.
    /// </summary>
    private void CheckAwaitOutsideAsync(AstNode node, bool isAsync)
    {
        if (!isAsync)
        {
            switch (node)
            {
                case WaitStmtAst ws:
                    Error(ws.Span, AwaitOutsideAsyncMessage, DiagnosticCodes.AwaitOutsideAsync);
                    break;
                case WaitExprAst w:
                    Error(w.Span, AwaitOutsideAsyncMessage, DiagnosticCodes.AwaitOutsideAsync);
                    break;
            }
        }

        foreach (var child in AstQuery.ChildrenOf(node))
            CheckAwaitOutsideAsync(child, isAsync);
    }

    /// <summary>
    /// Переменная модуля в общем модуле: платформа такое не примет («общий модуль
    /// без состояния»), поэтому вместо `Перем` значение передают параметром —
    /// в том числе в <c>Вычислить</c>, которому видны параметры своей функции
    /// (см. главу 8 руководства, ручной диспетчер легаси-функций).
    /// </summary>
    private static string ModuleVarInCommonMessage(string name, ModuleKind kind)
        => $"Переменная модуля '{name}' недопустима в {CommonModuleKindName(kind)}: " +
           "1С не поддерживает переменные в общих модулях (общий модуль без состояния). " +
           "Храните значение в реквизите/структуре или передавайте параметром.";

    /// <summary>Вид общего модуля для диагностики (только <c>server-common/client-common</c>).</summary>
    private static string CommonModuleKindName(ModuleKind kind) => kind switch
    {
        ModuleKind.ServerCommon => "серверном общем модуле",
        ModuleKind.ClientCommon => "клиентском общем модуле",
        _ => "общем модуле",
    };

    private const string AwaitOutsideAsyncMessage =
        "'Ждать' допустим только в 'Асинх' методе: добавьте 'Асинх' к объявлению " +
        "метода (и его вызовам) или уберите 'Ждать'.";

    // ───────────── call-context checks ─────────────

    private void CheckBlock(BlockStmtAst block)
    {
        foreach (var s in block.Statements) CheckStmt(s);
    }

    /// <summary>
    /// P4-19: обход операторов/выражений — через общий <see cref="AstQuery.ChildrenOf"/>
    /// (как в LSP): своих switch'ей по всем видам операторов больше нет.
    /// </summary>
    private void CheckStmt(StmtAst stmt)
    {
        foreach (var child in AstQuery.ChildrenOf(stmt))
        {
            if (child is StmtAst inner) CheckStmt(inner);
            else if (child is ExprAst expr) CheckExpr(expr);
        }
    }

    private void CheckExpr(ExprAst expr)
    {
        if (expr is CallExprAst c) CheckCall(c);
        foreach (var child in AstQuery.ChildrenOf(expr))
            if (child is ExprAst inner) CheckExpr(inner);
    }

    private void CheckCall(CallExprAst c)
    {
        if (c.Target is not IdentifierExprAst id) return;
        if (!_funcContexts.TryGetValue(id.Name, out var calleeCtx)) return;
        if (IsCallAllowed(_currentContext, calleeCtx)) return;

        Error(c.Span,
            $"Нельзя вызвать '{id.Name}' ({ContextName(calleeCtx)}) " +
            $"из контекста {ContextName(_currentContext)}.",
            DiagnosticCodes.CrossContextCall);
    }

    // ───────────── compatibility table ─────────────

    private static bool IsCallAllowed(MethodContext caller, MethodContext callee)
    {
        // Тривиальные пары: вызывающий == вызываемый или вызываемый — no-context
        if (caller == callee) return true;
        if (callee == MethodContext.ServerNoContext) return true;
        if (callee == MethodContext.ClientOnServerNoContext) return true;

        return (caller, callee) switch
        {
            // Server / ServerNoContext не могут дотянуться до клиента
            (MethodContext.Server, MethodContext.Client) => false,
            (MethodContext.ServerNoContext, MethodContext.Client) => false,

            // ServerNoContext не имеет контекста формы, Server — имеет
            (MethodContext.ServerNoContext, MethodContext.Server) => false,

            // ClientOnServerNoContext выполняется без контекста где угодно,
            // значит не может дотянуться ни до клиента, ни до формы
            (MethodContext.ClientOnServerNoContext, MethodContext.Server) => false,
            (MethodContext.ClientOnServerNoContext, MethodContext.Client) => false,

            // Client → Server разрешено (RPC в модуле формы)
            _ => true,
        };
    }

    private static bool IsNoContext(MethodContext ctx)
        => ctx is MethodContext.ServerNoContext or MethodContext.ClientOnServerNoContext;

    private static string ContextName(MethodContext ctx) => ctx switch
    {
        MethodContext.Client => "&НаКлиенте",
        MethodContext.Server => "&НаСервере",
        MethodContext.ServerNoContext => "&НаСервереБезКонтекста",
        MethodContext.ClientOnServerNoContext => "&НаКлиентеНаСервереБезКонтекста",
        _ => "Unknown",
    };

    /// <summary>
    /// P-15/P-16: вид модуля в предложном падеже для диагностики. У модуля объекта
    /// вид берётся из <c>config-path</c> («модуле объекта справочника»); без вида —
    /// обработка, как в v0.8.0-beta.
    /// </summary>
    private string ModuleKindName(ModuleKind kind) => kind switch
    {
        ModuleKind.ObjectModule => "модуле объекта "
            + (_objectKind ?? MetadataKind.ByKind("DataProcessor")!).Genitive,
        ModuleKind.ManagerModule => "модуле менеджера " + (_objectKind?.Genitive ?? "1С"),
        // Модуль HTTP-сервиса: вид у него один — «модуле HTTP-сервиса».
        ModuleKind.HttpServiceModule => "модуле HTTP-сервиса",
        _ => CommonModuleKindName(kind),
    };

    private void Error(SourceSpan span, string message, string code)
        => _diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Error, code));

}
