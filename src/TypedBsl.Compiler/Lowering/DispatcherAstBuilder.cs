using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// Сборка AST диспетчера лямбд. Один диспетчер — одна арность
/// (<see cref="GeneratedNames.InvokeName"/>): сигнатура
/// <c>(__lambda, __a_0 … __a_{N-1})</c> и ветка на каждую лямбду контекста.
/// Слотов ровно столько, сколько аргументов у вызова, поэтому потолка
/// «не больше 5 параметров» нет.
///
/// Если лямбда объявлена с меньшим числом аргументов, чем слотов у
/// диспетчера, лишние слоты просто не передаются. Если наоборот — лямбда
/// ждёт больше аргументов, чем есть у вызова (вызов значения функции, у
/// которой часть параметров со значением по умолчанию), недостающие слоты
/// добираются <c>Неопределено</c> — как и в прежнем диспетчере с
/// фиксированными 5 слотами.
///
/// Один и тот же builder обслуживает:
///   - локальные диспетчеры single-file / модуля формы (<see cref="DispatcherEmitPass"/>);
///   - общий runtime-модуль проекта (<c>RuntimeModuleGenerator</c>): там лямбды
///     группируются по модулю-владельцу (<c>__lambda.Module</c>).
/// </summary>
internal static class DispatcherAstBuilder
{
    /// <summary>
    /// Лямбда в таблице диспетчера: имя body-функции, число захватов и
    /// аргументов, признак процедуры и (для runtime-модуля) модуль-владелец.
    /// </summary>
    public sealed record Lambda(
        string BodyName,
        int CaptureCount,
        int ArgCount,
        bool IsProcedure,
        string? ModuleName = null);

    /// <param name="runtimeStyle">Диспетчер — функция runtime-модуля проекта
    /// (таблица лямбд с модулями-владельцами): стиль «через <c>__mod</c>» нужен
    /// и тогда, когда лямбд в таблице ещё нет.</param>
    public static FuncDeclAst Build(
        SourceSpan span,
        string dispatcherName,
        MethodContext ctx,
        int arity,
        IReadOnlyList<Lambda> lambdas,
        bool isExport,
        bool runtimeStyle = false)
    {
        var lambdaVar = new IdentifierExprAst(span, GeneratedNames.LambdaVariable);
        var stmts = new List<StmtAst>();

        runtimeStyle = runtimeStyle || lambdas.Any(l => l.ModuleName is not null);
        IdentifierExprAst? modVar = null;
        // Guard на входе: ожидается функциональное значение — Структура с полем
        // Name (её собирает materializer). Из обычного BSL функцию значением не
        // передать, а без проверки 1С падает невнятным «Поле объекта не
        // обнаружено (Name)».
        stmts.Add(BuildLambdaGuard(span, lambdaVar, runtimeStyle));
        if (runtimeStyle)
        {
            modVar = new IdentifierExprAst(span, "__mod");
            stmts.Add(new AssignmentStmtAst(span, modVar,
                new MemberAccessExprAst(span, lambdaVar, "Module")));
        }

        var branches = BuildBranches(span, lambdaVar, arity, lambdas, runtimeStyle);
        if (branches is not null) stmts.Add(branches);

        var errorMessage = runtimeStyle
            ? new CallExprAst(span,
                new IdentifierExprAst(span, "СтрШаблон"),
                new List<ExprAst?>
                {
                    StringLit(span,
                        "Неизвестная лямбда: %1.%2. Она из другого TypedBSL-проекта " +
                        "(у каждого проекта свой runtime-модуль-диспетчер) " +
                        "или runtime-модуль устарел."),
                    modVar!,
                    new MemberAccessExprAst(span, lambdaVar, "Name"),
                })
            : new CallExprAst(span,
                new IdentifierExprAst(span, "СтрШаблон"),
                new List<ExprAst?>
                {
                    StringLit(span, "Неизвестная лямбда: %1"),
                    new MemberAccessExprAst(span, lambdaVar, "Name"),
                });
        stmts.Add(new RaiseStmtAst(span, errorMessage));

        var dispatcherParams = new List<ParamAst>
        {
            new(span, GeneratedNames.LambdaVariable, null, null, ByVal: false),
        };
        for (int i = 0; i < arity; i++)
            dispatcherParams.Add(new ParamAst(span, $"{GeneratedNames.ArgParamPrefix}{i}", null,
                new LiteralExprAst(span, null, LiteralKind.Undefined), ByVal: false));

        return new FuncDeclAst(
            span,
            dispatcherName,
            dispatcherParams,
            Array.Empty<VarDeclAst>(),
            ReturnType: null,
            Body: new BlockStmtAst(span, stmts),
            IsFunction: true,
            IsExport: isExport,
            IsAsync: false,
            CompilerDirectives: Array.Empty<string>(),
            Context: ctx);
    }

    // ───────────── branches ─────────────

