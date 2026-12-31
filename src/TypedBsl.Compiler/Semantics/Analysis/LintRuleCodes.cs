namespace TypedBsl.Compiler.Semantics.Analysis;

/// <summary>
/// Коды lint-правил (<see cref="Diagnostic.Code"/>) — стабильные идентификаторы
/// для управляющих комментариев
/// (<c>// typedbsl-lint-disable-next-line self-assign</c>, см.
/// <see cref="Compilation.LintSuppressions"/>) и для LSP.
///
/// Строки кодов менять нельзя — на них ссылаются комментарии в коде
/// пользователей. Новое правило = новая константа здесь + строка в
/// <c>docs/lint-rules.md</c>.
/// </summary>
public static class LintRuleCodes
{
    // Правила 1–6, 18 — SemanticAnalyzer.Lint.cs
    public const string UnusedTypeParam = "unused-type-param";
    public const string MissingReturnAnnotation = "missing-return-annotation";
    public const string MissingReturn = "missing-return";
    public const string BreakOutsideLoop = "break-outside-loop";
    public const string ContinueOutsideLoop = "continue-outside-loop";
    public const string UnreachableCode = "unreachable-code";
    public const string MissingReturnValue = "missing-return-value";

    // Правила 7–17, 19–32 — SemanticAnalyzer.LintSmells.cs
    public const string ConstantCondition = "constant-condition";
    public const string SelfAssign = "self-assign";
    public const string SelfCompare = "self-compare";
    public const string EmptyExcept = "empty-except";
    public const string DoubleNegation = "double-negation";
    public const string LonelyIf = "lonely-if";
    public const string UselessReturn = "useless-return";
    public const string DuplicateCondition = "duplicate-condition";
    public const string DuplicateBranch = "duplicate-branch";
    public const string DuplicateAlternative = "duplicate-alternative";
    public const string StrTemplateArgs = "str-template-args";
    public const string DuplicateCaseBranch = "duplicate-case-branch";
    public const string RedundantNullComparison = "redundant-null-comparison";
    public const string RedundantTypeCheck = "redundant-type-check";
    public const string CompareWithBoolean = "compare-with-boolean";
    public const string UselessTernary = "useless-ternary";
    public const string NestedTernary = "nested-ternary";
    public const string ParamReassign = "param-reassign";
    public const string EmptyBlock = "empty-block";
    public const string RedundantObjectAccess = "redundant-object-access";
    public const string YodaConditions = "yoda-conditions";
    public const string UsingGoto = "using-goto";
    public const string UnusedLambdaParam = "unused-lambda-param";
    public const string DeepNesting = "deep-nesting";
    public const string TooManyReturns = "too-many-returns";

    // Правило 18 — SemanticAnalyzer.Lint.cs
    public const string UninferableTypeParam = "uninferable-type-param";

    // Правило 33 — BsldocLint.cs (нужен исходник: комментарии над объявлением)
    public const string MissingBsldoc = "missing-bsldoc";
    public const string InvalidBsldoc = "invalid-bsldoc";

    // BSL-совместимость экспортного API — BslApiLint.cs (R1: функция-значение
    // в сигнатуре экспортной функции из обычного BSL не вызывается)
    public const string BslApiFunctionValue = "bsl-api-function-value";

    // Правило 35 — SemanticAnalyzer.LintSmells.cs (явный тип «Любое»)
    public const string ExplicitAny = "explicit-any";

    // Правило 36 — ContextValidatePass.cs: переменные модуля (`Перем`, `let`
    // верхнего уровня) в общем модуле. Платформа такое не примет (общий модуль
    // в 1С без состояния), поэтому это Error, а не lint-предупреждение.
    public const string ModuleVarInCommonModule = "module-var-in-common-module";

    // Правила 37–40 — SemanticAnalyzer.LintReliability.cs (P4-14j: надёжность)
    public const string SwallowedException = "swallowed-exception";
    public const string TooManyParams = "too-many-params";
    public const string WriteOnlyRecordField = "write-only-record-field";
    public const string RedundantExtend = "redundant-extend";

    // Правило 41–42 — SemanticAnalyzer.LintSmells.cs (P3-21: лишние `??` и `?.`)
    public const string RedundantCoalesce = "redundant-coalesce";
    public const string RedundantSafeAccess = "redundant-safe-access";

    // Правило 43 — SemanticAnalyzer.HandleCrossModuleCall (P5-40): вызов
    // экспортного метода клиентского общего модуля из серверного кода. В 1С
    // так нельзя (у клиентского общего модуля нет серверных методов), поэтому
    // это Error, а не lint-предупреждение. Подавляется управляющим
    // комментарием — нужно фикстурам, которые исполняет OneScript.
    public const string ClientCommonFromServer = "client-common-from-server";

    /// <summary>Все известные коды (порядок — как в docs/lint-rules.md).</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        UnusedTypeParam,
        MissingReturnAnnotation,
        MissingReturn,
        BreakOutsideLoop,
        ContinueOutsideLoop,
        UnreachableCode,
        MissingReturnValue,
        ConstantCondition,
        SelfAssign,
        SelfCompare,
        EmptyExcept,
        DoubleNegation,
        LonelyIf,
        UselessReturn,
        DuplicateCondition,
        DuplicateBranch,
        DuplicateAlternative,
        StrTemplateArgs,
        UninferableTypeParam,
        DuplicateCaseBranch,
        RedundantNullComparison,
        RedundantTypeCheck,
        CompareWithBoolean,
        UselessTernary,
        NestedTernary,
        ParamReassign,
        EmptyBlock,
        RedundantObjectAccess,
        YodaConditions,
        UsingGoto,
        UnusedLambdaParam,
        DeepNesting,
        TooManyReturns,
        MissingBsldoc,
        InvalidBsldoc,
        BslApiFunctionValue,
        ExplicitAny,
        ModuleVarInCommonModule,
        SwallowedException,
        TooManyParams,
        WriteOnlyRecordField,
        RedundantExtend,
        RedundantCoalesce,
        RedundantSafeAccess,
        ClientCommonFromServer,
    };

    /// <summary>
    /// Каноническое написание кода (без учёта регистра — как в BSL-идентификаторах)
    /// или <c>null</c>, если такого правила нет.
    /// </summary>
    public static string? Canonical(string? code)
    {
        if (code is null) return null;
        foreach (var known in All)
            if (string.Equals(known, code, StringComparison.OrdinalIgnoreCase))
                return known;
        return null;
    }

    /// <summary>Известен ли код (без учёта регистра).</summary>
    public static bool IsKnown(string? code) => Canonical(code) is not null;
}
