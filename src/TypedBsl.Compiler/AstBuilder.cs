using Antlr4.Runtime;
using Antlr4.Runtime.Tree;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler;

public sealed class AstBuilder : BSLParserBaseVisitor<AstNode?>
{
    public List<ParseError> Errors { get; } = new();

    public ModuleAst Build(BSLParser.FileContext tree)
    {
        if (Visit(tree) is ModuleAst m) return m;
        throw new InvalidOperationException("AST builder did not produce a ModuleAst from file root.");
    }

    // ───────────── declarations ─────────────

    public override AstNode? VisitFile(BSLParser.FileContext context)
    {
        var span = SpanOf(context);
        var vars = new List<VarDeclAst>();
        var records = new List<RecordDeclAst>();
        var aliases = new List<AliasDeclAst>();
        var funcs = new List<FuncDeclAst>();
        var stmts = new List<StmtAst>();

        var children = context.children;
        if (children is not null)
        {
            foreach (var child in children)
            {
                if (child is null) continue;
                switch (child)
                {
                    case BSLParser.ModuleVarsContext mv:
                        foreach (var mvItem in mv.moduleVar())
                            foreach (var decl in mvItem.moduleVarsList().moduleVarDeclaration())
                                if (Visit(decl) is VarDeclAst v) vars.Add(v);
                        break;
                    case BSLParser.PreprocessorContext pp:
                        if (Visit(pp) is StmtAst st) stmts.Add(st);
                        break;
                    case BSLParser.RecordDeclarationContext rd:
                        if (Visit(rd) is RecordDeclAst r) records.Add(r);
                        break;
                    case BSLParser.AliasDeclarationContext ad:
                        if (Visit(ad) is AliasDeclAst al) aliases.Add(al);
                        break;
                    case BSLParser.SubsContext subs:
                        foreach (var sub in subs.sub())
                            if (Visit(sub) is FuncDeclAst f) funcs.Add(f);
                        break;
                    case BSLParser.FileCodeBlockBeforeSubContext pre:
                        if (Visit(pre) is BlockStmtAst preBlock)
                            stmts.AddRange(preBlock.Statements);
                        break;
                    case BSLParser.FileCodeBlockContext fcb:
                        if (Visit(fcb) is BlockStmtAst endBlock)
                            stmts.AddRange(endBlock.Statements);
                        break;
                }
            }
        }

        var body = new BlockStmtAst(span, stmts);
        return new ModuleAst(
            span, vars, funcs, body,
            Records: records.Count > 0 ? records : null,
            Aliases: aliases.Count > 0 ? aliases : null);
    }

    public override AstNode? VisitRegionStart(BSLParser.RegionStartContext context)
    {
        var span = SpanOf(context);
        var name = context.regionName()?.GetText() ?? "";
        return new RegionStmtAst(span, name);
    }

    public override AstNode? VisitRegionEnd(BSLParser.RegionEndContext context)
        => new EndRegionStmtAst(SpanOf(context));

    public override AstNode? VisitPreprocessor(BSLParser.PreprocessorContext context)
    {
        if (context.regionStart() is { } rs) return Visit(rs);
        if (context.regionEnd() is { } re) return Visit(re);
        return null;
    }

    public override AstNode? VisitModuleVarDeclaration(BSLParser.ModuleVarDeclarationContext context)
    {
        var name = context.var_name().GetText();
        var type = context.typeExpr() is { } te ? Visit(te) as TypeRef : null;
        var isExport = context.EXPORT_KEYWORD() is not null;
        return new VarDeclAst(SpanOf(context), name, type, isExport,
            NameSpan: SpanOf(context.var_name()));
    }

    public override AstNode? VisitSubVarDeclaration(BSLParser.SubVarDeclarationContext context)
    {
        var name = context.var_name().GetText();
        var type = context.typeExpr() is { } te ? Visit(te) as TypeRef : null;
        return new VarDeclAst(SpanOf(context), name, type, IsExport: false,
            NameSpan: SpanOf(context.var_name()));
    }

    public override AstNode? VisitParam(BSLParser.ParamContext context)
    {
        var name = context.IDENTIFIER().GetText();
        var type = context.typeExpr() is { } te ? Visit(te) as TypeRef : null;
        var dflt = context.defaultValue()?.constValue() is { } cv ? Visit(cv) as ExprAst : null;
        var byVal = context.VAL_KEYWORD() is not null;
        return new ParamAst(SpanOf(context), name, type, dflt, byVal,
            NameSpan: SpanOf(context.IDENTIFIER().Symbol));
    }

    public override AstNode? VisitProcedure(BSLParser.ProcedureContext context)
        => BuildFuncDecl(context, context.procDeclaration(), null, context.subCodeBlock(), isFunction: false);

    public override AstNode? VisitFunction(BSLParser.FunctionContext context)
        => BuildFuncDecl(context, null, context.funcDeclaration(), context.subCodeBlock(), isFunction: true);

    public override AstNode? VisitRecordDeclaration(BSLParser.RecordDeclarationContext context)
    {
        var span = SpanOf(context);
        var name = context.IDENTIFIER().GetText();
        var isExport = context.EXPORT_KEYWORD() is not null;

        var fields = new List<ParamAst>();
        if (context.paramList() is { } pl)
            foreach (var p in pl.param())
                if (Visit(p) is ParamAst pa) fields.Add(pa);

        // P3-8: в теле Record'а допустимы и функции, и процедуры (void-методы).
        // Идём по children, чтобы сохранить порядок объявления.
        var methods = new List<FuncDeclAst>();
        if (context.children is not null)
        {
            foreach (var child in context.children)
            {
                if (child is BSLParser.FunctionContext or BSLParser.ProcedureContext
                    && Visit(child) is FuncDeclAst m)
                    methods.Add(m);
            }
        }

        // P2-15h: `Рекорд X = <тип>` — именованный производный Record:
        // схема полей берётся из выражения типа (резолвит семантика).
        var aliasType = context.typeExpr() is { } te ? Visit(te) as TypeRef : null;

        // P2-10: generic-параметры `<T, R: Строка>` — как у функций.
        var genericParams = new List<string>();
        var genericBounds = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        if (context.typeParams() is { } tp)
        {
            foreach (var p in tp.typeParam())
            {
                var pname = p.IDENTIFIER().GetText();
                genericParams.Add(pname);
                if (p.typeExpr() is { } boundCtx && Visit(boundCtx) is TypeRef bound)
                    genericBounds[pname] = bound;
            }
        }

        return new RecordDeclAst(
            span, name, fields,
            Methods: methods.Count > 0 ? methods : null,
            IsExport: isExport,
            NameSpan: SpanOf(context.IDENTIFIER().Symbol),
            AliasType: aliasType,
            GenericParams: genericParams.Count > 0 ? genericParams : null,
            GenericParamBounds: genericBounds.Count > 0 ? genericBounds : null);
    }