    /// <summary>
    /// <c>Если ТипЗнч(__lambda) &lt;&gt; Тип("Структура") Или НЕ __lambda.Свойство("Name") … Тогда
    /// ВызватьИсключение … КонецЕсли;</c> — понятная ошибка вместо падения 1С на
    /// обращении к полю не-структуры. В runtime-режиме проверяется и <c>Module</c>.
    /// </summary>
    private static IfStmtAst BuildLambdaGuard(
        SourceSpan span, IdentifierExprAst lambdaVar, bool runtimeStyle)
    {
        ExprAst typeOfLambda = new CallExprAst(span,
            new IdentifierExprAst(span, "ТипЗнч"), new List<ExprAst?> { lambdaVar });

        ExprAst condition = new BinaryExprAst(span,
            typeOfLambda,
            BinaryOp.Neq,
            new CallExprAst(span, new IdentifierExprAst(span, "Тип"),
                new List<ExprAst?> { StringLit(span, "Структура") }));

        condition = new BinaryExprAst(span, condition, BinaryOp.Or,
            NotHasProperty(span, lambdaVar, "Name"));
        if (runtimeStyle)
            condition = new BinaryExprAst(span, condition, BinaryOp.Or,
                NotHasProperty(span, lambdaVar, "Module"));

        var message = new CallExprAst(span,
            new IdentifierExprAst(span, "СтрШаблон"),
            new List<ExprAst?>
            {
                StringLit(span,
                    "Ожидается функциональное значение TypedBSL (Структура с полем Name), "
                    + "получено %1. Из обычного BSL функцию как значение не передают — "
                    + "вызывайте функцию модуля напрямую, а не через диспетчер."),
                typeOfLambda,
            });

        return new IfStmtAst(span, condition,
            new BlockStmtAst(span, new StmtAst[] { new RaiseStmtAst(span, message) }),
            Array.Empty<(ExprAst, BlockStmtAst)>(), ElseBody: null);
    }

    private static ExprAst NotHasProperty(
        SourceSpan span, IdentifierExprAst lambdaVar, string property)
        => new UnaryExprAst(span, UnaryOp.Not,
            new CallExprAst(span,
                new MemberAccessExprAst(span, lambdaVar, "Свойство"),
                new List<ExprAst?> { StringLit(span, property) }));

    private static IfStmtAst? BuildBranches(
        SourceSpan span,
        IdentifierExprAst lambdaVar,
        int arity,
        IReadOnlyList<Lambda> lambdas,
        bool runtimeStyle)
    {
        if (lambdas.Count == 0) return null;

        if (!runtimeStyle)
            return Chain(span, lambdas.Select(l => BuildBranch(span, lambdaVar, arity, l)).ToList());

        // Runtime-модуль: `Если __mod = "A" Тогда … ИначеЕсли __mod = "B" …`,
        // внутри — ветки по имени лямбды (порядок как был: по имени функции).
        var groups = lambdas
            .GroupBy(l => l.ModuleName!, StringComparer.Ordinal)
            .OrderBy(g => g.Key, StringComparer.Ordinal)
            .ToList();

        var moduleBranches = groups
            .Select(g =>
            {
                var check = new BinaryExprAst(
                    span, new IdentifierExprAst(span, "__mod"), BinaryOp.Eq,
                    StringLit(span, g.Key));
                var inner = Chain(span,
                    g.OrderBy(l => l.BodyName, StringComparer.Ordinal)
                        .Select(l => BuildBranch(span, lambdaVar, arity, l))
                        .ToList());
                return (Condition: (ExprAst)check,
                        Body: new BlockStmtAst(span, new[] { (StmtAst)inner }));
            })
            .ToList();

        var first = moduleBranches[0];
        var elseIfs = moduleBranches
            .Skip(1)
            .Select(b => ((ExprAst, BlockStmtAst))(b.Condition, b.Body))
            .ToList();
        return new IfStmtAst(span, first.Condition, first.Body, elseIfs, ElseBody: null);
    }

    private static IfStmtAst BuildBranch(
        SourceSpan span, IdentifierExprAst lambdaVar, int arity, Lambda l)
    {
        var check = new BinaryExprAst(
            span,
            new MemberAccessExprAst(span, lambdaVar, "Name"),
            BinaryOp.Eq,
            StringLit(span, l.BodyName));

        var callArgs = new List<ExprAst?>();
        for (int i = 0; i < l.CaptureCount; i++)
            callArgs.Add(new MemberAccessExprAst(span, lambdaVar, $"Cap{i}"));
        for (int i = 0; i < l.ArgCount; i++)
            callArgs.Add(i < arity
                ? new IdentifierExprAst(span, $"{GeneratedNames.ArgParamPrefix}{i}")
                : new LiteralExprAst(span, null, LiteralKind.Undefined));

        ExprAst target = l.ModuleName is null
            ? new IdentifierExprAst(span, l.BodyName)
            : new MemberAccessExprAst(span,
                new IdentifierExprAst(span, l.ModuleName), l.BodyName);
        var call = new CallExprAst(span, target, callArgs);

        StmtAst[] body;
        if (l.IsProcedure)
        {
            // Void-лямбда: вызываем процедуру, возвращаем Неопределено.
            // Иначе в BSL `Возврат __typedbsl_lambda_0(__a_0);` даст ошибку
            // «обращение к процедуре как к функции» на этапе выполнения 1С.
            body = new StmtAst[]
            {
                new CallStmtAst(span, call),
                new ReturnStmtAst(span, new LiteralExprAst(span, null, LiteralKind.Undefined)),
            };
        }
        else
        {
            body = new StmtAst[] { new ReturnStmtAst(span, call) };
        }

        return new IfStmtAst(span, check, new BlockStmtAst(span, body),
            Array.Empty<(ExprAst, BlockStmtAst)>(), ElseBody: null);
    }

    private static IfStmtAst Chain(SourceSpan span, IReadOnlyList<IfStmtAst> branches)
    {
        var first = branches[0];
        var elseIfs = branches
            .Skip(1)
            .Select(b => ((ExprAst, BlockStmtAst))(b.Condition, b.ThenBody))
            .ToList();
        return first with { ElseIfs = elseIfs };
    }

    private static LiteralExprAst StringLit(SourceSpan span, string value)
        => new(span, "\"" + value + "\"", LiteralKind.String);
}

