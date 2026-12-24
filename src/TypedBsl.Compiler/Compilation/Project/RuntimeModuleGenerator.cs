using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Lowering;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Query;

namespace TypedBsl.Compiler.Compilation.Project;

/// <summary>
/// Собирает AST для <c>__typedbsl_runtime_server</c> и <c>__typedbsl_runtime_client</c>
/// из финальных AST модулей проекта.
///
/// Сканирует все <c>Экспорт</c>-функции с префиксом <c>__typedbsl_lambda_&lt;Module&gt;__</c>
/// в модулях <see cref="ModuleKind.ServerCommon"/> / <see cref="ModuleKind.ClientCommon"/>.
/// Модули формы и legacy <see cref="ModuleKind.Server"/> / <see cref="ModuleKind.Client"/>
/// не попадают в runtime — их лямбды и диспетчер локальные.
///
/// Диспетчеры — по арности вызова (<c>__typedbsl_invoke_&lt;N&gt;</c>, см.
/// <see cref="DispatcherAstBuilder"/>), поэтому потолка «не больше 5 параметров»
/// нет. Один диспетчер на (контекст, арность):
///   Функция __typedbsl_invoke_1(__lambda, __a_0 = Неопределено) Экспорт
///       __mod = __lambda.Module;
///       Если __mod = "A" Тогда ... ИначеЕсли __mod = "B" Тогда ... КонецЕсли;
///       ВызватьИсключение СтрШаблон("Неизвестная лямбда: %1.%2", __mod, __lambda.Name);
///   КонецФункции
///
/// Генерируется, если есть хоть одна лямбда соответствующего контекста или
/// хотя бы один вызов диспетчера в готовых AST модулей (включая runtime-хелперы
/// интринсиков): вызов <c>__typedbsl_invoke_&lt;N&gt;</c> без модуля — висячая
/// ссылка, а функциональное значение может прийти извне (отдельно
/// скомпилированная библиотека, тестовый фреймворк). Пустая таблица диспетчера
/// честно отвечает «Неизвестная лямбда». Арности — из лямбд (их число
/// аргументов) и из вызовов.
///
/// Имя модуля — с суффиксом проекта (<paramref name="projectSuffix"/>):
/// <c>__typedbsl_runtime_server_zod_1c</c>. Так диспетчеры двух отдельно
/// скомпилированных проектов в одной конфигурации 1С не перезаписывают друг
/// друга: таблица диспетчера знает лямбды только своего проекта.
///
/// Кросс-проектный вызов: значение функции несёт поле <c>Dispatcher</c> — имя
/// runtime-модуля проекта-создателя; если лямбды в таблице нет, диспетчер
/// передаёт вызов туда (поздним связыванием через <c>Вычислить</c>, см.
/// <see cref="DispatcherAstBuilder"/>). Поэтому диспетчеры строятся на все
/// арности 0..max (<see cref="PadArities"/>), а не только на используемые.
/// </summary>
public static class RuntimeModuleGenerator
{
    public static IReadOnlyList<RuntimeModuleAst> Generate(
        IReadOnlyList<ModuleInfo> modules,
        IReadOnlyDictionary<string, ModuleAst> finalAsts,
        string? projectSuffix = null)
    {
        var serverLambdas = new List<LambdaSig>();
        var clientLambdas = new List<LambdaSig>();
        var serverArities = new SortedSet<int>();
        var clientArities = new SortedSet<int>();

        foreach (var m in modules)
        {
            if (m.Kind != ModuleKind.ServerCommon && m.Kind != ModuleKind.ClientCommon)
                continue;
            if (!finalAsts.TryGetValue(m.Name, out var ast))
                continue;

            var isServer = m.Kind == ModuleKind.ServerCommon;
            var lambdas = isServer ? serverLambdas : clientLambdas;
            var arities = isServer ? serverArities : clientArities;

            foreach (var sig in ExtractLambdas(m.Name, ast))
            {
                lambdas.Add(sig);
                arities.Add(sig.ArgCount);
            }
            foreach (var arity in CollectUsedArities(ast))
                arities.Add(arity);
        }

        var result = new List<RuntimeModuleAst>();
        // Лямбд может не быть, а вызовы диспетчера — быть: ссылка на модуль
        // должна разрешаться (см. шапку класса).
        PadArities(serverArities);
        PadArities(clientArities);
        if (serverLambdas.Count > 0 || serverArities.Count > 0)
        {
            var name = GeneratedNames.ServerRuntimeModule(projectSuffix);
            var ast = BuildDispatcherModule(name, MethodContext.Server,
                serverLambdas, serverArities);
            result.Add(new RuntimeModuleAst(name, ModuleKind.ServerCommon, ast));
        }
        if (clientLambdas.Count > 0 || clientArities.Count > 0)
        {
            var name = GeneratedNames.ClientRuntimeModule(projectSuffix);
            var ast = BuildDispatcherModule(name, MethodContext.Client,
                clientLambdas, clientArities);
            result.Add(new RuntimeModuleAst(name, ModuleKind.ClientCommon, ast));
        }
        return result;
    }

