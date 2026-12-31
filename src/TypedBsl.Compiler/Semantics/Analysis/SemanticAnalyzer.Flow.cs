using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Metadata;
using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Query;
using static TypedBsl.Compiler.Semantics.Types.TypeCompat;

namespace TypedBsl.Compiler.Semantics.Analysis;

public sealed partial class SemanticAnalyzer
{
    private Type CheckResolvedType(TypeRef? tref, Type resolved)
    {
        if (resolved is NamedType nt
            && !PlatformTypeRegistry.TryGet(nt.QualifiedName, out _)
            && !KnownOpaqueTypes.Contains(nt.QualifiedName))
        {
            var span = tref?.Span ?? SourceSpan.None;
            var msg = UnknownTypeMessage(nt.QualifiedName);
            // Дедуп: params резолвятся дважды (CollectModuleDeclarations + CheckFunction).
            if (!_diagnostics.Any(d => d.Span == span && d.Message == msg))
                Error(span, msg, DiagnosticCodes.UnknownType);
            return Type.Unknown;
        }
        return resolved;
    }

    /// <summary>
    /// Текст «Неизвестный тип» — с подсказкой, если имя на самом деле объявлено
    /// в другом модуле проекта (<c>Рекорд</c>/<c>Псевдоним</c>). Без подсказки
    /// «Неизвестный тип 'СхемаЭксп'» ставит в тупик: тип объявлен и даже с
    /// <c>Экспорт</c>, а компилятор его «не знает» — не хватает имени модуля
    /// (<c>Схемы.СхемаЭксп</c>), импортов в языке нет.
    /// </summary>
    private string UnknownTypeMessage(string name)
    {
        var hint = CrossModuleTypeHint(name);
        return hint is null
            ? $"Неизвестный тип '{name}'."
            : $"Неизвестный тип '{name}'. {hint}";
    }

    /// <summary>
    /// Подсказка к неизвестному типу: имя объявлено в модуле проекта как
    /// <c>Рекорд</c> или <c>Псевдоним</c>. Квалифицированное имя
    /// (<c>A.Схема</c>) — модуль назван явно: подсказка только про отсутствие
    /// <c>Экспорт</c>. Простое имя (<c>Схема</c>) — модуль ищем по всем модулям
    /// проекта (кроме текущего): либо не хватает квалификации, либо и экспорта.
    /// <c>null</c> — в других модулях такого имени нет (обычная опечатка).
    /// </summary>
    private string? CrossModuleTypeHint(string name)
    {
        if (_projectContext is null) return null;

        var dot = name.LastIndexOf('.');
        if (dot > 0)
        {
            var moduleName = name[..dot];
            var typeName = name[(dot + 1)..];
            if (!DeclaresType(moduleName, typeName, out var exported) || exported) return null;
            return $"Тип '{typeName}' в модуле '{moduleName}' не экспортирован — " +
                "добавьте 'Экспорт' в объявление.";
        }

        foreach (var m in _projectContext.Modules)
        {
            if (string.Equals(m.Name, _currentModuleName, StringComparison.OrdinalIgnoreCase))
                continue;
            if (!DeclaresType(m.Name, name, out var exported)) continue;
            return exported
                ? $"Тип объявлен в модуле '{m.Name}' — обращайтесь как '{m.Name}.{name}'."
                : $"Тип объявлен в модуле '{m.Name}', но не экспортирован — " +
                  $"добавьте 'Экспорт' и обращайтесь как '{m.Name}.{name}'.";
        }
        return null;
    }

    /// <summary>
    /// Объявлен ли тип (<c>Рекорд</c> или <c>Псевдоним</c>) в модуле проекта —
    /// включая неэкспортированные: символьная таблица проекта хранит только
    /// экспорт, поэтому смотрим в AST модулей.
    /// </summary>
    private bool DeclaresType(string moduleName, string typeName, out bool exported)
    {
        exported = false;
        if (_projectContext is null) return false;
        foreach (var m in _projectContext.Modules)
        {
            if (!string.Equals(m.Name, moduleName, StringComparison.OrdinalIgnoreCase)) continue;
            foreach (var a in m.Ast.AliasesOrEmpty)
            {
                if (!string.Equals(a.Name, typeName, StringComparison.OrdinalIgnoreCase)) continue;
                exported = a.IsExport;
                return true;
            }
            foreach (var r in m.Ast.RecordsOrEmpty)
            {
                if (!string.Equals(r.Name, typeName, StringComparison.OrdinalIgnoreCase)) continue;
                exported = r.IsExport;
                return true;
            }
            return false;
        }
        return false;
    }

    // ───────────── Narrowing (flow analysis) ─────────────

    /// <summary>
    /// Распознаёт guard <c>ЭтоТипЗнч(X, T)</c> или <c>НЕ ЭтоТипЗнч(X, T)</c>.
    /// Цель guard'а — переменная (<c>X</c>) либо путь поля (<c>X.Поле</c>,
    /// вложенный — тоже). Возвращает имя цели, тип <c>T</c> (RecordType), флаг
    /// инверсии и Kind корневой переменной. <c>null</c> — не guard либо X/T не
    /// резолвятся.
    /// </summary>
    private (string VarName, Type GuardType, bool Negated, SymbolKind Kind)? MatchTypeGuard(
        ExprAst cond, Scope scope)
    {
        var negated = false;
        var core = cond;
        if (cond is UnaryExprAst { Op: UnaryOp.Not } u)
        {
            negated = true;
            core = u.Operand;
        }

        // ЭтоТипЗнч(X, T)  /  ЭтоТипЗнч(X.Поле, T)
        if (core is CallExprAst { Target: IdentifierExprAst { Name: "ЭтоТипЗнч" } } call)
        {
            if (call.Arguments.Count < 2) return null;
            if (PathText(call.Arguments[0]) is not { } path) return null;

            var original = scope.Lookup(RootName(path));
            if (original is null) return null;

            var typeArgExpr = call.Arguments[1];
            if (typeArgExpr is null) return null;
            var rt = ResolveTypeArg(typeArgExpr, scope);
            if (rt is null) return null;

            // Селектор — переменная (`X`) либо поле (`X.Поле`). Тип поля берём из
            // scope; если он ещё не резолвится (корень — union), считаем Unknown:
            // сам guard всё равно сужает по имени паттерна.
            var selectorType = path.Contains('.')
                ? ResolveTypeByName(scope, EmptyNarrowings, path) ?? Type.Unknown
                : original.Type;

            // P2-10 (1б): имя generic-Record'а в guard'е — номинал; сужение
            // сохраняет инстанс переменной (`Схема<Строка>` остаётся им).
            return (path, NarrowToPattern(selectorType, rt), negated, original.Kind);
        }

        // ТипЗнч(X) = Тип("Запрос")  /  ТипЗнч(X.Поле) <> Тип("Запрос")  (P2-1f)
        if (core is BinaryExprAst { Op: BinaryOp.Eq or BinaryOp.Neq } typeBin)
        {
            if (TryMatchTypeOfGuard(typeBin) is { } tg
                && scope.Lookup(RootName(tg.VarName)) is { } tgRoot)
            {
                var finalNegated = negated ^ (typeBin.Op == BinaryOp.Neq);
                return (tg.VarName, tg.GuardType, finalNegated, tgRoot.Kind);
            }
        }

        // X <> Неопределено  /  X = Неопределено  (или Null), а также X.Поле <> ...
        if (core is BinaryExprAst { Op: BinaryOp.Neq or BinaryOp.Eq } bin)
        {
            var varSide = bin.Left;
            var constSide = bin.Right;
            if (varSide is LiteralExprAst && constSide is not LiteralExprAst)
                (varSide, constSide) = (constSide, varSide);  // инверсия сторон

            // Сторона переменной: X либо путь X.Поле (narrowing поля).
            if (PathText(varSide) is not { } key) return null;

            // R7: X = "литерал" / X <> "литерал" — сужение до литерального типа
            // (в отрицательной ветке — комплемент: union без этого литерала).
            // Так `Если Вид = "pickup" Тогда` даёт в ветке Вид: "pickup", а
            // `Иначе` — оставшиеся альтернативы.
            if (constSide is LiteralExprAst litSide
                && TypeOfLiteral(litSide) is LiteralType litGuard)
            {
                var litOriginal = scope.Lookup(RootName(key));
                if (litOriginal is null) return null;
                var litNegated = negated ^ (bin.Op == BinaryOp.Neq);
                return (key, litGuard, litNegated, litOriginal.Kind);
            }

            if (!IsUndefinedOrNullLiteral(constSide)) return null;

            var original = scope.Lookup(RootName(key));
            if (original is null) return null;

            var nullType = constSide is LiteralExprAst { Kind: LiteralKind.Null }
                ? Type.Null
                : Type.Undefined;

            // Ключ сужения: переменная "X" либо путь "X.Поле".
            // Neq: "X не null" → Negated=true (complement), GuardType=nullType.
            // Eq:  "X = null"  → Negated=false (Shadow nullType).
            // НЕ снаружи инвертирует.
            var finalNegated = negated ^ (bin.Op == BinaryOp.Neq);
            return (key, nullType, finalNegated, original.Kind);
        }

        return null;
    }

    /// <summary>
    /// Путь выражения-цели guard'а: <c>X</c>, <c>X.Поле</c>, <c>X.Поле.Поле2</c>.
    /// <c>null</c> — не цепочка имён (вызов, индексация, литерал): такого ключа
    /// в scope нет, сужать нечего.
    /// </summary>
    private static string? PathText(ExprAst? expr) => expr switch
    {
        IdentifierExprAst id => id.Name,
        MemberAccessExprAst m when PathText(m.Target) is { } prefix => $"{prefix}.{m.Member}",
        _ => null,
    };

    /// <summary>Корень пути: <c>X</c> у <c>X.Поле.Поле2</c>.</summary>
    private static string RootName(string path)
    {
        var dot = path.IndexOf('.');
        return dot <= 0 ? path : path[..dot];
    }

    private static bool IsUndefinedOrNullLiteral(ExprAst expr)
        => expr is LiteralExprAst { Kind: LiteralKind.Undefined or LiteralKind.Null };

    /// <summary>
    /// P2-1f: распознаёт <c>ТипЗнч(X) = Тип("Запрос")</c> (или <>). Одна сторона —
    /// <c>ТипЗнч(X)</c>, другая — <c>Тип("имя")</c> со строковым литералом.
    /// Возвращает имя переменной и резолвнутый тип (NamedType/PlatformType/primitive).
    /// </summary>
    private static (string VarName, Type GuardType)? TryMatchTypeOfGuard(BinaryExprAst bin)
    {
        if (TryGetTypeOfVar(bin.Left, out var lVar) && TryGetTypeNameArg(bin.Right, out var rType))
            return (lVar, rType);
        if (TryGetTypeOfVar(bin.Right, out var rVar) && TryGetTypeNameArg(bin.Left, out var lType))
            return (rVar, lType);
        return null;
    }

    private static bool TryGetTypeOfVar(ExprAst expr, out string varName)
    {
        varName = "";
        if (expr is CallExprAst { Target: IdentifierExprAst { Name: "ТипЗнч" }, Arguments: [var arg] }
            && PathText(arg) is { } path)
        {
            varName = path;
            return true;
        }
        return false;
    }

    private static bool TryGetTypeNameArg(ExprAst expr, out Type type)
    {
        type = Type.Unknown;
        if (expr is CallExprAst { Target: IdentifierExprAst { Name: "Тип" }, Arguments: [LiteralExprAst { Kind: LiteralKind.String } lit] }
            && lit.Value is { } raw)
        {
            var s = raw.ToString()!;
            if (s.Length >= 2 && s[0] == '"' && s[^1] == '"')
                s = s[1..^1];
            type = TypeConversion.FromName(s);
            return true;
        }
        return false;
    }