    /// <summary>
    /// P-2: <c>Псевдоним Схема = Zod_Объект | Zod_Массив;</c> — union-алиас типа.
    /// </summary>
    /// <remarks>
    /// «Псевдоним» — мягкое ключевое слово: в лексере это обычный
    /// <c>IDENTIFIER</c> (иначе сломались бы <c>Перем Псевдоним</c>,
    /// <c>С.Псевдоним</c>), поэтому текст первого слова проверяется здесь, а
    /// запись <c>HasAliasKeyword</c> превращается в диагностику в семантике
    /// (<c>AstBuilder.Errors</c> конвейер не читает).
    /// </remarks>
    public override AstNode? VisitAliasDeclaration(BSLParser.AliasDeclarationContext context)
    {
        var ids = context.IDENTIFIER();
        var nameCtx = ids[1];
        if (context.typeExpr() is not { } te || Visit(te) is not TypeRef type) return null;

        // P3-12: generic-параметры алиаса и их bounds (`Псевдоним X<T: Число> = ...`).
        var genericParams = new List<string>();
        var genericBounds = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
        if (context.typeParams() is { } tp)
        {
            foreach (var p in tp.typeParam())
            {
                var paramName = p.IDENTIFIER().GetText();
                genericParams.Add(paramName);
                if (p.typeExpr() is { } boundCtx && Visit(boundCtx) is TypeRef bound)
                    genericBounds[paramName] = bound;
            }
        }

        return new AliasDeclAst(
            SpanOf(context), nameCtx.GetText(), type,
            IsExport: context.EXPORT_KEYWORD() is not null,
            NameSpan: SpanOf(nameCtx.Symbol),
            GenericParams: genericParams.Count > 0 ? genericParams : null,
            HasAliasKeyword: IsAliasKeyword(ids[0].GetText()),
            GenericParamBounds: genericBounds.Count > 0 ? genericBounds : null);
    }

    /// <summary>Мягкое ключевое слово объявления алиаса: <c>Псевдоним</c> / <c>Alias</c>.</summary>
    public static bool IsAliasKeyword(string text)
        => text.Equals("Псевдоним", StringComparison.OrdinalIgnoreCase)
           || text.Equals("Alias", StringComparison.OrdinalIgnoreCase);

    private FuncDeclAst BuildFuncDecl(
        ParserRuleContext spanCtx,
        BSLParser.ProcDeclarationContext? proc,
        BSLParser.FuncDeclarationContext? func,
        BSLParser.SubCodeBlockContext? body,
        bool isFunction)
    {
        // Span функции — от PROCEDURE_KEYWORD/FUNCTION_KEYWORD до
        // ENDPROCEDURE_KEYWORD/ENDFUNCTION_KEYWORD. НЕ от spanCtx.Start:
        // preprocessors (#Область, #КонецОбласти) перед функцией входят в
        // procDeclaration, и spanCtx.Start указывает на них. Это ломает
        // сортировку preprocessors+functions по Line в codegen.
        var keywordToken = (Antlr4.Runtime.IToken?)proc?.PROCEDURE_KEYWORD()?.Symbol
            ?? func?.FUNCTION_KEYWORD()?.Symbol;

        var span = keywordToken is null
            ? SpanOf(spanCtx)
            : new SourceSpan(
                keywordToken.Line, keywordToken.Column,
                spanCtx.Stop?.Line ?? keywordToken.Line,
                (spanCtx.Stop?.Column ?? keywordToken.Column)
                    + (spanCtx.Stop?.Text?.Length ?? 0));

        var nameCtx = proc?.subName() ?? func?.subName();
        var name = nameCtx!.GetText();
        var nameSpan = SpanOf(nameCtx);
        var paramList = proc?.paramList() ?? func?.paramList();
        var parameters = paramList is not null ? CollectParams(paramList) : Array.Empty<ParamAst>();
        var returnType = func?.typeExpr() is { } rt ? Visit(rt) as TypeRef : null;
        var isExport = proc?.EXPORT_KEYWORD() is not null || func?.EXPORT_KEYWORD() is not null;
        var isAsync = proc?.ASYNC_KEYWORD() is not null || func?.ASYNC_KEYWORD() is not null;

        // Compiler directives (&НаКлиенте, &Перед, ...)
        var directives = new List<string>();
        if (proc?.compilerDirective() is { } pds)
            foreach (var d in pds) directives.Add(d.GetText());
        if (func?.compilerDirective() is { } fds)
            foreach (var d in fds) directives.Add(d.GetText());
        if (proc?.annotation() is { } pas)
            foreach (var d in pas) directives.Add(d.GetText());
        if (func?.annotation() is { } fas)
            foreach (var d in fas) directives.Add(d.GetText());

        // Preprocessors (#Область / #КонецОбласти перед функцией)
        var preprocessors = new List<StmtAst>();
        if (proc?.preprocessor() is { } pps)
            foreach (var p in pps)
                if (Visit(p) is StmtAst st) preprocessors.Add(st);
        if (func?.preprocessor() is { } fps)
            foreach (var p in fps)
                if (Visit(p) is StmtAst st) preprocessors.Add(st);

        // Generic-параметры <T, R: Строка>
        var genericParams = new List<string>();
        var genericBounds = new Dictionary<string, TypeRef>(StringComparer.Ordinal);

        void CollectTypeParams(BSLParser.TypeParamsContext? tp)
        {
            if (tp is null) return;
            foreach (var p in tp.typeParam())
            {
                var pname = p.IDENTIFIER().GetText();
                genericParams.Add(pname);
                if (p.typeExpr() is { } boundCtx && Visit(boundCtx) is TypeRef bound)
                    genericBounds[pname] = bound;
            }
        }

        CollectTypeParams(proc?.typeParams());
        CollectTypeParams(func?.typeParams());

        // Контекст исполнения из директив
        var context = MethodContext.Unknown;
        foreach (var d in directives)
        {
            var parsed = ParseContext(d);
            if (parsed != MethodContext.Unknown) { context = parsed; break; }
        }

        var localVars = new List<VarDeclAst>();
        if (body?.subVars() is { } sv)
            foreach (var s in sv.subVar())
                foreach (var d in s.subVarsList().subVarDeclaration())
                    if (Visit(d) is VarDeclAst v) localVars.Add(v);

        var codeBlock = body?.codeBlock() is { } cb && Visit(cb) is BlockStmtAst b
            ? b
            : new BlockStmtAst(span, Array.Empty<StmtAst>());

        return new FuncDeclAst(
            span, name, parameters, localVars, returnType, codeBlock,
            isFunction, isExport, isAsync, directives,
            Context: context,
            GenericParams: genericParams.Count > 0 ? genericParams : null,
            Preprocessors: preprocessors.Count > 0 ? preprocessors : null,
            GenericParamBounds: genericBounds.Count > 0 ? genericBounds : null,
            NameSpan: nameSpan);
    }

    private IReadOnlyList<ParamAst> CollectParams(BSLParser.ParamListContext paramList)
    {
        var result = new List<ParamAst>();
        foreach (var p in paramList.param())
            if (Visit(p) is ParamAst pa) result.Add(pa);
        return result;
    }

    // ───────────── statements ─────────────

