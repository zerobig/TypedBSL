using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Semantics;
using TypedBsl.Compiler.Semantics.Analysis;
using TypedBsl.Compiler.Semantics.Types;

namespace TypedBsl.Compiler.Lowering;

/// <summary>
/// P-6: подстановка Self-типа Record'а — <c>ЭтотТип</c> → имя самого Record'а
/// (см. <see cref="SelfType"/>).
///
///   Рекорд Точка(X: Число, Y: Число)
///       Функция Сдвиг(DX: Число): ЭтотТип
///           Возврат Новый ЭтотТип(this.X + DX, this.Y);
///       КонецФункции
///   КонецРекорда
///
///   ↓
///
///   Рекорд Точка(X: Число, Y: Число)
///       Функция Сдвиг(DX: Число): Точка
///           Возврат Новый Точка(this.X + DX, this.Y);
///       КонецФункции
///   КонецРекорда
///
/// Идёт ДО <c>RecordDesugarPass</c> и семантики: дальше компилятор видит
/// обычное имя типа, поэтому <c>ЭтотТип</c> работает во всех позициях без
/// правок резолвера — поля, сигнатуры и локальные аннотации методов,
/// <c>Новый</c>, <c>ЭтоТипЗнч</c>, type-паттерны <c>Выбор</c>,
/// <c>ТаблицаЗначений&lt;...&gt;</c>.
///
/// У именованного производного (<c>Рекорд X = Расширить&lt;Базовый, ...&gt;</c>)
/// подставляется имя производного — <c>X</c>, а не базовый Record.
///
/// Вне Record'а <c>ЭтотТип</c> недопустим — проход сообщает об этом сам.
///
/// В generic-Record'е (<c>Рекорд Схема&lt;T&gt;</c>) <c>ЭтотТип</c> подставляется
/// инстансом с параметрами самого Record'а — <c>Схема&lt;T&gt;</c> (см.
/// <see cref="SelfType.SelfTarget"/>); <c>Новый ЭтотТип(...)</c> в теле метода
/// даёт <c>Новый Схема&lt;T&gt;(...)</c>. В позициях-именах (<c>ЭтоТипЗнч(X, ...)</c>,
/// паттерн <c>Когда ... =&gt;</c>) подставляется «сырое» имя: проверка и покрытие
/// номинальные, а сужение в ветке сохраняет инстанс селектора.
/// </summary>
public sealed class SelfTypeSubstitutePass : IAstPass
{
    public string Name => "Self Type Substitute";

    public PassResult Run(ModuleAst module, PassContext context)
    {
        // Быстрый путь: имени `ЭтотТип` в модуле нет — проходу нечего делать.
        // Полный обход AST с копированием узлов на больших модулях заметен, а
        // подстрока проверяется один раз.
        if (context.SourceText is { } source
            && !source.Contains(SelfType.Name, StringComparison.OrdinalIgnoreCase))
            return new PassResult(module, Array.Empty<Diagnostic>());

        var diagnostics = new List<Diagnostic>();

        var records = new List<RecordDeclAst>(module.RecordsOrEmpty.Count);
        foreach (var r in module.RecordsOrEmpty)
            records.Add(RewriteRecord(r, diagnostics));

        var aliases = new List<AliasDeclAst>(module.AliasesOrEmpty.Count);
        foreach (var a in module.AliasesOrEmpty)
            aliases.Add(a with { Type = RewriteType(a.Type, null, diagnostics)! });

        var variables = new List<VarDeclAst>(module.Variables.Count);
        foreach (var v in module.Variables)
            variables.Add(v with { Type = RewriteType(v.Type, null, diagnostics) });

        var declarations = new List<FuncDeclAst>(module.Declarations.Count);
        foreach (var f in module.Declarations)
            declarations.Add(RewriteFunction(f, null, diagnostics));

        var topLevel = RewriteBlock(module.TopLevelStatements, null, diagnostics);

        return new PassResult(module with
        {
            Variables = variables,
            Declarations = declarations,
            TopLevelStatements = topLevel,
            Records = records.Count > 0 ? records : module.Records,
            Aliases = aliases.Count > 0 ? aliases : module.Aliases,
        }, diagnostics);
    }

