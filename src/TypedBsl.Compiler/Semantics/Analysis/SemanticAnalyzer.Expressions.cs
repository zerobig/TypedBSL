using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Platform;
using TypedBsl.Compiler.Semantics.Query;
using static TypedBsl.Compiler.Semantics.Types.TypeCompat;

namespace TypedBsl.Compiler.Semantics.Analysis;

public sealed partial class SemanticAnalyzer
{

    // ───────────── Type inference ─────────────

    public Type TypeOf(ExprAst expr, Scope scope, Type? expected = null)
    {
        var result = TypeOfCore(expr, scope, expected);
        _typeTable[expr.Span] = result;
        return result;
    }

    /// <summary>
    /// Тип по Span из таблицы, заполненной во время <see cref="Analyze"/>.
    /// <c>null</c> — Span не из AST или позиция не в expression.
    /// </summary>
    public Type? TryGetType(SourceSpan span)
        => _typeTable.TryGetValue(span, out var t) ? t : null;

    private Type TypeOfCore(ExprAst expr, Scope scope, Type? expected = null)
        => expr switch
        {
            LiteralExprAst lit => LiteralType(lit),
            IdentifierExprAst id => ResolveIdentifierType(id, scope),
            MemberAccessExprAst m => TypeOfMemberAccess(m, scope),
            IndexAccessExprAst ix => TypeOfIndex(ix, scope),
            CallExprAst c => TypeOfCall(c, scope),
            BinaryExprAst b => TypeOfBinary(b, scope),
            UnaryExprAst u => TypeOfUnary(u, scope),
            TernaryExprAst t => TypeOfTernary(t, scope, expected),
            CaseExprAst c => TypeOfCase(c, scope, expected),
            NewExprAst n => TypeOfNew(n, scope),
            LambdaExprAst lam => TypeOfLambda(lam, scope, expected as FunctionType),
            WaitExprAst w => TypeOf(w.Operand, scope),
            ArrayLiteralExprAst arr => TypeOfArrayLiteral(arr, scope),
            StructLiteralExprAst s => TypeOfStructLiteral(s, scope),
            _ => Type.Unknown,
        };

    private static Type LiteralType(LiteralExprAst lit)
        => lit.Kind switch
        {
            LiteralKind.Number => Type.Number,
            LiteralKind.String => Type.String,
            LiteralKind.Boolean => Type.Boolean,
            LiteralKind.Date => Type.Date,
            LiteralKind.Undefined => Type.Undefined,
            LiteralKind.Null => Type.Null,
            _ => Type.Unknown,
        };

    /// <summary>
    /// Тип переменной; для нетипизированного массива — выведенный тип элемента
    /// из <see cref="_arrayElementHints"/> (P4-9: <c>Arr = Новый Массив; Arr.Добавить(X)</c>
    /// → <c>Arr: Массив&lt;T&gt;</c>).
    /// </summary>
    private Type ResolveIdentifierType(IdentifierExprAst id, Scope scope)
    {
        var t = scope.Lookup(id.Name)?.Type ?? Type.Unknown;
        if (t is NamedType { QualifiedName: "Массив" })
        {
            RecordArrayVariableSpan(id.Name, id.Span);
            if (_arrayElementHints.TryGetValue(id.Name, out var elem) && elem is not UnknownType)
                return Type.Array(elem);
        }
        return t;
    }

    /// <summary>P4-9: запоминает span вхождения нетипизированного массива
    /// для пост-обработки (см. <see cref="FinalizeArrayElementHints"/>).</summary>
    private void RecordArrayVariableSpan(string name, SourceSpan span)
    {
        if (_arrayVariableSpans.TryGetValue(name, out var list))
            list.Add(span);
        else
            _arrayVariableSpans[name] = new List<SourceSpan> { span };
    }

    /// <summary>
    /// P4-9: после анализа тела функции пропатчивает <c>_typeTable</c> для всех
    /// вхождений нетипизированного массива финальным типом <c>Массив&lt;T&gt;</c>.
    /// Без этого hover показывал бы промежуточный тип (зависящий от того, сколько
    /// <c>Добавить</c> уже обработано), а не единый финальный union.
    /// </summary>
    private void FinalizeArrayElementHints()
    {
        foreach (var (name, spans) in _arrayVariableSpans)
        {
            if (!_arrayElementHints.TryGetValue(name, out var elem) || elem is UnknownType)
                continue;
            var finalType = Type.Array(elem);
            foreach (var span in spans)
                _typeTable[span] = finalType;
        }
    }

    /// <summary>P4-9: является ли метод мутатором массива (меняет состав элементов).</summary>
    private static bool IsArrayMutator(string member)
        => member is "Добавить" or "Вставить" or "Установить";