    public override AstNode? VisitCodeBlock(BSLParser.CodeBlockContext context)
    {
        var stmts = new List<StmtAst>();
        var children = context.children;
        if (children is not null)
        {
            foreach (var child in children)
            {
                if (child is null) continue;
                AstNode? visited = child switch
                {
                    BSLParser.StatementContext s => Visit(s),
                    BSLParser.PreprocessorContext p => Visit(p),
                    _ => null,
                };
                if (visited is StmtAst st) stmts.Add(st);
            }
        }
        return new BlockStmtAst(SpanOf(context), stmts);
    }

    public override AstNode? VisitStatement(BSLParser.StatementContext context)
    {
        // Preprocessor (region) — самый приоритетный, потому что может быть
        // вместе с label/assignment в некоторых грамматиках
        if (context.preprocessor() is { } pp)
            return Visit(pp);

        if (context.letStatement() is { } ls)
            return Visit(ls);

        if (context.label() is { } lbl)
        {
            StmtAst? inner = null;
            if (context.assignment() is { } a) inner = Visit(a) as StmtAst;
            else if (context.callStatement() is { } c) inner = Visit(c) as StmtAst;
            else if (context.waitStatement() is { } w) inner = Visit(w) as StmtAst;
            else if (context.compoundStatement() is { } cs) inner = Visit(cs) as StmtAst;
            else if (context.preprocessor() is { } pInner) inner = Visit(pInner) as StmtAst;
            return new LabelStmtAst(SpanOf(context), lbl.labelName().GetText(), inner);
        }

        if (context.assignment() is { } a2) return Visit(a2);
        if (context.callStatement() is { } c2) return Visit(c2);
        if (context.waitStatement() is { } w2) return Visit(w2);
        if (context.compoundStatement() is { } cs2) return Visit(cs2);

        // Голый `;` или другие statement без полезной нагрузки
        return null;
    }

    public override AstNode? VisitAssignment(BSLParser.AssignmentContext context)
    {
        var target = Visit(context.lValue()) as ExprAst;
        var value = Visit(context.expression()) as ExprAst;
        if (target is null || value is null) return null;
        return new AssignmentStmtAst(SpanOf(context), target, value);
    }

    public override AstNode? VisitLetStatement(BSLParser.LetStatementContext context)
    {
        var span = SpanOf(context);
        // P5-22: при `A: СправочникСсылка.` (trailing dot) ANTLR recovery
        // создаёт letStatement без typeExpr — Visit(null) → NRE. Возвращаем
        // null, statement отбрасывается.
        var idCtx = context.IDENTIFIER();
        if (idCtx is null) return null;
        var name = idCtx.GetText();

        var typeCtx = context.typeExpr();
        if (typeCtx is null) return null;
        var type = Visit(typeCtx) as TypeRef;

        var initCtx = context.expression();
        if (initCtx is null) return null;
        var init = Visit(initCtx) as ExprAst;

        if (type is null || init is null) return null;
        return new LetStmtAst(span, name, type, init);
    }

    public override AstNode? VisitCallStatement(BSLParser.CallStatementContext context)
    {
        ExprAst? baseExpr = null;
        if (context.IDENTIFIER() is { } id)
            baseExpr = new IdentifierExprAst(SpanOf(id.Symbol), id.GetText());
        else if (context.globalMethodCall() is { } gm)
            baseExpr = Visit(gm) as ExprAst;

        if (baseExpr is null) return null;

        var current = ApplyModifiers(baseExpr, context.modifier());

        if (context.accessCall() is { } ac)
        {
            var methodName = ac.methodCall().methodName();
            var member = new MemberAccessExprAst(
                SpanOf(current.Span, ac), current, methodName.GetText(),
                SpanOf(methodName));
            var (args, seps) = ExtractCallArgs(ac.methodCall().doCall());
            current = new CallExprAst(SpanOf(current.Span, ac), member, args, seps);
        }

        // incompleteAccess (trailing dot, `Модуль.`): обращение недописано.
        // Синтетический вызов без аргументов помечаем Incomplete — семантика
        // не считает его вызовом и не выдаёт ложное «функция не найдена».
        var incomplete = context.incompleteAccess() is not null;

        var call = current is CallExprAst c
            ? c
            : new CallExprAst(SpanOf(context), current, Array.Empty<ExprAst?>(), Incomplete: incomplete);

        return new CallStmtAst(SpanOf(context), call);
    }

    public override AstNode? VisitCompoundStatement(BSLParser.CompoundStatementContext context)
    {
        if (context.ifStatement() is { } i) return Visit(i);
        if (context.whileStatement() is { } w) return Visit(w);
        if (context.forStatement() is { } f) return Visit(f);
        if (context.forEachStatement() is { } fe) return Visit(fe);
        if (context.tryStatement() is { } t) return Visit(t);
        if (context.returnStatement() is { } r) return Visit(r);
        if (context.continueStatement() is { } c) return Visit(c);
        if (context.breakStatement() is { } b) return Visit(b);
        if (context.raiseStatement() is { } ra) return Visit(ra);
        if (context.executeStatement() is { } ex) return Visit(ex);
        if (context.gotoStatement() is { } g) return Visit(g);
        if (context.addHandlerStatement() is { } ah) return Visit(ah);
        if (context.removeHandlerStatement() is { } rh) return Visit(rh);
        return null;
    }

    public override AstNode? VisitIfStatement(BSLParser.IfStatementContext context)
    {
        var span = SpanOf(context);
        var branches = context.elsifBranch();
        var condition = Visit(context.ifBranch().expression()) as ExprAst;
        var thenBody = Visit(context.ifBranch().codeBlock()) as BlockStmtAst;

        var elseIfs = new List<(ExprAst, BlockStmtAst)>();
        foreach (var b in branches)
        {
            if (Visit(b.expression()) is ExprAst c && Visit(b.codeBlock()) is BlockStmtAst body)
                elseIfs.Add((c, body));
        }

        var elseBody = context.elseBranch() is { } eb ? Visit(eb.codeBlock()) as BlockStmtAst : null;

        if (condition is null || thenBody is null) return null;
        return new IfStmtAst(span, condition, thenBody, elseIfs, elseBody);
    }

    public override AstNode? VisitWhileStatement(BSLParser.WhileStatementContext context)
    {
        var cond = Visit(context.expression()) as ExprAst;
        var body = Visit(context.codeBlock()) as BlockStmtAst;
        if (cond is null || body is null) return null;
        return new WhileStmtAst(SpanOf(context), cond, body);
    }

    public override AstNode? VisitForStatement(BSLParser.ForStatementContext context)
    {
        var varName = context.IDENTIFIER().GetText();
        var exprs = context.expression();
        var from = exprs.Length > 0 ? Visit(exprs[0]) as ExprAst : null;
        var to = exprs.Length > 1 ? Visit(exprs[1]) as ExprAst : null;
        var body = Visit(context.codeBlock()) as BlockStmtAst;
        if (from is null || to is null || body is null) return null;
        return new ForStmtAst(SpanOf(context), varName, SpanOf(context.IDENTIFIER().Symbol), from, to, body);
    }