    // ───────────── records ─────────────

    private static RecordDeclAst RewriteRecord(RecordDeclAst rec, List<Diagnostic> diagnostics)
    {
        // P2-10: в generic-Record'е `ЭтотТип` — инстанс с параметрами самого
        // Record'а: в `Рекорд Схема<T>` это `Схема<T>` (см. SelfType.SelfTarget).
        SelfType.SelfTarget? self = new SelfType.SelfTarget(rec.Name, rec.GenericParams);

        var fields = new List<ParamAst>(rec.Fields.Count);
        foreach (var f in rec.Fields)
        {
            fields.Add(f with
            {
                Type = RewriteType(f.Type, self, diagnostics),
                DefaultValue = f.DefaultValue is null
                    ? null
                    : RewriteExpr(f.DefaultValue, self, diagnostics),
            });
        }

        var methods = rec.Methods is null
            ? null
            : rec.Methods.Select(m => RewriteFunction(m, self, diagnostics)).ToList();

        return rec with
        {
            Fields = fields,
            Methods = methods,
            AliasType = RewriteType(rec.AliasType, self, diagnostics),
        };
    }

    // ───────────── functions ─────────────

    private static FuncDeclAst RewriteFunction(
        FuncDeclAst f, SelfType.SelfTarget? selfName, List<Diagnostic> diagnostics)
    {
        var parameters = new List<ParamAst>(f.Params.Count);
        foreach (var p in f.Params)
        {
            parameters.Add(p with
            {
                Type = RewriteType(p.Type, selfName, diagnostics),
                DefaultValue = p.DefaultValue is null
                    ? null
                    : RewriteExpr(p.DefaultValue, selfName, diagnostics),
            });
        }

        var localVars = new List<VarDeclAst>(f.LocalVars.Count);
        foreach (var v in f.LocalVars)
            localVars.Add(v with { Type = RewriteType(v.Type, selfName, diagnostics) });

        return f with
        {
            Params = parameters,
            LocalVars = localVars,
            ReturnType = RewriteType(f.ReturnType, selfName, diagnostics),
            Body = RewriteBlock(f.Body, selfName, diagnostics),
        };
    }

    // ───────────── TypeRef ─────────────

    /// <summary>
    /// <paramref name="selfName"/> != null — режим подстановки (внутри Record'а);
    /// null — режим диагностики (<c>ЭтотТип</c> вне Record'а).
    /// </summary>
    private static TypeRef? RewriteType(
        TypeRef? tref, SelfType.SelfTarget? selfName, List<Diagnostic> diagnostics)
    {
        if (tref is null) return null;

        if (tref is NamedTypeRef named && SelfType.IsSelfParts(named.Name))
        {
            if (selfName is null)
            {
                ReportOutsideRecord(named.Span, diagnostics);
                return named;
            }
            var self = selfName.Value;
            var rewrittenArgs = named.TypeArgs is not null
                ? named.TypeArgs.Select(a => RewriteType(a, selfName, diagnostics)!).ToList()
                : SelfType.TypeParamRefs(named.Span, self.TypeParams);
            return named with
            {
                Name = new QualifiedName(new[] { self.Name }),
                TypeArgs = rewrittenArgs,
            };
        }

        if (tref is NamedTypeRef withArgs && withArgs.TypeArgs is not null)
        {
            return withArgs with
            {
                TypeArgs = withArgs.TypeArgs
                    .Select(a => RewriteType(a, selfName, diagnostics)!).ToList(),
            };
        }

        if (tref is UnionTypeRef union)
        {
            return union with
            {
                Alternatives = union.Alternatives
                    .Select(a => RewriteType(a, selfName, diagnostics)!).ToList(),
            };
        }

        if (tref is FunctionTypeRef fn)
        {
            return fn with
            {
                Parameters = fn.Parameters
                    .Select(a => RewriteType(a, selfName, diagnostics)!).ToList(),
                Return = RewriteType(fn.Return, selfName, diagnostics)!,
            };
        }

        if (tref is StructTypeRef st)
        {
            return st with
            {
                Fields = st.Fields.ToDictionary(
                    kv => kv.Key,
                    kv => RewriteType(kv.Value, selfName, diagnostics)!,
                    StringComparer.Ordinal),
            };
        }

        return tref;
    }

