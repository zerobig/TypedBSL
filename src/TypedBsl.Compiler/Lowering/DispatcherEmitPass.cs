using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Passes;
using TypedBsl.Compiler.Semantics;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// Лямбды, материализованные в модуле (<c>LambdaMaterializerPass</c>), —
/// вход <see cref="DispatcherEmitPass"/>. Список живёт в <c>PassContext</c>:
/// диспетчеры генерируются позже, после <c>RewriteHoFBodiesPass</c>, когда
/// известны все арности вызовов.
/// </summary>
public sealed class MaterializedLambdaTable
{
    public sealed record Entry(
        string BodyName,
        MethodContext Context,
        int CaptureCount,
        int ArgCount,
        bool IsProcedure);

    public IReadOnlyList<Entry> Entries { get; }

    public MaterializedLambdaTable(IReadOnlyList<Entry> entries) => Entries = entries;

    public static readonly MaterializedLambdaTable Empty =
        new(Array.Empty<Entry>());
}

/// <summary>
/// Генерирует локальные диспетчеры лямбд (single-file / модуль формы).
///
/// Диспетчер специализирован по арности — <c>__typedbsl_invoke_&lt;N&gt;</c>
/// (плюс контекстный суффикс) с ровно N слотами аргументов, поэтому
/// ограничения «не больше 5 параметров» нет. Арности собираются из:
///   - материализованных лямбд (<see cref="MaterializedLambdaTable"/>) —
///     диспетчер существует для каждой арности лямбды;
///   - вызовов диспетчера в AST (их ставят <c>RewriteHoFBodiesPass</c> и
///     <c>RecordMethodCallDesugarPass</c>);
///   - runtime-интринсиков (<c>Преобразовать</c>/<c>Фильтр</c>/<c>Свернуть</c>/
///     <c>ДляКаждого</c>): кодогенератор зовёт диспетчер с 1 аргументом, для
///     <c>Свернуть</c> — с 2;
///   - HoF-деклараций (функция с функциональным параметром) — по арности
///     объявленного функционального типа: диспетчер существует, даже если
///     параметр в теле не вызывается.
///
/// В runtime-режиме (<see cref="PassContext.DispatcherModuleName"/> != null)
/// проход ничего не делает: диспетчеры собирает <c>RuntimeModuleGenerator</c>.
/// </summary>
public sealed class DispatcherEmitPass : ILoweringPass
{
    public string Name => "Dispatcher Emit";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        if (context.DispatcherModuleName is not null)
            return new PassResult(module, Array.Empty<Diagnostic>());

        var table = context.Get<MaterializedLambdaTable>() ?? MaterializedLambdaTable.Empty;

        var arities = new Dictionary<MethodContext, SortedSet<int>>();
        void Add(MethodContext ctx, int arity)
        {
            if (!arities.TryGetValue(ctx, out var set))
                arities[ctx] = set = new SortedSet<int>();
            set.Add(arity);
        }

        foreach (var e in table.Entries)
            Add(e.Context, e.ArgCount);

        // HoF-декларации: арность объявленного функционального параметра.
        foreach (var f in module.Declarations)
            foreach (var p in f.Params)
                if (p.Type is FunctionTypeRef ftr)
                    Add(f.Context, ftr.Parameters.Count);

        // Вызовы диспетчера и runtime-интринсики в готовом AST.
        foreach (var (ctx, call) in RuntimeIntrinsicDetector.Find(module))
        {
            if (call.Target is IdentifierExprAst id
                && GeneratedNames.TryParseInvokeArity(id.Name, out var invokeArity))
            {
                Add(ctx, invokeArity);
                continue;
            }
            if (RuntimeIntrinsicArity(call) is int intrinsicArity)
                Add(ctx, intrinsicArity);
        }

        if (arities.Count == 0)
            return new PassResult(module, Array.Empty<Diagnostic>());

        var newDecls = new List<FuncDeclAst>(module.Declarations);
        foreach (var (ctx, set) in arities.OrderBy(kv => (int)kv.Key))
        {
            var lambdas = table.Entries
                .Where(e => e.Context == ctx)
                .Select(e => new DispatcherAstBuilder.Lambda(
                    e.BodyName, e.CaptureCount, e.ArgCount, e.IsProcedure))
                .ToList();

            foreach (var arity in set)
                newDecls.Add(DispatcherAstBuilder.Build(
                    module.Span,
                    ctx.DispatcherName(arity),
                    ctx,
                    arity,
                    lambdas,
                    isExport: false));
        }

        return new PassResult(
            module with { Declarations = newDecls },
            Array.Empty<Diagnostic>());
    }

    /// <summary>
    /// Арность вызова диспетчера из runtime-хелпера интринсика (см.
    /// <c>BslCodeGenerator.EmitRuntimeHelper</c>): <c>Преобразовать</c>,
    /// <c>Фильтр</c>, <c>ДляКаждого</c> — 1 аргумент, <c>Свернуть</c> — 2.
    /// <c>null</c> — это не runtime-хелпер (интринсик инлайнится, либо
    /// диспетчер не нужен вовсе).
    /// </summary>
    internal static int? RuntimeIntrinsicArity(CallExprAst call)
    {
        if (call.Target is not IdentifierExprAst id) return null;
        if (!IntrinsicRegistry.TryGet(id.Name, out var kind)) return null;

        // ЭтоТипЗнч / ИмяТипа — отдельные ветки кодогенерации, диспетчер не зовут.
        if (kind is IntrinsicKind.EtoTipZnch or IntrinsicKind.ImyaTipa) return null;

        // Инлайн-хелпер работает с expression-лямбдой; иначе — runtime-путь
        // (BslCodeGenerator.EmitIntrinsicCall).
        var lambda = call.Arguments.OfType<LambdaExprAst>().FirstOrDefault();
        if (lambda is not null && !lambda.IsBlockBody) return null;
        if (call.Arguments.Count < 2) return null;

        return kind == IntrinsicKind.Reduce ? 2 : 1;
    }
}