    public override AstNode? VisitForEachStatement(BSLParser.ForEachStatementContext context)
    {
        var varName = context.IDENTIFIER().GetText();
        var inn = Visit(context.expression()) as ExprAst;
        var body = Visit(context.codeBlock()) as BlockStmtAst;
        if (inn is null || body is null) return null;
        return new ForEachStmtAst(SpanOf(context), varName, SpanOf(context.IDENTIFIER().Symbol), inn, body);
    }

    public override AstNode? VisitTryStatement(BSLParser.TryStatementContext context)
    {
        var tryBody = Visit(context.tryCodeBlock()?.codeBlock()) as BlockStmtAst;
        var exceptBody = Visit(context.exceptCodeBlock()?.codeBlock()) as BlockStmtAst;
        if (tryBody is null || exceptBody is null) return null;
        return new TryStmtAst(SpanOf(context), tryBody, exceptBody);
    }

    public override AstNode? VisitReturnStatement(BSLParser.ReturnStatementContext context)
    {
        var value = context.expression() is { } e ? Visit(e) as ExprAst : null;
        return new ReturnStmtAst(SpanOf(context), value);
    }

    public override AstNode? VisitContinueStatement(BSLParser.ContinueStatementContext context)
        => new ContinueStmtAst(SpanOf(context));

    public override AstNode? VisitBreakStatement(BSLParser.BreakStatementContext context)
        => new BreakStmtAst(SpanOf(context));

    public override AstNode? VisitRaiseStatement(BSLParser.RaiseStatementContext context)
    {
        ExprAst? value = null;
        if (context.expression() is { } e) value = Visit(e) as ExprAst;
        else if (context.doCall() is { } dc)
        {
            var (args, seps) = ExtractCallArgs(dc);
            value = new CallExprAst(SpanOf(dc), new IdentifierExprAst(SpanOf(dc), ""), args, seps);
        }
        return new RaiseStmtAst(SpanOf(context), value);
    }

    public override AstNode? VisitExecuteStatement(BSLParser.ExecuteStatementContext context)
    {
        ExprAst? arg = null;
        if (context.doCall() is { } dc) arg = Visit(dc) as ExprAst;
        else if (context.callParamList() is { } cpl)
        {
            foreach (var cp in cpl.callParam())
                if (cp.expression() is { } e) { arg = Visit(e) as ExprAst; break; }
        }
        return arg is null ? null : new ExecuteStmtAst(SpanOf(context), arg);
    }

    public override AstNode? VisitGotoStatement(BSLParser.GotoStatementContext context)
        => new GotoStmtAst(SpanOf(context), context.labelName().GetText());

    public override AstNode? VisitAddHandlerStatement(BSLParser.AddHandlerStatementContext context)
    {
        var ev = Visit(context.@event()?.expression()) as ExprAst;
        var h = Visit(context.handler()?.expression()) as ExprAst;
        if (ev is null || h is null) return null;
        return new AddHandlerStmtAst(SpanOf(context), ev, h);
    }

    public override AstNode? VisitRemoveHandlerStatement(BSLParser.RemoveHandlerStatementContext context)
    {
        var ev = Visit(context.@event()?.expression()) as ExprAst;
        var h = Visit(context.handler()?.expression()) as ExprAst;
        if (ev is null || h is null) return null;
        return new RemoveHandlerStmtAst(SpanOf(context), ev, h);
    }

    public override AstNode? VisitWaitStatement(BSLParser.WaitStatementContext context)
    {
        if (context.waitExpression()?.expression() is { } e && Visit(e) is ExprAst operand)
            return new WaitStmtAst(SpanOf(context), operand);
        return null;
    }

    // ───────────── expressions ─────────────

    public override AstNode? VisitExpression(BSLParser.ExpressionContext context)
    {
        var members = context.member();
        var ops = context.operation();
        if (members.Length == 0) return null;
        if (members.Length == 1) return Visit(members[0]);

        var operands = new List<ExprAst?>(members.Length);
        foreach (var m in members) operands.Add(Visit(m) as ExprAst);

        var operations = new List<BinaryOp>(ops.Length);
        foreach (var op in ops) operations.Add(MapOperation(op));

        return BuildBinaryTree(operands, operations);
    }

    /// <summary>
    /// Строит дерево бинарного выражения с учётом приоритетов операторов
    /// (shunting-yard). Плоский ANTLR-список <c>member (operation member)*</c>
    /// перестраивается в дерево; при равном приоритете оператор применяется
    /// лево-ассоциативно (стандарт для 1С и C#).
    ///
    /// Пример: <c>1 + 2 * 3</c> даёт <c>Add(1, Mul(2, 3))</c>,
    /// а не плоское <c>Add(Add(1, 2), 3)</c>, как было раньше.
    /// </summary>
    private ExprAst? BuildBinaryTree(
        IReadOnlyList<ExprAst?> operands, IReadOnlyList<BinaryOp> operations)
    {
        if (operands.Count == 0 || operands[0] is null) return null;

        var opStack = new Stack<BinaryOp>();
        var valStack = new Stack<ExprAst>();
        valStack.Push(operands[0]!);

        for (int i = 0; i < operations.Count; i++)
        {
            var op = operations[i];

            // Лево-ассоциативно: пока на вершине оператор с приоритетом
            // не ниже текущего — применяем его.
            while (opStack.Count > 0
                   && BinaryOpPrecedence.Get(opStack.Peek()) >= BinaryOpPrecedence.Get(op))
            {
                if (!ApplyTopBinary(opStack, valStack)) return null;
            }
            opStack.Push(op);

            if (i + 1 < operands.Count && operands[i + 1] is not null)
                valStack.Push(operands[i + 1]!);
            else
                return null;  // parse-error case — ANTLR восстановился, но операнда нет
        }

        while (opStack.Count > 0)
            if (!ApplyTopBinary(opStack, valStack)) return null;

        return valStack.Count == 1 ? valStack.Pop() : null;
    }

    /// <summary>
    /// Снимает с вершины <paramref name="opStack"/> оператор, а с
    /// <paramref name="valStack"/> два операнда; результат кладёт обратно
    /// в <paramref name="valStack"/>. Возвращает <c>false</c>, если
    /// операндов не хватает (parse-error).
    /// </summary>
    private static bool ApplyTopBinary(Stack<BinaryOp> opStack, Stack<ExprAst> valStack)
    {
        if (valStack.Count < 2) return false;
        var op = opStack.Pop();
        var right = valStack.Pop();
        var left = valStack.Pop();
        var span = new SourceSpan(
            left.Span.Line, left.Span.Column,
            right.Span.EndLine, right.Span.EndColumn);
        valStack.Push(new BinaryExprAst(span, left, op, right));
        return true;
    }

    public override AstNode? VisitMember(BSLParser.MemberContext context)
    {
        if (context.unaryModifier() is { } um)
        {
            var operand = ExtractMemberOperand(context);
            if (operand is null) return null;
            var op = um.NOT_KEYWORD() is not null ? UnaryOp.Not
                   : um.MINUS() is not null ? UnaryOp.Minus
                   : UnaryOp.Plus;
            return new UnaryExprAst(SpanOf(context), op, operand);
        }
        return ExtractMemberOperand(context);
    }