    // ───────────── statements ─────────────

    private static BlockStmtAst RewriteBlock(
        BlockStmtAst block, SelfType.SelfTarget? selfName, List<Diagnostic> diagnostics)
    {
        var stmts = new List<StmtAst>(block.Statements.Count);
        foreach (var s in block.Statements)
            stmts.Add(RewriteStmt(s, selfName, diagnostics));
        return block with { Statements = stmts };
    }

    private static StmtAst RewriteStmt(
        StmtAst stmt, SelfType.SelfTarget? selfName, List<Diagnostic> diagnostics)
    {
        switch (stmt)
        {
            case BlockStmtAst b:
                return RewriteBlock(b, selfName, diagnostics);
            case VarDeclStmtAst v:
                return v with
                {
                    Decl = v.Decl with { Type = RewriteType(v.Decl.Type, selfName, diagnostics) },
                };
            case LetStmtAst let:
                return let with
                {
                    Type = RewriteType(let.Type, selfName, diagnostics)!,
                    Initializer = RewriteExpr(let.Initializer, selfName, diagnostics),
                };
            case AssignmentStmtAst a:
                return a with
                {
                    Target = RewriteExpr(a.Target, selfName, diagnostics),
                    Value = RewriteExpr(a.Value, selfName, diagnostics),
                };
            case CallStmtAst c:
                return c with { Call = (CallExprAst)RewriteExpr(c.Call, selfName, diagnostics) };
            case ReturnStmtAst r:
                return r with
                {
                    Value = r.Value is null ? null : RewriteExpr(r.Value, selfName, diagnostics),
                };
            case IfStmtAst i:
                {
                    var newElseIfs = new List<(ExprAst, BlockStmtAst)>();
                    foreach (var (cond, body) in i.ElseIfs)
                        newElseIfs.Add((
                            RewriteExpr(cond, selfName, diagnostics),
                            RewriteBlock(body, selfName, diagnostics)));
                    return i with
                    {
                        Condition = RewriteExpr(i.Condition, selfName, diagnostics),
                        ThenBody = RewriteBlock(i.ThenBody, selfName, diagnostics),
                        ElseIfs = newElseIfs,
                        ElseBody = i.ElseBody is null
                            ? null
                            : RewriteBlock(i.ElseBody, selfName, diagnostics),
                    };
                }
            case WhileStmtAst w:
                return w with
                {
                    Condition = RewriteExpr(w.Condition, selfName, diagnostics),
                    Body = RewriteBlock(w.Body, selfName, diagnostics),
                };
            case ForStmtAst f:
                return f with
                {
                    From = RewriteExpr(f.From, selfName, diagnostics),
                    To = RewriteExpr(f.To, selfName, diagnostics),
                    Body = RewriteBlock(f.Body, selfName, diagnostics),
                };
            case ForEachStmtAst fe:
                return fe with
                {
                    In = RewriteExpr(fe.In, selfName, diagnostics),
                    Body = RewriteBlock(fe.Body, selfName, diagnostics),
                };
            case TryStmtAst t:
                return t with
                {
                    TryBody = RewriteBlock(t.TryBody, selfName, diagnostics),
                    ExceptBody = RewriteBlock(t.ExceptBody, selfName, diagnostics),
                };
            case RaiseStmtAst ra:
                return ra with
                {
                    Value = ra.Value is null ? null : RewriteExpr(ra.Value, selfName, diagnostics),
                };
            case ExecuteStmtAst ex:
                return ex with { Arg = RewriteExpr(ex.Arg, selfName, diagnostics) };
            case AddHandlerStmtAst ah:
                return ah with
                {
                    Event = RewriteExpr(ah.Event, selfName, diagnostics),
                    Handler = RewriteExpr(ah.Handler, selfName, diagnostics),
                };
            case RemoveHandlerStmtAst rh:
                return rh with
                {
                    Event = RewriteExpr(rh.Event, selfName, diagnostics),
                    Handler = RewriteExpr(rh.Handler, selfName, diagnostics),
                };
            case WaitStmtAst ws:
                return ws with { Operand = RewriteExpr(ws.Operand, selfName, diagnostics) };
            case LabelStmtAst lbl:
                return lbl.Inner is null
                    ? lbl
                    : lbl with { Inner = RewriteStmt(lbl.Inner, selfName, diagnostics) };
            default:
                return stmt;
        }
    }