    /// <summary>
    /// P4-9: регистрирует тип элемента для нетипизированного массива по вызову
    /// мутатора <c>X.Добавить(v)</c> / <c>X.Вставить(i, v)</c> / <c>X.Установить(i, v)</c>,
    /// где <c>X: NamedType("Массив")</c>. Тип элемента — union по всем вызовам
    /// (sound over-approximation, не зависит от control flow).
    /// </summary>
    private void RecordArrayElementHint(CallExprAst c, Scope scope)
    {
        if (c.Target is not MemberAccessExprAst m) return;
        if (m.Target is not IdentifierExprAst id) return;

        var varType = scope.Lookup(id.Name)?.Type;
        if (varType is not NamedType { QualifiedName: "Массив" }) return;

        var elementArg = m.Member switch
        {
            "Добавить" => c.Arguments.Count > 0 ? c.Arguments[0] : null,
            "Вставить" or "Установить" => c.Arguments.Count > 1 ? c.Arguments[1] : null,
            _ => null,
        };
        if (elementArg is null) return;

        var elementType = TypeOf(elementArg, scope);
        if (elementType is UnknownType) return;

        _arrayElementHints[id.Name] = _arrayElementHints.TryGetValue(id.Name, out var existing)
            ? UnionType.Normalize(new[] { existing, elementType })
            : elementType;
    }

    // ───────────── Member access ─────────────

    private Type TypeOfMemberAccess(MemberAccessExprAst m, Scope scope)
    {
        // P2-11: Справочники.X / Документы.X / Перечисления.X.
        // Справочники — не переменная в scope, это platform-root; без этого
        // TypeOf(Справочники) вернул бы Unknown и member access провалился.
        if (m.Target is IdentifierExprAst { Name: var rootName }
            && scope.Lookup(rootName) is null
            && PlatformTypeFactory.IsManagerRoot(rootName))
        {
            var manager = PlatformTypeFactory.ResolveManager(rootName, m.Member);
            if (manager is not null) return manager;
        }

        var target = TypeOf(m.Target, scope);

        // P2-11: NamedType("СправочникСсылка.X") — self-ref из кэша
        // (внутри BuildXxx) или поле `Ссылка` manager'а. Разворачиваем
        // в RecordType для member lookup.
        if (target is NamedType pnt && PlatformTypeFactory.IsPlatformRefType(pnt.QualifiedName))
        {
            if (PlatformTypeFactory.ResolvePlatformType(pnt.QualifiedName) is { } resolved)
                target = resolved;
        }

        target = EnrichWithMetadata(target);

        if (target is TypeVarType tv)
        {
            if (tv.Bound is null)
            {
                TypeErrorOrWarn(MemberSpan(m),
                    $"Доступ к члену '{m.Member}' на обобщённом параметре без bound. " +
                    $"Добавьте bound (например, '<{tv.Name}: RecordName>').");
                return Type.Unknown;
            }
            target = tv.Bound;
        }

        if (target is UnionType)
        {
            TypeErrorOrWarn(MemberSpan(m),
                $"Доступ к члену '{m.Member}' на union-типе '{target}'. " +
                "Сначала сузьте тип (narrowing через 'ЭтоТипЗнч' " +
                "либо объявите конкретный тип).");
            return Type.Unknown;
        }

        // P2-12b: табличная часть. Методы как FunctionType (для `f = TS.Добавить`,
        // редко); колонки — только на строках (TS.Цена — невалидно, ts[0].Цена — валидно).
        if (target is TableType tt)
        {
            if (tt.Methods.TryGetValue(m.Member, out var tsMethod))
                return tsMethod;

            if (tt.Columns.Any(col =>
                col.Name.Equals(m.Member, StringComparison.OrdinalIgnoreCase)))
            {
                TypeErrorOrWarn(MemberSpan(m),
                    $"Колонка '{m.Member}' табличной части '{tt.Name}' доступна " +
                    $"только через строку. Используйте '{tt.Name}[0].{m.Member}' " +
                    $"или 'Для Каждого ... '.");
                return Type.Unknown;
            }

            TypeErrorOrWarn(MemberSpan(m),
                $"Табличная часть '{tt.Name}' не имеет поля или метода '{m.Member}'.");
            return Type.Unknown;
        }

        if (target is RecordType rt)
        {
            var field = rt.GetField(m.Member);
            if (field is not null) return ApplyFieldNarrowing(field.Type, m, scope);

            var msg = $"Record '{rt.Name}' has no field '{m.Member}'.";
            if (_strict) Error(MemberSpan(m), msg);
            else Warn(MemberSpan(m), msg + " (non-strict: use --strict to fail on this)");
            return Type.Unknown;
        }

        // PlatformType: стандартные поля + пользовательские реквизиты.
        // HasUnknownFields — реквизит, известный только из metadata (P2-12):
        // Unknown без диагностики.
        if (target is PlatformType pt)
        {
            var field = pt.GetField(m.Member);
            if (field is not null) return ApplyFieldNarrowing(field.Type, m, scope);

            if (pt.HasUnknownFields) return Type.Unknown;

            var msg = $"Платформенный тип '{pt.Name}' не имеет поля '{m.Member}'.";
            if (_strict) Error(MemberSpan(m), msg);
            else Warn(MemberSpan(m), msg + " (non-strict: use --strict to fail on this)");
            return Type.Unknown;
        }

        // Платформенные типы без параметров (Запрос, ТаблицаЗначений, Массив, Структура,
        // КоллекцияКолонокТаблицыЗначений, ...) в системе типов — NamedType/контейнер, а не
        // PlatformType. Их свойства берём из реестра (platform-types.json → `properties`),
        // как это уже сделано для методов в TypeOfCall. Без этого `ТЗ.Колонки` давало
        // Unknown → пустой completion после `ТЗ.Колонки.` и псевдо-unknown в strict-проверках.
        var platformName = NormalizeForPlatformLookup(target);
        if (platformName is not null
            && PlatformTypeRegistry.TryGet(platformName, out var ptInfo)
            && ptInfo.Properties.TryGetValue(m.Member, out var propertyTypeName))
        {
            return TypeConversion.FromName(propertyTypeName);
        }

        if (target is KeyAndValueType kv)
        {
            if (m.Member.Equals("Ключ", StringComparison.OrdinalIgnoreCase)) return kv.Key;
            if (m.Member.Equals("Значение", StringComparison.OrdinalIgnoreCase)) return kv.Value;
            var msg = $"Тип 'КлючИЗначение' не имеет поля '{m.Member}'.";
            if (_strict) Error(MemberSpan(m), msg);
            else Warn(MemberSpan(m), msg + " (non-strict: use --strict to fail on this)");
            return Type.Unknown;
        }

        if (target is not StructType st)
            return Type.Unknown;

        if (st.Fields.TryGetValue(m.Member, out var ft))
            return ft;

        if (st.HasUnknownFields)
            return Type.Unknown;

        var msg2 = $"Структура не имеет поля '{m.Member}'. " +
                   "Объявите переменную как 'Перем X: Структура' для динамического доступа.";
        if (_strict) Error(MemberSpan(m), msg2);
        else Warn(MemberSpan(m), msg2 + " (non-strict: use --strict to fail on this)");
        return Type.Unknown;
    }