    private ExprAst? ExtractMemberOperand(BSLParser.MemberContext context)
    {
        if (context.caseExpr() is { } ce) return Visit(ce) as ExprAst;
        if (context.lambdaExpr() is { } lam) return Visit(lam) as ExprAst;
        if (context.constValue() is { } cv) return Visit(cv) as ExprAst;
        // P3-22: интерполированная строка `f"…{X}…"` → вызов СтрШаблон.
        if (context.interpolatedString() is { } interp) return Visit(interp) as ExprAst;
        if (context.complexIdentifier() is { } ci) return Visit(ci) as ExprAst;
        if (context.expression() is { } e)
        {
            var inner = Visit(e) as ExprAst;
            if (inner is null) return null;
            return context.modifier().Length == 0 ? inner : ApplyModifiers(inner, context.modifier());
        }
        if (context.globalMethodCall() is { } gm) return Visit(gm) as ExprAst;
        if (context.waitExpression() is { } w) return Visit(w) as ExprAst;
        if (context.IDENTIFIER() is { } id)
            return new IdentifierExprAst(SpanOf(id.Symbol), id.GetText());
        return null;
    }

    public override AstNode? VisitComplexIdentifier(BSLParser.ComplexIdentifierContext context)
    {
        ExprAst? baseExpr = null;
        if (context.IDENTIFIER() is { } id)
            baseExpr = new IdentifierExprAst(SpanOf(id.Symbol), id.GetText());
        else if (context.newExpression() is { } ne) baseExpr = Visit(ne) as ExprAst;
        else if (context.ternaryOperator() is { } to) baseExpr = Visit(to) as ExprAst;
        else if (context.globalMethodCall() is { } gm) baseExpr = Visit(gm) as ExprAst;
        else if (context.arrayLiteral() is { } al) baseExpr = Visit(al) as ExprAst;
        else if (context.structLiteral() is { } sl) baseExpr = Visit(sl) as ExprAst;
        if (baseExpr is null) return null;
        return ApplyModifiers(baseExpr, context.modifier());
    }

    public override AstNode? VisitLValue(BSLParser.LValueContext context)
    {
        ExprAst? baseExpr = null;
        if (context.IDENTIFIER() is { } id)
            baseExpr = new IdentifierExprAst(SpanOf(id.Symbol), id.GetText());
        else if (context.globalMethodCall() is { } gm)
            baseExpr = Visit(gm) as ExprAst;

        if (baseExpr is null) return null;

        if (context.acceptor() is { } acc)
        {
            // 1. Промежуточные modifier* — как раньше
            var current = ApplyModifiers(baseExpr, acc.modifier());

            // 2. Финальный accessProperty / accessIndex — то, что терялось
            if (acc.accessProperty() is { } ap)
                return new MemberAccessExprAst(
                    SpanOf(current.Span, ap), current, ap.IDENTIFIER().GetText(),
                    SpanOfToken(ap.IDENTIFIER()));
            if (acc.accessIndex() is { } ai)
            {
                if (Visit(ai.expression()) is ExprAst idx)
                    return new IndexAccessExprAst(
                        SpanOf(current.Span, ai), current, idx);
            }
            return current;
        }
        return baseExpr;
    }

    private ExprAst ApplyModifiers(ExprAst target, BSLParser.ModifierContext[] modifiers)
    {
        var current = target;
        foreach (var mod in modifiers)
        {
            if (mod.accessProperty() is { } ap)
            {
                current = new MemberAccessExprAst(
                    SpanOf(current.Span, mod), current, ap.IDENTIFIER().GetText(),
                    SpanOfToken(ap.IDENTIFIER()));
            }
            else if (mod.accessIndex() is { } ai)
            {
                if (Visit(ai.expression()) is ExprAst idx)
                    current = new IndexAccessExprAst(
                        SpanOf(current.Span, mod), current, idx);
            }
            else if (mod.accessCall() is { } ac)
            {
                var methodName = ac.methodCall().methodName();
                var member = new MemberAccessExprAst(
                    SpanOf(current.Span, ac), current, methodName.GetText(),
                    SpanOf(methodName));
                var (args, seps) = ExtractCallArgs(ac.methodCall().doCall());
                current = new CallExprAst(SpanOf(current.Span, ac), member, args, seps);
            }
            else if (mod.safeAccessProperty() is { } sap)
            {
                // P3-21: `Заказ?.Клиент` — обращение с опциональной цепочкой.
                current = new MemberAccessExprAst(
                    SpanOf(current.Span, mod), current, sap.IDENTIFIER().GetText(),
                    SpanOfToken(sap.IDENTIFIER()), Safe: true);
            }
            else if (mod.safeAccessCall() is { } sac)
            {
                // `Заказ?.Оплатить(Сумма)` — вызов метода по `?.`.
                var methodName = sac.methodCall().methodName();
                var member = new MemberAccessExprAst(
                    SpanOf(current.Span, sac), current, methodName.GetText(),
                    SpanOf(methodName), Safe: true);
                var (args, seps) = ExtractCallArgs(sac.methodCall().doCall());
                current = new CallExprAst(SpanOf(current.Span, sac), member, args, seps);
            }
            else if (mod.incompleteAccess() is not null)
            {
                // incompleteAccess (trailing dot, `X.`, `X.Поле.`): обращение
                // недописано. Как и в callStatement — синтетический вызов без
                // аргументов с флагом Incomplete: семантика типизирует его как
                // базу и выдаёт «Незавершённое обращение», а codegen печатает
                // точку (иначе `Сообщить(X.)` молча превращалось в `Сообщить(X)`,
                // а `X.;` — в вызов `X()`).
                current = new CallExprAst(SpanOf(current.Span, mod), current,
                    Array.Empty<ExprAst?>(), Incomplete: true);
            }
        }
        return current;
    }

    public override AstNode? VisitGlobalMethodCall(BSLParser.GlobalMethodCallContext context)
    {
        var span = SpanOf(context);
        var name = context.methodName().GetText();
        var (args, seps) = ExtractCallArgs(context.doCall());
        return new CallExprAst(span, new IdentifierExprAst(span, name), args, seps);
    }

    public override AstNode? VisitNewExpression(BSLParser.NewExpressionContext context)
    {
        var span = SpanOf(context);
        QualifiedName? typeName = null;
        ExprAst? typeExpr = null;
        SourceSpan? typeNameSpan = null;
        IReadOnlyList<ExprAst?> args = Array.Empty<ExprAst?>();
        IReadOnlyList<SourceSpan> separators = Array.Empty<SourceSpan>();

        // Имя типа — qualified: `Новый Point(...)` (одна часть) или
        // `Новый Модели.Point(...)` (cross-module Record).
        if (context.qualifiedName() is { } qn)
        {
            typeName = new QualifiedName(qn.typeNamePart().Select(t => t.GetText()).ToArray());
            typeNameSpan = SpanOf(qn);
        }

        // P3-16: generic-аргументы — `Новый ТаблицаЗначений<Данные>(...)`.
        // Разбираются тем же VisitTypeExpr, что и аннотации.
        IReadOnlyList<TypeRef>? typeArgs = null;
        if (context.typeArgs() is { } ta)
        {
            var parsed = new List<TypeRef>();
            foreach (var t in ta.typeExprList().typeExpr())
                if (Visit(t) is TypeRef tr) parsed.Add(tr);
            if (parsed.Count > 0) typeArgs = parsed;
        }

        if (context.doCall() is { } dc)
        {
            (args, separators) = ExtractCallArgs(dc);
            if (typeName is null
                && args.Count > 0 && args[0] is LiteralExprAst lit && lit.Kind == LiteralKind.String)
                typeExpr = lit;
        }

        return new NewExprAst(
            span, typeName, typeExpr, args,
            TypeNameSpan: typeNameSpan, ArgumentSeparators: separators,
            TypeArgs: typeArgs);
    }