    // ───────────── expressions ─────────────

    private static ExprAst RewriteExpr(
        ExprAst expr, SelfType.SelfTarget? selfName, List<Diagnostic> diagnostics)
    {
        switch (expr)
        {
            case LiteralExprAst:
            case IdentifierExprAst:
                return expr;

            case MemberAccessExprAst m:
                return m with { Target = RewriteExpr(m.Target, selfName, diagnostics) };

            case IndexAccessExprAst ix:
                return ix with
                {
                    Target = RewriteExpr(ix.Target, selfName, diagnostics),
                    Index = RewriteExpr(ix.Index, selfName, diagnostics),
                };

            case CallExprAst c:
                {
                    var target = RewriteExpr(c.Target, selfName, diagnostics);
                    var arguments = c.Arguments
                        .Select(a => a is null ? null : RewriteExpr(a, selfName, diagnostics))
                        .ToList();

                    // `ЭтоТипЗнч(X, ЭтотТип)`: второй аргумент — имя типа, а не
                    // выражение, поэтому IdentifierExprAst подменяем отдельно.
                    // P2-10: подставляется «сырое» имя и для generic-Record'а
                    // (`ЭтоТипЗнч(X, Схема)` — проверка номинальная, по маркеру
                    // `__typedbsl_type`); сужение при этом сохраняет инстанс
                    // селектора (см. `NarrowToPattern` в SemanticAnalyzer.Flow).
                    if (c.Target is IdentifierExprAst callee
                        && callee.Name.Equals("ЭтоТипЗнч", StringComparison.OrdinalIgnoreCase)
                        && arguments.Count >= 2
                        && arguments[1] is IdentifierExprAst typeArg
                        && SelfType.IsName(typeArg.Name))
                    {
                        if (selfName is null)
                            ReportOutsideRecord(typeArg.Span, diagnostics);
                        else
                            arguments[1] = new IdentifierExprAst(typeArg.Span, selfName.Value.Name);
                    }

                    return c with { Target = target, Arguments = arguments };
                }

            case NewExprAst n:
                {
                    var typeName = n.TypeName;
                    var selfNew = false;
                    if (typeName is not null && SelfType.IsSelfParts(typeName))
                    {
                        if (selfName is null)
                            ReportOutsideRecord(n.TypeNameSpan ?? n.Span, diagnostics);
                        else
                        {
                            typeName = new QualifiedName(new[] { selfName.Value.Name });
                            selfNew = true;
                        }
                    }

                    // P2-10: `Новый ЭтотТип(...)` в generic-Record'е — это
                    // `Новый Схема<T>(...)`, а не «сырая» схема.
                    var typeArgs = n.TypeArgs is not null
                        ? n.TypeArgs.Select(a => RewriteType(a, selfName, diagnostics)!).ToList()
                        : selfNew
                            ? SelfType.TypeParamRefs(n.Span, selfName!.Value.TypeParams)
                            : null;

                    return n with
                    {
                        TypeName = typeName,
                        TypeExpr = n.TypeExpr is null
                            ? null
                            : RewriteExpr(n.TypeExpr, selfName, diagnostics),
                        TypeArgs = typeArgs,
                        Arguments = n.Arguments
                            .Select(a => a is null ? null : RewriteExpr(a, selfName, diagnostics))
                            .ToList(),
                    };
                }

            case BinaryExprAst b:
                return b with
                {
                    Left = RewriteExpr(b.Left, selfName, diagnostics),
                    Right = RewriteExpr(b.Right, selfName, diagnostics),
                };

            case UnaryExprAst u:
                return u with { Operand = RewriteExpr(u.Operand, selfName, diagnostics) };

            case TernaryExprAst t:
                return t with
                {
                    Condition = RewriteExpr(t.Condition, selfName, diagnostics),
                    Then = RewriteExpr(t.Then, selfName, diagnostics),
                    Else = RewriteExpr(t.Else, selfName, diagnostics),
                };

            case WaitExprAst w:
                return w with { Operand = RewriteExpr(w.Operand, selfName, diagnostics) };

            case LambdaExprAst lam:
                return lam with
                {
                    Body = RewriteExpr(lam.Body, selfName, diagnostics),
                    BlockBody = lam.BlockBody is null
                        ? null
                        : RewriteBlock(lam.BlockBody, selfName, diagnostics),
                };

            case ArrayLiteralExprAst arr:
                return arr with
                {
                    Elements = arr.Elements
                        .Select(el => el with
                        {
                            Value = RewriteExpr(el.Value, selfName, diagnostics),
                        })
                        .ToList(),
                };

            case StructLiteralExprAst s:
                return s with
                {
                    Fields = s.Fields.Select(f => f switch
                    {
                        NamedStructFieldAst nf => nf with
                        {
                            Value = RewriteExpr(nf.Value, selfName, diagnostics),
                        },
                        SpreadStructFieldAst sf => sf with
                        {
                            Value = RewriteExpr(sf.Value, selfName, diagnostics),
                        },
                        _ => f,
                    }).ToList(),
                };

            case CaseExprAst k:
                return RewriteCase(k, selfName, diagnostics);

            default:
                return expr;
        }
    }