    /// <summary>
    /// Резолвит второй аргумент <c>ЭтоТипЗнч</c>:
    /// unqualified (Point) → ResolveRecordType;
    /// qualified (A.Point через MemberAccessExprAst) → ProjectContext.Symbols.
    /// </summary>
    private RecordType? ResolveTypeArg(ExprAst arg, Scope scope)
    {
        if (arg is IdentifierExprAst id)
            return ResolveRecordType(id.Name, scope);

        if (arg is MemberAccessExprAst m)
        {
            var parts = new List<string>();
            ExprAst current = m;
            while (current is MemberAccessExprAst mm)
            {
                parts.Insert(0, mm.Member);
                current = mm.Target;
            }
            if (current is not IdentifierExprAst root) return null;
            parts.Insert(0, root.Name);

            if (parts.Count < 2 || _projectContext?.Symbols is null) return null;
            var mod = parts[0];
            var recName = string.Join(".", parts.Skip(1));
            return _projectContext.Symbols.ResolveRecord(mod, recName);
        }

        return null;
    }

    /// <summary>
    /// Двусторонняя совместимость — «тот же тип». Не использует <c>==</c>,
    /// потому что <see cref="RecordType"/>/<see cref="StructType"/> содержат
    /// ref-equality на словарях полей (см. `limitations.md`).
    /// </summary>
    private static bool SameType(Type a, Type b)
        => TypeCompat.IsCompatible(a, b) && TypeCompat.IsCompatible(b, a);

    /// <summary>
    /// Комплемент: из <paramref name="original"/> удаляются альтернативы,
    /// совместимые с <paramref name="guardType"/>. Возвращает <c>null</c>,
    /// если <paramref name="original"/> не Union, либо если после удаления
    /// ничего не осталось (противоречивый guard — не сужаем).
    /// </summary>
    private static Type? NarrowNegative(Type original, Type guardType)
    {
        if (original is not UnionType ut) return null;
        var remaining = ut.Alternatives
            .Where(a => !SameType(a, guardType))
            .ToList();
        if (remaining.Count == 0 || remaining.Count == ut.Alternatives.Count)
            return null;
        if (remaining.Count == 1) return remaining[0];
        return new UnionType(remaining);
    }

