using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Types;

namespace TypedBsl.Compiler.Semantics.Query;

/// <summary>
/// Строит <see cref="NavigationIndex"/> по <b>исходному</b> AST модуля
/// (до <c>LetDesugar</c>/<c>UfcsDesugar</c>/<c>RecordDesugar</c>): только в нём
/// есть <c>X: T = …</c>, <c>X.M(a)</c> и методы внутри <c>Рекорд</c>.
///
/// Типы выражений и резолв имён — синтаксические (по объявлениям этого же AST):
/// <c>GetScopeAtPosition</c> семантики не покрывает тела методов Record'ов
/// (в LSP-пайплайне они не дезератся в helper-функции). Для доступа к членам
/// Record'а тип базы берётся из таблицы типов анализатора, а если её нет
/// (тело метода) — из аннотации объявления базы.
/// </summary>
internal sealed class NavigationIndexBuilder
{
    private readonly ModuleAst _original;
    private readonly SemanticAnalyzer _analyzer;
    private readonly ModuleAst _analyzed;
    private readonly ProjectContext? _project;
    private readonly string? _moduleName;

    private readonly List<NavigationOccurrence> _occurrences = new();
    private readonly List<NavigationSymbol> _declarations = new();
    private readonly Dictionary<string, NavigationSymbol> _recordsByName = new(StringComparer.OrdinalIgnoreCase);
    // P-2: union-алиасы типов (`Псевдоним Схема = A | B`) — в том же
    // type-namespace, что и Records.
    private readonly Dictionary<string, NavigationSymbol> _aliasesByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, NavigationSymbol> _functionsByName = new(StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _derivedSourceRecords = new(StringComparer.OrdinalIgnoreCase);
    private readonly List<NavigationSymbol> _untypedDeclarations = new();

    public NavigationIndexBuilder(ModuleAst original, TypeInfoProvider provider)
    {
        _original = original;
        _analyzer = provider.Analyzer;
        _analyzed = provider.AnalyzedModule;
        _project = provider.Project;
        _moduleName = provider.CurrentModuleName;
    }

    /// <summary>Record'ы этого модуля, на которых построена производная схема
    /// (<c>Расширить&lt;R, …&gt;</c>, <c>ТолькоПоля&lt;R, …&gt;</c>, <c>БезПолей&lt;R, …&gt;</c>).
    /// Переименование их полей не поддержано: имена полей в схеме — строки без спанов.</summary>
    public IReadOnlySet<string> DerivedSourceRecords => _derivedSourceRecords;

    /// <summary>Контейнер области видимости: модуль, функция, метод Record'а, лямбда.</summary>
    private sealed class Container
    {
        public Container(SourceSpan span, Container? parent, RecordDeclAst? record = null)
        {
            Span = span;
            Parent = parent;
            Record = record;
        }

        public SourceSpan Span { get; }
        public Container? Parent { get; }
        /// <summary>Record, внутри метода которого мы находимся (<c>this</c>).</summary>
        public RecordDeclAst? Record { get; }
        public Dictionary<string, NavigationSymbol> Values { get; } = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>Аннотация типа объявления (нужна, когда семантика тело не покрыла).</summary>
        public Dictionary<string, TypeRef?> ValueTypes { get; } = new(StringComparer.OrdinalIgnoreCase);
    }

    public NavigationIndex Build()
    {
        var module = new Container(_original.Span, parent: null);

        // ── Проход 1: объявления верхнего уровня (до обхода тел — чтобы вызов
        //    функции, объявленной ниже по тексту, уже имел цель).
        foreach (var v in _original.Variables)
            RegisterVariable(v.Name, NameRange(v.NameSpan, v.Span, v.Name), v.Span,
                NavigationKind.ModuleVariable, module, isExported: v.IsExport, type: v.Type);

        foreach (var f in _original.Declarations)
            RegisterFunction(f, module);

        foreach (var r in _original.RecordsOrEmpty)
            RegisterRecord(r, module);

        foreach (var a in _original.AliasesOrEmpty)
            RegisterAlias(a);

        // ── Проход 2: тела.
        foreach (var f in _original.Declarations) WalkFunctionBody(f, module);
        foreach (var r in _original.RecordsOrEmpty) WalkRecordBodies(r, module);
        foreach (var a in _original.AliasesOrEmpty) WalkTypeRef(a.Type, module);
        WalkBlock(_original.TopLevelStatements, module);

        return new NavigationIndex(
            _moduleName, _occurrences, _declarations, _derivedSourceRecords, _untypedDeclarations);
    }

    // ───────────── объявления верхнего уровня ─────────────

    private NavigationSymbol RegisterVariable(
        string name, SourceSpan nameSpan, SourceSpan fullSpan, NavigationKind kind,
        Container container, bool isExported = false, TypeRef? type = null)
    {
        var sym = new NavigationSymbol(
            kind, name, _moduleName, nameSpan, container.Span, fullSpan, isExported);
        container.Values[name] = sym;
        container.ValueTypes[name] = type;
        if (type is null) _untypedDeclarations.Add(sym);
        _declarations.Add(sym);
        _occurrences.Add(new NavigationOccurrence(nameSpan, sym, OccurrenceRole.Declaration));
        return sym;
    }

    private NavigationSymbol RegisterFunction(FuncDeclAst f, Container module)
    {
        var sym = new NavigationSymbol(
            NavigationKind.Function, f.Name, _moduleName,
            NameRange(f.NameSpan, f.Span, f.Name), SourceSpan.None, f.Span, f.IsExport);
        _functionsByName.TryAdd(f.Name, sym);
        _declarations.Add(sym);
        _occurrences.Add(new NavigationOccurrence(sym.NameSpan, sym, OccurrenceRole.Declaration));
        return sym;
    }

    private NavigationSymbol RegisterRecord(RecordDeclAst r, Container module)
    {
        var sym = new NavigationSymbol(
            NavigationKind.Record, r.Name, _moduleName,
            NameRange(r.NameSpan, r.Span, r.Name), SourceSpan.None, r.Span, r.IsExport);
        _recordsByName.TryAdd(r.Name, sym);
        _declarations.Add(sym);
        _occurrences.Add(new NavigationOccurrence(sym.NameSpan, sym, OccurrenceRole.Declaration));

        // Поля и методы — отдельные объявления с контейнером = сам Record.
        foreach (var field in r.Fields)
            RegisterMember(sym, r, field.Name, NameRange(field.NameSpan, field.Span, field.Name),
                field.Span, NavigationKind.RecordField);

        foreach (var m in r.MethodsOrEmpty)
            RegisterMember(sym, r, m.Name, NameRange(m.NameSpan, m.Span, m.Name),
                m.Span, NavigationKind.RecordMethod);

        return sym;
    }

    /// <summary>
    /// P-2: union-алиас типа (<c>Псевдоним Схема = Zod_Объект | Zod_Массив;</c>).
    /// Переход из аннотации (<c>С: Схема</c>) ведёт на объявление алиаса.
    /// </summary>
    private NavigationSymbol RegisterAlias(AliasDeclAst a)
    {
        var sym = new NavigationSymbol(
            NavigationKind.Alias, a.Name, _moduleName,
            NameRange(a.NameSpan, a.Span, a.Name), SourceSpan.None, a.Span, a.IsExport);
        _aliasesByName.TryAdd(a.Name, sym);
        _declarations.Add(sym);
        _occurrences.Add(new NavigationOccurrence(sym.NameSpan, sym, OccurrenceRole.Declaration));
        return sym;
    }

    private void RegisterMember(
        NavigationSymbol recordSym, RecordDeclAst r, string name,
        SourceSpan nameSpan, SourceSpan fullSpan, NavigationKind kind)
    {
        var sym = new NavigationSymbol(
            kind, name, recordSym.ModuleName, nameSpan, r.Span, fullSpan, recordSym.IsExported);
        _declarations.Add(sym);
        _occurrences.Add(new NavigationOccurrence(nameSpan, sym, OccurrenceRole.Declaration));
    }

    // ───────────── тела ─────────────

    private void WalkFunctionBody(FuncDeclAst f, Container module)
    {
        var container = new Container(f.Span, module);
        foreach (var p in f.Params)
        {
            RegisterVariable(p.Name, NameRange(p.NameSpan, p.Span, p.Name), p.Span,
                NavigationKind.Parameter, container, type: p.Type);
            WalkTypeRef(p.Type, container);
            if (p.DefaultValue is not null) WalkExpr(p.DefaultValue, container);
        }
        foreach (var v in f.LocalVars)
        {
            RegisterVariable(v.Name, NameRange(v.NameSpan, v.Span, v.Name), v.Span,
                NavigationKind.LocalVariable, container, v.IsExport, v.Type);
            WalkTypeRef(v.Type, container);
        }
        WalkTypeRef(f.ReturnType, container);
        WalkBlock(f.Body, container);
    }

    private void WalkRecordBodies(RecordDeclAst r, Container module)
    {
        WalkTypeRef(r.AliasType, module);

        foreach (var m in r.MethodsOrEmpty)
        {
            var container = new Container(m.Span, module, record: r);
            foreach (var p in m.Params)
            {
                RegisterVariable(p.Name, NameRange(p.NameSpan, p.Span, p.Name), p.Span,
                    NavigationKind.Parameter, container, type: p.Type);
                WalkTypeRef(p.Type, container);
                if (p.DefaultValue is not null) WalkExpr(p.DefaultValue, container);
            }
            foreach (var v in m.LocalVars)
            {
                RegisterVariable(v.Name, NameRange(v.NameSpan, v.Span, v.Name), v.Span,
                    NavigationKind.LocalVariable, container, v.IsExport, v.Type);
                WalkTypeRef(v.Type, container);
            }
            WalkTypeRef(m.ReturnType, container);
            WalkBlock(m.Body, container);
        }

        foreach (var field in r.Fields)
            WalkTypeRef(field.Type, module);
    }

    private void WalkBlock(BlockStmtAst block, Container container)
    {
        foreach (var stmt in block.Statements) WalkStmt(stmt, container);
    }

    private void WalkStmt(StmtAst stmt, Container container)
    {
        switch (stmt)
        {
            case BlockStmtAst b:
                WalkBlock(b, container);
                break;

            case VarDeclStmtAst vd:
                RegisterVariable(vd.Decl.Name, NameRange(vd.Decl.NameSpan, vd.Decl.Span, vd.Decl.Name),
                    vd.Decl.Span, NavigationKind.LocalVariable, container, vd.Decl.IsExport, vd.Decl.Type);
                WalkTypeRef(vd.Decl.Type, container);
                break;

            case LetStmtAst let:
                // `X: T = expr` — имя в самом начале span'а (NameSpan у LetStmtAst нет).
                var letNameSpan = new SourceSpan(
                    let.Span.Line, let.Span.Column, let.Span.Line, let.Span.Column + let.Name.Length);
                RegisterVariable(let.Name, letNameSpan, let.Span,
                    NavigationKind.LocalVariable, container, type: let.Type);
                WalkTypeRef(let.Type, container);
                WalkExpr(let.Initializer, container);
                break;

            case AssignmentStmtAst a:
                WalkAssignTarget(a.Target, container, a.Span);
                WalkExpr(a.Value, container);
                break;

            case CallStmtAst c:
                WalkExpr(c.Call, container);
                break;

            case IfStmtAst i:
                WalkExpr(i.Condition, container);
                WalkBlock(i.ThenBody, container);
                foreach (var (cond, body) in i.ElseIfs)
                {
                    WalkExpr(cond, container);
                    WalkBlock(body, container);
                }
                if (i.ElseBody is not null) WalkBlock(i.ElseBody, container);
                break;

            case WhileStmtAst w:
                WalkExpr(w.Condition, container);
                WalkBlock(w.Body, container);
                break;

            case ForStmtAst f:
                RegisterVariable(f.Variable, f.VariableSpan, f.VariableSpan,
                    NavigationKind.LoopVariable, container);
                WalkExpr(f.From, container);
                WalkExpr(f.To, container);
                WalkBlock(f.Body, container);
                break;

            case ForEachStmtAst fe:
                RegisterVariable(fe.Variable, fe.VariableSpan, fe.VariableSpan,
                    NavigationKind.LoopVariable, container);
                WalkExpr(fe.In, container);
                WalkBlock(fe.Body, container);
                break;

            case TryStmtAst t:
                WalkBlock(t.TryBody, container);
                WalkBlock(t.ExceptBody, container);
                break;

            case ReturnStmtAst r:
                if (r.Value is not null) WalkExpr(r.Value, container);
                break;

            case RaiseStmtAst ra:
                if (ra.Value is not null) WalkExpr(ra.Value, container);
                break;

            case ExecuteStmtAst ex:
                WalkExpr(ex.Arg, container);
                break;

            case AddHandlerStmtAst ah:
                WalkExpr(ah.Event, container);
                WalkExpr(ah.Handler, container);
                break;

            case RemoveHandlerStmtAst rh:
                WalkExpr(rh.Event, container);
                WalkExpr(rh.Handler, container);
                break;

            case WaitStmtAst ws:
                WalkExpr(ws.Operand, container);
                break;

            case LabelStmtAst lbl:
                if (lbl.Inner is not null) WalkStmt(lbl.Inner, container);
                break;

            // ContinueStmt / BreakStmt / GotoStmt / RegionStmt / EndRegionStmt —
            // имён, на которые можно перейти, не содержат.
        }
    }

    private void WalkAssignTarget(ExprAst target, Container container, SourceSpan stmtSpan)
    {
        switch (target)
        {
            case IdentifierExprAst id:
                if (!IsLocalName(id.Name, container))
                {
                    // BSL-стиль: `X = 5` без `Перем X` — первое присваивание и есть
                    // объявление переменной (семантика объявляет её молча).
                    var kind = container.Parent is null
                        ? NavigationKind.ModuleVariable
                        : NavigationKind.LocalVariable;
                    RegisterVariable(id.Name,
                        new SourceSpan(id.Span.Line, id.Span.Column, id.Span.Line,
                            id.Span.Column + id.Name.Length),
                        stmtSpan, kind, container);
                    break;
                }
                AddIdentifierOccurrence(id, container, OccurrenceRole.Write);
                break;

            case MemberAccessExprAst m:
                AddMemberOccurrence(m, container, OccurrenceRole.Write);
                WalkExpr(m.Target, container);
                break;

            case IndexAccessExprAst ix:
                WalkExpr(ix.Target, container);
                WalkExpr(ix.Index, container);
                break;

            default:
                WalkExpr(target, container);
                break;
        }
    }

    // ───────────── выражения ─────────────

    private void WalkExpr(ExprAst expr, Container container)
    {
        switch (expr)
        {
            case IdentifierExprAst id:
                AddIdentifierOccurrence(id, container, OccurrenceRole.Reference);
                break;

            case MemberAccessExprAst m:
                AddMemberOccurrence(m, container, OccurrenceRole.Reference);
                WalkExpr(m.Target, container);
                break;

            case CallExprAst c:
                WalkCallTarget(c.Target, container, c.Span);
                foreach (var arg in c.Arguments)
                    if (arg is not null) WalkExpr(arg, container);
                break;

            case NewExprAst n:
                AddNewTypeOccurrence(n);
                // P3-16: `Новый ТаблицаЗначений<Данные>(...)` — аргументы типа ведут
                // к Record'у, как и аннотация.
                foreach (var typeArg in n.TypeArgsOrEmpty) WalkTypeRef(typeArg, container);
                if (n.TypeExpr is not null) WalkExpr(n.TypeExpr, container);
                foreach (var arg in n.Arguments)
                    if (arg is not null) WalkExpr(arg, container);
                break;

            case IndexAccessExprAst ix:
                WalkExpr(ix.Target, container);
                WalkExpr(ix.Index, container);
                break;

            case BinaryExprAst b:
                WalkExpr(b.Left, container);
                WalkExpr(b.Right, container);
                break;

            case UnaryExprAst u:
                WalkExpr(u.Operand, container);
                break;

            case TernaryExprAst t:
                WalkExpr(t.Condition, container);
                WalkExpr(t.Then, container);
                WalkExpr(t.Else, container);
                break;

            case WaitExprAst w:
                WalkExpr(w.Operand, container);
                break;

            case LambdaExprAst lam:
                WalkLambda(lam, container);
                break;

            case ArrayLiteralExprAst arr:
                foreach (var el in arr.Elements) WalkExpr(el.Value, container);
                break;

            case StructLiteralExprAst s:
                foreach (var f in s.Fields)
                {
                    switch (f)
                    {
                        case NamedStructFieldAst nf: WalkExpr(nf.Value, container); break;
                        case SpreadStructFieldAst sf: WalkExpr(sf.Value, container); break;
                    }
                }
                break;

            case CaseExprAst c:
                WalkExpr(c.Selector, container);
                foreach (var br in c.Branches)
                {
                    foreach (var pat in br.Patterns)
                    {
                        if (pat is TypeCasePatternAst tp)
                            AddTypeNameOccurrence(tp.TypeName, tp.Span, OccurrenceRole.TypeReference);
                        else if (pat is LiteralCasePatternAst lp)
                            WalkExpr(lp.Value, container);
                    }
                    if (br.Guard is not null) WalkExpr(br.Guard, container);
                    WalkExpr(br.Body, container);
                }
                if (c.Else is not null) WalkExpr(c.Else, container);
                break;

            // LiteralExprAst — имён нет.
        }
    }

    private void WalkCallTarget(ExprAst target, Container container, SourceSpan callSpan)
    {
        switch (target)
        {
            case IdentifierExprAst id:
                AddIdentifierOccurrence(id, container, OccurrenceRole.Call, callSpan);
                break;

            case MemberAccessExprAst m:
                AddMemberOccurrence(m, container, OccurrenceRole.Call, callSpan);
                WalkExpr(m.Target, container);
                break;

            default:
                WalkExpr(target, container);
                break;
        }
    }

    private void WalkLambda(LambdaExprAst lam, Container parent)
    {
        var container = new Container(lam.Span, parent, parent.Record);
        foreach (var p in lam.Params)
        {
            RegisterVariable(p.Name, NameRange(p.NameSpan, p.Span, p.Name), p.Span,
                NavigationKind.Parameter, container, type: p.Type);
            WalkTypeRef(p.Type, container);
            if (p.DefaultValue is not null) WalkExpr(p.DefaultValue, container);
        }
        WalkExpr(lam.Body, container);
        if (lam.BlockBody is not null) WalkBlock(lam.BlockBody, container);
    }

    // ───────────── аннотации типов ─────────────

    private void WalkTypeRef(TypeRef? tref, Container container)
    {
        switch (tref)
        {
            case NamedTypeRef n:
                if (DerivedRecords.IsConstructor(n.Name.ToString()))
                    TrackDerivedSource(n);
                else
                    AddTypeNameOccurrence(n.Name, n.Span, OccurrenceRole.TypeReference);
                foreach (var arg in n.TypeArgsOrEmpty) WalkTypeRef(arg, container);
                break;

            case UnionTypeRef u:
                foreach (var alt in u.Alternatives) WalkTypeRef(alt, container);
                break;

            case FunctionTypeRef ft:
                foreach (var p in ft.Parameters) WalkTypeRef(p, container);
                WalkTypeRef(ft.Return, container);
                break;

            case StructTypeRef s:
                foreach (var f in s.Fields.Values) WalkTypeRef(f, container);
                break;
        }
    }

    // ───────────── вхождения ─────────────

    private void AddIdentifierOccurrence(
        IdentifierExprAst id, Container container, OccurrenceRole role, SourceSpan? callSpan = null)
    {
        var target = ResolveIdentifier(id, container, isCallTarget: role == OccurrenceRole.Call);
        if (target is null) return;

        // Span идентификатора в AstBuilder бывает расширен до всего выражения
        // (P4-18), но начинается с самого токена — режем по длине имени.
        var span = new SourceSpan(
            id.Span.Line, id.Span.Column, id.Span.Line, id.Span.Column + id.Name.Length);
        _occurrences.Add(new NavigationOccurrence(span, target, role, callSpan));
    }

    private void AddMemberOccurrence(
        MemberAccessExprAst m, Container container, OccurrenceRole role, SourceSpan? callSpan = null)
    {
        if (string.IsNullOrEmpty(m.Member)) return;
        var target = ResolveMember(m, container);
        if (target is null) return;

        var span = m.MemberSpan is { } ms && ms != SourceSpan.None && ms.Line > 0
            ? ms
            : new SourceSpan(m.Span.EndLine, m.Span.EndColumn - m.Member.Length,
                m.Span.EndLine, m.Span.EndColumn);
        _occurrences.Add(new NavigationOccurrence(span, target, role, callSpan));
    }

    private void AddNewTypeOccurrence(NewExprAst n)
    {
        if (n.TypeName is null) return;
        var span = n.TypeNameSpan ?? n.Span;
        var name = n.TypeName.ToString();
        if (n.TypeName.Parts.Count >= 2)
        {
            var module = n.TypeName.Parts[0];
            var recName = string.Join(".", n.TypeName.Parts.Skip(1));
            var ast = FindModuleAst(module);
            var decl = ast?.RecordsOrEmpty.FirstOrDefault(
                r => r.Name.Equals(recName, StringComparison.OrdinalIgnoreCase));
            if (decl is null) return;
            var sym = RecordSymbol(decl, module);
            _occurrences.Add(new NavigationOccurrence(
                TailRange(span, recName), sym, OccurrenceRole.Call, n.Span));
            return;
        }

        if (!_recordsByName.TryGetValue(name, out var local)) return;
        _occurrences.Add(new NavigationOccurrence(
            NameSpanOf(span, name), local, OccurrenceRole.Call, n.Span));
    }

    private void AddTypeNameOccurrence(
        QualifiedName qname, SourceSpan span, OccurrenceRole role)
    {
        var name = qname.ToString();
        if (span == SourceSpan.None || span.Line < 1) return;

        if (qname.Parts.Count >= 2)
        {
            // `Модуль.Рекорд` (или `Модуль.Рекорд.Вложенный`).
            var module = qname.Parts[0];
            var recName = string.Join(".", qname.Parts.Skip(1));
            var ast = FindModuleAst(module);

            // P-2: `Модуль.Алиас` — объявление union-алиаса в чужом модуле.
            var aliasDecl = ast?.AliasesOrEmpty.FirstOrDefault(
                a => a.Name.Equals(recName, StringComparison.OrdinalIgnoreCase));
            if (aliasDecl is not null)
            {
                _occurrences.Add(new NavigationOccurrence(
                    TailRange(span, recName), AliasSymbol(aliasDecl, module), role));
                return;
            }

            var decl = ast?.RecordsOrEmpty.FirstOrDefault(
                r => r.Name.Equals(recName, StringComparison.OrdinalIgnoreCase));
            if (decl is null) return;
            _occurrences.Add(new NavigationOccurrence(
                TailRange(span, recName), RecordSymbol(decl, module), role));
            return;
        }

        // P-2: локальный union-алиас (`С: Схема`).
        if (_aliasesByName.TryGetValue(name, out var aliasSym))
        {
            _occurrences.Add(new NavigationOccurrence(NameSpanOf(span, name), aliasSym, role));
            return;
        }

        var local = _original.RecordsOrEmpty.FirstOrDefault(
            r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (local is null) return;
        if (_recordsByName.TryGetValue(local.Name, out var recSym))
            _occurrences.Add(new NavigationOccurrence(NameSpanOf(span, name), recSym, role));
    }

    /// <summary>Помечает локальный Record как источник производной схемы
    /// (<c>Расширить&lt;R, …&gt;</c> и т.п.) — его поля переименовывать нельзя.</summary>
    private void TrackDerivedSource(NamedTypeRef ctor)
    {
        if (ctor.TypeArgsOrEmpty.Count == 0) return;
        if (ctor.TypeArgsOrEmpty[0] is not NamedTypeRef source) return;
        var name = source.Name.ToString();
        if (source.Name.Parts.Count == 1)
        {
            if (_recordsByName.ContainsKey(name)) _derivedSourceRecords.Add(name);
            return;
        }
        // `Расширить<Модуль.R, …>` — производная от чужого Record'а; для
        // переименования полей текущего модуля неважно.
        if (_moduleName is not null
            && source.Name.Parts[0].Equals(_moduleName, StringComparison.OrdinalIgnoreCase))
        {
            _derivedSourceRecords.Add(string.Join(".", source.Name.Parts.Skip(1)));
        }
    }

    // ───────────── резолв имён ─────────────

    private NavigationSymbol? ResolveIdentifier(
        IdentifierExprAst id, Container container, bool isCallTarget)
    {
        if (IsThis(id.Name) && EnclosingRecord(container) is { } rec
            && _recordsByName.TryGetValue(rec.Name, out var recSym))
        {
            return recSym;
        }

        // P4-25: в 1С позиция имени различает сущности — `Р = …` это переменная,
        // `Р(…)` это метод. Поэтому в позиции вызова ищем только функцию.
        if (isCallTarget)
            return _functionsByName.TryGetValue(id.Name, out var fn) ? fn : null;

        for (var c = container; c is not null; c = c.Parent)
            if (c.Values.TryGetValue(id.Name, out var v))
                return v;

        if (_functionsByName.TryGetValue(id.Name, out var fnAsValue)) return fnAsValue;
        if (_recordsByName.TryGetValue(id.Name, out var record)) return record;
        if (IsProjectModule(id.Name)) return ModuleSymbol(id.Name);
        return null;
    }

    private NavigationSymbol? ResolveMember(
        MemberAccessExprAst m, Container container)
    {
        // `Модуль.Член` — функция или Record из манифеста проекта. Локальная
        // переменная с тем же именем (если объявлена) — не модуль.
        if (m.Target is IdentifierExprAst baseId && IsProjectModule(baseId.Name)
            && !IsLocalName(baseId.Name, container))
            return FindModuleMember(baseId.Name, m.Member);

        // `this.Поле` / `this.Метод()` внутри метода Record'а.
        if (m.Target is IdentifierExprAst thisId && IsThis(thisId.Name)
            && EnclosingRecord(container) is { } self)
        {
            return FindRecordMember(self, _moduleName, m.Member);
        }

        var baseType = ResolveBaseType(m.Target, container);
        if (baseType is RecordType rt)
            return ResolveRecordMember(rt, m.Member);
        if (baseType is PlatformType pt)
            return ResolveObjectModuleMember(pt, m.Member);
        return null;
    }

    /// <summary>
    /// P-1/P-15/P-16: метод модуля объекта или менеджера 1С
    /// (<c>Обработки.X.Создать().МойМетод()</c>, <c>ЭтотОбъект.МойМетод()</c>,
    /// <c>Справочники.X.МойМетод()</c>): в XML-выгрузке методов нет, объявление —
    /// в AST модуля проекта, переход ведёт в его файл. <c>null</c> — член
    /// платформенный либо такого модуля в проекте нет.
    /// </summary>
    private NavigationSymbol? ResolveObjectModuleMember(PlatformType pt, string member)
    {
        var module = _analyzer.FindModuleOfType(pt);
        return module is null ? null : FindModuleMember(module.Name, member);
    }

    private static bool IsThis(string name)
        => name.Equals("this", StringComparison.OrdinalIgnoreCase);

    private static RecordDeclAst? EnclosingRecord(Container container)
    {
        for (var c = container; c is not null; c = c.Parent)
            if (c.Record is not null) return c.Record;
        return null;
    }

    /// <summary>Имя объявлено локально (переменная/параметр) — тогда это не имя
    /// модуля проекта, даже если совпало.</summary>
    private static bool IsLocalName(string name, Container container)
    {
        for (var c = container; c is not null; c = c.Parent)
            if (c.Values.ContainsKey(name)) return true;
        return false;
    }

    private Type? ResolveBaseType(ExprAst expr, Container container)
    {
        if (_analyzer.TryGetType(expr.Span) is { } known && known is not UnknownType)
            return known;

        var scope = _analyzer.GetScopeAtPosition(_analyzed, expr.Span.Line, expr.Span.Column);
        if (scope is not null)
        {
            var t = _analyzer.TypeOf(expr, scope);
            if (t is not UnknownType) return t;
        }

        // Тела методов Record'а в LSP-пайплайне не анализируются: тип базы
        // берём из аннотации её объявления (`X: Point`) или из `this`.
        if (expr is IdentifierExprAst id)
        {
            if (IsThis(id.Name) && EnclosingRecord(container) is { } self
                && _analyzer.ModuleRecords.TryGetValue(self.Name, out var selfType))
            {
                return selfType;
            }

            var declared = FindDeclaredType(id, container);
            if (declared is not null && ResolveRecordDeclFromTypeRef(declared) is { } found
                && _analyzer.ModuleRecords.TryGetValue(found.Decl.Name, out var rt))
            {
                return rt;
            }
        }

        return null;
    }

    private static TypeRef? FindDeclaredType(IdentifierExprAst id, Container container)
    {
        for (var c = container; c is not null; c = c.Parent)
            if (c.ValueTypes.TryGetValue(id.Name, out var tref)) return tref;
        return null;
    }

    private NavigationSymbol? ResolveRecordMember(RecordType rt, string member)
    {
        // Inline-производный (`Расширить<…>`): объявления с таким именем нет.
        if (DerivedRecords.IsDerivedName(rt.Name)) return null;

        var (moduleName, recName) = NavigationLookup.SplitRecordName(rt.Name);
        var decl = NavigationLookup.FindRecord(FindModuleAst(moduleName), recName);
        return decl is null ? null : FindRecordMember(decl, moduleName ?? _moduleName, member);
    }

    private NavigationSymbol? FindRecordMember(
        RecordDeclAst rec, string? moduleName, string member, int depth = 0)
    {
        if (depth > 8) return null;

        foreach (var m in rec.MethodsOrEmpty)
            if (m.Name.Equals(member, StringComparison.OrdinalIgnoreCase))
                return new NavigationSymbol(
                    NavigationKind.RecordMethod, m.Name, moduleName,
                    NameRange(m.NameSpan, m.Span, m.Name), rec.Span, m.Span, rec.IsExport);

        foreach (var f in rec.Fields)
            if (f.Name.Equals(member, StringComparison.OrdinalIgnoreCase))
                return new NavigationSymbol(
                    NavigationKind.RecordField, f.Name, moduleName,
                    NameRange(f.NameSpan, f.Span, f.Name), rec.Span, f.Span, rec.IsExport);

        // Поле могло прийти из базового Record'а именованного производного алиаса
        // (`Рекорд X = Расширить<Y, …>`): ищем объявление там.
        if (rec.AliasType is not null
            && ResolveRecordDeclFromTypeRef(rec.AliasType) is { } source)
        {
            return FindRecordMember(source.Decl, source.Module ?? _moduleName, member, depth + 1);
        }

        return null;
    }

    /// <summary>
    /// Record, на который указывает type-выражение (с учётом производных
    /// конструкторов: у <c>Расширить&lt;Y, …&gt;</c> источник — <c>Y</c>).
    /// <c>null</c> — это не Record (примитив, платформа, generic-параметр).
    /// </summary>
    private (RecordDeclAst Decl, string? Module)? ResolveRecordDeclFromTypeRef(TypeRef? tref)
    {
        if (tref is not NamedTypeRef named) return null;

        if (DerivedRecords.IsConstructor(named.Name.ToString()))
        {
            return named.TypeArgsOrEmpty.Count > 0
                ? ResolveRecordDeclFromTypeRef(named.TypeArgsOrEmpty[0])
                : null;
        }

        if (named.Name.Parts.Count >= 2)
        {
            var module = named.Name.Parts[0];
            var recName = string.Join(".", named.Name.Parts.Skip(1));
            var ast = FindModuleAst(module);
            var decl = ast?.RecordsOrEmpty.FirstOrDefault(
                r => r.Name.Equals(recName, StringComparison.OrdinalIgnoreCase));
            return decl is null ? null : (decl, module);
        }

        var name = named.Name.ToString();
        var local = _original.RecordsOrEmpty.FirstOrDefault(
            r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        return local is null ? null : (local, _moduleName);
    }

    // ───────────── модули проекта ─────────────

    private NavigationSymbol? FindModuleMember(string moduleName, string memberName)
    {
        var ast = FindModuleAst(moduleName);
        if (ast is null) return null;

        foreach (var f in ast.Declarations)
            if (f.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase))
                return new NavigationSymbol(
                    NavigationKind.Function, f.Name, moduleName,
                    NameRange(f.NameSpan, f.Span, f.Name), SourceSpan.None, f.Span, f.IsExport);

        foreach (var r in ast.RecordsOrEmpty)
            if (r.Name.Equals(memberName, StringComparison.OrdinalIgnoreCase))
                return RecordSymbol(r, moduleName);

        return null;
    }

    private ModuleAst? FindModuleAst(string? moduleName)
    {
        if (moduleName is null) return _original;
        if (_moduleName is not null && moduleName.Equals(_moduleName, StringComparison.OrdinalIgnoreCase))
            return _original;
        return _project is not null && _project.ByName.TryGetValue(moduleName, out var info)
            ? info.Ast
            : null;
    }

    private bool IsProjectModule(string name)
        => _project is not null && _project.ByName.ContainsKey(name);

    private static NavigationSymbol ModuleSymbol(string moduleName)
        => new(NavigationKind.Module, moduleName, moduleName,
            new SourceSpan(1, 0, 1, 0), SourceSpan.None, new SourceSpan(1, 0, 1, 0));

    private static NavigationSymbol RecordSymbol(RecordDeclAst r, string? moduleName)
        => new(NavigationKind.Record, r.Name, moduleName,
            NameRange(r.NameSpan, r.Span, r.Name), SourceSpan.None, r.Span, r.IsExport);

    /// <summary>P-2: символ объявления union-алиаса (для чужого модуля — без AST-контейнера текущего).</summary>
    private static NavigationSymbol AliasSymbol(AliasDeclAst a, string? moduleName)
        => new(NavigationKind.Alias, a.Name, moduleName,
            NameRange(a.NameSpan, a.Span, a.Name), SourceSpan.None, a.Span, a.IsExport);

    // ───────────── диапазоны ─────────────

    /// <summary>Диапазон имени объявления: <c>NameSpan</c>, иначе — начало span'а
    /// объявления длиной в имя.</summary>
    private static SourceSpan NameRange(SourceSpan? nameSpan, SourceSpan fallback, string name)
        => nameSpan is { } ns && ns != SourceSpan.None && ns.Line > 0
            ? ns
            : new SourceSpan(fallback.Line, fallback.Column, fallback.Line, fallback.Column + name.Length);

    /// <summary>Диапазон имени, начинающегося в начале <paramref name="span"/>.</summary>
    private static SourceSpan NameSpanOf(SourceSpan span, string name)
        => new(span.Line, span.Column, span.Line, span.Column + name.Length);

    /// <summary>Диапазон последнего сегмента квалифицированного имени
    /// (<c>Модуль.Рекорд</c> → <c>Рекорд</c>): вхождения хранят только имя,
    /// которое заменяется при переименовании.</summary>
    private static SourceSpan TailRange(SourceSpan span, string name)
        => new(span.EndLine, Math.Max(span.Column, span.EndColumn - name.Length),
            span.EndLine, span.EndColumn);
}