    public override AstNode? VisitTernaryOperator(BSLParser.TernaryOperatorContext context)
    {
        var exprs = context.expression();
        if (exprs.Length < 3) return null;
        var cond = Visit(exprs[0]) as ExprAst;
        var then = Visit(exprs[1]) as ExprAst;
        var els = Visit(exprs[2]) as ExprAst;
        if (cond is null || then is null || els is null) return null;
        return new TernaryExprAst(SpanOf(context), cond, then, els);
    }

    public override AstNode? VisitConstValue(BSLParser.ConstValueContext context)
    {
        var span = SpanOf(context);
        if (context.numeric() is { } n)
        {
            var text = n.GetText();
            // MINUS/PLUS внутри constValue (не в member) — применимо для
            // casePattern и defaultValue. В member (X = -5) знак снимается
            // на уровне unaryModifier, сюда приходит numeric без знака.
            var sign = context.MINUS() is not null ? -1.0 : 1.0;
            var value = double.TryParse(text, System.Globalization.NumberStyles.Any,
                System.Globalization.CultureInfo.InvariantCulture, out var d)
                ? (object)(sign * d) : text;
            return new LiteralExprAst(span, value, LiteralKind.Number);
        }
        if (context.@string() is { } s) return new LiteralExprAst(span, SourceText(s), LiteralKind.String);
        if (context.TRUE() is not null) return new LiteralExprAst(span, true, LiteralKind.Boolean);
        if (context.FALSE() is not null) return new LiteralExprAst(span, false, LiteralKind.Boolean);
        if (context.UNDEFINED() is not null) return new LiteralExprAst(span, null, LiteralKind.Undefined);
        if (context.NULL() is not null) return new LiteralExprAst(span, null, LiteralKind.Null);
        if (context.DATETIME() is not null) return new LiteralExprAst(span, context.DATETIME().GetText(), LiteralKind.Date);
        return null;
    }

    public override AstNode? VisitLambdaExpr(BSLParser.LambdaExprContext context)
    {
        var span = SpanOf(context);

        // Параметры
        var parameters = new List<ParamAst>();
        if (context.lambdaParamList() is { } lpl)
        {
            foreach (var lp in lpl.lambdaParam())
            {
                var idTok = lp.IDENTIFIER().Symbol;
                var name = lp.IDENTIFIER().GetText();
                var type = lp.typeExpr() is { } te ? Visit(te) as TypeRef : null;
                parameters.Add(new ParamAst(SpanOf(idTok), name, type, null, ByVal: false));
            }
        }
        else if (context.IDENTIFIER() is { } id)
        {
            // Точечный Span идентификатора, не весь lambda (P4-18: иначе
            // ParamAst.Span == LambdaExprAst.Span → коллизия в _typeTable).
            parameters.Add(new ParamAst(SpanOf(id.Symbol), id.GetText(), null, null, ByVal: false));
        }

        // Expression-форма
        if (context.expression() is { } exprCtx)
        {
            var bodyExpr = Visit(exprCtx) as ExprAst;
            if (bodyExpr is null) return null;
            return new LambdaExprAst(span, parameters, bodyExpr);
        }

        // Block-форма
        if (context.lambdaBlock() is { } blockCtx)
        {
            var stmts = new List<StmtAst>();
            foreach (var s in blockCtx.statement())
                if (Visit(s) is StmtAst st) stmts.Add(st);

            var blockSpan = SpanOf(blockCtx);
            var block = new BlockStmtAst(blockSpan, stmts);

            // Эффективное return-выражение: последний Возврат с значением, либо Undefined
            var effectiveBody = ExtractEffectiveReturn(blockSpan, stmts);
            return new LambdaExprAst(span, parameters, effectiveBody, BlockBody: block);
        }

        return null;
    }

    private static ExprAst ExtractEffectiveReturn(SourceSpan span, IReadOnlyList<StmtAst> stmts)
    {
        // Ищем последний ReturnStmtAst с non-null Value на верхнем уровне блока
        for (int i = stmts.Count - 1; i >= 0; i--)
        {
            if (stmts[i] is ReturnStmtAst r && r.Value is not null)
                return r.Value;
        }
        return new LiteralExprAst(span, null, LiteralKind.Undefined);
    }

    public override AstNode? VisitArrayLiteral(BSLParser.ArrayLiteralContext context)
    {
        var span = SpanOf(context);
        var elements = new List<ArrayElementAst>();
        foreach (var e in context.arrayElement())
            if (Visit(e) is ArrayElementAst ast)
                elements.Add(ast);
        return new ArrayLiteralExprAst(span, elements);
    }

    public override AstNode? VisitArrayElement(BSLParser.ArrayElementContext context)
    {
        var span = SpanOf(context);
        var isSpread = context.ELLIPSIS() is not null;
        var value = Visit(context.expression()) as ExprAst;
        if (value is null) return null;
        return new ArrayElementAst(span, value, isSpread);
    }

    public override AstNode? VisitStructLiteral(BSLParser.StructLiteralContext context)
    {
        var span = SpanOf(context);
        var fields = new List<StructFieldAst>();
        foreach (var f in context.structField())
            if (Visit(f) is StructFieldAst ast)
                fields.Add(ast);
        return new StructLiteralExprAst(span, fields);
    }

    public override AstNode? VisitStructField(BSLParser.StructFieldContext context)
    {
        var span = SpanOf(context);
        var value = Visit(context.expression()) as ExprAst;
        if (value is null) return null;

        if (context.ELLIPSIS() is not null)
            return new SpreadStructFieldAst(span, value);

        // Ключ: IDENTIFIER (без кавычек) или STRING (с кавычками).
        // Оба варианта приводим к одной форме: AST хранит ключ уже как "строковый литерал в кавычках".
        string key;
        if (context.IDENTIFIER() is { } id)
            key = "\"" + id.GetText() + "\"";
        else if (context.STRING() is { } s)
            key = s.GetText();
        else
            return null;

        return new NamedStructFieldAst(span, key, value);
    }

    public override AstNode? VisitWaitExpression(BSLParser.WaitExpressionContext context)
    {
        if (context.expression() is { } e && Visit(e) is ExprAst operand)
            return new WaitExprAst(SpanOf(context), operand);
        return null;
    }