    private static CaseExprAst RewriteCase(
        CaseExprAst kase, SelfType.SelfTarget? selfName, List<Diagnostic> diagnostics)
    {
        var branches = new List<CaseBranchAst>(kase.Branches.Count);
        foreach (var b in kase.Branches)
        {
            var patterns = new List<CasePatternAst>(b.Patterns.Count);
            foreach (var p in b.Patterns)
            {
                if (p is TypeCasePatternAst tp && SelfType.IsSelfParts(tp.TypeName))
                {
                    if (selfName is null)
                    {
                        ReportOutsideRecord(tp.Span, diagnostics);
                        patterns.Add(tp);
                    }
                    else
                    {
                        // P2-10: паттерн называет «сырую» схему (`Когда Схема =>`) —
                        // покрытие union и сужение идут по номиналу, а ветка
                        // сохраняет инстанс селектора (см. `NarrowToPattern`).
                        patterns.Add(tp with
                        {
                            TypeName = new QualifiedName(new[] { selfName.Value.Name }),
                        });
                    }
                    continue;
                }
                patterns.Add(p);
            }

            branches.Add(b with
            {
                Patterns = patterns,
                Body = RewriteExpr(b.Body, selfName, diagnostics),
                Guard = b.Guard is null ? null : RewriteExpr(b.Guard, selfName, diagnostics),
            });
        }

        return kase with
        {
            Selector = RewriteExpr(kase.Selector, selfName, diagnostics),
            Branches = branches,
            Else = kase.Else is null ? null : RewriteExpr(kase.Else, selfName, diagnostics),
        };
    }

    // ───────────── diagnostics ─────────────

    private static void ReportOutsideRecord(SourceSpan span, List<Diagnostic> diagnostics)
    {
        const string message =
            "'ЭтотТип' допустим только внутри Record'а — в его полях и методах " +
            "(укажите имя типа явно).";
        if (!diagnostics.Any(d => d.Span == span && d.Message == message))
            diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Error,
                DiagnosticCodes.SelfTypeOutsideRecord));
    }
}