    /// <summary>
    /// Span только члена MemberAccessExprAst (без Target). Покрывает
    /// последние m.Member.Length символов до конца выражения.
    ///
    /// Для <c>U.Email</c> со span 1:4..1:11 и Member = "Email" (5 символов)
    /// возвращает 1:6..1:11 — подсвечивается только "Email".
    /// </summary>
    private static SourceSpan MemberSpan(MemberAccessExprAst m)
    {
        var start = m.Span.EndColumn - m.Member.Length;
        return new SourceSpan(m.Span.EndLine, start, m.Span.EndLine, m.Span.EndColumn);
    }

    /// <summary>
    /// Narrowing поля: если scope содержит сужение пути <c>X.Поле</c> (после
    /// <c>X.Поле &lt;&gt; Неопределено</c>), возвращает суженный тип вместо исходного.
    /// </summary>
    private static Type ApplyFieldNarrowing(Type fieldType, MemberAccessExprAst m, Scope scope)
    {
        if (m.Target is IdentifierExprAst id)
        {
            var narrowed = scope.Lookup($"{id.Name}.{m.Member}")?.Type;
            if (narrowed is not null) return narrowed;
        }
        return fieldType;
    }

    // ───────────── Index access ─────────────

    private Type TypeOfIndex(IndexAccessExprAst ix, Scope scope)
    {
        var target = TypeOf(ix.Target, scope);
        if (target is ArrayType at) return at.Element;
        // P2-12b: TS[i] → тип строки.
        if (target is TableType tt) return tt.RowType;
        if (target is UnionType)
        {
            TypeErrorOrWarn(ix.Span,
                $"Индексация union-типа '{target}'. " +
                "Сначала сузьте тип (narrowing через 'ЭтоТипЗнч' " +
                "либо объявите конкретный тип).");
        }
        return Type.Unknown;
    }

    // ───────────── Calls ─────────────