    /// <summary>
    /// Диспетчеры на все арности 0..max (а не только на реально используемые):
    /// значение функции вызывают и из чужого проекта, а там своя таблица арностей.
    /// Лямбда с двумя параметрами, вызванная с одним аргументом (`Ф(1)` —
    /// недостающие слоты добираются <c>Неопределено</c>), требует диспетчера
    /// своей арности в проекте-создателе — иначе кросс-проектный вызов не найдёт,
    /// кого звать.
    /// </summary>
    private static void PadArities(SortedSet<int> arities)
    {
        if (arities.Count == 0) return;
        var max = arities.Max;
        for (int a = 0; a <= max; a++)
            arities.Add(a);
    }

    /// <summary>
    /// Арности, с которыми в этом модуле зовут диспетчер: из имён вызовов
    /// (<c>__typedbsl_invoke_&lt;N&gt;</c>, в т.ч. <c>Модуль.__typedbsl_invoke_&lt;N&gt;</c>)
    /// и из runtime-хелперов интринсиков (их зовёт кодогенерация, в AST их нет).
    /// </summary>
    private static IEnumerable<int> CollectUsedArities(ModuleAst ast)
    {
        foreach (var call in WalkCalls(ast))
        {
            switch (call.Target)
            {
                case IdentifierExprAst id:
                    if (GeneratedNames.TryParseInvokeArity(id.Name, out var a))
                    {
                        yield return a;
                        continue;
                    }
                    break;
                case MemberAccessExprAst ma:
                    if (GeneratedNames.TryParseInvokeArity(ma.Member, out var b))
                    {
                        yield return b;
                        continue;
                    }
                    break;
            }
            if (DispatcherEmitPass.RuntimeIntrinsicArity(call) is int k)
                yield return k;
        }
    }

    private static IEnumerable<CallExprAst> WalkCalls(AstNode node)
    {
        if (node is CallExprAst c) yield return c;
        foreach (var child in AstQuery.ChildrenOf(node))
            foreach (var inner in WalkCalls(child))
                yield return inner;
    }

    // ───────────── signature extraction ─────────────

    private sealed record LambdaSig(
        string ModuleName,
        string BodyFuncName,
        int CaptureCount,
        int ArgCount,
        bool IsProcedure);

    private static IEnumerable<LambdaSig> ExtractLambdas(string moduleName, ModuleAst ast)
    {
        var prefix = GeneratedNames.LambdaModulePrefix(moduleName);
        foreach (var f in ast.Declarations)
        {
            if (!f.IsExport) continue;
            if (!f.Name.StartsWith(prefix, StringComparison.Ordinal)) continue;
            // Void-лямбда материализуется Процедурой (тело без `Возврат <значение>`):
            // ветка диспетчера вызывает её оператором и возвращает Неопределено.

            int captures = 0, args = 0;
            foreach (var p in f.Params)
            {
                if (p.Name.StartsWith(GeneratedNames.CaptureParamPrefix, StringComparison.Ordinal)) captures++;
                else if (p.Name.StartsWith(GeneratedNames.ArgParamPrefix, StringComparison.Ordinal)) args++;
            }

            yield return new LambdaSig(moduleName, f.Name, captures, args, IsProcedure: !f.IsFunction);
        }
    }

    // ───────────── dispatcher AST construction ─────────────

    private static ModuleAst BuildDispatcherModule(
        string moduleName,
        MethodContext ctx,
        IReadOnlyList<LambdaSig> lambdas,
        IEnumerable<int> arities)
    {
        var span = SourceSpan.None;
        var entries = lambdas
            .Select(l => new DispatcherAstBuilder.Lambda(
                l.BodyFuncName, l.CaptureCount, l.ArgCount, l.IsProcedure, l.ModuleName))
            .ToList();

        var dispatchers = new List<FuncDeclAst>();
        foreach (var arity in arities.OrderBy(a => a))
            dispatchers.Add(DispatcherAstBuilder.Build(
                span, GeneratedNames.InvokeName(arity), ctx, arity, entries,
                isExport: true, runtimeStyle: true,
                ownDispatcherModuleName: moduleName));

        return new ModuleAst(
            span,
            Array.Empty<VarDeclAst>(),
            dispatchers,
            new BlockStmtAst(span, Array.Empty<StmtAst>()),
            DefaultContext: ctx,
            ModuleName: moduleName);
    }
}