    /// <summary>
    /// P3-22: интерполированная строка <c>f"Заказ {Номер} на {Сумма} р."</c> —
    /// сахар над <c>СтрШаблон</c>: <c>СтрШаблон("Заказ %1 на %2 р.", Номер, Сумма)</c>.
    /// Текст: <c>""</c> → кавычка, <c>{{</c>/<c>}}</c> → фигурные скобки, <c>%</c> →
    /// <c>%%</c> (иначе 1С приняла бы его за плейсхолдер). Выражения — обычные узлы
    /// AST с настоящими позициями: типизация, hover и переходы работают как везде.
    /// </summary>
    public override AstNode? VisitInterpolatedString(BSLParser.InterpolatedStringContext context)
    {
        var span = SpanOf(context);
        var template = new System.Text.StringBuilder();
        var args = new List<ExprAst?> { null };   // [0] — шаблон (заполним ниже)

        foreach (var chunk in context.interpolatedChunk())
        {
            if (chunk.INTERP_TEXT() is { } text)
            {
                AppendInterpolatedText(template, text.GetText());
                continue;
            }
            if (chunk.INTERP_OPEN() is null || chunk.expression() is not { } exprCtx) continue;
            if (Visit(exprCtx) is not ExprAst expr) return null;
            args.Add(expr);
            template.Append('%').Append(args.Count - 1);   // %1, %2, …
        }

        args[0] = new LiteralExprAst(span, QuoteBslString(template.ToString()), LiteralKind.String);
        return new CallExprAst(span, new IdentifierExprAst(span, "СтрШаблон"), args);
    }

    /// <summary>
    /// Обрамляет значение строковым литералом BSL: <c>"…"</c>, внутренние
    /// кавычки удваиваются (в AST <c>LiteralKind.String</c> хранит текст в кавычках,
    /// как в исходнике).
    /// </summary>
    private static string QuoteBslString(string value)
        => "\"" + value.Replace("\"", "\"\"") + "\"";

