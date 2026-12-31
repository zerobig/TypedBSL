using System.Globalization;
using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Codegen;

public sealed record CodegenResult(
    string Code, IReadOnlyList<Diagnostic> Diagnostics, SourceMap? Map = null)
{
    public bool Success => Diagnostics.All(d => d.Severity != DiagnosticSeverity.Error);
}

public sealed class BslCodeGenerator
{
    private readonly List<Diagnostic> _diagnostics = new();
    private readonly List<string> _helpers = new();
    private HashSet<string> _globalNames = new(StringComparer.OrdinalIgnoreCase);
    private HashSet<string> _recordNames = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, HashSet<MethodContext>> _recordUsageContexts = new(StringComparer.OrdinalIgnoreCase);
    private Dictionary<string, string> _recordQualifiedNames = new(StringComparer.OrdinalIgnoreCase);
    private int _helperCounter;
    private int _rtHelperCounter;
    private MethodContext _currentContext = MethodContext.Server;
    private bool _emitDirectives = true;
    private string? _dispatcherModuleName;
    private readonly HashSet<string> _generatedHelpers = new();
    private CommentAttachments _comments = CommentAttachments.Empty;

    // P5-2: куски вывода, порождённые узлом исходника — (начало, конец, строка
    // исходника) в буфере `body`. Отметка ставится ПОСЛЕ детей (EmitStmt
    // оборачивает EmitStmtCore), поэтому вложенный оператор перекрывает
    // родителя: строки тела относятся к своим операторам, а `Если … Тогда` /
    // `Иначе` / `КонецЕсли;` — к самому `Если`.
    private readonly List<(int Start, int End, int SourceLine)> _lineMarks = new();

    /// <param name="moduleNames">
    /// Имена модулей проекта (манифест): <c>А.Удвоить</c> в теле inline-лямбды —
    /// обращение к чужому модулю, а не свободная переменная (см.
    /// <c>FreeVarCollector</c>). <c>null</c> — single-file режим, модулей нет.
    /// </param>
    public CodegenResult Generate(
        ModuleAst module,
        bool emitDirectives = true,
        string? dispatcherModuleName = null,
        CommentAttachments? comments = null,
        IReadOnlyCollection<string>? moduleNames = null)
    {
        _diagnostics.Clear();
        _helpers.Clear();
        _generatedHelpers.Clear();
        _lineMarks.Clear();
        _helperCounter = 0;
        _rtHelperCounter = 0;
        _emitDirectives = emitDirectives;
        _dispatcherModuleName = dispatcherModuleName;
        _comments = comments ?? CommentAttachments.Empty;
        _recordUsageContexts.Clear();

        _globalNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var v in module.Variables) _globalNames.Add(v.Name);
        foreach (var f in module.Declarations) _globalNames.Add(f.Name);
        if (moduleNames is not null)
            foreach (var n in moduleNames) _globalNames.Add(n);