    /// <summary>
    /// 1б (P2-10): сужение по имени generic-Record'а сохраняет инстанс селектора.
    ///
    /// <c>ЭтоТипЗнч(С, Схема)</c> и паттерн <c>Когда Схема =&gt;</c> называют
    /// «сырую» схему — имя Record'а без аргументов типа. Проверка при этом
    /// номинальная (в структуре значения лежит маркер <c>__typedbsl_type</c>), и
    /// сужать переменную до схемы нельзя: у <c>Схема&lt;Строка&gt;</c> параметр типа
    /// потерялся бы, и <c>С.Необязательное()</c> вернуло бы
    /// <c>Схема&lt;T | Неопределено&gt;</c> с несвязанным <c>T</c>. Поэтому берём тип
    /// селектора, если он — инстанс того же Record'а; для union-селектора —
    /// совпавшие альтернативы-инстансы (иначе union остаётся как был).
    /// </summary>
    private static Type NarrowToPattern(Type selectorType, Type patternType)
    {
        if (patternType is UnionType patternUnion)
            return UnionType.Normalize(patternUnion.Alternatives
                .Select(a => NarrowToPattern(selectorType, a)).ToList());
        if (patternType is not RecordType pat || pat.TypeArgs is not null)
            return patternType;

        if (selectorType is RecordType sel && IsInstance(sel)) return selectorType;
        if (selectorType is UnionType ut)
        {
            var matched = ut.Alternatives
                .Where(a => a is RecordType ra && IsInstance(ra))
                .ToList();
            if (matched.Count > 0)
                return matched.Count == 1 ? matched[0] : UnionType.Normalize(matched);
        }
        return patternType;

        bool IsInstance(RecordType candidate)
            => candidate.TypeArgs is not null
               && candidate.Name.Equals(pat.Name, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Текущий тип по имени (переменная или путь <c>X.Поле</c>): narrowed
    /// (из <paramref name="narrowings"/>) → оригинальный (из <paramref name="scope"/>) →
    /// тип поля пути. Поддерживает вложенные пути (<c>X.Поле.Поле2</c>).
    /// </summary>
    private static Type? ResolveTypeByName(
        Scope scope, IReadOnlyDictionary<string, Type> narrowings, string name)
    {
        if (narrowings.TryGetValue(name, out var t)) return t;
        var dot = name.IndexOf('.');
        if (dot <= 0) return scope.Lookup(name)?.Type;
        var root = name[..dot];
        var member = name[(dot + 1)..];
        var rootType = ResolveTypeByName(scope, narrowings, root);
        return rootType switch
        {
            RecordType rt when rt.GetField(member) is { } f => f.Type,
            PlatformType pt when pt.GetField(member) is { } pf => pf.Type,
            StructType st when st.Fields.TryGetValue(member, out var sf) => sf,
            _ => null,
        };
    }

    /// <summary>
    /// Применяет накопленные narrowings (shadow'ы) к дочернему scope.
    /// Для пустого <paramref name="narrowings"/> — no-op.
    /// </summary>
    private void ApplyNarrowings(
        Scope originalScope, Scope child, IReadOnlyDictionary<string, Type> narrowings)
    {
        foreach (var (name, type) in narrowings)
        {
            var orig = originalScope.Lookup(name);
            child.Shadow(name, type, orig?.Kind ?? SymbolKind.Variable);
        }
    }

    /// <summary>
    /// Применяет guard к scope тела ветки:
    /// прямой guard → shadow(<c>guardType</c>), negated → shadow(complement).
    /// </summary>
    private void ApplyGuard(
        Scope target,
        (string VarName, Type GuardType, bool Negated, SymbolKind Kind)? guard,
        IReadOnlyDictionary<string, Type> narrowings,
        Scope originalScope)
    {
        if (guard is not { } g) return;
        if (!g.Negated)
        {
            target.Shadow(g.VarName, g.GuardType, g.Kind);
            return;
        }
        var current = ResolveTypeByName(originalScope, narrowings, g.VarName);
        if (current is null) return;
        var neg = NarrowNegative(current, g.GuardType);
        if (neg is not null) target.Shadow(g.VarName, neg, g.Kind);
    }

    /// <summary>
    /// Накапливает негатив от guard'а для последующих веток:
    /// прямой guard → <c>X ∈ complement</c>, negated → <c>X = guardType</c>.
    /// </summary>
    private static void AccumulateNegative(
        Dictionary<string, Type> narrowings,
        (string VarName, Type GuardType, bool Negated, SymbolKind Kind)? guard,
        Scope originalScope)
    {
        if (guard is not { } g) return;
        if (g.Negated)
        {
            narrowings[g.VarName] = g.GuardType;
            return;
        }
        var current = ResolveTypeByName(originalScope, narrowings, g.VarName);
        if (current is null) return;
        var neg = NarrowNegative(current, g.GuardType);
        if (neg is not null) narrowings[g.VarName] = neg;
    }

    /// <summary>
    /// Собирает narrowing-guards из цепочки <c>И</c> (слева направо):
    /// <c>A И B И C</c> → [gA, gB, gC]. Одиночное условие → список из одного
    /// guard'а (или пустой, если это не guard). Нужно, чтобы then-ветка
    /// compound-условия сужала переменные по всем guard'ам цепочки.
    /// </summary>
    private List<(string VarName, Type GuardType, bool Negated, SymbolKind Kind)> CollectAndGuards(
        ExprAst cond, Scope scope)
    {
        var result = new List<(string VarName, Type GuardType, bool Negated, SymbolKind Kind)>();
        CollectAndGuardsCore(cond, scope, result);
        return result;
    }

    private void CollectAndGuardsCore(
        ExprAst cond, Scope scope,
        List<(string VarName, Type GuardType, bool Negated, SymbolKind Kind)> result)
    {
        if (cond is BinaryExprAst { Op: BinaryOp.And } and)
        {
            CollectAndGuardsCore(and.Left, scope, result);
            CollectAndGuardsCore(and.Right, scope, result);
            return;
        }
        if (MatchTypeGuard(cond, scope) is { } g)
            result.Add(g);
    }

    /// <summary>
    /// Последовательно применяет guards к <paramref name="target"/>: каждый
    /// следующий guard видит результат предыдущего (накопленное сужение той же
    /// переменной). Отличие от <see cref="ApplyGuard"/> — читает текущий тип из
    /// <paramref name="target"/>, а не из оригинального scope.
    /// <paramref name="body"/> — тело ветки: guard по пути поля, корень которого
    /// в теле переприсваивается, пропускается (сужение устарело бы).
    /// </summary>
    private void ApplyGuardChain(
        Scope target,
        IReadOnlyList<(string VarName, Type GuardType, bool Negated, SymbolKind Kind)> guards,
        Scope originalScope,
        BlockStmtAst? body = null)
    {
        foreach (var g in guards)
        {
            if (body is not null && !IsPathGuardStable(g.VarName, body)) continue;
            var current = ResolveTypeByName(target, EmptyNarrowings, g.VarName)
                       ?? ResolveTypeByName(originalScope, EmptyNarrowings, g.VarName);
            if (current is null) continue;
            if (!g.Negated)
            {
                target.Shadow(g.VarName, g.GuardType, g.Kind);
                continue;
            }
            var neg = NarrowNegative(current, g.GuardType);
            if (neg is not null) target.Shadow(g.VarName, neg, g.Kind);
        }
    }

    /// <summary>
    /// Устойчиво ли сужение пути <c>X.Поле</c> внутри блока: если корень пути
    /// переприсваивается в теле (<c>X = …</c>), «Поле» — уже другое, и сужение
    /// врало бы. Для обычной переменной (<c>X</c>) проверять не нужно:
    /// присваивание обновляет shadow в <see cref="CheckBlock"/>.
    /// </summary>
    private static bool IsPathGuardStable(string varName, BlockStmtAst body)
        => !varName.Contains('.') || !AssignsRoot(body, RootName(varName));

    private static bool AssignsRoot(BlockStmtAst block, string root)
        => block.Statements.Any(s => AssignsRoot(s, root));

    private static bool AssignsRoot(StmtAst stmt, string root) => stmt switch
    {
        AssignmentStmtAst a => PathText(a.Target) is { } t
            && RootName(t).Equals(root, StringComparison.OrdinalIgnoreCase),
        ForStmtAst f => f.Variable.Equals(root, StringComparison.OrdinalIgnoreCase)
                        || AssignsRoot(f.Body, root),
        ForEachStmtAst fe => fe.Variable.Equals(root, StringComparison.OrdinalIgnoreCase)
                             || AssignsRoot(fe.Body, root),
        IfStmtAst i => AssignsRoot(i.ThenBody, root)
                       || i.ElseIfs.Any(e => AssignsRoot(e.Body, root))
                       || (i.ElseBody is not null && AssignsRoot(i.ElseBody, root)),
        WhileStmtAst w => AssignsRoot(w.Body, root),
        TryStmtAst tr => AssignsRoot(tr.TryBody, root) || AssignsRoot(tr.ExceptBody, root),
        BlockStmtAst b => AssignsRoot(b, root),
        LabelStmtAst { Inner: { } inner } => AssignsRoot(inner, root),
        _ => false,
    };

    // ───────────── Narrowing после «Если» (P2-1i) ─────────────

    /// <summary>
    /// Анализ оператора «Если»: сужение внутри ветвей (P2-1g) + сужения,
    /// действующие <b>после</b> него (control-flow как в TS/C#):
    /// <list type="bullet">
    /// <item>ветвь, завершившаяся <c>Возврат</c>/<c>Выбросить исключение</c> по
    /// всем путям, в join не участвует — её условие инвертируется (<c>Если X =
    /// Неопределено Тогда Возврат; КонецЕсли;</c> → дальше X уже не Неопределено);</item>
    /// <item>неявное «Иначе» (условие ложно) получает комплементы guard'ов;</item>
    /// <item>join ветвей — union их типов (совпавшие схлопываются; <c>Unknown</c>
    /// хотя бы в одной ветви — не сужаем).</item>
    /// </list>
    /// Возвращает сужения для последующих операторов блока (name → тип) либо
    /// <c>null</c>, если после «Если» ничего не изменилось.
    /// </summary>
    private Dictionary<string, Type>? CheckIf(IfStmtAst i, Scope scope, Type returnType)
    {
        TypeOf(i.Condition, scope);

        // Narrowing внутри цепочки Если/ИначеЕсли/Иначе:
        //   then-ветка      → X = guardType
        //   else/elseIf     → X ∈ complement (накапливается)
        //   elseIf-then     → X = guardType (на фоне предыдущих негативов)
        var narrowings = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);

        // Выходные состояния ветвей, через которые исполнение идёт дальше:
        // (сужения из тела ветви, её scope с guard'ами, имена-кандидаты).
        var branches = new List<(Dictionary<string, Type> State, Scope? Scope, IReadOnlyCollection<string> Names)>();

        var thenGuards = CollectAndGuards(i.Condition, scope);
        var thenScope = new NarrowScope(scope);
        ApplyNarrowings(scope, thenScope, narrowings);
        ApplyGuardChain(thenScope, thenGuards, scope, i.ThenBody);
        var thenState = CheckBlock(i.ThenBody, thenScope, returnType);
        if (!AlwaysTerminates(i.ThenBody))
            branches.Add((thenState, thenScope, thenGuards.Select(g => g.VarName).ToList()));
        // Else — негатив от первого guard'а (приближение для compound).
        if (thenGuards.Count > 0)
            AccumulateNegative(narrowings, thenGuards[0], scope);

        foreach (var (cond, body) in i.ElseIfs)
        {
            var elseIfScope = new NarrowScope(scope);
            ApplyNarrowings(scope, elseIfScope, narrowings);
            TypeOf(cond, elseIfScope);

            var elseIfGuard = MatchTypeGuard(cond, elseIfScope);
            // Guard по пути поля, корень которого переприсваивается в ветке, дал бы
            // устаревшее сужение — не применяем его к телу.
            if (elseIfGuard is { } eg && !IsPathGuardStable(eg.VarName, body))
                elseIfGuard = null;
            ApplyGuard(elseIfScope, elseIfGuard, narrowings, scope);
            var elseIfState = CheckBlock(body, elseIfScope, returnType);
            if (!AlwaysTerminates(body))
                branches.Add((elseIfState, elseIfScope,
                    elseIfGuard is { } g ? new[] { g.VarName } : Array.Empty<string>()));
            AccumulateNegative(narrowings, elseIfGuard, scope);
        }

        if (i.ElseBody is not null)
        {
            var elseScope = new NarrowScope(scope);
            ApplyNarrowings(scope, elseScope, narrowings);
            var elseState = CheckBlock(i.ElseBody, elseScope, returnType);
            if (!AlwaysTerminates(i.ElseBody))
                branches.Add((elseState, elseScope, (IReadOnlyCollection<string>)narrowings.Keys));
        }
        else
        {
            // Неявное «Иначе» (условие ложно): состояние — комплементы guard'ов.
            branches.Add((narrowings, null, (IReadOnlyCollection<string>)narrowings.Keys));
        }

        if (branches.Count == 0) return null;   // все ветви завершают исполнение

        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var b in branches) names.UnionWith(b.Names);
        names.UnionWith(narrowings.Keys);

        Dictionary<string, Type>? post = null;
        foreach (var name in names)
        {
            var baseType = scope.Lookup(name)?.Type;
            if (baseType is null) continue;   // объявлена внутри ветви — не сужаем

            var types = new List<Type>(branches.Count);
            foreach (var (state, branchScope, _) in branches)
                types.Add(state.TryGetValue(name, out var t) ? t
                    : branchScope?.Lookup(name)?.Type ?? baseType);

            var joined = JoinBranchTypes(types);
            if (joined is UnknownType || SameType(joined, baseType)) continue;
            (post ??= new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase))[name] = joined;
        }
        return post;
    }

    /// <summary>Объединение типов ветвей после «Если»: совпавшие схлопываются,
    /// <c>Unknown</c> хотя бы в одной ветви — тип неизвестен (не сужаем).</summary>
    private static Type JoinBranchTypes(IReadOnlyList<Type> types)
    {
        if (types.Count == 0 || types.Any(t => t is UnknownType)) return Type.Unknown;
        return UnionType.Normalize(types);
    }

    /// <summary>
    /// Гарантированно ли блок завершает исполнение (все пути приводят к
    /// <c>Возврат</c>/<c>Выбросить исключение</c>). Нужно для narrowing после
    /// раннего выхода: <c>Если X = Неопределено Тогда Возврат; КонецЕсли;</c> →
    /// дальше X сужается комплементом. <c>Прервать</c>/<c>Продолжить</c> не
    /// считаются — они завершают итерацию цикла, а не исполнение.
    /// </summary>
    private static bool AlwaysTerminates(BlockStmtAst block)
        => block.Statements.Any(AlwaysTerminates);

    private static bool AlwaysTerminates(StmtAst stmt) => stmt switch
    {
        ReturnStmtAst or RaiseStmtAst => true,
        IfStmtAst i => i.ElseBody is not null
                       && AlwaysTerminates(i.ThenBody)
                       && i.ElseIfs.All(e => AlwaysTerminates(e.Body))
                       && AlwaysTerminates(i.ElseBody),
        TryStmtAst t => AlwaysTerminates(t.TryBody) && AlwaysTerminates(t.ExceptBody),
        LabelStmtAst l => l.Inner is not null && AlwaysTerminates(l.Inner),
        _ => false,
    };

    /// <summary>
    /// Нормализация типа для lookup'а в <see cref="PlatformTypeRegistry"/>:
    ///   ArrayType → "Массив"
    ///   StructType → "Структура"
    ///   ValueTableType → "ТаблицаЗначений"
    ///   QuerySelectionType → "ВыборкаИзРезультатаЗапроса"
    ///   QueryResultType → "РезультатЗапроса"
    ///   TreeValueType → "ДеревоЗначений"
    ///   TreeRowType → "СтрокаДереваЗначений"
    ///   TreeRowCollectionType → "КоллекцияСтрокДереваЗначений"
    ///   MetadataCollectionType → "КоллекцияОбъектовМетаданных"
    ///   NamedType(name) → name
    ///   остальное (RecordType, TypeVarType, FunctionType, ...) → null
    ///
    /// RecordType намеренно не нормализуется: он обрабатывается раньше как
    /// user-defined тип. TypeVarType уже раскрыт через ExpandBound в вызывающем коде.
    /// </summary>
    private static string? NormalizeForPlatformLookup(Type t) => t switch
    {
        ArrayType => "Массив",
        MapType => "Соответствие",
        StructType => "Структура",
        ValueTableType => "ТаблицаЗначений",
        QuerySelectionType => "ВыборкаИзРезультатаЗапроса",
        // P2-15i: результат запроса и дерево по группировкам — их методы/свойства
        // описаны в реестре под непараметризованными именами.
        QueryResultType => QueryResultType.RegistryName,
        TreeValueType => TreeValueType.RegistryName,
        TreeRowType => TreeRowType.RegistryName,
        TreeRowCollectionType => TreeRowCollectionType.RegistryName,
        // P2-16c: коллекция метаданных одного вида — по имени платформенной
        // коллекции (вид в реестре не описан, он — доработка компилятора).
        MetadataCollectionType => MetadataCollectionType.RegistryName,
        NamedType nt => nt.QualifiedName,
        _ => null,
    };

    /// <summary>
    /// P-1/P-15/P-16: префиксы платформенных типов, у которых бывает свой модуль
    /// в проекте: объекты (<c>ОбработкаОбъект</c>, <c>ДокументОбъект</c>,
    /// <c>СправочникОбъект</c>, ... — модуль <c>object-module</c>) и менеджеры
    /// (<c>СправочникМенеджер</c>, <c>ДокументМенеджер</c>, ... — модуль
    /// <c>manager-module</c>). Из таблицы видов (<see cref="MetadataKind.All"/>),
    /// чтобы не хардкодить имена в анализаторе.
    /// </summary>
    private static readonly Dictionary<string, ModuleKind> _moduleTypePrefixes =
        BuildModuleTypePrefixes();

    private static Dictionary<string, ModuleKind> BuildModuleTypePrefixes()
    {
        var map = new Dictionary<string, ModuleKind>(StringComparer.OrdinalIgnoreCase);
        foreach (var kind in MetadataKind.All)
        {
            if (kind.ObjectTypePrefix is { } objectPrefix)
                map[objectPrefix] = ModuleKind.ObjectModule;
            if (kind.ManagerTypePrefix is { } managerPrefix)
                map[managerPrefix] = ModuleKind.ManagerModule;
        }
        return map;
    }

    /// <summary>
    /// Кэш «объект 1С + методы его модуля» (<c>ОбработкаОбъект.X</c>,
    /// <c>СправочникМенеджер.X</c>). <c>null</c> — модуля у этого типа нет
    /// (поиск запомнен).
    /// </summary>
    private readonly Dictionary<string, PlatformType?> _objectModuleTypes =
        new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// P2-12: обогащает wildcard-RecordType (СправочникСсылка.X и т.п.)
    /// реквизитами из metadata, а объект/менеджер 1С (<c>ОбработкаОбъект.X</c>,
    /// <c>СправочникМенеджер.X</c>) — ещё и методами его модуля
    /// (<see cref="AddMetadataModuleMethods"/>).
    /// <c>null</c> metadata / не платформенный RecordType → возвращает как есть.
    /// </summary>
    private Type EnrichWithMetadata(Type wildcard)
    {
        var metadata = _projectContext?.Metadata;

        if (metadata is not null)
        {
            if (wildcard is PlatformType pt)
                return AddMetadataModuleMethods(metadata.Enrich(pt.Name, pt) ?? wildcard);

            if (wildcard is NamedType nt)
            {
                var stub = new PlatformType(
                    nt.QualifiedName,
                    Array.Empty<RecordField>(),
                    new Dictionary<string, FunctionType>(StringComparer.OrdinalIgnoreCase));
                return AddMetadataModuleMethods(metadata.Enrich(nt.QualifiedName, stub) ?? wildcard);
            }
        }

        return AddMetadataModuleMethods(wildcard);
    }

    /// <summary>
    /// P-1/P2-12/P-15/P-16: методы объекта или менеджера 1С, объявленные в модуле
    /// проекта (<c>kind: object-module</c> / <c>manager-module</c>, <c>Экспорт</c>).
    /// В XML-выгрузке их нет — без слияния после обогащения метаданными
    /// (<c>HasUnknownFields = false</c>) любой вызов своего метода даёт ложную
    /// ошибку «Платформенный тип … не имеет метода»: и в самом модуле
    /// (<c>ЭтотОбъект.Инициализировать()</c>, <c>МойМетод()</c>), и извне
    /// (<c>Обработки.X.Создать().Инициализировать()</c>,
    /// <c>Справочники.X.МойМетод()</c>). Сигнатура — из
    /// <see cref="ProjectSymbolTable"/> (аннотации параметров модуля);
    /// одноимённые платформенные методы приоритетнее, реквизиты не трогаются.
    /// </summary>
    private Type AddMetadataModuleMethods(Type type)
    {
        if (type is not PlatformType pt || _projectContext is null) return type;
        if (!IsMetadataModuleTypeName(pt.Name)) return type;

        if (_objectModuleTypes.TryGetValue(pt.Name, out var cached)) return cached ?? type;

        var module = FindModuleOfType(pt);
        var exported = module is null
            ? null
            : _projectContext.Symbols?.ExportedSymbols(module.Name);

        Dictionary<string, FunctionType>? methods = null;
        Dictionary<string, PlatformMethod>? methodInfo = null;

        if (module is not null && exported is not null)
        {
            foreach (var (name, symbol) in exported)
            {
                if (symbol is not FunctionType fn) continue;
                if (pt.GetMethod(name) is not null) continue;

                methods ??= new Dictionary<string, FunctionType>(
                    pt.Methods, StringComparer.OrdinalIgnoreCase);
                methods[name] = fn;

                // Имена параметров — из объявления модуля: иначе LSP показывал бы
                // позиционные a0, a1, ... (см. BuildModuleMethodInfo).
                var decl = module.Ast.Declarations.FirstOrDefault(
                    d => d.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
                if (decl is null) continue;
                methodInfo ??= pt.MethodInfo is null
                    ? new Dictionary<string, PlatformMethod>(StringComparer.OrdinalIgnoreCase)
                    : new Dictionary<string, PlatformMethod>(
                        pt.MethodInfo, StringComparer.OrdinalIgnoreCase);
                methodInfo[name] = BuildModuleMethodInfo(decl, fn);
            }
        }

        var result = methods is null
            ? null
            : pt with { Methods = methods, MethodInfo = methodInfo ?? pt.MethodInfo };
        _objectModuleTypes[pt.Name] = result;
        return result ?? type;
    }

    /// <summary>
    /// P-1/P-15/P-16: <c>ОбработкаОбъект.X</c>, <c>СправочникОбъект.X</c>,
    /// <c>СправочникМенеджер.X</c> — платформенный тип, у которого бывает свой
    /// модуль в проекте (модуль объекта или менеджера)?
    /// </summary>
    private static bool IsMetadataModuleTypeName(string typeName)
        => KindOfMetadataModuleType(typeName) is not null;

    /// <summary>
    /// Вид модуля, которому принадлежит платформенный тип
    /// (<c>ДокументОбъект.X</c> → <c>object-module</c>,
    /// <c>СправочникМенеджер.X</c> → <c>manager-module</c>).
    /// <c>null</c> — у типа своего модуля не бывает.
    /// </summary>
    private static ModuleKind? KindOfMetadataModuleType(string typeName)
    {
        var dot = typeName.IndexOf('.');
        return dot > 0 && _moduleTypePrefixes.TryGetValue(typeName[..dot], out var kind)
            ? kind
            : null;
    }

    /// <summary>
    /// P-1/P-15/P-16: модуль проекта для платформенного типа объекта или менеджера
    /// (<c>ДокументОбъект.X</c> → модуль <c>kind: object-module</c> с
    /// <c>config-path: Document.X</c>; <c>СправочникМенеджер.X</c> → модуль
    /// <c>kind: manager-module</c>). <c>null</c> — тип не объектный/менеджерский
    /// или такого модуля в проекте нет. Общий для слияния методов
    /// (<see cref="AddMetadataModuleMethods"/>) и навигации (F12 в модуль —
    /// <c>NavigationIndexBuilder</c>).
    /// </summary>
    internal ModuleInfo? FindModuleOfType(PlatformType type)
    {
        if (_projectContext is null) return null;
        if (KindOfMetadataModuleType(type.Name) is not { } moduleKind) return null;

        var expected = type.Name;
        return _projectContext.Modules.FirstOrDefault(m =>
            m.Kind == moduleKind
            && string.Equals(m.ObjectTypeName, expected, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// <see cref="PlatformMethod"/> для экспортного метода модуля объекта или
    /// менеджера: имена и значения по умолчанию — из AST объявления, типы — из
    /// символа (<see cref="FunctionType"/>), чтобы completion/hover/signature help
    /// показывали <c>Инициализировать(ТипСхемы: Строка, ...)</c>.
    /// </summary>
    private static PlatformMethod BuildModuleMethodInfo(FuncDeclAst decl, FunctionType fn)
    {
        var ps = decl.Params
            .Select((p, i) =>
            {
                var type = i < fn.Parameters.Count ? fn.Parameters[i] : Type.Unknown;
                return new PlatformParameter(
                    p.Name,
                    PlatformTypeRegistry.TypeDisplayName(type),
                    type,
                    IsOptional: p.DefaultValue is not null,
                    Default: DefaultLiteralText(p.DefaultValue),
                    IsVariadic: false);
            })
            .ToList();

        var returnType = fn.Return;
        var returnTypeName = PlatformTypeRegistry.TypeDisplayName(returnType);
        var parts = ps.Select(p => p.IsOptional
            ? $"{p.Name}: {p.TypeName} = {p.Default ?? "Неопределено"}"
            : $"{p.Name}: {p.TypeName}");
        var signature = $"{decl.Name}({string.Join(", ", parts)}): {returnTypeName}";
        return new PlatformMethod(decl.Name, null, fn, ps, returnTypeName, returnType, signature);
    }

    /// <summary>Текст значения по умолчанию для подписи параметра.</summary>
    private static string? DefaultLiteralText(ExprAst? e) => e switch
    {
        LiteralExprAst { Kind: LiteralKind.Undefined } => "Неопределено",
        LiteralExprAst { Kind: LiteralKind.Null } => "Null",
        LiteralExprAst { Kind: LiteralKind.Boolean, Value: bool b } => b ? "Истина" : "Ложь",
        LiteralExprAst { Value: not null } lit => lit.Value.ToString(),
        _ => null,
    };

    /// <summary>
    /// Тип элемента итерации: для <c>Массив&lt;T&gt;</c> — <c>T</c>,
    /// для <c>Соответствие&lt;K, V&gt;</c> — <c>КлючИЗначение{Ключ: K, Значение: V}</c>,
    /// для <c>Структура</c> — <c>КлючИЗначение{Ключ: Строка, Значение: ...}</c>.
    /// Непараметризованные <c>Структура</c>/<c>Соответствие</c> — тоже
    /// <c>КлючИЗначение</c> (с Unknown-полями). Прочие контейнеры — <c>Unknown</c>.
    /// </summary>
    private static Type ElementTypeOf(Type collectionType) => collectionType switch
    {
        ArrayType at => at.Element,
        MapType mt => mt.ElementType,
        // Структура → КлючИЗначение{Ключ: Строка, Значение: union(values)}.
        StructType st => new KeyAndValueType(Type.String, StructValueType(st)),
        // Непараметризованные контейнеры итерируются в КлючИЗначение.
        NamedType { QualifiedName: "Структура" } => new KeyAndValueType(Type.String, Type.Unknown),
        NamedType { QualifiedName: "Соответствие" } => new KeyAndValueType(Type.Unknown, Type.Unknown),
        // P2-12b: табличная часть → тип строки.
        TableType tt => tt.RowType,
        // P2-15a: ТаблицаЗначений<Record> → строка — Record-схема.
        ValueTableType vt => vt.Row,
        // P2-15b: ВыборкаИзРезультатаЗапроса<Record> → строка — Record-схема
        // (обход выборки через `Для Каждого`).
        QuerySelectionType qs => qs.Row,
        // P2-15i: коллекция строк дерева (`Дерево.Строки`, `Стр.Строки`) →
        // строка дерева со схемой. Само ДеревоЗначений не итерируется: в 1С
        // обход идёт по `Дерево.Строки`.
        TreeRowCollectionType treeRows => treeRows.ElementType,
        // P2-16c: коллекция объектов метаданных одного вида → объект этого вида.
        MetadataCollectionType mc => mc.ElementType,
        // P2-11: Справочники.X iterable → СправочникСсылка.X.
        PlatformType pt when PlatformTypeFactory.ElementTypeOfManager(pt.Name) is { } elem => elem,
        _ => Type.Unknown,
    };

    /// <summary>Тип значения <see cref="StructType"/> при итерации: union по полям,
    /// либо <c>Unknown</c>, если есть неизвестные поля или значения.</summary>
    private static Type StructValueType(StructType st)
    {
        if (st.HasUnknownFields) return Type.Unknown;
        var values = st.Fields.Values.ToList();
        if (values.Count == 0 || values.Any(v => v is UnknownType)) return Type.Unknown;
        return UnionType.Normalize(values);
    }

    /// <summary>
    /// P4-17: гарантированно ли тип НЕ итерируем. Используется для диагностики
    /// <c>Для Каждого X Из 5</c> — в 1С это runtime-ошибка. <c>true</c> — только
    /// для типов, про которые точно известно, что они скалярные (не коллекция):
    /// примитивы, Records, функции и платформенные ссылки/объекты. Для неизвестных
    /// типов (<c>Unknown</c>, <c>TypeVar</c>, <c>NamedType</c>, union) — <c>false</c>
    /// (permissive: не выдаём ложных ошибок).
    /// </summary>
    private static bool IsDefinitelyNotIterable(Type t) => t switch
    {
        PrimitiveType or RecordType or FunctionType => true,
        // R7: литеральный тип — подтип строки, тоже не итерируется.
        LiteralType => true,
        PlatformType pt => IsNonIterablePlatformRef(pt.Name),
        _ => false,
    };

    /// <summary>Ссылка/объект/ключ записи — одиночный объект, не итерируется.</summary>
    private static bool IsNonIterablePlatformRef(string name)
    {
        var dot = name.IndexOf('.');
        if (dot <= 0) return false;
        var prefix = name[..dot];
        return prefix.EndsWith("Ссылка", StringComparison.OrdinalIgnoreCase)
            || prefix.EndsWith("Объект", StringComparison.OrdinalIgnoreCase)
            || prefix.EndsWith("КлючЗаписи", StringComparison.OrdinalIgnoreCase);
    }

    private Type TypeOfUnary(UnaryExprAst u, Scope scope)
    {
        var operand = TypeOf(u.Operand, scope);

        if (operand is TypeVarType && ExpandBound(operand) is null)
        {
            TypeErrorOrWarn(u.Span,
                $"Унарная операция '{u.Op}' с обобщённым параметром без bound. " +
                "Добавьте bound (например, '<T: Число>').", DiagnosticCodes.GenericWithoutBound);
            return Type.Unknown;
        }

        return u.Op switch
        {
            UnaryOp.Not => Type.Boolean,
            _ => operand is UnknownType ? Type.Unknown : Type.Number,
        };
    }

    private Type TypeOfTernary(TernaryExprAst t, Scope scope, Type? expected)
    {
        TypeOf(t.Condition, scope);

        // Narrowing: ?(ЭтоТипЗнч(X, A), X.Field, ...) — then видит X = A,
        // else — комплемент. Тот же механизм, что в IfStmtAst, но без цепочки
        // ИначеЕсли (ternary двухветочный).
        var guard = MatchTypeGuard(t.Condition, scope);
        var narrowings = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);

        var thenScope = new NarrowScope(scope);
        ApplyGuard(thenScope, guard, narrowings, scope);
        var thenType = TypeOf(t.Then, thenScope, expected);

        var elseNarrowings = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
        AccumulateNegative(elseNarrowings, guard, scope);
        var elseScope = new NarrowScope(scope);
        ApplyNarrowings(scope, elseScope, elseNarrowings);
        var elseType = TypeOf(t.Else, elseScope, expected);

        if (thenType is UnknownType) return elseType;
        if (elseType is UnknownType) return thenType;
        // P3-13: ветки разных типов → union (`?(cond, 5, "hi")` → `Число | Строка`),
        // а не `Unknown`: иначе narrowing по результату не работает и ошибка
        // «нельзя присвоить» не ловится. Как в `Выбор` (`InferCaseReturn`).
        // R7: литералы ветвей расширяются до базы (`?(*, "a", "b")` → Строка) —
        // иначе переменная получила бы тип "a" | "b" и следующее присваивание
        // другой строки не прошло бы (как в TS: `let x = c ? "a" : "b"` → string).
        if (SameType(thenType, elseType)) return LiteralType.Widen(thenType);
        return LiteralType.Widen(UnionType.Normalize(new[] { thenType, elseType }));
    }

    // ───────────── Case (pattern matching) ─────────────

    private Type TypeOfCase(CaseExprAst c, Scope scope, Type? expected)
    {
        var selectorType = TypeOf(c.Selector, scope);
        var selectorVar = c.Selector is IdentifierExprAst id ? id.Name : null;

        var coveredAlts = new HashSet<Type>();
        var coveredLiterals = new HashSet<object>();
        var coveredNonUnion = false;
        var bodyTypes = new List<Type>(c.Branches.Count + (c.Else is null ? 0 : 1));

        foreach (var branch in c.Branches)
        {
            var branchType = AnalyzeCaseBranch(
                branch, selectorType, selectorVar, scope, expected,
                coveredAlts, coveredLiterals, ref coveredNonUnion);
            if (branchType is not null) bodyTypes.Add(branchType);
        }

        if (c.Else is not null)
            bodyTypes.Add(AnalyzeCaseElse(c.Else, c.Selector, selectorType, selectorVar, scope, expected, coveredAlts));
        else
            CheckCaseExhaustive(c.Span, selectorType, coveredAlts, coveredNonUnion);

        return InferCaseReturn(bodyTypes);
    }

    /// <summary>
    /// Анализ одной ветки <c>Когда P1 | P2 Если guard => body</c>.
    /// Возвращает тип body или <c>null</c>, если ветка отброшена (ошибка).
    ///
    /// Or-паттерн (P2-2c): альтернативы обрабатываются по очереди; каждая
    /// покрывает свои альтернативы селектора. Guard (P2-2b) — доп. условие:
    /// ветка с guard <b>не</b> засчитывается в покрытие (условие может быть ложно),
    /// поэтому полноту обеспечивают последующие безусловные ветки либо <c>Иначе</c>.
    /// </summary>
    private Type? AnalyzeCaseBranch(
        CaseBranchAst branch, Type selectorType, string? selectorVar,
        Scope scope, Type? expected,
        HashSet<Type> coveredAlts, HashSet<object> coveredLiterals, ref bool coveredNonUnion)
    {
        var branchScope = new NarrowScope(scope);

        // Guard не покрывает альтернативу: ветка может не сработать.
        var covers = branch.Guard is null;
        var matchedTypes = new List<Type>();

        foreach (var pattern in branch.Patterns)
        {
            if (pattern is TypeCasePatternAst tp)
            {
                var guardType = ResolveCasePattern(tp, scope);
                if (guardType is null)
                {
                    // P-2: union-алиас в паттерне — не «неизвестный тип»: в рантайме
                    // маркер типа у каждой альтернативы свой, поэтому перечисляем
                    // альтернативы явно (`Когда Zod_Объект =>`, `Когда Zod_Массив =>`).
                    if (IsAliasTypeName(tp.TypeName.ToString()))
                        Error(tp.Span,
                            $"'{tp.TypeName}' — алиас типа, а не Record: паттерн должен быть " +
                            "конкретным Record'ом — перечислите альтернативы алиаса " +
                            "(Когда A =>, Когда B =>).", DiagnosticCodes.NotARecord);
                    else
                        Error(tp.Span,
                            $"Pattern '{tp.TypeName}' должен быть Record, платформенным или " +
                            "primitive-типом (Число, Строка, Булево, Дата, Неопределено, Null)", DiagnosticCodes.InvalidPattern);
                    return null;
                }

                if (!IsCasePatternCompatible(selectorType, guardType))
                {
                    Error(tp.Span,
                        $"Паттерн '{tp.TypeName}' несовместим с типом селектора '{selectorType}'", DiagnosticCodes.InvalidPattern);
                    return null;
                }

                if (!IsCaseBranchReachable(guardType, selectorType, coveredAlts, coveredNonUnion))
                {
                    Error(tp.Span, $"Недостижимый паттерн '{tp.TypeName}': уже покрыт предыдущей веткой", DiagnosticCodes.UnreachablePattern);
                    return null;
                }

                matchedTypes.Add(guardType);
                if (!covers) continue;

                if (selectorType is UnionType ut)
                {
                    foreach (var alt in ut.Alternatives)
                        if (SameType(alt, guardType))
                            coveredAlts.Add(alt);
                }
                else if (SameType(selectorType, guardType))
                {
                    coveredNonUnion = true;
                }
            }
            else if (pattern is LiteralCasePatternAst lp)
            {
                var litType = TypeOfLiteral(lp.Value);
                if (!IsCasePatternCompatible(selectorType, litType))
                {
                    Error(lp.Span, $"Литерал несовместим с типом селектора '{selectorType}'", DiagnosticCodes.InvalidPattern);
                    return null;
                }
                // Reachability: тот же literal уже покрыт выше.
                var litKey = lp.Value.Kind switch
                {
                    LiteralKind.Undefined => (object)"__undefined__",
                    LiteralKind.Null => (object)"__null__",
                    _ => lp.Value.Value ?? (object)"__unknown__",
                };
                if (coveredLiterals.Contains(litKey))
                {
                    Error(lp.Span, "Недостижимый литерал: уже покрыт предыдущей веткой", DiagnosticCodes.UnreachablePattern);
                    return null;
                }
                if (covers) coveredLiterals.Add(litKey);

                // R7: литеральный паттерн (`Когда "pickup"`) покрывает одноимённую
                // альтернативу union-селектора (`"pickup" | "delivery"`) — тогда
                // Выбор по литеральному union полон без `Иначе`, а `Иначе` сужается
                // до непокрытых альтернатив.
                if (selectorType is UnionType litUnion)
                {
                    if (covers)
                    {
                        foreach (var alt in litUnion.Alternatives)
                            if (SameType(alt, litType))
                                coveredAlts.Add(alt);
                    }
                }
                else if (covers && litType is LiteralType && SameType(selectorType, litType))
                {
                    coveredNonUnion = true;
                }

                // Сужение селектора в теле ветки: `Когда "pickup" =>` видит
                // селектор как "pickup" (как type-паттерн — см. блок ниже).
                matchedTypes.Add(litType);
            }
            else
            {
                return null;
            }
        }

        // Сужение селектора в теле ветки — только если все паттерны типовые:
        // при `Когда A | 0` значение может быть числом, сужать до A нельзя.
        // Один type-паттерн → он сам; несколько (`Когда A | B`) → union.
        if (selectorVar is not null
            && matchedTypes.Count > 0
            && matchedTypes.Count == branch.Patterns.Count)
        {
            var kind = scope.Lookup(selectorVar)?.Kind ?? SymbolKind.Variable;
            // P2-10 (1б): паттерн `Когда Схема =>` называет «сырую» схему —
            // сужение сохраняет инстанс селектора (`Схема<Строка>`).
            var narrowed = matchedTypes.Count == 1
                ? NarrowToPattern(selectorType, matchedTypes[0])
                : UnionType.Normalize(matchedTypes
                    .Select(t => NarrowToPattern(selectorType, t)).ToList());
            branchScope.Shadow(selectorVar, narrowed, kind);
        }

        // Guard видит суженный селектор: `Когда Ok Если X.Value > 0`.
        // Тип условия не проверяем — как и в `Если`.
        if (branch.Guard is { } guardExpr)
            TypeOf(guardExpr, branchScope);

        // P5-23: scope ветки — в список scope'ов, иначе LSP-запросы внутри
        // `Когда X => …` не видят сужения (`GetScopeAtPosition` возвращал
        // внешний scope → completion после `Результат.` пустой, т.к. у union
        // членов не показываем).
        _scopeList.Add((branch.Span, branchScope));
        return TypeOf(branch.Body, branchScope, expected);
    }

    /// <summary>
    /// Анализ <c>Иначе => body</c>. Селектор сужается до комплемента
    /// (альтернативы, не покрытые предыдущими ветками).
    /// </summary>
    private Type AnalyzeCaseElse(
        ExprAst elseBody, ExprAst selector, Type selectorType, string? selectorVar,
        Scope scope, Type? expected, HashSet<Type> coveredAlts)
    {
        var elseScope = new NarrowScope(scope);
        if (selectorVar is not null && selectorType is UnionType ut)
        {
            var remaining = ut.Alternatives
                .Where(a => !coveredAlts.Any(cv => SameType(cv, a)))
                .ToList();
            if (remaining.Count > 0)
            {
                var narrowed = remaining.Count == 1
                    ? remaining[0]
                    : new UnionType(remaining);
                var kind = scope.Lookup(selectorVar)?.Kind ?? SymbolKind.Variable;
                elseScope.Shadow(selectorVar, narrowed, kind);
            }
        }
        // Как и у ветки `Когда` — scope `Иначе` в списке scope'ов (P5-23).
        _scopeList.Add((elseBody.Span, elseScope));
        return TypeOf(elseBody, elseScope, expected);
    }

    /// <summary>
    /// Проверка полноты для <c>Выбор</c> без <c>Иначе</c>.
    /// Union: все альтернативы должны быть покрыты type-паттернами.
    /// Non-union: type-паттерн должен совпадать с типом селектора.
    /// Literals не покрывают — для них нужен <c>Иначе</c>.
    /// </summary>
    private void CheckCaseExhaustive(
        SourceSpan span, Type selectorType,
        HashSet<Type> coveredAlts, bool coveredNonUnion)
    {
        if (selectorType is UnionType ut)
        {
            var uncovered = ut.Alternatives
                .Where(a => !coveredAlts.Any(cv => SameType(cv, a)))
                .ToList();
            if (uncovered.Count > 0)
            {
                // Record'ы этого модуля — без префикса модуля (как в исходнике).
                var names = uncovered.Select(a => TypeText.Format(a, _currentModuleName)).ToList();
                Error(span,
                    $"Выбор без Иначе: не покрыты {string.Join(", ", names)}. " +
                    "Добавьте ветки или Иначе.", DiagnosticCodes.NonExhaustiveMatch,
                    // P5-46: те же имена — данные правки «вставить ветки».
                    fix: new DiagnosticFix(DiagnosticFixKinds.CaseExhaustive, names));
            }
            return;
        }
        if (!coveredNonUnion)
            Error(span,
                "Выбор без Иначе требует, чтобы type-паттерн покрывал тип селектора " +
                "(либо добавьте Иначе для literal/partial matching).", DiagnosticCodes.NonExhaustiveMatch);
    }

    /// <summary>
    /// Резолвит паттерн в Record или primitive-тип.
    /// Qualified (A.Point) → через ProjectContext.Symbols.ResolveQualified.
    /// Unqualified (Point) → через ResolveRecordType (локальный Record).
    /// </summary>
    private Type? ResolveCasePattern(TypeCasePatternAst p, Scope scope)
    {
        if (p.TypeName.Parts.Count >= 2)
        {
            if (_projectContext?.Symbols is not null)
            {
                var mod = p.TypeName.Parts[0];
                var recName = string.Join(".", p.TypeName.Parts.Skip(1));
                if (_projectContext.Symbols.ResolveRecord(mod, recName) is { } qr)
                    return qr;
            }
            // P2-2y: платформенный тип с точкой — `СправочникСсылка.Номенклатура`,
            // `ПеречислениеСсылка.ВидыЦен`, `ДокументТабличнаяЧасть.X.Y`.
            if (TypeConversion.FromName(p.TypeName.ToString()) is PlatformType platform)
                return platform;
            return null;
        }

        var name = p.TypeName.ToString();
        var rec = ResolveRecordType(name, scope);
        if (rec is not null) return rec;
        var fromName = TypeConversion.FromName(name);
        if (fromName is PrimitiveType) return fromName;
        // P2-2y: платформенный тип без точки (`Запрос`, `Массив`, `ТаблицаЗначений`):
        // в аннотациях он тоже остаётся `NamedType(name)` (методы — из
        // `PlatformTypeRegistry`), поэтому для паттерна достаточно имени.
        if (PlatformTypeRegistry.TryGet(name, out _)) return fromName;
        return null;
    }

    /// <summary>Совместимость pattern-типа с селектором: для union — хотя бы одна альтернатива.</summary>
    private static bool IsCasePatternCompatible(Type selectorType, Type patternType)
    {
        if (selectorType is UnionType ut)
            return ut.Alternatives.Any(a => TypeCompat.IsCompatible(a, patternType));
        return TypeCompat.IsCompatible(selectorType, patternType);
    }

    /// <summary>Достижима ли ветка: не покрыт ли её тип предыдущими.</summary>
    private static bool IsCaseBranchReachable(
        Type guardType, Type selectorType,
        HashSet<Type> coveredAlts, bool coveredNonUnion)
    {
        if (selectorType is UnionType ut)
        {
            var matching = ut.Alternatives
                .Where(a => SameType(a, guardType))
                .ToList();
            if (matching.Count == 0) return true; // несoвместимость — отдельно
            return !matching.All(a => coveredAlts.Any(c => SameType(c, a)));
        }
        return !(coveredNonUnion && SameType(guardType, selectorType));
    }

    /// <summary>
    /// Тип результата <c>Выбор</c>: одиночный, если все ветки дают один тип,
    /// иначе — union. При наличии <c>Unknown</c> в любой ветке — <c>Unknown</c>
    /// (permissive, как в ternary).
    /// </summary>
    private static Type InferCaseReturn(IReadOnlyList<Type> bodyTypes)
    {
        if (bodyTypes.Count == 0) return Type.Unknown;
        if (bodyTypes.Any(t => t is UnknownType)) return Type.Unknown;
        // R7: литералы ветвей расширяются до базы — как в тернарнике.
        if (bodyTypes.Count == 1) return LiteralType.Widen(bodyTypes[0]);
        return LiteralType.Widen(UnionType.Normalize(bodyTypes));
    }

    private Type TypeOfNew(NewExprAst n, Scope scope)
    {
        if (n.TypeName is null)
            return Type.Unknown;

        var typeName = n.TypeName.ToString();

        var rt = ResolveRecordType(typeName, scope);
        if (rt is not null)
        {
            // P2-10: `Новый Pair<Число>(1, 2)` — инстанцируем generic-схему.
            // Диагностика (аргументы у обычного Record'а, отсутствующие/лишние
            // аргументы у generic-схемы, аргумент вне bound'а) — в ResolveRecordRef.
            if (rt.IsGeneric || n.TypeArgsOrEmpty.Count > 0)
            {
                var recRef = new NamedTypeRef(
                    n.TypeNameSpan ?? n.Span,
                    n.TypeName!,
                    n.TypeArgs);

                if (rt.IsGeneric && n.TypeArgsOrEmpty.Count == 0)
                {
                    TypeErrorOrWarnOnce(n.TypeNameSpan ?? n.Span,
                        $"Record '{rt.Name}' ожидает параметров типа: {rt.TypeParams!.Count}, передано: 0.", DiagnosticCodes.WrongArgCount);
                    foreach (var a in n.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return rt;
                }

                // P2-10: `Новый Схема<T>(...)` в теле generic-функции — аргументы
                // типа резолвим с typeVars текущей функции (как локальные аннотации
                // в BuildFunctionScope), иначе `T` → «Неизвестный тип 'T'».
                var instantiated = ResolveRecordRef(rt, recRef,
                        a => ResolveTypeRef(a, scope, _currentTypeVars, _currentTypeVarBounds))
                    as RecordType;
                if (instantiated?.TypeArgs is null)
                {
                    // Диагностика уже выдана (число аргументов / bound) — аргументы
                    // конструктора не проверяем, чтобы не плодить каскад про 'T'.
                    foreach (var a in n.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return rt;
                }
                rt = instantiated;
            }

            // P3-7: хвостовые поля со значением по умолчанию можно не передавать.
            var optionalCount = rt.OptionalFieldCount;
            var required = rt.Fields.Count - optionalCount;
            if (n.Arguments.Count < required)
            {
                // Аргументы короче обязательной части: `CheckFunctionCallArgs`
                // обходит только переданные позиции, поэтому недобор ловим здесь.
                Error(n.Span,
                    $"Недостаточно аргументов для Record '{rt.Name}': " +
                    $"всего полей {rt.Fields.Count}, обязательно {required}, " +
                    $"передано {n.Arguments.Count}.", DiagnosticCodes.WrongArgCount);
            }
            var ctorType = new FunctionType(
                rt.Fields.Select(f => f.Type).ToArray(), rt, optionalCount);
            var result = CheckFunctionCallArgs(ctorType, n.Arguments, scope, n.Span);

            // Cross-module: имя "A.Point", текущий модуль ≠ "A" — записываем для RecordResolvePass
            var recordModule = ExtractModulePart(rt.Name);
            if (recordModule is not null
                && !recordModule.Equals(_currentModuleName, StringComparison.OrdinalIgnoreCase))
            {
                _crossModuleRecords.NewExprQualifiedNames[n.Span] = rt.Name;
            }

            return result;
        }

        // P-2 / P3-12: `Новый Схема(...)`, где Схема — алиас типа: конструктора с
        // таким именем в рантайме нет (у альтернатив union'а — разные хелперы, у
        // алиаса на Record — хелпер с именем самого Record'а). Явная диагностика
        // вместо молчаливого `Новый Схема(...)` в BSL.
        if (IsAliasTypeName(typeName))
        {
            var alias = FindAlias(typeName);
            TypeErrorOrWarnOnce(n.TypeNameSpan ?? n.Span,
                alias?.Body is RecordType bodyRecord
                    ? $"'{typeName}' — алиас типа, а не Record: 'Новый' по алиасу невозможен. " +
                      $"Напишите имя Record'а напрямую — '{bodyRecord.Name}'."
                    : alias?.Body is UnionType
                        ? $"'{typeName}' — union-алиас типа: 'Новый' по алиасу невозможен. " +
                          "Создайте конкретный Record из альтернатив алиаса."
                        : $"'{typeName}' — алиас типа: 'Новый' по алиасу невозможен. " +
                          "Напишите конкретный тип явно.", DiagnosticCodes.NotARecord);
            foreach (var a in n.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        // P3-16: `Новый ТаблицаЗначений<Данные>()` — тип берётся из generic-аргументов,
        // как в аннотации: `ТаблицаЗначений<Record>` → ValueTableType,
        // `Массив<T>` → ArrayType, `Соответствие<K, V>` → MapType.
        var createdType = n.TypeArgsOrEmpty.Count > 0
            ? ResolveGenericNewType(n, scope)
            : new NamedType(typeName);

        // Платформенный тип с известным конструктором (platform-overrides.json →
        // types.<Имя>.constructors): проверяем аргументы как у обычного вызова.
        // Без этого аргументы `Новый ОписаниеТипов("Число", Новый КвалификаторыЧисла(...))`
        // не анализировались вовсе — ни типов (hover), ни ошибок.
        if (PlatformTypeRegistry.TryGet(typeName, out var ptInfo) && ptInfo.Constructors.Count > 0)
            CheckConstructorArgs(ptInfo, n, scope);
        else
            foreach (var a in n.Arguments)
                if (a is not null) TypeOf(a, scope);

        return createdType;
    }

    /// <summary>
    /// P3-16: <c>Новый X&lt;…&gt;(…)</c> — generic-аргументы конструктора.
    /// Резолвятся тем же <see cref="ResolveTypeRef"/>, что и аргументы аннотации:
    /// <c>ТаблицаЗначений&lt;Record&gt;</c> → <see cref="ValueTableType"/>,
    /// <c>ДеревоЗначений&lt;Record&gt;</c> → <see cref="TreeValueType"/>, <c>Массив&lt;T&gt;</c> →
    /// <see cref="ArrayType"/>, <c>Соответствие&lt;K, V&gt;</c> → <see cref="MapType"/>.
    /// Параметры типа есть только у этих контейнеров: у остальных имён
    /// (<c>Новый Point&lt;Число&gt;(1, 2)</c>) — диагностика, результат остаётся
    /// обычным <c>NamedType</c> (каскада ошибок нет).
    /// </summary>
    private Type ResolveGenericNewType(NewExprAst n, Scope scope)
    {
        var name = n.TypeName!.ToString();
        var expected = name.ToLowerInvariant() switch
        {
            "таблицазначений" => 1,
            // P2-15i: `Новый ДеревоЗначений<Данные>()` — дерево со схемой строки.
            "деревозначений" => 1,
            "массив" => 1,
            "соответствие" => 2,
            _ => 0,
        };

        if (expected == 0)
        {
            TypeErrorOrWarnOnce(n.TypeNameSpan ?? n.Span,
                $"Тип '{name}' не имеет параметров типа: аргументы '<...>' в 'Новый' " +
                "поддерживаются только у ТаблицаЗначений, ДеревоЗначений, Массив и Соответствие.", DiagnosticCodes.WrongArgCount);
            return new NamedType(name);
        }

        if (n.TypeArgsOrEmpty.Count != expected)
        {
            TypeErrorOrWarnOnce(n.TypeNameSpan ?? n.Span,
                $"Тип '{name}' ожидает параметров типа: {expected}, передано: {n.TypeArgsOrEmpty.Count}.", DiagnosticCodes.WrongArgCount);
            return new NamedType(name);
        }

        return ResolveTypeRef(
            new NamedTypeRef(n.TypeNameSpan ?? n.Span, n.TypeName!, n.TypeArgs),
            scope, _currentTypeVars, _currentTypeVarBounds);
    }

    /// <summary>
    /// Проверка аргументов <c>Новый X(...)</c> по данным конструктора
    /// (<see cref="PlatformTypeInfo.Constructors"/>). Несколько конструкторов —
    /// выбирается первый, которому подходят аргументы (overload-подбор, как в
    /// <c>CheckFunctionCallArgs</c> — без TypeVar-унификации, конструкторы
    /// платформы generic-параметров не имеют). Если не подошёл ни один (ошибка
    /// в аргументах), диагностика выводится по «ближайшему» конструктору —
    /// с самым длинным совпавшим префиксом аргументов.
    /// </summary>
    private void CheckConstructorArgs(PlatformTypeInfo info, NewExprAst n, Scope scope)
    {
        var argTypes = new Type?[n.Arguments.Count];
        for (var i = 0; i < n.Arguments.Count; i++)
            if (n.Arguments[i] is { } arg) argTypes[i] = TypeOf(arg, scope);

        var ctor = info.Constructors.FirstOrDefault(c => ConstructorAccepts(c, argTypes))
                   ?? BestConstructorCandidate(info.Constructors, argTypes);
        var ft = ctor.Type;

        for (var i = 0; i < argTypes.Length; i++)
        {
            var actual = argTypes[i];
            if (actual is null)
            {
                // Пропущенный аргумент: допустим только для optional-параметров.
                if (i < ft.Parameters.Count - ft.OptionalCount)
                    Error(n.Span,
                        $"Параметр {i + 1} конструктора '{info.Name}' не может быть " +
                        "пропущен — нет значения по умолчанию.", DiagnosticCodes.MissingArgument);
                continue;
            }
            if (i >= ft.Parameters.Count) continue;   // лишние аргументы не проверяем
            // T-11: «Неопределено» в необязательном параметре конструктора — норма.
            if (actual == Type.Undefined && i < ctor.Params.Count && ctor.Params[i].IsOptional)
                continue;
            var expected = ft.Parameters[i];
            if (!TypeCompat.IsCompatible(expected, actual))
                TypeErrorOrWarn(n.Arguments[i]!.Span,
                    $"Аргумент {i + 1}: ожидается '{expected}', получено '{actual}'. " +
                    $"Сигнатура: {ctor.Signature}.", DiagnosticCodes.TypeMismatch);
        }
    }

    private static bool ConstructorAccepts(PlatformConstructor ctor, IReadOnlyList<Type?> argTypes)
    {
        var ft = ctor.Type;
        for (var i = 0; i < argTypes.Count; i++)
        {
            var actual = argTypes[i];
            if (actual is null)
            {
                if (i < ft.Parameters.Count - ft.OptionalCount) return false;
                continue;
            }
            if (i >= ft.Parameters.Count) return false;
            // T-11: «Неопределено» в необязательном параметре — совместимо.
            if (actual == Type.Undefined && i < ctor.Params.Count && ctor.Params[i].IsOptional)
                continue;
            if (!TypeCompat.IsCompatible(ft.Parameters[i], actual)) return false;
        }
        return true;
    }

    /// <summary>
    /// Конструктор для диагностики, когда ни один не подошёл: максимум совпавших
    /// ведущих аргументов. Аргументы сверх числа параметров не считаются ошибкой
    /// (их и не проверяем — в 1С есть конструкторы-«списки» вроде
    /// <c>Новый Массив(1, 2)</c>, которых в справке нет как отдельной подписи).
    /// </summary>
    private static PlatformConstructor BestConstructorCandidate(
        IReadOnlyList<PlatformConstructor> ctors, IReadOnlyList<Type?> argTypes)
    {
        var best = ctors[0];
        var bestScore = -1;
        foreach (var ctor in ctors)
        {
            var ft = ctor.Type;
            var score = 0;
            for (var i = 0; i < argTypes.Count && i < ft.Parameters.Count; i++)
            {
                var actual = argTypes[i];
                if (actual is not null && !TypeCompat.IsCompatible(ft.Parameters[i], actual))
                    break;
                score++;
            }
            if (score > bestScore) { best = ctor; bestScore = score; }
        }
        return best;
    }

    // ───────────── Lambda ─────────────

    private Type TypeOfLambda(LambdaExprAst lam, Scope scope, FunctionType? expected)
    {
        var paramTypes = new List<Type>();
        for (int i = 0; i < lam.Params.Count; i++)
        {
            var p = lam.Params[i];
            Type t;
            if (p.Type is not null)
            {
                t = TypeConversion.FromRef(p.Type);
                if (expected is not null && i < expected.Parameters.Count
                    && !IsCompatible(expected.Parameters[i], t))
                {
                    TypeErrorOrWarn(p.Span,
                        $"Параметр лямбды {i + 1} имеет тип '{t}', " +
                        $"но контекст ожидает '{expected.Parameters[i]}'", DiagnosticCodes.TypeMismatch);
                }
            }
            else if (expected is not null && i < expected.Parameters.Count)
                t = expected.Parameters[i];
            else
                t = Type.Unknown;
            paramTypes.Add(t);
            _typeTable[p.Span] = t;  // для hover на параметре
        }

        var lamScope = new Scope(scope);
        for (int i = 0; i < lam.Params.Count; i++)
            lamScope.TryDeclare(lam.Params[i].Name, paramTypes[i], SymbolKind.Parameter);

        // Block-bodied лямбда: обходим блок, чтобы поймать вложенные NewExprAst,
        // HoF-вызовы, и записать их для downstream-проходов (RecordResolvePass
        // и т.п.). Expression-body обходится через TypeOf(lam.Body) ниже.
        if (lam.BlockBody is not null)
        {
            // P4-24e: в лямбде `Возврат <значение>;` разрешён всегда (она
            // разворачивается в helper-функцию), даже если лямбда — внутри процедуры.
            var wasReturnValueAllowed = _returnValueAllowed;
            _returnValueAllowed = true;
            // B-2: «Процедура или Функция» — тот же признак, что и в
            // LambdaMaterializer (LambdaReturns): лямбда с `Возврат <значение>`
            // станет helper-функцией, поэтому голый `Возврат;` в ней — ошибка,
            // как в функции; void-лямбда (helper-процедура) его допускает.
            var wasFunctionBody = _isFunctionBody;
            _isFunctionBody = LambdaReturns.HasValueReturn(lam);
            CheckBlock(lam.BlockBody, lamScope, expected?.Return ?? Type.Undefined);
            _returnValueAllowed = wasReturnValueAllowed;
            _isFunctionBody = wasFunctionBody;
        }

        var returnExpected = expected?.Return;
        var bodyType = TypeOf(lam.Body, lamScope, returnExpected);

        // Если returnExpected содержит TypeVar — здесь не проверяем,
        // снаружи CheckFunctionCallArgs сделает Unify (см. вызов выше).
        if (returnExpected is not null
            && !TypeUnifier.HasTypeVars(returnExpected)
            && !TypeCompat.IsCompatible(returnExpected, bodyType))
        {
            TypeErrorOrWarn(lam.Body.Span,
                $"Тело лямбды возвращает '{bodyType}', а ожидается '{returnExpected}'.", DiagnosticCodes.TypeMismatch);
        }

        return new FunctionType(paramTypes, LiteralType.Widen(bodyType));
    }

    // ───────────── Array literal ─────────────

    private Type TypeOfArrayLiteral(ArrayLiteralExprAst arr, Scope scope, Type? expected = null)
    {
        // R3: литерал в позиции кортежа — проверяем длину и типы поэлементно.
        // Значение в рантайме — обычный Массив (литерал → __typedbsl_array_N).
        if (expected is TupleType tuple)
        {
            if (arr.Elements.Any(e => e.IsSpread))
            {
                TypeErrorOrWarn(arr.Span,
                    "Многоточие '...' в литерале кортежа не поддерживается.", DiagnosticCodes.UnsupportedFeature);
                foreach (var el in arr.Elements) TypeOf(el.Value, scope);
                return tuple;
            }

            if (arr.Elements.Count != tuple.Arity)
            {
                TypeErrorOrWarn(arr.Span,
                    $"Кортеж '{tuple}' ожидает {tuple.Arity} элементов, " +
                    $"передано {arr.Elements.Count}.", DiagnosticCodes.WrongArgCount);
                foreach (var el in arr.Elements) TypeOf(el.Value, scope);
                return tuple;
            }

            for (int i = 0; i < tuple.Arity; i++)
            {
                var el = arr.Elements[i];
                var actual = TypeOf(el.Value, scope, tuple.Elements[i]);
                if (!IsCompatible(tuple.Elements[i], actual))
                    TypeErrorOrWarn(el.Span,
                        $"Элемент кортежа {i + 1}: ожидается '{tuple.Elements[i]}', " +
                        $"получено '{actual}'.", DiagnosticCodes.WrongArgCount);
            }
            return tuple;
        }

        if (arr.Elements.Count == 0)
            return Type.Array(Type.Unknown);

        if (arr.Elements.Any(e => e.IsSpread))
        {
            foreach (var el in arr.Elements) TypeOf(el.Value, scope);
            return Type.Array(Type.Unknown);
        }

        // R7: контекст `Массив<"a" | "b">` — литералы элементов не расширяем,
        // иначе `["a", "b"]` дал бы Массив<Строка> и не подошёл бы ожиданию.
        if (expected is ArrayType literalArray && LiteralType.IsLiteralish(literalArray.Element))
        {
            for (var i = 0; i < arr.Elements.Count; i++)
            {
                var el = arr.Elements[i];
                var actual = TypeOf(el.Value, scope, literalArray.Element);
                if (!IsCompatible(literalArray.Element, actual))
                    TypeErrorOrWarn(el.Span,
                        $"Элемент массива {i + 1}: ожидается '{literalArray.Element}', " +
                        $"получено '{actual}'.", DiagnosticCodes.TypeMismatch);
            }
            return literalArray;
        }

        var elementTypes = new List<Type>(arr.Elements.Count);
        foreach (var el in arr.Elements)
            elementTypes.Add(TypeOf(el.Value, scope, expected is ArrayType ea ? ea.Element : null));

        var elementType = UnifyArrayElements(elementTypes, arr.Span);
        return Type.Array(elementType);
    }

    private Type UnifyArrayElements(IReadOnlyList<Type> types, SourceSpan span)
    {
        // R7: элементы-литералы расширяются до базы: `["a", "b"]` → Массив<Строка>
        // (как в TS: `let a = ["a", "b"]` → string[]).
        types = types.Select(LiteralType.Widen).ToList();
        var known = types.Where(t => t is not UnknownType).ToList();
        if (known.Count == 0) return Type.Unknown;

        var elementType = known[0];
        for (int i = 1; i < known.Count; i++)
        {
            var t = known[i];
            if (IsCompatible(elementType, t) && IsCompatible(t, elementType))
                continue;
            if (IsCompatible(elementType, t)) { elementType = t; continue; }
            if (IsCompatible(t, elementType)) continue;

            // Все элементы — структуры разных форм → fallback на NamedType("Структура")
            if (AllStructLike(known))
                return new NamedType("Структура");

            var message = "Массив содержит элементы несовместимых типов: " +
                          string.Join(", ", types.Select(x => $"'{x}'"));
            if (_strict) Error(span, message, DiagnosticCodes.TypeMismatch);
            else Warn(span, message + NonStrictSuffix, DiagnosticCodes.TypeMismatch);
            return Type.Unknown;
        }
        return elementType;
    }

    private static bool AllStructLike(IReadOnlyList<Type> types)
        => types.All(t => t is StructType
            || (t is NamedType nt && nt.QualifiedName == "Структура"));

    // ───────────── Struct literal ─────────────

    private Type TypeOfStructLiteral(StructLiteralExprAst s, Scope scope, Type? expected = null)
    {
        var fields = new Dictionary<string, Type>(StringComparer.Ordinal);
        var named = new List<(NamedStructFieldAst Node, string Key, Type Value)>();
        bool hasUnknown = false;
        RecordType? spreadRecord = null;
        var spreadRecordCount = 0;

        foreach (var f in s.Fields)
        {
            switch (f)
            {
                case NamedStructFieldAst nf:
                    var key = nf.Key.Trim('"');
                    // R7: поле-литерал расширяется до базы ({Вид: "pickup"} →
                    // {Вид: Строка}) — структура не фиксирует значение, как и в TS.
                    // Но если контекст ждёт литеральный тип поля
                    // ({Вид: "pickup" | "delivery"}), литерал сверяется с ним и
                    // поле получает тип контекста — как у массива.
                    var expectedField = expected is StructType es
                        && es.Fields.TryGetValue(key, out var et)
                        && LiteralType.IsLiteralish(et) ? et : null;
                    var rawField = TypeOf(nf.Value, scope, expectedField);
                    var value = expectedField is not null
                        ? (IsCompatible(expectedField, rawField) ? expectedField : rawField)
                        : LiteralType.Widen(rawField);
                    fields[key] = value;
                    named.Add((nf, key, value));
                    break;
                case SpreadStructFieldAst sf:
                    var spread = TypeOf(sf.Value, scope);
                    switch (spread)
                    {
                        case StructType st:
                            foreach (var (k, v) in st.Fields) fields[k] = v;
                            if (st.HasUnknownFields) hasUnknown = true;
                            break;

                        case RecordType rt:
                            // Record — структура с маркером __typedbsl_type; поля закрыты
                            // (как и сам Record), поэтому hasUnknown не поднимаем.
                            spreadRecord = rt;
                            spreadRecordCount++;
                            foreach (var fld in rt.Fields)
                                fields[fld.Name] = fld.Type;
                            break;

                        case NamedType nt when nt.QualifiedName == "Структура":
                            hasUnknown = true;
                            break;

                        case UnknownType:
                            hasUnknown = true;
                            break;

                        default:
                            Error(sf.Span,
                                $"Spread-оператор ожидает Структуру, получено '{spread}'", DiagnosticCodes.InvalidOperands);
                            hasUnknown = true;
                            break;
                    }
                    break;
            }
        }

        // P2-6: spread Record'а сохраняет номинальную идентичность (аналог
        // with-выражения в C#): {...P, Y: 5}, где P: Point, и все именованные
        // ключи — поля Point с совместимыми типами → результат того же Record'а.
        // Маркер __typedbsl_type при этом копируется в runtime сам (spread
        // копирует все ключи структуры), так что ЭтоТипЗнч и методы работают.
        // Новый ключ (не поле Record'а), второй spread или неизвестные поля
        // источника → обычная Структура: номинал теряется.
        if (spreadRecord is not null && spreadRecordCount == 1 && !hasUnknown)
        {
            var known = true;
            foreach (var n in named)
            {
                var rf = spreadRecord.GetField(n.Key);
                if (rf is null) { known = false; break; }
                if (!IsCompatible(rf.Type, n.Value))
                    TypeErrorOrWarn(n.Node.Value.Span,
                        $"Нельзя присвоить '{n.Value}' в поле '{n.Key}' типа '{rf.Type}'", DiagnosticCodes.TypeMismatch);
            }
            if (known) return spreadRecord;
        }

        return new StructType(fields, hasUnknown);
    }

    private static bool HasLambdaArg(CallExprAst c)
    => c.Arguments.Any(a => a is LambdaExprAst);

    /// <summary>
    /// Имя — модуль проекта из манифеста (<c>typedbsl.json</c>): обычный модуль
    /// или external-декларация (E1/E2). Импортов в языке нет: все модули
    /// манифеста видны друг другу, вызов <c>Модуль.Член(...)</c> резолвится по
    /// манифесту. Локальная переменная/параметр с тем же именем выигрывает у
    /// модуля — обращение идёт по типу переменной. Учитываются и модули,
    /// которые не загрузились (ошибка разбора): их имя всё равно не переменная
    /// (P2-13), иначе потребитель получает ложное «Переменная не определена».
    /// </summary>
    private bool IsProjectModuleName(string name, Scope scope)
    {
        if (scope.Lookup(name) is not null) return false;
        return _projectContext?.IsKnownModuleName(name) == true;
    }

    private static string? ExtractModulePart(string qualifiedName)
    {
        var dot = qualifiedName.LastIndexOf('.');
        return dot > 0 ? qualifiedName[..dot] : null;
    }

    /// <summary>
    /// Cross-module Record в <c>ЭтоТипЗнч(Obj, Point)</c> / <c>ЭтоТипЗнч(Obj, A.Point)</c>:
    /// запоминает span аргумента, чтобы RecordResolvePass переписал его в
    /// литерал "A.Point". Локальный Record не трогаем — codegen разворачивает
    /// имя сам (через <c>_recordNames</c>).
    /// </summary>
    private void RecordCrossModuleEtoTipZnch(SourceSpan argSpan, RecordType rt)
    {
        var recordModule = ExtractModulePart(rt.Name);
        if (recordModule is not null
            && !recordModule.Equals(_currentModuleName, StringComparison.OrdinalIgnoreCase))
        {
            _crossModuleRecords.EtoTipZnchIdentifiers[argSpan] = rt.Name;
        }
    }

    /// <summary>
    /// Резолвинг имени в RecordType: локальный Record (type-namespace, P1-6)
    /// либо квалифицированный cross-module <c>A.Point</c> (модуль — из
    /// манифеста, импортов нет). Возвращает <c>null</c>, если имя не Record
    /// (или не найдено).
    /// </summary>
    private RecordType? ResolveRecordType(string name, Scope scope)
    {
        // P-2 / P3-12: алиас — прозрачное имя типа, а не Record, даже когда его
        // тело — Record (в type-namespace тело алиаса лежит под именем самого
        // алиаса, см. `TryDeclareType(a.Name, Body)` в `AnalyzeModule`). Без этой
        // проверки `Новый Алиас(...)`, `ЭтоТипЗнч(X, Алиас)` и `Когда Алиас =>`
        // приняли бы алиас за Record и сгенерировали BSL с несуществующим
        // конструктором/маркером `__typedbsl_record_<Алиас>`.
        if (IsAliasTypeName(name))
            return null;

        // P1-6: Records — в type-namespace, поэтому одноимённая переменная/
        // параметр/функция Record в позиции типа больше не затеняет.
        if (scope.LookupType(name)?.Type is RecordType local)
            return local;

        if (_projectContext?.Symbols is null)
            return null;

        // Cross-module: `A.Point` → RecordType(A.Point) (P1-5).
        var dot = name.LastIndexOf('.');
        if (dot > 0)
        {
            var moduleName = name[..dot];
            var recordName = name[(dot + 1)..];
            if (_projectContext.Symbols.ResolveRecord(moduleName, recordName) is { } qualified)
                return qualified;
        }

        return null;
    }

    /// <summary>
    /// P-2: <paramref name="name"/> — имя алиаса типа (union-алиаса или алиаса на
    /// Record). Нужно для явных диагностик: <c>Новый Схема(...)</c> и
    /// <c>ЭтоТипЗнч(X, Схема)</c> по алиасу невозможны — в рантайме у альтернатив
    /// разные конструкторы и разные маркеры типа, а кодогенератор разворачивает
    /// имена Record'ов по их собственным именам.
    /// </summary>
    private bool IsAliasTypeName(string name) => FindAlias(name) is not null;

    /// <summary>
    /// P-2 / P3-12: алиас типа по имени из исходника — локальный
    /// (<c>Схема</c>) или квалифицированный (<c>Модуль.Схема</c>).
    /// <c>null</c>, если имя — не алиас.
    /// </summary>
    private TypeAlias? FindAlias(string name)
    {
        if (_moduleAliases.TryGetValue(name, out var local)) return local;

        var dot = name.LastIndexOf('.');
        return dot > 0
            ? _projectContext?.Symbols?.ResolveAlias(name[..dot], name[(dot + 1)..])
            : null;
    }

    /// <summary>
    /// P5-40: вызов экспортного метода клиентского общего модуля из серверного
    /// кода. В 1С у клиентского общего модуля (вид <c>client-common</c>) нет
    /// серверных методов — платформа такой вызов не выполнит («Общий модуль …
    /// не может быть использован на сервере»). Проверка идёт по виду модуля из
    /// манифеста и контексту вызывающего кода (директива метода либо контекст
    /// модуля по умолчанию).
    ///
    /// Обратное направление (серверный общий модуль из <c>&amp;НаКлиенте</c>)
    /// сознательно не ловим: в 1С это зависит от флага «Вызов сервера» у
    /// модуля, которого в манифесте нет, — предупреждение было бы ложным.
    ///
    /// Диагностика с кодом <see cref="LintRuleCodes.ClientCommonFromServer"/>:
    /// её можно подавить управляющим комментарием там, где код исполняет не 1С,
    /// а OneScript (фикстуры прогона — см. <c>examples/tests</c>).
    /// </summary>
    private void CheckClientCommonCall(string moduleName, string funcName, CallExprAst c)
    {
        if (_currentMethodContext == MethodContext.Client) return;
        if (_projectContext is null) return;
        if (!_projectContext.ByName.TryGetValue(moduleName, out var module)) return;
        if (module.Kind != ModuleKind.ClientCommon) return;

        Error(c.Span,
            $"Клиентский общий модуль '{moduleName}' недоступен с сервера: " +
            $"в 1С у клиентского общего модуля нет серверных методов " +
            $"('{funcName}' вызывается из серверного кода). Перенесите метод в " +
            "серверный общий модуль или вызывайте его из клиентского кода.",
            LintRuleCodes.ClientCommonFromServer);
    }

    private Type HandleCrossModuleCall(
        string moduleName, string funcName, CallExprAst c, Scope scope)
    {
        // P5-40: клиентский общий модуль с сервера не вызвать — проверяем до
        // всего остального, чтобы ошибка была и тогда, когда символы проекта
        // ещё не собраны.
        CheckClientCommonCall(moduleName, funcName, c);

        if (_projectContext?.Symbols is null)
        {
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        if (!_projectContext.Symbols.IsExported(moduleName, funcName))
        {
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            // Модуль известен из манифеста, но не загрузился (ошибка разбора):
            // в symbol table его нет вовсе. «Не экспортная» тут неуместна —
            // ошибка принадлежит самому модулю, в потребителе молчим (P2-13).
            if (!_projectContext.ByName.ContainsKey(moduleName))
                return Type.Unknown;
            Error(c.Span,
                $"Функция '{funcName}' в модуле '{moduleName}' не экспортная.", DiagnosticCodes.NotExported);
            return Type.Unknown;
        }

        var type = _projectContext.Symbols.ResolveFunction(moduleName, funcName);
        if (type is not FunctionType ft)
        {
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        // Cross-module HoF с лямбдой: разрешено только в runtime-режиме
        // (dispatcherModuleName != null). В single-file / форме — ошибка:
        // лямбда материализуется локально, runtime-диспетчер её не знает.
        if (HasLambdaArg(c) && _currentDispatcherModuleName is null)
        {
            Error(c.Span,
                "Межмодульная функция высшего порядка с лямбдой пока не поддерживается. " +
                $"Модуль '{moduleName}' не может вызвать лямбду, определённую в текущем модуле.", DiagnosticCodes.UnsupportedFeature);
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        return CheckFunctionCallArgs(ft, c.Arguments, scope, c.Span);
    }

    /// <summary>
    /// Экспортированные члены модуля проекта (имя → тип: функции и Records) —
    /// для LSP completion после <c>Модуль.</c>. Модуль известен из манифеста
    /// (E1/E2), в т.ч. external-декларации; импортов в языке нет — имена
    /// видны всегда. <c>null</c> — модуля нет в проекте.
    /// </summary>
    public IReadOnlyDictionary<string, Type>? ResolveModuleMembers(string moduleName)
    {
        if (_projectContext?.ByName.ContainsKey(moduleName) != true) return null;
        return _projectContext.Symbols?.ExportedSymbols(moduleName);
    }

    /// <summary>
    /// Сигнатура cross-module функции: тип + имена параметров (из объявления).
    /// <c>null</c> — не экспортирована/не найдена. Используется LSP для
    /// signature help (<c>Модуль.Функция(...)</c>).
    /// </summary>
    public (FunctionType Type, IReadOnlyList<string>? ParamNames)? ResolveCrossModuleSignature(
        string moduleName, string funcName)
    {
        if (_projectContext?.Symbols is null) return null;
        if (!_projectContext.Symbols.IsExported(moduleName, funcName)) return null;
        if (_projectContext.Symbols.ResolveFunction(moduleName, funcName) is not { } ft)
            return null;

        IReadOnlyList<string>? names = null;
        if (_projectContext.ByName.TryGetValue(moduleName, out var m))
        {
            var decl = m.Ast.Declarations.FirstOrDefault(
                f => f.Name.Equals(funcName, StringComparison.OrdinalIgnoreCase));
            names = decl?.Params.Select(p => p.Name).ToList();
        }
        return (ft, names);
    }

    /// <summary>
    /// Объявление cross-module функции по имени: арность, признак
    /// «функция/процедура» и контекст директивы. Нужно lowering'у: ссылка на
    /// функцию чужого модуля в позиции значения (<c>Применить(А.Удвоить, 5)</c>,
    /// <c>Ф = А.Удвоить</c>) превращается в лямбду-делегат
    /// (<see cref="Lowering.FunctionReferencePass"/>). <c>null</c> — не
    /// экспортирована, не найдена или модуль не загружен.
    /// </summary>
    public FuncDeclAst? ResolveCrossModuleFunction(string moduleName, string funcName)
    {
        if (_projectContext?.Symbols is null) return null;
        if (!_projectContext.Symbols.IsExported(moduleName, funcName)) return null;
        if (!_projectContext.ByName.TryGetValue(moduleName, out var m)) return null;
        return m.Ast.Declarations.FirstOrDefault(
            f => f.Name.Equals(funcName, StringComparison.OrdinalIgnoreCase));
    }

    /// <param name="code">Код диагностики (<see cref="DiagnosticCodes"/> для
    /// семантики, <see cref="LintRuleCodes"/> для правил линтера) — P4-30: код
    /// обязателен, это публичный контракт (LSP <c>code</c>, CLI, CI).</param>
    private void Error(SourceSpan span, string message, string code, DiagnosticFix? fix = null)
        => _diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Error, code) { Fix = fix });

    /// <param name="code">См. <see cref="Error"/>.</param>
    private void Warn(SourceSpan span, string message, string code, DiagnosticFix? fix = null)
        => _diagnostics.Add(new Diagnostic(span, message, DiagnosticSeverity.Warning, code) { Fix = fix });

    private const string NonStrictSuffix = " (нестрогий режим: --strict сделает это ошибкой)";

    private void TypeErrorOrWarn(SourceSpan span, string message, string code, DiagnosticFix? fix = null)
    {
        if (_strict) Error(span, message, code, fix);
        else Warn(span, message + NonStrictSuffix, code, fix);
    }

    /// <summary>
    /// <see cref="TypeErrorOrWarn"/> с дедупликацией по (span, итоговый текст):
    /// аннотации параметров резолвятся дважды (CollectModuleDeclarations +
    /// CheckFunction), без дедупа одна ошибка в аннотации давала бы две
    /// диагностики.
    /// </summary>
    private void TypeErrorOrWarnOnce(SourceSpan span, string message, string code)
    {
        var effective = _strict ? message : message + NonStrictSuffix;
        if (!_diagnostics.Any(d => d.Span == span && d.Message == effective))
            TypeErrorOrWarn(span, message, code);
    }
}