    /// <summary>
    /// Текст интерполированной строки: <c>""</c> → <c>"</c>, <c>{{</c>/<c>}}</c> →
    /// <c>{</c>/<c>}</c>, <c>%</c> → <c>%%</c> (экранирование плейсхолдера 1С).
    /// </summary>
    private static void AppendInterpolatedText(System.Text.StringBuilder sb, string raw)
    {
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if ((ch is '"' or '{' or '}') && i + 1 < raw.Length && raw[i + 1] == ch)
            {
                sb.Append(ch);
                i++;
                continue;
            }
            if (ch == '%') sb.Append("%%");
            else sb.Append(ch);
        }
    }

    // ───────────── types ─────────────

    // ───────────── types ─────────────

    public override AstNode? VisitTypeExpr(BSLParser.TypeExprContext context)
    {
        var simples = context.typeExprSimple();
        if (simples.Length == 0) return null;

        // Одиночный тип (в т.ч. function/struct/parens) — без union-обёртки.
        if (simples.Length == 1)
            return Visit(simples[0]);

        // Union: typeExprSimple (BAR typeExprSimple)*
        var alternatives = new List<TypeRef>(simples.Length);
        foreach (var s in simples)
        {
            if (Visit(s) is not TypeRef alt) return null;
            alternatives.Add(alt);
        }
        return new UnionTypeRef(SpanOf(context), alternatives);
    }

    public override AstNode? VisitTypeExprSimple(BSLParser.TypeExprSimpleContext context)
    {
        var span = SpanOf(context);
        if (context.QUESTION() is not { } question)
            return VisitTypeExprCore(context, span);

        // P3-14: `T?` → `T | Неопределено` (сахар разворачивается здесь, в AST —
        // дальше работает обычный union: резолв, совместимость, narrowing).
        var coreSpan = new SourceSpan(span.Line, span.Column,
            question.Symbol.Line, question.Symbol.Column);
        if (VisitTypeExprCore(context, coreSpan) is not { } core) return null;
        return new UnionTypeRef(span, new TypeRef[]
        {
            core,
            new NamedTypeRef(SpanOf(question.Symbol), new QualifiedName(new[] { "Неопределено" })),
        });
    }

    private TypeRef? VisitTypeExprCore(BSLParser.TypeExprSimpleContext context, SourceSpan span)
    {
        // (T1, T2) => R   /   () => R
        // ARROW — дискриминатор между функциональным типом и голыми скобками.
        if (context.ARROW() is not null)
        {
            var parameters = new List<TypeRef>();
            if (context.typeExprList() is { } list)
            {
                foreach (var p in list.typeExpr())
                    if (Visit(p) is TypeRef t) parameters.Add(t);
            }
            if (context.typeExpr() is not { } retCtx) return null;
            if (Visit(retCtx) is not TypeRef ret) return null;
            return new FunctionTypeRef(span, parameters, ret);
        }

        // (T) — голые скобки. Нужны для ((A | B)) => C и ((A) => B) | C.
        if (context.LPAREN() is not null)
        {
            if (context.typeExpr() is not { } inner) return null;
            return Visit(inner) as TypeRef;
        }

        // { f: T, ... }
        if (context.LBRACE() is not null)
        {
            var fields = new Dictionary<string, TypeRef>(StringComparer.Ordinal);
            if (context.structTypeFieldList() is { } stfl)
            {
                foreach (var f in stfl.structTypeField())
                {
                    var key = f.IDENTIFIER() is { } id
                        ? id.GetText()
                        : f.STRING() is { } s ? s.GetText().Trim('"') : null;
                    var vt = Visit(f.typeExpr()) as TypeRef;
                    if (key is not null && vt is not null) fields[key] = vt;
                }
            }
            return new StructTypeRef(span, fields);
        }

        // P2-15g: "А" — строковый литерал в позиции типа (имя поля в
        // аргументах БезПолей/ТолькоПоля; в обычной аннотации — диагностика).
        if (context.STRING() is { } str)
            return new StringLiteralTypeRef(span, UnquoteStringLiteral(str.GetText()));

        // Name<Args>?
        if (context.qualifiedName() is { } qn)
        {
            var parts = qn.typeNamePart().Select(t => t.GetText()).ToArray();
            var typeArgs = new List<TypeRef>();
            if (context.typeArgs() is { } ta)
            {
                foreach (var t in ta.typeExprList().typeExpr())
                    if (Visit(t) is TypeRef tr) typeArgs.Add(tr);
            }
            return new NamedTypeRef(span, new QualifiedName(parts),
                typeArgs.Count > 0 ? typeArgs : null);
        }

        return null;
    }

    /// <summary>
    /// Снимает кавычки со строкового литерала (<c>"А"</c> → <c>А</c>) и
    /// раскрывает удвоенные кавычки BSL (<c>""</c> → <c>"</c>).
    /// </summary>
    private static string UnquoteStringLiteral(string text)
    {
        if (text.Length >= 2 && text[0] == '"' && text[^1] == '"')
            return text[1..^1].Replace("\"\"", "\"");
        return text;
    }

    // ───────────── case (pattern matching) ─────────────

    public override AstNode? VisitCaseExpr(BSLParser.CaseExprContext context)
    {
        var span = SpanOf(context);
        if (Visit(context.expression()) is not ExprAst selector) return null;

        var branches = new List<CaseBranchAst>(context.caseBranch().Length);
        foreach (var b in context.caseBranch())
        {
            if (Visit(b) is not CaseBranchAst branch) return null;
            branches.Add(branch);
        }
        if (branches.Count == 0) return null;

        ExprAst? elseExpr = null;
        if (context.caseElseBranch() is { } eb
            && eb.expression() is { } elseCtx)
            elseExpr = Visit(elseCtx) as ExprAst;

        return new CaseExprAst(span, selector, branches, elseExpr);
    }

    public override AstNode? VisitCaseBranch(BSLParser.CaseBranchContext context)
    {
        var span = SpanOf(context);
        // P5-22: при невалидном `Когда <pattern> =` (без `=>`) ANTLR recovery
        // оставляет caseOrPattern/expression = null. Visit(null) → NRE.
        // Возвращаем null — ветка отбрасывается, AstBuilder терпит.
        var orPatternCtx = context.caseOrPattern();
        if (orPatternCtx is null) return null;
        var patterns = new List<CasePatternAst>();
        foreach (var pc in orPatternCtx.casePattern())
        {
            if (Visit(pc) is not CasePatternAst pattern) return null;
            patterns.Add(pattern);
        }
        if (patterns.Count == 0) return null;

        ExprAst? guard = null;
        if (context.caseGuard()?.expression() is { } guardCtx)
        {
            if (Visit(guardCtx) is not ExprAst guardExpr) return null;
            guard = guardExpr;
        }

        var bodyCtx = context.expression();
        if (bodyCtx is null) return null;
        if (Visit(bodyCtx) is not ExprAst body) return null;

        return new CaseBranchAst(span, patterns, body, guard);
    }

    public override AstNode? VisitCasePattern(BSLParser.CasePatternContext context)
    {
        var span = SpanOf(context);
        if (context.constValue() is { } cv)
        {
            if (Visit(cv) is not LiteralExprAst lit) return null;
            return new LiteralCasePatternAst(span, lit);
        }
        if (context.qualifiedName() is { } qn)
        {
            var parts = qn.typeNamePart().Select(t => t.GetText()).ToArray();
            return new TypeCasePatternAst(span, new QualifiedName(parts));
        }
        return null;
    }

    // ───────────── helpers ─────────────

    private (IReadOnlyList<ExprAst?> Args, IReadOnlyList<SourceSpan> Separators) ExtractCallArgs(
        BSLParser.DoCallContext? call)
    {
        if (call?.callParamList() is null)
            return (Array.Empty<ExprAst?>(), Array.Empty<SourceSpan>());

        var result = new List<ExprAst?>();
        foreach (var p in call.callParamList().callParam())
            result.Add(p.expression() is { } e ? Visit(e) as ExprAst : null);

        // ANTLR-артефакт: `F()` парсится как один пустой callParam (грамматика
        // требует callParamList, а callParam допускает expression?). Аналогично
        // `F(1, )` даёт хвостовой null. В BSL оба случая означают "без аргумента".
        // Хвостовые null срезаем — downstream видит честный список.
        //
        // Интерьерные null (`F(, 1)`) не трогаем: это невалидный 1С-синтаксис,
        // пусть семантика или кодогенератор ругаются.
        while (result.Count > 0 && result[^1] is null)
            result.RemoveAt(result.Count - 1);

        // Позиции запятых — для точного подсчёта активного параметра при пропусках.
        var separators = call.callParamList().COMMA()
            .Select(c => SpanOf(c.Symbol))
            .ToList();
        return (result, separators);
    }

    private static BinaryOp MapOperation(BSLParser.OperationContext op)
    {
        if (op.PLUS() is not null) return BinaryOp.Add;
        if (op.MINUS() is not null) return BinaryOp.Sub;
        if (op.MUL() is not null) return BinaryOp.Mul;
        if (op.QUOTIENT() is not null) return BinaryOp.Div;
        if (op.MODULO() is not null) return BinaryOp.Mod;
        // P3-21: `А ?? Б` — значение по умолчанию (см. CoalesceDesugarPass).
        if (op.QUESTION_QUESTION() is not null) return BinaryOp.Coalesce;
        if (op.boolOperation() is { } b)
        {
            if (b.AND_KEYWORD() is not null) return BinaryOp.And;
            return BinaryOp.Or;
        }
        if (op.compareOperation() is { } c)
        {
            if (c.LESS() is not null) return BinaryOp.Lt;
            if (c.LESS_OR_EQUAL() is not null) return BinaryOp.Lte;
            if (c.GREATER() is not null) return BinaryOp.Gt;
            if (c.GREATER_OR_EQUAL() is not null) return BinaryOp.Gte;
            if (c.ASSIGN() is not null) return BinaryOp.Eq;
            if (c.NOT_EQUAL() is not null) return BinaryOp.Neq;
        }
        throw new InvalidOperationException($"Unmapped operation: {op.GetText()}");
    }

    /// <summary>
    /// Исходный текст правила из входного потока, включая пробелы и переводы
    /// строк между токенами. GetText() склеивает токены без них, что портит
    /// многострочные строковые литералы (STRINGSTART/STRINGPART/STRINGTAIL).
    /// </summary>
    private static string SourceText(ParserRuleContext ctx)
    {
        var start = ctx.Start;
        var stop = ctx.Stop;
        if (start?.InputStream is { } input && stop is not null &&
            start.StartIndex >= 0 && stop.StopIndex >= start.StartIndex)
            return input.GetText(Antlr4.Runtime.Misc.Interval.Of(start.StartIndex, stop.StopIndex));
        return ctx.GetText();
    }

    private static SourceSpan SpanOf(ParserRuleContext ctx)
    {
        var start = ctx.Start;
        if (start is null) return SourceSpan.None;
        var stop = ctx.Stop ?? start;
        var endCol = stop.Column + (stop.Text?.Length ?? 0);
        return new SourceSpan(start.Line, start.Column, stop.Line, endCol);
    }

    /// <summary>Точечный Span одного токена (для Identifier/Param, где
    /// SpanOf(context) расширяется до всего выражения — P4-18).</summary>
    private static SourceSpan SpanOf(IToken token)
        => new(token.Line, token.Column, token.Line, token.Column + (token.Text?.Length ?? 0));

    /// <summary>Span токена-терминала либо <c>null</c>, если узел отсутствует
    /// (error recovery — недописанный member access).</summary>
    private static SourceSpan? SpanOfToken(ITerminalNode? node)
        => node?.Symbol is { } token ? SpanOf(token) : null;

    /// <summary>Span от base до конца контекста (P4-18 (3): MemberAccess/CallExpr
    /// в цепочке модификаторов должны включать base, иначе cursor на base
    /// не попадает в span всего выражения).</summary>
    private static SourceSpan SpanOf(SourceSpan baseSpan, ParserRuleContext ctx)
    {
        var stop = ctx.Stop;
        if (stop is null) return baseSpan;
        return new SourceSpan(baseSpan.Line, baseSpan.Column,
            stop.Line, stop.Column + (stop.Text?.Length ?? 0));
    }

    private static MethodContext ParseContext(string directiveText)
        => MethodContextExtensions.Parse(directiveText);
}