        _recordNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        _recordQualifiedNames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in module.RecordsOrEmpty)
        {
            _recordNames.Add(r.Name);
            var qual = string.IsNullOrEmpty(module.ModuleName)
                ? r.Name
                : $"{module.ModuleName}.{r.Name}";
            _recordQualifiedNames[r.Name] = qual;
        }

        CollectRecordContexts(module);

        // ─── Разделение user-деклараций и сгенерированных помощников.
        //     Пользователь читает свой код сверху, helpers — в конце под
        //     разделителем. Иначе `invoke` и `array_10` идут вперемешку
        //     с `Процедура Тест` и читать невозможно.
        var userFuncs = module.Declarations
            .Where(f => !f.Name.StartsWith(GeneratedNames.Prefix, StringComparison.Ordinal))
            .ToList();
        var helperFuncs = module.Declarations
            .Where(f => f.Name.StartsWith(GeneratedNames.Prefix, StringComparison.Ordinal))
            .ToList();

        var body = new StringBuilder();

        // ─── User-часть: функции + preprocessors + top-level, сортировка по Span.Line
        var userItems = new List<(int Line, int Column, Action<StringBuilder> Emit)>();

        foreach (var f in userFuncs)
        {
            foreach (var p in f.PreprocessorsOrEmpty)
            {
                var pre = p;
                userItems.Add((pre.Span.Line, pre.Span.Column,
                    sb => EmitStmtCore(sb, pre, 0)));
            }
            var fn = f;
            userItems.Add((fn.Span.Line, fn.Span.Column,
                sb => EmitFuncDecl(sb, fn)));
        }
        foreach (var s in module.TopLevelStatements.Statements)
        {
            var st = s;
            userItems.Add((st.Span.Line, st.Span.Column,
                sb => EmitStmt(sb, st, 0)));
        }
        userItems.Sort((a, b) =>
        {
            var cmp = a.Line.CompareTo(b.Line);
            return cmp != 0 ? cmp : a.Column.CompareTo(b.Column);
        });

        var savedContext = _currentContext;
        _currentContext = module.DefaultContext;
        foreach (var item in userItems)
            item.Emit(body);
        _currentContext = savedContext;

        // ─── Разделитель перед блоком helpers (только если блок не пуст)
        var hasHelperBlock = helperFuncs.Count > 0
            || _helpers.Count > 0
            || module.RecordsOrEmpty.Count > 0;

        if (hasHelperBlock)
        {
            body.AppendLine();
            body.AppendLine("// ============================================================");
            body.AppendLine("// Сгенерированные помощники");
            body.AppendLine("// ============================================================");
            // Служебная область: в конфигураторе и автодополнении помощники
            // (`__typedbsl_*`) не смешиваются с авторским API, а линтеры
            // (bsl-language-server) не требуют для них «Программного интерфейса».
            body.AppendLine("#Область СлужебныеПроцедурыИФункции");
        }

        // ─── Helper-функции из lowering-проходов (lambda/materialized/invoke).
        //     Порядок — как в module.Declarations, без сортировки по Line:
        //     у синтетических функций SourceSpan может быть None или указывать
        //     на исходный узел, что не соответствует их позиции в выходе.
        foreach (var f in helperFuncs)
            EmitFuncDecl(body, f);

        // ─── Inline-helpers интринсиков (map/filter/reduce/array/struct_set)
        foreach (var h in _helpers)
        {
            body.AppendLine();
            body.Append(h);
        }

        // ─── Record-конструкторы
        foreach (var record in module.RecordsOrEmpty)
        {
            var contexts = _recordUsageContexts.TryGetValue(record.Name, out var c)
                ? c
                : new HashSet<MethodContext> { module.DefaultContext };
            var qualifiedName = _recordQualifiedNames[record.Name];
            foreach (var ctx in contexts.OrderBy(x => x))
            {
                body.AppendLine();
                EmitWithComments(body, record.Span, 0,
                    () => Marked(body, record.Span,
                        () => EmitRecordHelperCore(body, record, ctx, qualifiedName)));
            }
        }

        if (hasHelperBlock)
        {
            body.AppendLine();
            body.AppendLine("#КонецОбласти");
        }

        var sb = new StringBuilder();

        if (_comments.Header.Count > 0)
        {
            foreach (var h in _comments.Header) sb.AppendLine(h);
            sb.AppendLine();
        }

        foreach (var v in module.Variables)
            if (!v.IsExport)
            {
                var anchor = new SourceSpan(v.Span.Line, 0, v.Span.EndLine, v.Span.EndColumn);
                foreach (var cm in _comments.At(anchor))
                    if (cm.Placement == CommentPlacement.LeadingDeclaration)
                        sb.AppendLine(cm.Text);
            }

        var nonExport = module.Variables.Where(v => !v.IsExport).Select(v => v.Name).ToList();
        if (nonExport.Count > 0) sb.AppendLine($"Перем {string.Join(", ", nonExport)};");

        foreach (var v in module.Variables)
            if (v.IsExport)
            {
                var anchor = new SourceSpan(v.Span.Line, 0, v.Span.EndLine, v.Span.EndColumn);
                foreach (var cm in _comments.At(anchor))
                    if (cm.Placement == CommentPlacement.LeadingDeclaration)
                        sb.AppendLine(cm.Text);
            }

        var export = module.Variables.Where(v => v.IsExport).Select(v => v.Name).ToList();
        if (export.Count > 0) sb.AppendLine($"Перем {string.Join(", ", export)} Экспорт;");

        // P5-2: смещения в отметках — от начала `body`, а итоговый текст — это
        // префикс (шапка, `Перем`) плюс body: запоминаем длину префикса.
        var prefixLength = sb.Length;
        sb.Append(body);
        var code = sb.ToString();
        return new CodegenResult(code, _diagnostics.ToArray(), BuildSourceMap(code, prefixLength));
    }

    // ───────────── source map (P5-2) ─────────────

    /// <summary>
    /// P5-2: отметить кусок вывода, порождённый узлом исходника: строки, которые
    /// он занял, будут ссылаться на <paramref name="span"/>. Узел без позиции
    /// (<see cref="SourceSpan.None"/>) и пустой вывод не отмечаются.
    /// </summary>
    private void Marked(StringBuilder sb, SourceSpan span, Action emit)
    {
        var start = sb.Length;
        emit();
        if (span.Line > 0 && sb.Length > start)
            _lineMarks.Add((start, sb.Length, span.Line));
    }

    /// <summary>
    /// P5-2: карта строк по отметкам. Идём в порядке отметок (дети — раньше
    /// родителя) и заполняем только ещё не занятые строки: так вложенный
    /// оператор выигрывает у объемлющего.
    /// </summary>
    private SourceMap BuildSourceMap(string code, int prefixLength)
    {
        if (_lineMarks.Count == 0) return SourceMap.Empty;

        var lineStarts = new List<int> { 0 };
        for (var i = 0; i < code.Length; i++)
            if (code[i] == '\n') lineStarts.Add(i + 1);

        // 1-based номер строки, в которую попадает смещение (binsearch по началам строк).
        int LineOf(int offset)
        {
            var lo = 0;
            var hi = lineStarts.Count - 1;
            while (lo < hi)
            {
                var mid = (lo + hi + 1) / 2;
                if (lineStarts[mid] <= offset) lo = mid;
                else hi = mid - 1;
            }
            return lo + 1;
        }

        var byLine = new SortedDictionary<int, int>();
        foreach (var (start, end, sourceLine) in _lineMarks)
        {
            var from = LineOf(prefixLength + start);
            var to = LineOf(prefixLength + end - 1);
            for (var line = from; line <= to; line++)
                byLine.TryAdd(line, sourceLine);
        }

        return byLine.Count == 0
            ? SourceMap.Empty
            : new SourceMap(byLine
                .Select(kv => new SourceMapEntry(kv.Key, kv.Value))
                .ToArray());
    }

    // ───────────── declarations ─────────────

    private void EmitFuncDecl(StringBuilder sb, FuncDeclAst f)
    {
        EmitWithComments(sb, f.Span, 0,
            () => Marked(sb, f.Span, () => EmitFuncDeclCore(sb, f)));
    }

    private void EmitFuncDeclCore(StringBuilder sb, FuncDeclAst f)
    {
        // Preprocessors НЕ эмитятся здесь — они уже в общем списке Generate
        // (отсортированы по Span.Line вместе с functions и top-level statements).

        // bsldoc-типы из аннотаций TypedBSL: после компиляции типы иначе теряются,
        // а текст комментария читают и человек (обычный BSL), и EDT/BSL LS, и
        // `--gen-extern` (см. BslDocTypeRenderer).
        if (f.IsExport && !f.Name.StartsWith(GeneratedNames.Prefix, StringComparison.Ordinal))
            EmitBsldocTypes(sb, f);

        var ctxDirective = f.Context.Directive();
        if (_emitDirectives && ctxDirective is not null) sb.AppendLine(ctxDirective);

        foreach (var d in f.CompilerDirectives)
            if (MethodContextExtensions.Parse(d) == MethodContext.Unknown)
                sb.AppendLine(d);

        var kw = f.IsFunction ? "Функция" : "Процедура";
        var endKw = f.IsFunction ? "КонецФункции" : "КонецПроцедуры";
        var asyncPrefix = f.IsAsync ? "Асинх " : "";
        var exportSuffix = f.IsExport ? " Экспорт" : "";
        var paramsList = string.Join(", ", f.Params.Select(p =>
            p.DefaultValue is null
                ? p.Name
                : $"{p.Name} = {EmitExpr(p.DefaultValue)}"));

        sb.AppendLine($"{asyncPrefix}{kw} {f.Name}({paramsList}){exportSuffix}");

        if (f.LocalVars.Count > 0)
            sb.AppendLine($"    Перем {string.Join(", ", f.LocalVars.Select(v => v.Name))};");

        var savedContext = _currentContext;
        _currentContext = f.Context;
        EmitBlock(sb, f.Body, 1);
        _currentContext = savedContext;

        sb.AppendLine(endKw);
    }

    // ───────────── statements ─────────────

    private void EmitBlock(StringBuilder sb, BlockStmtAst block, int indent)
    {
        foreach (var s in block.Statements) EmitStmt(sb, s, indent);
    }

    private void EmitStmt(StringBuilder sb, StmtAst stmt, int indent)
    {
        EmitWithComments(sb, stmt.Span, indent,
            () => Marked(sb, stmt.Span, () => EmitStmtCore(sb, stmt, indent)));
    }

    private void EmitStmtCore(StringBuilder sb, StmtAst stmt, int indent)
    {
        var ind = new string(' ', indent * 4);
        switch (stmt)
        {
            case AssignmentStmtAst a:
                sb.AppendLine($"{ind}{EmitExpr(a.Target)} = {EmitExpr(a.Value)};");
                break;

            case CallStmtAst c:
                sb.AppendLine($"{ind}{EmitExpr(c.Call)};");
                break;

            case ReturnStmtAst r:
                sb.AppendLine(r.Value is null ? $"{ind}Возврат;" : $"{ind}Возврат {EmitExpr(r.Value)};");
                break;

            case IfStmtAst i:
                sb.AppendLine($"{ind}Если {EmitExpr(i.Condition)} Тогда");
                EmitBlock(sb, i.ThenBody, indent + 1);
                foreach (var (cond, body) in i.ElseIfs)
                {
                    sb.AppendLine($"{ind}ИначеЕсли {EmitExpr(cond)} Тогда");
                    EmitBlock(sb, body, indent + 1);
                }
                if (i.ElseBody is not null)
                {
                    sb.AppendLine($"{ind}Иначе");
                    EmitBlock(sb, i.ElseBody, indent + 1);
                }
                sb.AppendLine($"{ind}КонецЕсли;");
                break;

            case WhileStmtAst w:
                sb.AppendLine($"{ind}Пока {EmitExpr(w.Condition)} Цикл");
                EmitBlock(sb, w.Body, indent + 1);
                sb.AppendLine($"{ind}КонецЦикла;");
                break;

            case ForStmtAst f:
                sb.AppendLine($"{ind}Для {f.Variable} = {EmitExpr(f.From)} По {EmitExpr(f.To)} Цикл");
                EmitBlock(sb, f.Body, indent + 1);
                sb.AppendLine($"{ind}КонецЦикла;");
                break;

            case ForEachStmtAst fe:
                sb.AppendLine($"{ind}Для Каждого {fe.Variable} Из {EmitExpr(fe.In)} Цикл");
                EmitBlock(sb, fe.Body, indent + 1);
                sb.AppendLine($"{ind}КонецЦикла;");
                break;

            case TryStmtAst t:
                sb.AppendLine($"{ind}Попытка");
                EmitBlock(sb, t.TryBody, indent + 1);
                sb.AppendLine($"{ind}Исключение");
                EmitBlock(sb, t.ExceptBody, indent + 1);
                sb.AppendLine($"{ind}КонецПопытки;");
                break;

            case ContinueStmtAst:
                sb.AppendLine($"{ind}Продолжить;");
                break;

            case BreakStmtAst:
                sb.AppendLine($"{ind}Прервать;");
                break;

            case RaiseStmtAst ra:
                sb.AppendLine(ra.Value is null
                    ? $"{ind}ВызватьИсключение;"
                    : $"{ind}ВызватьИсключение {EmitExpr(ra.Value)};");
                break;

            case ExecuteStmtAst ex:
                sb.AppendLine($"{ind}Выполнить({EmitExpr(ex.Arg)});");
                break;

            case GotoStmtAst g:
                sb.AppendLine($"{ind}Перейти ~{g.Label};");
                break;

            case LabelStmtAst lbl:
                sb.AppendLine($"{ind}~{lbl.Name}:");
                if (lbl.Inner is not null) EmitStmt(sb, lbl.Inner, indent);
                break;

            case AddHandlerStmtAst ah:
                sb.AppendLine($"{ind}ДобавитьОбработчик {EmitExpr(ah.Event)}, {EmitExpr(ah.Handler)};");
                break;

            case RemoveHandlerStmtAst rh:
                sb.AppendLine($"{ind}УдалитьОбработчик {EmitExpr(rh.Event)}, {EmitExpr(rh.Handler)};");
                break;

            case WaitStmtAst ws:
                sb.AppendLine($"{ind}Ждать {EmitExpr(ws.Operand)};");
                break;

            case BlockStmtAst bl:
                EmitBlock(sb, bl, indent);
                break;

            case RegionStmtAst r:
                sb.AppendLine($"{ind}#Область {r.Name}");
                break;

            case EndRegionStmtAst:
                sb.AppendLine($"{ind}#КонецОбласти");
                break;

            case VarDeclStmtAst:
                break;
        }
    }

    // ───────────── expressions ─────────────

    private string EmitExpr(ExprAst expr, Dictionary<string, string>? renames = null)
        => expr switch
        {
            LiteralExprAst lit => EmitLiteral(lit),
            IdentifierExprAst id => renames?.GetValueOrDefault(id.Name) ?? id.Name,
            // `?.` разворачивается в `?(...)` проходом NullSafeDesugarPass; сюда
            // доходить не должен — иначе обращение молча потеряло бы проверку.
            MemberAccessExprAst { Safe: true } =>
                throw new InvalidOperationException(
                    "Опциональная цепочка '?.' должна быть развёрнута NullSafeDesugarPass."),
            MemberAccessExprAst m => $"{EmitExpr(m.Target, renames)}.{m.Member}",
            IndexAccessExprAst ix => $"{EmitExpr(ix.Target, renames)}[{EmitExpr(ix.Index, renames)}]",
            CallExprAst c => EmitCall(c, renames),
            BinaryExprAst b => EmitBinary(b, renames),
            UnaryExprAst u => EmitUnary(u, renames),
            TernaryExprAst t => EmitTernary(t, renames),
            NewExprAst n => EmitNew(n, renames),
            WaitExprAst w => $"Ждать {EmitExpr(w.Operand, renames)}",
            LambdaExprAst lam => EmitStrayLambda(lam),
            // Z1: необработанный lowering'ом литерал — всегда баг компилятора.
            // Раньше оба уходили в `_ => "Неопределено"` без диагностики, и
            // данные тихо терялись (`{...X, Поле: [...X.Поле, Ф]}`).
            ArrayLiteralExprAst arr => EmitUnlowered(
                arr, "Литерал массива", "Inline Array Desugar"),
            StructLiteralExprAst s => EmitUnlowered(
                s, "Литерал структуры", "Inline Struct Desugar"),
            CaseExprAst c => EmitUnlowered(
                c, "Выбор", "Match Desugar"),
            _ => "Неопределено",
        };

    private string EmitStrayLambda(LambdaExprAst lam)
    {
        Error(lam.Span,
            "[internal] Лямбда дошла до кодогенератора. " +
            "Проход Defunctionalizer должен был устранить все лямбды вне интринсиков.",
            DiagnosticCodes.InternalError);
        return "/*stray-lambda*/";
    }

    private string EmitUnlowered(ExprAst expr, string what, string pass)
    {
        Error(expr.Span,
            $"[internal] {what} дошёл до кодогенератора. " +
            $"Проход {pass} должен был развернуть его раньше.",
            DiagnosticCodes.InternalError);
        return "/*unlowered*/";
    }

    private string EmitCall(CallExprAst c, Dictionary<string, string>? renames)
    {
        // Недописанное обращение (`X.`, `Модуль.`, `X.Поле.`) — incompleteAccess
        // (P4-21a): после точки в исходнике нет имени. Печатаем как есть, без
        // синтетических `()`: иначе `Сообщить(X.)` превращалось в `Сообщить(X)`,
        // а `X.;` — в вызов `X()`. Диагностика уже выдана семантикой.
        if (c.Incomplete)
            return $"{EmitExpr(c.Target, renames)}.";

        if (c.Target is IdentifierExprAst id && IntrinsicRegistry.TryGet(id.Name, out var kind))
            return EmitIntrinsicCall(kind, c, renames);

        var target = EmitExpr(c.Target, renames);
        var args = string.Join(", ", c.Arguments.Select(a => a is null ? "" : EmitExpr(a, renames)));
        return $"{target}({args})";
    }

    private string EmitIntrinsicCall(IntrinsicKind kind, CallExprAst c, Dictionary<string, string>? outerRenames)
    {
        // Runtime-identity — отдельные ветки
        if (kind == IntrinsicKind.EtoTipZnch)
            return EmitEtoTipZnch(c, outerRenames);
        if (kind == IntrinsicKind.ImyaTipa)
            return EmitImyaTipa(c, outerRenames);

        var lambda = c.Arguments.OfType<LambdaExprAst>().FirstOrDefault();

        // Inline-helper умеет работать только с expression-лямбдой.
        // block-лямбда (или её отсутствие — переменная) идёт в runtime-путь.
        if (lambda is null || lambda.IsBlockBody)
            return EmitRuntimeIntrinsicCall(kind, c, outerRenames);

        // Inline-путь — expression-лямбда:
        var helperName = GeneratedNames.HoFHelperName(kind.ToString().ToLowerInvariant(), _helperCounter++);
        var arrArg = EmitExpr(c.Arguments[0]!, outerRenames);

        string? initialArg = null;
        if (kind == IntrinsicKind.Reduce)
        {
            if (c.Arguments.Count < 3 || c.Arguments[2] is null)
            {
                Error(c.Span, "Свернуть требует третий аргумент — начальное значение",
                    DiagnosticCodes.WrongArgCount);
                return "/*reduce-noinit*/";
            }
            initialArg = EmitExpr(c.Arguments[2]!, outerRenames);
        }

        var bodyRenames = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var lambdaParamNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        if (kind == IntrinsicKind.Reduce)
        {
            if (lambda.Params.Count < 2)
            {
                Error(lambda.Span, "Свернуть требует лямбду с двумя параметрами: (acc, x)",
                    DiagnosticCodes.WrongArgCount);
                return "/*reduce-params*/";
            }
            bodyRenames[lambda.Params[0].Name] = "__acc";
            bodyRenames[lambda.Params[1].Name] = "__el";
            lambdaParamNames.Add(lambda.Params[0].Name);
            lambdaParamNames.Add(lambda.Params[1].Name);
        }
        else
        {
            if (lambda.Params.Count < 1)
            {
                Error(lambda.Span, "Лямбда интринсика требует как минимум один параметр",
                    DiagnosticCodes.WrongArgCount);
                return "/*lambda-params*/";
            }
            bodyRenames[lambda.Params[0].Name] = "__el";
            lambdaParamNames.Add(lambda.Params[0].Name);
        }

        var freeVars = new List<string>();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var name in FreeVarCollector.Collect(lambda.Body, lambdaParamNames, _globalNames))
        {
            if (IntrinsicRegistry.TryGet(name, out _)) continue;
            if (seen.Add(name)) freeVars.Add(name);
        }

        var helperCaptureParams = new List<string>(freeVars.Count);
        var captureArgs = new List<string>(freeVars.Count);
        for (int i = 0; i < freeVars.Count; i++)
        {
            var capName = $"{GeneratedNames.CaptureParamPrefix}{i}";
            bodyRenames[freeVars[i]] = capName;
            helperCaptureParams.Add(capName);
            captureArgs.Add(outerRenames?.GetValueOrDefault(freeVars[i]) ?? freeVars[i]);
        }

        var bodyStr = EmitExpr(lambda.Body, bodyRenames);
        EmitHelper(kind, helperName, bodyStr, helperCaptureParams);

        var args = kind == IntrinsicKind.Reduce
            ? new[] { arrArg, initialArg! }.Concat(captureArgs)
            : new[] { arrArg }.Concat(captureArgs);
        return $"{helperName}({string.Join(", ", args)})";
    }

    private void EmitHelper(IntrinsicKind kind, string name, string body, IReadOnlyList<string> captureParams)
    {
        var extra = captureParams.Count > 0 ? ", " + string.Join(", ", captureParams) : "";
        var h = new StringBuilder();

        // Директива контекста — тот же, что у функции-хозяина.
        var directive = _emitDirectives ? _currentContext.Directive() : null;
        if (directive is not null) h.AppendLine(directive);

        switch (kind)
        {
            case IntrinsicKind.Map:
                h.AppendLine($"Функция {name}(__arr{extra})");
                h.AppendLine("    __res = Новый Массив;");
                h.AppendLine("    Для Каждого __el Из __arr Цикл");
                h.AppendLine($"        __res.Добавить({body});");
                h.AppendLine("    КонецЦикла;");
                h.AppendLine("    Возврат __res;");
                h.AppendLine("КонецФункции");
                break;

            case IntrinsicKind.Filter:
                h.AppendLine($"Функция {name}(__arr{extra})");
                h.AppendLine("    __res = Новый Массив;");
                h.AppendLine("    Для Каждого __el Из __arr Цикл");
                h.AppendLine($"        Если {body} Тогда");
                h.AppendLine("            __res.Добавить(__el);");
                h.AppendLine("        КонецЕсли;");
                h.AppendLine("    КонецЦикла;");
                h.AppendLine("    Возврат __res;");
                h.AppendLine("КонецФункции");
                break;

            case IntrinsicKind.Reduce:
                h.AppendLine($"Функция {name}(__arr, __acc{extra})");
                h.AppendLine("    Для Каждого __el Из __arr Цикл");
                h.AppendLine($"        __acc = {body};");
                h.AppendLine("    КонецЦикла;");
                h.AppendLine("    Возврат __acc;");
                h.AppendLine("КонецФункции");
                break;

            case IntrinsicKind.ForEach:
                h.AppendLine($"Процедура {name}(__arr{extra})");
                h.AppendLine("    Для Каждого __el Из __arr Цикл");
                h.AppendLine($"        {body};");
                h.AppendLine("    КонецЦикла;");
                h.AppendLine("КонецПроцедуры");
                break;
        }
        _helpers.Add(h.ToString());
    }

    private string EmitRuntimeIntrinsicCall(
        IntrinsicKind kind, CallExprAst c, Dictionary<string, string>? outerRenames)
    {
        if (c.Arguments.Count < 2
            || c.Arguments[0] is not { } arrExpr
            || c.Arguments[1] is not { } fnExpr)
        {
            Error(c.Span, "Интринсик требует как минимум два аргумента",
                DiagnosticCodes.WrongArgCount);
            return "/*runtime-badargs*/";
        }

        var arrArg = EmitExpr(arrExpr, outerRenames);
        var fnArg = EmitExpr(fnExpr, outerRenames);

        string? initialArg = null;
        if (kind == IntrinsicKind.Reduce)
        {
            if (c.Arguments.Count < 3 || c.Arguments[2] is not { } initExpr)
            {
                Error(c.Span, "Свернуть требует третий аргумент — начальное значение",
                    DiagnosticCodes.WrongArgCount);
                return "/*reduce-noinit*/";
            }
            initialArg = EmitExpr(initExpr, outerRenames);
        }

        var rtHelperName = GeneratedNames.RuntimeHoFHelperName(kind.ToString().ToLowerInvariant(), _rtHelperCounter++);
        EmitRuntimeHelper(kind, rtHelperName);

        return kind == IntrinsicKind.Reduce
            ? $"{rtHelperName}({arrArg}, {fnArg}, {initialArg})"
            : $"{rtHelperName}({arrArg}, {fnArg})";
    }

    private void EmitRuntimeHelper(IntrinsicKind kind, string name)
    {
        var h = new StringBuilder();
        var directive = _emitDirectives ? _currentContext.Directive() : null;
        if (directive is not null) h.AppendLine(directive);

        // Диспетчер специализирован по арности: Преобразовать/Фильтр/ДляКаждого
        // зовут его с одним аргументом, Свернуть — с двумя.
        var dispatcherArity = kind == IntrinsicKind.Reduce ? 2 : 1;
        var dispatcherName = _dispatcherModuleName is not null
            ? $"{_dispatcherModuleName}.{GeneratedNames.InvokeName(dispatcherArity)}"
            : _currentContext.DispatcherName(dispatcherArity);

        switch (kind)
        {
            case IntrinsicKind.Map:
                h.AppendLine($"Функция {name}(__arr, __f)");
                h.AppendLine("    __res = Новый Массив;");
                h.AppendLine("    Для Каждого __el Из __arr Цикл");
                h.AppendLine($"        __res.Добавить({dispatcherName}(__f, __el));");
                h.AppendLine("    КонецЦикла;");
                h.AppendLine("    Возврат __res;");
                h.AppendLine("КонецФункции");
                break;

            case IntrinsicKind.Filter:
                h.AppendLine($"Функция {name}(__arr, __f)");
                h.AppendLine("    __res = Новый Массив;");
                h.AppendLine("    Для Каждого __el Из __arr Цикл");
                h.AppendLine($"        Если {dispatcherName}(__f, __el) Тогда");
                h.AppendLine("            __res.Добавить(__el);");
                h.AppendLine("        КонецЕсли;");
                h.AppendLine("    КонецЦикла;");
                h.AppendLine("    Возврат __res;");
                h.AppendLine("КонецФункции");
                break;

            case IntrinsicKind.Reduce:
                h.AppendLine($"Функция {name}(__arr, __f, __acc)");
                h.AppendLine("    Для Каждого __el Из __arr Цикл");
                h.AppendLine($"        __acc = {dispatcherName}(__f, __acc, __el);");
                h.AppendLine("    КонецЦикла;");
                h.AppendLine("    Возврат __acc;");
                h.AppendLine("КонецФункции");
                break;

            case IntrinsicKind.ForEach:
                h.AppendLine($"Процедура {name}(__arr, __f)");
                h.AppendLine("    Для Каждого __el Из __arr Цикл");
                h.AppendLine($"        {dispatcherName}(__f, __el);");
                h.AppendLine("    КонецЦикла;");
                h.AppendLine("КонецПроцедуры");
                break;
        }
        _helpers.Add(h.ToString());
    }

    private void CollectRecordContexts(ModuleAst module)
    {
        foreach (var f in module.Declarations)
        {
            _currentContext = f.Context;
            CollectRecordUsageInStmt(f.Body);
        }
        _currentContext = module.DefaultContext;
        CollectRecordUsageInStmt(module.TopLevelStatements);
    }

    private void CollectRecordUsageInStmt(StmtAst stmt)
    {
        switch (stmt)
        {
            case BlockStmtAst b:
                foreach (var s in b.Statements) CollectRecordUsageInStmt(s);
                break;
            case AssignmentStmtAst a:
                CollectRecordUsageInExpr(a.Target);
                CollectRecordUsageInExpr(a.Value);
                break;
            case CallStmtAst c:
                CollectRecordUsageInExpr(c.Call);
                break;
            case ReturnStmtAst r:
                if (r.Value is not null) CollectRecordUsageInExpr(r.Value);
                break;
            case IfStmtAst i:
                CollectRecordUsageInExpr(i.Condition);
                CollectRecordUsageInStmt(i.ThenBody);
                foreach (var (cond, body) in i.ElseIfs)
                {
                    CollectRecordUsageInExpr(cond);
                    CollectRecordUsageInStmt(body);
                }
                if (i.ElseBody is not null) CollectRecordUsageInStmt(i.ElseBody);
                break;
            case WhileStmtAst w:
                CollectRecordUsageInExpr(w.Condition);
                CollectRecordUsageInStmt(w.Body);
                break;
            case ForStmtAst f:
                CollectRecordUsageInExpr(f.From);
                CollectRecordUsageInExpr(f.To);
                CollectRecordUsageInStmt(f.Body);
                break;
            case ForEachStmtAst fe:
                CollectRecordUsageInExpr(fe.In);
                CollectRecordUsageInStmt(fe.Body);
                break;
            case TryStmtAst t:
                CollectRecordUsageInStmt(t.TryBody);
                CollectRecordUsageInStmt(t.ExceptBody);
                break;
            case RaiseStmtAst ra:
                if (ra.Value is not null) CollectRecordUsageInExpr(ra.Value);
                break;
            case ExecuteStmtAst ex:
                CollectRecordUsageInExpr(ex.Arg);
                break;
            case AddHandlerStmtAst ah:
                CollectRecordUsageInExpr(ah.Event);
                CollectRecordUsageInExpr(ah.Handler);
                break;
            case RemoveHandlerStmtAst rh:
                CollectRecordUsageInExpr(rh.Event);
                CollectRecordUsageInExpr(rh.Handler);
                break;
            case WaitStmtAst ws:
                CollectRecordUsageInExpr(ws.Operand);
                break;
            case LabelStmtAst lbl:
                if (lbl.Inner is not null) CollectRecordUsageInStmt(lbl.Inner);
                break;
        }
    }

    private void CollectRecordUsageInExpr(ExprAst expr)
    {
        switch (expr)
        {
            case LiteralExprAst:
            case IdentifierExprAst:
                return;
            case NewExprAst n when n.TypeName is not null
                                  && _recordNames.Contains(n.TypeName.ToString()):
                {
                    var name = n.TypeName.ToString();
                    if (!_recordUsageContexts.TryGetValue(name, out var set))
                        _recordUsageContexts[name] = set = new HashSet<MethodContext>();
                    set.Add(_currentContext);
                    foreach (var a in n.Arguments)
                        if (a is not null) CollectRecordUsageInExpr(a);
                    break;
                }
            case NewExprAst n:
                if (n.TypeExpr is not null) CollectRecordUsageInExpr(n.TypeExpr);
                foreach (var a in n.Arguments)
                    if (a is not null) CollectRecordUsageInExpr(a);
                break;
            case MemberAccessExprAst m:
                CollectRecordUsageInExpr(m.Target);
                break;
            case IndexAccessExprAst ix:
                CollectRecordUsageInExpr(ix.Target);
                CollectRecordUsageInExpr(ix.Index);
                break;
            case CallExprAst c:
                CollectRecordUsageInExpr(c.Target);
                foreach (var a in c.Arguments)
                    if (a is not null) CollectRecordUsageInExpr(a);
                break;
            case BinaryExprAst b:
                CollectRecordUsageInExpr(b.Left);
                CollectRecordUsageInExpr(b.Right);
                break;
            case UnaryExprAst u:
                CollectRecordUsageInExpr(u.Operand);
                break;
            case TernaryExprAst t:
                CollectRecordUsageInExpr(t.Condition);
                CollectRecordUsageInExpr(t.Then);
                CollectRecordUsageInExpr(t.Else);
                break;
            case WaitExprAst w:
                CollectRecordUsageInExpr(w.Operand);
                break;
            case LambdaExprAst lam:
                CollectRecordUsageInExpr(lam.Body);
                if (lam.BlockBody is not null)
                    CollectRecordUsageInStmt(lam.BlockBody);
                break;
            case ArrayLiteralExprAst arr:
                foreach (var el in arr.Elements) CollectRecordUsageInExpr(el.Value);
                break;
            case StructLiteralExprAst s:
                foreach (var f in s.Fields)
                    switch (f)
                    {
                        case NamedStructFieldAst nf: CollectRecordUsageInExpr(nf.Value); break;
                        case SpreadStructFieldAst sf: CollectRecordUsageInExpr(sf.Value); break;
                    }
                break;
        }
    }

    private string EmitLiteral(LiteralExprAst lit) => lit.Kind switch
    {
        LiteralKind.Number => FormatNumber(lit.Value),
        LiteralKind.String => lit.Value?.ToString() ?? "\"\"",
        LiteralKind.Boolean => lit.Value is true ? "Истина" : "Ложь",
        LiteralKind.Undefined => "Неопределено",
        LiteralKind.Null => "NULL",
        LiteralKind.Date => lit.Value?.ToString() ?? "''",
        _ => "Неопределено",
    };

    /// <summary>
    /// Числовой литерал в BSL — всегда с точкой и без культуры: разделитель
    /// дробной части зависит от локали машины, где идёт компиляция, а BSL
    /// (и 1С, и OneScript) понимает только точку — запятая там разделитель
    /// аргументов. Найдено прогоном сгенерированного BSL в OneScript
    /// (<c>0.05</c> в ru-RU печаталось как <c>0,05</c>).
    /// </summary>
    private static string FormatNumber(object? value) => value switch
    {
        null => "0",
        double d => d.ToString(CultureInfo.InvariantCulture),
        _ => Convert.ToString(value, CultureInfo.InvariantCulture) ?? "0",
    };

    private string EmitBinary(BinaryExprAst b, Dictionary<string, string>? r)
    {
        var op = BinaryOpToText(b.Op);
        var left = EmitBinaryOperand(b.Left, b.Op, isRight: false, r);
        var right = EmitBinaryOperand(b.Right, b.Op, isRight: true, r);
        return $"{left} {op} {right}";
    }

    /// <summary>
    /// Эмитит операнд бинарного выражения, добавляя скобки там, где нужно
    /// сохранить AST-приоритет в BSL-тексте:
    ///   - childPrec &lt; parentPrec — ребёнок ниже по приоритету, скобки нужны;
    ///   - childPrec == parentPrec и isRight — для лево-ассоциативных операторов
    ///     правая часть того же приоритета требует скобок;
    ///   - childPrec &gt; parentPrec — без скобок.
    ///
    /// Без этого шага AST <c>(A + B) * C</c> эмитился бы как <c>A + B * C</c>,
    /// и runtime (или BSL-парсер) вычислил бы неправильно.
    /// </summary>
    private string EmitBinaryOperand(
        ExprAst operand, BinaryOp parentOp, bool isRight,
        Dictionary<string, string>? r)
    {
        var text = EmitExpr(operand, r);
        if (operand is not BinaryExprAst child) return text;

        var parentPrec = BinaryOpPrecedence.Get(parentOp);
        var childPrec = BinaryOpPrecedence.Get(child.Op);

        var needParens = childPrec < parentPrec
            || (childPrec == parentPrec && isRight);

        return needParens ? $"({text})" : text;
    }

    private static string BinaryOpToText(BinaryOp op) => op switch
    {
        BinaryOp.Add => "+",
        BinaryOp.Sub => "-",
        BinaryOp.Mul => "*",
        BinaryOp.Div => "/",
        BinaryOp.Mod => "%",
        BinaryOp.And => "И",
        BinaryOp.Or => "ИЛИ",
        BinaryOp.Eq => "=",
        BinaryOp.Neq => "<>",
        BinaryOp.Lt => "<",
        BinaryOp.Gt => ">",
        BinaryOp.Lte => "<=",
        BinaryOp.Gte => ">=",
        // `??` разворачивается в `?(...)` проходом CoalesceDesugarPass; сюда
        // доходить не должен — молчаливый '+' скрыл бы поломку lowering'а.
        BinaryOp.Coalesce => throw new InvalidOperationException(
            "Оператор '??' должен быть развёрнут CoalesceDesugarPass."),
        _ => "+",
    };

    private string EmitUnary(UnaryExprAst u, Dictionary<string, string>? r) => u.Op switch
    {
        UnaryOp.Not => $"НЕ {EmitExpr(u.Operand, r)}",
        UnaryOp.Minus => $"-{EmitExpr(u.Operand, r)}",
        UnaryOp.Plus => $"+{EmitExpr(u.Operand, r)}",
        _ => EmitExpr(u.Operand, r),
    };

    private string EmitTernary(TernaryExprAst t, Dictionary<string, string>? r)
        => $"?( {EmitExpr(t.Condition, r)}, {EmitExpr(t.Then, r)}, {EmitExpr(t.Else, r)} )";

    private string EmitNew(NewExprAst n, Dictionary<string, string>? r)
    {
        if (n.TypeName is not null)
        {
            var typeName = n.TypeName.ToString();

            // Local record
            if (_recordNames.Contains(typeName))
            {
                var argList = string.Join(", ", n.Arguments.Select(a => a is null ? "" : EmitExpr(a, r)));
                return $"{GeneratedNames.RecordHelperName(typeName, _currentContext.Suffix())}({argList})";
            }

            // Cross-module record: "A.Point" → A.__typedbsl_record_Point(...)
            var dot = typeName.LastIndexOf('.');
            if (dot > 0)
            {
                var moduleName = typeName[..dot];
                var shortName = typeName[(dot + 1)..];
                var argList = string.Join(", ", n.Arguments.Select(a => a is null ? "" : EmitExpr(a, r)));
                return $"{moduleName}.{GeneratedNames.RecordHelperName(shortName, "")}({argList})";
            }

            var argList2 = string.Join(", ", n.Arguments.Select(a => a is null ? "" : EmitExpr(a, r)));
            return n.Arguments.Count == 0
                ? $"Новый {n.TypeName}"
                : $"Новый {n.TypeName}({argList2})";
        }
        var typeArg = n.TypeExpr is not null ? EmitExpr(n.TypeExpr, r) : "";
        var allArgs = new[] { typeArg }
            .Concat(n.Arguments.Select(a => a is null ? "" : EmitExpr(a, r)));
        return $"Новый({string.Join(", ", allArgs)})";
    }

    private void EmitRecordHelperCore(
        StringBuilder sb, RecordDeclAst record, MethodContext ctx, string qualifiedName)
    {
        // Тот же контракт, что в EmitFuncDeclCore: директива эмитится
        // только если _emitDirectives (например, moduleKind=Server/Client).
        // Для ServerCommon/ClientCommon — директив не эмитим, иначе
        // выходной BSL невалиден в общем модуле.
        var directive = _emitDirectives ? ctx.Directive() : null;
        if (directive is not null) sb.AppendLine(directive);

        var helperName = GeneratedNames.RecordHelperName(record.Name, ctx.Suffix());
        var exportSuffix = record.IsExport ? " Экспорт" : "";
        var fields = record.Fields.Select(f => f.Name).ToList();

        var allKeys = new List<string> { GeneratedNames.TypeMarker };
        allKeys.AddRange(fields);
        var keyList = "\"" + string.Join(", ", allKeys) + "\"";

        // P3-7: `Record Point(X: Число, Y: Число = 0)` → `Функция ...(X, Y = 0)`:
        // значение по умолчанию подставляет сама платформа 1С, если аргумент
        // не передан (грамматика допускает в defaultValue только константы).
        var paramList = string.Join(", ", record.Fields.Select(f =>
            f.DefaultValue is null
                ? f.Name
                : $"{f.Name} = {EmitExpr(f.DefaultValue)}"));
        var allArgs = new List<string> { "\"" + qualifiedName + "\"" };
        allArgs.AddRange(fields);
        var argList = string.Join(", ", allArgs);

        sb.AppendLine($"Функция {helperName}({paramList}){exportSuffix}");
        sb.AppendLine($"    Возврат Новый Структура({keyList}, {argList});");
        sb.AppendLine("КонецФункции");
    }

    private string EmitEtoTipZnch(CallExprAst c, Dictionary<string, string>? outerRenames)
    {
        if (c.Arguments.Count < 2
            || c.Arguments[0] is not { } objExpr
            || c.Arguments[1] is not { } nameExpr)
        {
            Error(c.Span, "ЭтоТипЗнч требует два аргумента: (объект, имя типа)",
                DiagnosticCodes.WrongArgCount);
            return "Ложь";
        }

        var objArg = EmitExpr(objExpr, outerRenames);
        var nameArg = nameExpr is IdentifierExprAst id && _recordNames.Contains(id.Name)
            ? "\"" + _recordQualifiedNames[id.Name] + "\""
            : EmitExpr(nameExpr, outerRenames);

        var helperName = GetOrCreateEtoTipZnchHelper(c.Span);
        return $"{helperName}({objArg}, {nameArg})";
    }

    private string EmitImyaTipa(CallExprAst c, Dictionary<string, string>? outerRenames)
    {
        if (c.Arguments.Count < 1 || c.Arguments[0] is not { } objExpr)
        {
            Error(c.Span, "ИмяТипа требует один аргумент", DiagnosticCodes.WrongArgCount);
            return "\"\"";
        }

        var objArg = EmitExpr(objExpr, outerRenames);
        var helperName = GetOrCreateImyaTipaHelper(c.Span);
        return $"{helperName}({objArg})";
    }

    private string GetOrCreateEtoTipZnchHelper(SourceSpan span)
    {
        var key = GeneratedNames.EtoTipZnchName(_currentContext.Suffix());
        if (_generatedHelpers.Contains(key)) return key;
        _generatedHelpers.Add(key);

        var h = new StringBuilder();
        var directive = _emitDirectives ? _currentContext.Directive() : null;
        if (directive is not null) h.AppendLine(directive);

        h.AppendLine($"Функция {key}(__obj, __tipName)");
        h.AppendLine("    Если ТипЗнч(__obj) <> Тип(\"Структура\") Тогда");
        h.AppendLine("        Возврат Ложь;");
        h.AppendLine("    КонецЕсли;");
        h.AppendLine($"    Если НЕ __obj.Свойство(\"{GeneratedNames.TypeMarker}\") Тогда");
        h.AppendLine("        Возврат Ложь;");
        h.AppendLine("    КонецЕсли;");
        h.AppendLine($"    Возврат __obj.{GeneratedNames.TypeMarker} = __tipName;");
        h.AppendLine("КонецФункции");
        _helpers.Add(h.ToString());
        return key;
    }

    private string GetOrCreateImyaTipaHelper(SourceSpan span)
    {
        var key = GeneratedNames.ImyaTipaName(_currentContext.Suffix());
        if (_generatedHelpers.Contains(key)) return key;
        _generatedHelpers.Add(key);

        var h = new StringBuilder();
        var directive = _emitDirectives ? _currentContext.Directive() : null;
        if (directive is not null) h.AppendLine(directive);

        h.AppendLine($"Функция {key}(__obj)");
        h.AppendLine("    Если ТипЗнч(__obj) <> Тип(\"Структура\") Тогда");
        h.AppendLine("        Возврат \"\";");
        h.AppendLine("    КонецЕсли;");
        h.AppendLine($"    Если НЕ __obj.Свойство(\"{GeneratedNames.TypeMarker}\") Тогда");
        h.AppendLine("        Возврат \"\";");
        h.AppendLine("    КонецЕсли;");
        h.AppendLine($"    Возврат __obj.{GeneratedNames.TypeMarker};");
        h.AppendLine("КонецФункции");
        _helpers.Add(h.ToString());
        return key;
    }

    /// <summary>
    /// bsldoc-типы из аннотаций TypedBSL (std453) над сигнатурой экспортной
    /// функции:
    /// <code>
    /// // Параметры:
    /// //   Значение - Число
    /// // Возвращаемое значение:
    /// //   Массив из Строка
    /// </code>
    /// Типы исчезают в BSL, но текст комментария остаётся: его видит программист
    /// обычного BSL, подхватывают EDT / BSL Language Server, и его же читает
    /// <c>--gen-extern</c>. Если автор уже описал секции в своём комментарии —
    /// не дублируем. Служебные <c>__typedbsl_*</c> пропускаются (не авторский API).
    /// </summary>
    private void EmitBsldocTypes(StringBuilder sb, FuncDeclAst f)
    {
        if (HasAuthorBsldocSections(f)) return;

        var paramLines = new List<string>();
        foreach (var p in f.Params)
        {
            var text = Extern.BslDocTypeRenderer.Render(p.Type);
            if (text is not null) paramLines.Add($"//   {p.Name} - {text}");
        }

        var returnText = f.IsFunction ? Extern.BslDocTypeRenderer.Render(f.ReturnType) : null;
        if (paramLines.Count == 0 && returnText is null) return;

        if (paramLines.Count > 0)
        {
            sb.AppendLine("// Параметры:");
            foreach (var line in paramLines) sb.AppendLine(line);
        }

        if (returnText is not null)
        {
            sb.AppendLine("// Возвращаемое значение:");
            sb.AppendLine($"//   {returnText}");
        }
    }

    /// <summary>Автор уже написал секции bsldoc («Параметры:» / «Возвращаемое значение:»)?</summary>
    private bool HasAuthorBsldocSections(FuncDeclAst f)
    {
        foreach (var cm in _comments.At(f.Span))
        {
            if (cm.Placement is not (CommentPlacement.LeadingDeclaration
                or CommentPlacement.LeadingStatement))
                continue;
            var text = cm.Text;
            if (text.Contains("Параметры", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Parameters", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Возвращаемое значение", StringComparison.OrdinalIgnoreCase)
                || text.Contains("Returns", StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    private void EmitWithComments(
        StringBuilder sb, SourceSpan span, int indent, Action emit)
    {
        var ind = new string(' ', indent * 4);
        var attached = _comments.At(span);

        foreach (var cm in attached)
            if (cm.Placement is CommentPlacement.LeadingDeclaration
                             or CommentPlacement.LeadingStatement)
                sb.AppendLine($"{ind}{cm.Text}");

        emit();

        foreach (var cm in attached)
            if (cm.Placement == CommentPlacement.TrailingStatement)
                sb.AppendLine($"{ind}{cm.Text}");
    }

    private void Error(SourceSpan span, string message, string code)
        => _diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Error, code));
}