    private Type TypeOfCall(CallExprAst c, Scope scope)
    {
        // Record нельзя вызывать как функцию — только через `Новый`.
        if (c.Target is IdentifierExprAst recId
            && ResolveRecordType(recId.Name, scope) is not null)
        {
            Error(c.Span,
                $"Record '{recId.Name}' must be created via 'Новый {recId.Name}(...)', " +
                "not called as a function.");
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        // 1. Интринсики
        if (c.Target is IdentifierExprAst intrId
            && IntrinsicRegistry.TryGet(intrId.Name, out var kind))
            return TypeOfIntrinsicCall(kind, c, scope);

        // 2. Cross-module: Модуль.Функция(args) — только если Модуль в usings
        //    и не затенён локальной переменной.
        if (c.Target is MemberAccessExprAst crossModule
            && crossModule.Target is IdentifierExprAst moduleId
            && IsImportedModuleName(moduleId.Name, scope))
            return HandleCrossModuleCall(moduleId.Name, crossModule.Member, c, scope);

        // 3. Cross-module unqualified: Функция(args) где локально не объявлена
        if (c.Target is IdentifierExprAst unqId
            && scope.Lookup(unqId.Name) is null
            && _projectContext?.Symbols is not null
            && _currentModuleName is not null)
        {
            var resolution = _projectContext.Symbols.ResolveUnqualified(
                _currentModuleName, GetCurrentUsings(), unqId.Name);

            if (resolution is NameResolution.Resolved resolved
                && resolved.Type is FunctionType rft)
            {
                if (HasLambdaArg(c) && _currentDispatcherModuleName is null)
                {
                    Error(c.Span,
                        $"Cross-module HoF with lambda is not supported yet. " +
                        $"Function '{unqId.Name}' is imported from '{resolved.Module}'.");
                    foreach (var a in c.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return Type.Unknown;
                }
                return CheckFunctionCallArgs(rft, c.Arguments, scope, c.Span);
            }
            if (resolution is NameResolution.Ambiguous ambiguous)
            {
                Error(c.Span,
                    $"Ambiguous reference to '{unqId.Name}': " +
                    $"found in modules {string.Join(", ", ambiguous.Modules)}.");
                return Type.Unknown;
            }
            // NotFound — падаем в общий путь ниже (Unknown, без ошибки)
        }

        // 3.5. Платформенные функции 1С (СтрДлина, СтрШаблон, Год, ...)
        // Локальные функции и cross-module импорты выигрывают (проверены выше).
        if (c.Target is IdentifierExprAst platId
            && scope.Lookup(platId.Name) is null
            && PlatformFunctionRegistry.TryGet(platId.Name, out var pf))
        {
            return CheckFunctionCallArgs(pf.Type, c.Arguments, scope, c.Span, variadic: pf.Variadic);
        }

        // 4. Метод на объекте: X.M(args)
        if (c.Target is MemberAccessExprAst m)
        {
            var objType = TypeOf(m.Target, scope);

            // P4-9: мутаторы массива (Добавить/Вставить/Установить) работают с
            // «открытым» типом — берём исходный NamedType("Массив"), а не выведенный
            // ArrayType. Иначе второй Добавить с другим типом элемента дал бы false
            // error: `Arr.Добавить(5); Arr.Добавить("s")` → union Массив<Число | Строка>.
            if (IsArrayMutator(m.Member)
                && objType is ArrayType
                && m.Target is IdentifierExprAst idTarget
                && scope.Lookup(idTarget.Name)?.Type is NamedType rawArray)
            {
                objType = rawArray;
            }

            // P2-11: NamedType("СправочникСсылка.X") → RecordType.
            if (objType is NamedType pnt && PlatformTypeFactory.IsPlatformRefType(pnt.QualifiedName))
            {
                if (PlatformTypeFactory.ResolvePlatformType(pnt.QualifiedName) is { } resolved)
                    objType = resolved;
            }

            objType = EnrichWithMetadata(objType);

            // TypeVar: раскрываем bound для вызова метода/поля-функции на T
            if (objType is TypeVarType tv)
            {
                if (tv.Bound is null)
                {
                    TypeErrorOrWarn(c.Span,
                        $"Вызов '{m.Member}' на обобщённом параметре без bound. " +
                        $"Добавьте bound (например, '<{tv.Name}: RecordName>').");
                    return Type.Unknown;
                }
                objType = tv.Bound;
            }

            if (objType is UnionType)
            {
                TypeErrorOrWarn(c.Span,
                    $"Вызов '{m.Member}' на union-типе '{objType}'. " +
                    "Сначала сузьте тип (narrowing через 'ЭтоТипЗнч' — P2-1.5, " +
                    "либо объявите конкретный тип).");
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            // P2-12b: табличная часть — методы (Добавить, Количество, ...).
            if (objType is TableType tt)
            {
                if (tt.Methods.TryGetValue(m.Member, out var tsMethod))
                    return CheckFunctionCallArgs(tsMethod, c.Arguments, scope, c.Span);

                // Колонки на самой TS недоступны (только на строках).
                if (tt.Columns.Any(col =>
                    col.Name.Equals(m.Member, StringComparison.OrdinalIgnoreCase)))
                {
                    TypeErrorOrWarn(c.Span,
                        $"Колонка '{m.Member}' табличной части '{tt.Name}' не является " +
                        $"функцией. Используйте строку: 'Товары.Добавить().{m.Member}' " +
                        $"или 'Товары[0].{m.Member}'.");
                    foreach (var a in c.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return Type.Unknown;
                }

                TypeErrorOrWarn(c.Span,
                    $"Табличная часть '{tt.Name}' не имеет метода '{m.Member}'.");
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            // Record: метод или поле
            if (objType is RecordType rt)
            {
                var methodType = rt.GetMethod(m.Member);
                if (methodType is not null)
                {
                    var result = CheckFunctionCallArgs(methodType, c.Arguments, scope, c.Span);
                    _recordMethodCalls.Add(new RecordMethodCallInfo(
                        c.Span, rt.Name, m.Member, IsFieldFunction: false));
                    return result;
                }

                var field = rt.GetField(m.Member);
                if (field is not null)
                {
                    if (field.Type is FunctionType fieldFn)
                    {
                        var result = CheckFunctionCallArgs(fieldFn, c.Arguments, scope, c.Span);
                        _recordMethodCalls.Add(new RecordMethodCallInfo(
                            c.Span, rt.Name, m.Member, IsFieldFunction: true));
                        return result;
                    }
                    // Trailing dot (recovery): `X.Поле.` парсится как вызов без
                    // аргументов. Это member access (completion), не вызов —
                    // вернуть тип поля, а не «Record field … is not a function».
                    if (c.Arguments.Count == 0)
                        return field.Type;
                    Error(c.Span, $"Record field '{m.Member}' is not a function.");
                    return Type.Unknown;
                }

                var msg = $"Record '{rt.Name}' has no member '{m.Member}'.";
                if (_strict) Error(c.Span, msg);
                else Warn(c.Span, msg + " (non-strict: use --strict to fail on this)");
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            // PlatformType: стандартный метод платформы (не Record-сахар).
            if (objType is PlatformType platform)
            {
                var methodType = platform.GetMethod(m.Member);
                if (methodType is not null)
                    return CheckFunctionCallArgs(methodType, c.Arguments, scope, c.Span);

                if (platform.GetField(m.Member) is not null)
                {
                    Error(c.Span, $"Поле '{m.Member}' не является функцией и не может быть вызвано.");
                    return Type.Unknown;
                }

                // HasUnknownFields — метод может быть пользовательским или из metadata.
                if (platform.HasUnknownFields)
                {
                    foreach (var a in c.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return Type.Unknown;
                }

                var msg = $"Платформенный тип '{platform.Name}' не имеет метода '{m.Member}'.";
                if (_strict) Error(c.Span, msg);
                else Warn(c.Span, msg + " (non-strict: use --strict to fail on this)");
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            // Платформенные типы (Запрос, Массив, Структура, ...) — после Record,
            // до StructType-логики. Приоритет: реестр → StructType-fallback.
            var platformName = NormalizeForPlatformLookup(objType);
            if (platformName is not null
                && PlatformTypeRegistry.TryGet(platformName, out var pt)
                && pt.Methods.TryGetValue(m.Member, out var platformMethod))
            {
                var fnType = platformMethod.Type;

                // P2-7: подставляем type-переменные контейнера в сигнатуру метода.
                // Массив<T>.Получить(i) → T, Соответствие<K,V>.Получить(k) → V.
                if (TypeUnifier.HasTypeVars(fnType))
                {
                    var subst = new Dictionary<string, Type>(StringComparer.Ordinal);
                    if (objType is ArrayType at) subst["$Element"] = at.Element;
                    else if (objType is MapType mt) { subst["$Key"] = mt.Key; subst["$Value"] = mt.Value; }
                    if (subst.Count > 0)
                        fnType = (FunctionType)TypeUnifier.Substitute(fnType, subst);
                }

                return CheckFunctionCallArgs(fnType, c.Arguments, scope, c.Span);
            }

            var hasLambdaArg = HasLambdaArg(c);

            if (objType is StructType st)
            {
                if (st.Fields.TryGetValue(m.Member, out var fieldType))
                {
                    if (fieldType is FunctionType ft)
                        return CheckFunctionCallArgs(ft, c.Arguments, scope, c.Span);
                    Error(c.Span,
                        $"Поле '{m.Member}' не является функцией и не может быть вызвано.");
                    return Type.Unknown;
                }

                if (StructPlatformMethods.Contains(m.Member))
                {
                    foreach (var a in c.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return Type.Unknown;
                }

                if (st.HasUnknownFields)
                {
                    foreach (var a in c.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return Type.Unknown;
                }

                if (hasLambdaArg)
                {
                    TypeErrorOrWarn(c.Span,
                        $"Лямбда передана в '{m.Member}' на объекте типа '{objType}'. " +
                        "Cross-module HoF не поддерживается в single-file компиляции. " +
                        "Если '{m.Member}' — интринсик или локальная HoF, используйте " +
                        "прямой вызов 'Метод(Объект, ...)'.");
                }
                else
                {
                    TypeErrorOrWarn(c.Span,
                        $"Структура не имеет метода '{m.Member}'. " +
                        "Объявите переменную как 'Перем X: Структура' для динамического доступа.");
                }
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            if (hasLambdaArg)
            {
                TypeErrorOrWarn(c.Span,
                    $"Лямбда передана в '{m.Member}' на объекте типа '{objType}'. " +
                    "Cross-module HoF не поддерживается в single-file компиляции. " +
                    "Если '{m.Member}' — интринсик или локальная HoF, используйте " +
                    "прямой вызов 'Метод(Объект, ...)'.");
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        // 5. Прочие targets (лямбда, и т.п.)
        var targetType = TypeOf(c.Target, scope);
        if (targetType is not FunctionType targetFn)
        {
            foreach (var arg in c.Arguments)
                if (arg is not null) TypeOf(arg, scope);
            return Type.Unknown;
        }
        return CheckFunctionCallArgs(targetFn, c.Arguments, scope, c.Span);
    }

    private Type CheckFunctionCallArgs(
        FunctionType ft,
        IReadOnlyList<ExprAst?> args,
        Scope scope,
        SourceSpan callSpan,
        bool variadic = false)
    {
        // Быстрый путь: нет TypeVar в сигнатуре — обычная проверка
        if (!TypeUnifier.HasTypeVars(ft))
        {
            for (int i = 0; i < args.Count; i++)
            {
                var arg = args[i];
                if (arg is null)
                {
                    // Пропущенный аргумент: допустим только для optional-параметров.
                    if (i < ft.Parameters.Count - ft.OptionalCount)
                        Error(callSpan,
                            $"Параметр {i + 1} не может быть пропущен — нет значения по умолчанию.");
                    continue;
                }

                Type argExpected;
                if (i < ft.Parameters.Count)
                    argExpected = ft.Parameters[i];
                else if (variadic && ft.Parameters.Count > 0)
                    argExpected = ft.Parameters[ft.Parameters.Count - 1];
                else
                    continue;   // extras ignored for non-variadic

                var argActual = TypeOf(arg, scope, argExpected);
                if (!TypeCompat.IsCompatible(argExpected, argActual))
                    TypeErrorOrWarn(arg.Span,
                        $"Argument {i + 1}: expected '{argExpected}', got '{argActual}'");
            }
            return ft.Return;
        }

        // Generic: инкрементальный unify + substitution накапливается.
        //
        // Двухпроходный: union-параметры с несколькими TypeVar (T | U) могут
        // провалиться в основном проходе, если эти TypeVar ещё не связаны.
        // Пример: H<T, U>(X: T | U, Y: T) при H(5, "hi") — X идёт первым,
        // T и U не в subst → ambiguity. Но Y="hi" даёт T=String, после чего
        // X=5 однозначно даёт U=Number. Поэтому такие параметры откладываются
        // и ретраятся после остальных.
        var subst = new Dictionary<string, Type>(StringComparer.Ordinal);
        var deferred = new List<(int Index, ExprAst Arg, Type Pattern)>(0);

        for (int i = 0; i < args.Count; i++)
        {
            var arg = args[i];
            if (arg is null)
            {
                if (i < ft.Parameters.Count - ft.OptionalCount)
                    Error(callSpan,
                        $"Параметр {i + 1} не может быть пропущен — нет значения по умолчанию.");
                continue;
            }

            Type argPattern;
            if (i < ft.Parameters.Count)
                argPattern = ft.Parameters[i];
            else if (variadic && ft.Parameters.Count > 0)
                argPattern = ft.Parameters[ft.Parameters.Count - 1];
            else
                continue;

            var argExpected = TypeUnifier.Substitute(argPattern, subst);
            var argActual = TypeOf(arg, scope,
                argExpected is FunctionType aft ? aft : null);

            if (TypeUnifier.TryUnifyInto(subst, argPattern, argActual))
                continue;

            // Откладываем union-параметры — попробуем после остальных.
            if (argPattern is UnionType)
            {
                deferred.Add((i, arg, argPattern));
                continue;
            }

            TypeErrorOrWarn(arg.Span,
                $"Argument {i + 1}: type '{argActual}' does not match " +
                $"generic parameter '{argPattern}'");
        }

        // Второй проход для отложенных union-параметров.
        foreach (var (i, arg, argPattern) in deferred)
        {
            var argExpected = TypeUnifier.Substitute(argPattern, subst);
            var argActual = TypeOf(arg, scope,
                argExpected is FunctionType aft ? aft : null);

            if (TypeUnifier.TryUnifyInto(subst, argPattern, argActual))
                continue;

            var typeVarsInUnion = ((UnionType)argPattern)
                .Alternatives.OfType<TypeVarType>().Count();
            var message = typeVarsInUnion > 1
                ? $"Argument {i + 1}: cannot infer from '{argActual}' — " +
                  $"union '{argPattern}' contains multiple type parameters. " +
                  "Specify them explicitly or restructure the signature."
                : $"Argument {i + 1}: type '{argActual}' does not match " +
                  $"generic parameter '{argPattern}'";
            TypeErrorOrWarn(arg.Span, message);
        }

        return TypeUnifier.Substitute(ft.Return, subst);
    }

    private Type TypeOfIntrinsicCall(IntrinsicKind kind, CallExprAst c, Scope scope)
    {
        var arrayType = c.Arguments.Count > 0 && c.Arguments[0] is { } arrArg
            ? TypeOf(arrArg, scope) : Type.Unknown;
        var elementType = arrayType is ArrayType at ? at.Element : Type.Unknown;

        switch (kind)
        {
            case IntrinsicKind.Map:
                {
                    if (c.Arguments.Count < 2 || c.Arguments[1] is not { } fArg)
                        return Type.Array(Type.Unknown);
                    var expectedFn = new FunctionType(new[] { elementType }, Type.Unknown);
                    var fnType = TypeOf(fArg, scope, expectedFn);
                    return fnType is FunctionType ft
                        ? Type.Array(ft.Return) : Type.Array(Type.Unknown);
                }
            case IntrinsicKind.Filter:
                {
                    if (c.Arguments.Count < 2 || c.Arguments[1] is not { } fArg)
                        return Type.Array(elementType);
                    var expectedFn = new FunctionType(new[] { elementType }, Type.Boolean);
                    var fnType = TypeOf(fArg, scope, expectedFn);
                    if (fnType is FunctionType ft && !IsCompatible(Type.Boolean, ft.Return))
                        TypeErrorOrWarn(fArg.Span,
                            $"Предикат Фильтр должен возвращать Булево, получено '{ft.Return}'");
                    return Type.Array(elementType);
                }
            case IntrinsicKind.Reduce:
                {
                    if (c.Arguments.Count < 3 || c.Arguments[2] is null)
                        return Type.Unknown;
                    var initType = TypeOf(c.Arguments[2]!, scope);
                    if (c.Arguments[1] is not { } fArg) return initType;
                    var expectedFn = new FunctionType(new[] { initType, elementType }, initType);
                    var fnType = TypeOf(fArg, scope, expectedFn);
                    if (fnType is FunctionType ft && !IsCompatible(initType, ft.Return))
                        TypeErrorOrWarn(fArg.Span,
                            $"Функция Свернуть должна возвращать '{initType}', получено '{ft.Return}'");
                    return initType;
                }
            case IntrinsicKind.ForEach:
                {
                    if (c.Arguments.Count < 2 || c.Arguments[1] is not { } fArg)
                        return Type.Undefined;

                    // Ожидаем (T) => Undefined (void-лямбда).
                    var expectedFn = new FunctionType(new[] { elementType }, Type.Undefined);
                    var fnType = TypeOf(fArg, scope, expectedFn);

                    if (fnType is FunctionType ft && !TypeCompat.IsCompatible(Type.Undefined, ft.Return))
                        TypeErrorOrWarn(fArg.Span,
                            $"ДляКаждого ожидает лямбду без возврата значения, " +
                            $"получено '{ft.Return}'");

                    return Type.Undefined;
                }
            case IntrinsicKind.EtoTipZnch:
                {
                    // Argument 1: любое выражение
                    if (c.Arguments.Count >= 1 && c.Arguments[0] is { } objArg)
                        TypeOf(objArg, scope);

                    // Argument 2: identifier Record'а ИЛИ строковое выражение
                    if (c.Arguments.Count >= 2 && c.Arguments[1] is { } nameArg)
                    {
                        if (nameArg is IdentifierExprAst id)
                        {
                            var rt = ResolveRecordType(id.Name, scope, emitAmbiguityError: false);
                            if (rt is null)
                            {
                                Error(id.Span,
                                    $"Argument 2: unknown name '{id.Name}'. " +
                                    "Expected a Record name or a string literal.");
                            }
                            else
                            {
                                // Cross-module: имя "A.Point", текущий модуль ≠ "A" —
                                // RecordResolvePass перепишет identifier в литерал "A.Point"
                                var recordModule = ExtractModulePart(rt.Name);
                                if (recordModule is not null
                                    && !recordModule.Equals(_currentModuleName, StringComparison.OrdinalIgnoreCase))
                                {
                                    _crossModuleRecords.EtoTipZnchIdentifiers[id.Span] = rt.Name;
                                }
                                // Local — codegen EmitEtoTipZnch сам развернёт в литерал через _recordNames
                            }
                        }
                        else
                        {
                            // Не identifier — проверяем как выражение строкового типа
                            var argType = TypeOf(nameArg, scope, Type.String);
                            if (!TypeCompat.IsCompatible(Type.String, argType))
                                TypeErrorOrWarn(nameArg.Span,
                                    $"Argument 2: expected 'Строка' or Record name, got '{argType}'");
                        }
                    }

                    return Type.Boolean;
                }

            case IntrinsicKind.ImyaTipa:
                {
                    // (Любое) → Строка
                    if (c.Arguments.Count >= 1 && c.Arguments[0] is { } objArg)
                        TypeOf(objArg, scope);
                    return Type.String;
                }
        }
        return Type.Unknown;
    }

    // ───────────── Binary / unary / ternary ─────────────

    private Type TypeOfBinary(BinaryExprAst b, Scope scope)
    {
        // Compound condition: правая часть видит narrowing от левой части.
        //   `X <> Неопределено И X.Поле ...`   — прямой guard.
        //   `X = Неопределено ИЛИ X.Поле ...`  — инвертированный guard (правая
        //     часть выполняется только когда левая FALSE). Аналог C#/TS.
        if (b.Op is BinaryOp.And or BinaryOp.Or)
        {
            var guard = MatchTypeGuard(b.Left, scope);
            if (guard is { } g)
            {
                var effective = b.Op == BinaryOp.And
                    ? g
                    : (g.VarName, g.GuardType, Negated: !g.Negated, g.Kind);
                var narrowed = new NarrowScope(scope);
                ApplyGuard(narrowed, effective, EmptyNarrowings, scope);
                TypeOf(b.Left, scope);
                TypeOf(b.Right, narrowed);
                return Type.Boolean;
            }
        }

        var l = TypeOf(b.Left, scope);
        var r = TypeOf(b.Right, scope);

        // Equality (=, <>) работает для любого типа — records, примитивы,
        // typevar. Bound не нужен: `X = Y` семантически корректно для
        // любых X, Y. Проверяется ДО TypeVar-guard.
        if (b.Op is BinaryOp.Eq or BinaryOp.Neq)
            return Type.Boolean;

        // Раскрываем bound'ы TypeVar'ов
        var lEff = ExpandBound(l);
        var rEff = ExpandBound(r);

        // TypeVar без bound — операция недопустима. Для And/Or (логика
        // требует Boolean) и Lt/Gt/Lte/Gte (требует Number/String) —
        // T без bound не подходит.
        if ((l is TypeVarType && lEff is null)
            || (r is TypeVarType && rEff is null))
        {
            TypeErrorOrWarn(b.Span,
                $"Операция '{b.Op}' с обобщённым параметром без bound. " +
                "Добавьте bound (например, '<T: Число>') " +
                "или не используйте операцию в generic-функции.");
            return Type.Unknown;
        }

        // And/Or/Lt/Gt/Lte/Gte — Boolean, если операнды прошли TypeVar-guard.
        if (b.Op is BinaryOp.And or BinaryOp.Or
            or BinaryOp.Lt or BinaryOp.Gt or BinaryOp.Lte or BinaryOp.Gte)
            return Type.Boolean;

        // Safety: если раскрытие вернуло null (не должно случаться после
        // проверки выше), дальше не идём
        if (lEff is null || rEff is null)
            return Type.Unknown;

        if (b.Op == BinaryOp.Add)
        {
            if (lEff is UnknownType || rEff is UnknownType) return Type.Unknown;
            if (lEff is PrimitiveType { Kind: PrimitiveKind.Number }
                && rEff is PrimitiveType { Kind: PrimitiveKind.Number })
                return Type.Number;
            if (lEff is PrimitiveType { Kind: PrimitiveKind.String }
                || rEff is PrimitiveType { Kind: PrimitiveKind.String })
                return Type.String;

            // TypeVar с bound, несовместимым с арифметикой (например, T: Point + 1).
            // Для non-TypeVar оставляем permissive-поведение (Unknown) — как было.
            if (l is TypeVarType || r is TypeVarType)
            {
                Error(b.Span,
                    $"Operator '+' requires Number or String operands, " +
                    $"got '{lEff}' and '{rEff}'");
            }
            return Type.Unknown;
        }

        if (lEff is UnknownType || rEff is UnknownType) return Type.Unknown;
        if (lEff is PrimitiveType { Kind: PrimitiveKind.Number }
            && rEff is PrimitiveType { Kind: PrimitiveKind.Number })
            return Type.Number;
        Error(b.Span, $"Operator '{b.Op}' requires Number operands, " +
                      $"got '{lEff}' and '{rEff}'");
        return Type.Unknown;
    }

    /// <summary>
    /// Раскрывает TypeVar до его bound'а. Если bound отсутствует — возвращает
    /// <c>null</c> (операция на таком T запрещена). Non-TypeVar проходит как есть.
    ///
    /// Bound в MVP не может быть TypeVar'ом, но цикл на всякий случай: если
    /// когда-нибудь появится <c>&lt;T: U&gt;</c>, раскрытие пойдёт рекурсивно.
    /// </summary>
    private static Type? ExpandBound(Type t)
    {
        while (t is TypeVarType tv)
        {
            if (tv.Bound is null) return null;
            t = tv.Bound;
        }
        return t;
    }

    /// <summary>
    /// Платформенные типы без методов/свойств (opaque), которые не попадают
    /// в platform-types.json (нечего описывать), но валидны в аннотациях.
    /// Расширять по мере обнаружения.
    /// </summary>
    private static readonly HashSet<string> KnownOpaqueTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "Тип", "Type",
        "УникальныйИдентификатор", "UUID"
    };

    /// <summary>
    /// Ф1: NamedType из fallback'а <see cref="TypeConversion"/> — значит, имя
    /// не разрешилось ни в Record, ни в platform-тип, ни в primitive.
    /// Это ошибка аннотации. Единственное исключение — базовые платформенные
    /// типы без параметров (<c>Массив</c>, <c>Структура</c>, <c>Запрос</c>),
    /// которые <see cref="PlatformTypeRegistry"/> знает.
    /// </summary>
}
