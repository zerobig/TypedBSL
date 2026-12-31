using System.Text;
using TypedBsl.Compiler.Ast;
using TypedBsl.Compiler.Codegen;
using TypedBsl.Compiler.Compilation.Project;
using TypedBsl.Compiler.Semantics.Metadata;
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
            LiteralExprAst lit => TypeOfLiteral(lit),
            IdentifierExprAst id => ResolveIdentifierType(id, scope),
            MemberAccessExprAst m => TypeOfMemberAccess(m, scope),
            IndexAccessExprAst ix => TypeOfIndex(ix, scope),
            CallExprAst c => TypeOfCallWithSafety(c, scope),
            BinaryExprAst b => TypeOfBinary(b, scope),
            UnaryExprAst u => TypeOfUnary(u, scope),
            TernaryExprAst t => TypeOfTernary(t, scope, expected),
            CaseExprAst c => TypeOfCase(c, scope, expected),
            NewExprAst n => TypeOfNew(n, scope),
            LambdaExprAst lam => TypeOfLambda(lam, scope, expected as FunctionType),
            WaitExprAst w => TypeOf(w.Operand, scope),
            ArrayLiteralExprAst arr => TypeOfArrayLiteral(arr, scope, expected),
            StructLiteralExprAst s => TypeOfStructLiteral(s, scope, expected),
            _ => Type.Unknown,
        };

    private static Type TypeOfLiteral(LiteralExprAst lit)
        => lit.Kind switch
        {
            LiteralKind.Number => Type.Number,
            // R7: строковый литерал — литеральный тип (`"pickup"`): совместим со
            // Строкой и с одноимённым литеральным типом. Расширение до Строки —
            // на границах вывода типов (LiteralType.Widen). Многострочные строки
            // и конкатенации соседних литералов остаются Строкой.
            LiteralKind.String => (Type?)LiteralType.FromLiteralSource(lit.Value) ?? Type.String,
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
        var sym = scope.Lookup(id.Name);
        if (sym is null)
        {
            // P1-6: имя Record'а (type-namespace) — не переменная, но и не
            // опечатка: `ЭтоТипЗнч(X, Точка)` / `ТаблицаЗначений<Точка>` в
            // позиции значения дают тип Record'а, а не «не определена».
            if (scope.LookupType(id.Name) is { } typeSym)
                return typeSym.Type;
            // Имя платформенного объекта-квалификатора (`ДопустимыйЗнак`,
            // `БиблиотекаКартинок`, `WebЦвета`) — не переменная: типизируем как
            // объект этого типа, чтобы `Имя.Значение` и `К = БиблиотекаКартинок`
            // не давали «переменная не определена».
            if (PlatformTypeRegistry.IsValueQualifier(id.Name))
                return new NamedType(id.Name);
            // P2-7g: свойство глобального контекста (`Метаданные`, `ПараметрыСеанса`,
            // `ФоновыеЗадания`, ...) — тип из справки 1С (`platform-functions.json
            // → globalProperties`): `Метаданные.Справочники` →
            // `КоллекцияОбъектовМетаданных`, а не Unknown.
            if (PlatformFunctionRegistry.TryGetGlobalPropertyType(id.Name, out var globalTypeName))
                return TypeConversion.FromName(globalTypeName);
            ReportUndefinedIdentifier(id, scope);
            return Type.Unknown;
        }
        var t = sym.Type;
        if (t is NamedType { QualifiedName: "Массив" })
        {
            RecordArrayVariableSpan(id.Name, id.Span);
            if (_arrayElementHints.TryGetValue(id.Name, out var elem) && elem is not UnknownType)
                return Type.Array(elem);
        }
        return t;
    }

    /// <summary>
    /// P2-13: обращение к имени, которого нет ни в scope (локальные, параметры,
    /// переменные и функции модуля, Records), ни среди платформенных глобалов
    /// (<c>Метаданные</c>, <c>ПараметрыСеанса</c>, корни менеджеров). В 1С —
    /// runtime error «Переменная не определена»; без диагностики опечатка
    /// (<c>НеОписаниеТипов</c> вместо <c>ОписаниеТипов</c>) давала <c>Unknown</c>
    /// и молча проходила проверки совместимости.
    /// </summary>
    private void ReportUndefinedIdentifier(IdentifierExprAst id, Scope scope)
    {
        if (PlatformTypeRegistry.IsKnownGlobalName(id.Name)) return;
        // Модуль проекта (манифест / `.d.tbsl`) — не переменная: обращение
        // `Модуль.Член` резолвится по манифесту, отдельной диагностики нет.
        if (IsProjectModuleName(id.Name, scope)) return;

        var message = $"Переменная '{id.Name}' не определена.";
        // Дедуп (P4-13): один и тот же узел может обходиться дважды (narrowing,
        // повторный TypeOf условия/аргумента).
        if (_diagnostics.Any(d => d.Span == id.Span
                && d.Message.StartsWith(message, StringComparison.Ordinal)))
            return;
        TypeErrorOrWarn(id.Span, message, DiagnosticCodes.UndefinedName);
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

        // R7: `Arr.Добавить("abc")` — элемент получает Строку, а не литеральный
        // тип: в нетипизированный массив кладут значения, а не литералы.
        var elementType = LiteralType.Widen(TypeOf(elementArg, scope));
        if (elementType is UnknownType) return;

        _arrayElementHints[id.Name] = _arrayElementHints.TryGetValue(id.Name, out var existing)
            ? UnionType.Normalize(new[] { existing, elementType })
            : elementType;
    }

    // ───────────── P2-8: колонки ТаблицаЗначений ─────────────

    /// <summary>
    /// P2-8: снимает flow-подсказки с присваивания <c>Имя = expr</c>:
    /// <c>Описание = Новый ОписаниеТипов("Число", ...)</c> →
    /// <see cref="_typeDescriptions"/>; <c>Стр = ТЗ.Добавить()</c> /
    /// <c>ТЗ.Вставить(i)</c> / <c>ТЗ.Получить(i)</c> / <c>ТЗ[i]</c> →
    /// <see cref="_rowOwners"/> (строка → таблица). Аналог
    /// <see cref="RecordArrayElementHint"/> (P4-9).
    /// </summary>
    private void RecordTableHints(string variableName, ExprAst value, Scope scope)
    {
        // Описание типов (`Описание = Новый ОписаниеТипов(...)` или копия
        // `Описание = ДругоеОписание`). Прочее присваивание снимает подсказку:
        // переменная больше не хранит описание типа.
        if (value is NewExprAst { TypeName: not null } ne
            && ne.TypeName.ToString().Equals("ОписаниеТипов", StringComparison.OrdinalIgnoreCase)
            && DescriptionFromTypesString(ne.Arguments.Count > 0 ? ne.Arguments[0] : null) is { } desc)
            _typeDescriptions[variableName] = desc;
        else if (value is IdentifierExprAst srcDesc
            && _typeDescriptions.TryGetValue(srcDesc.Name, out var copiedDesc))
            _typeDescriptions[variableName] = copiedDesc;
        else
            _typeDescriptions.Remove(variableName);

        // Строка таблицы значений: владелец либо из выражения-производителя
        // (`ТЗ.Добавить()`, `ТЗ[i]`), либо копия `Стр = ДругаяСтр`. Иначе
        // переменная больше не строка таблицы — подсказку снимаем.
        if (TryGetTableOwnerOfRowExpr(value, scope) is { } owner)
            _rowOwners[variableName] = owner;
        else if (value is IdentifierExprAst srcRow
            && _rowOwners.TryGetValue(srcRow.Name, out var copiedOwner))
            _rowOwners[variableName] = copiedOwner;
        else
            _rowOwners.Remove(variableName);

        if (IsTableOfValuesVar(variableName, scope))
            RecordTableVariableHint(variableName, value, scope);
    }

    /// <summary>
    /// P2-8: состав колонок переменной-таблицы значений по присваиванию.
    /// <c>ТЗ = Новый ТаблицаЗначений</c> — набор колонок пуст, но считается
    /// полным (<see cref="_tableColumnsClosed"/>); <c>ТЗ2 = ТЗ</c> (алиас) и
    /// <c>ТЗ2 = ТЗ.Скопировать()</c> — копия известных колонок; любое другое
    /// выражение (<c>ТЗ = ПолучитьТаблицу()</c>) — колонки неизвестны, полнота
    /// снимается (никаких «колонка не найдена»).
    /// </summary>
    private void RecordTableVariableHint(string variableName, ExprAst value, Scope scope)
    {
        switch (value)
        {
            case NewExprAst { TypeName: not null } ne
                when ne.TypeName.ToString().Equals("ТаблицаЗначений", StringComparison.OrdinalIgnoreCase):
                _tableColumns[variableName] = new(StringComparer.OrdinalIgnoreCase);
                _tableColumnsClosed.Add(variableName);
                return;

            // Алиас: `ТЗ2 = ТЗ`. Колонки копируем (для типов), но полноту снимаем
            // у обеих ссылок — добавление колонки через любую из них сделает
            // вторую неполной.
            case IdentifierExprAst alias when IsTableOfValuesVar(alias.Name, scope):
                if (_tableColumns.TryGetValue(alias.Name, out var aliased))
                    _tableColumns[variableName] = new(aliased, StringComparer.OrdinalIgnoreCase);
                else
                    _tableColumns.Remove(variableName);
                _tableColumnsClosed.Remove(variableName);
                _tableColumnsClosed.Remove(alias.Name);
                return;

            // Копия: `ТЗ2 = ТЗ.Скопировать()` — снимок колонок на этот момент.
            case CallExprAst
            {
                Target: MemberAccessExprAst { Target: IdentifierExprAst copyOf } copyCall
            } when copyCall.Member.Equals("Скопировать", StringComparison.OrdinalIgnoreCase)
                  && IsTableOfValuesVar(copyOf.Name, scope):
                if (_tableColumns.TryGetValue(copyOf.Name, out var copied))
                {
                    _tableColumns[variableName] = new(copied, StringComparer.OrdinalIgnoreCase);
                    if (_tableColumnsClosed.Contains(copyOf.Name))
                        _tableColumnsClosed.Add(variableName);
                    else
                        _tableColumnsClosed.Remove(variableName);
                }
                else
                {
                    _tableColumns.Remove(variableName);
                    _tableColumnsClosed.Remove(variableName);
                }
                return;

            default:
                _tableColumns.Remove(variableName);
                _tableColumnsClosed.Remove(variableName);
                return;
        }
    }

    /// <summary>
    /// P2-8: регистрирует/сбрасывает колонки таблицы значений по вызову
    /// <c>ТЗ.Колонки.Добавить("Имя", ОписаниеТипов(...))</c>, <c>Вставить(...)</c>,
    /// <c>Очистить()</c>; <c>Удалить(...)</c> снимает полноту набора. Тип берётся
    /// из описания типа: <c>Новый ОписаниеТипов("Число", ...)</c> или переменная
    /// с таким описанием; нераспознанный тип — колонка запоминается с типом
    /// <c>Unknown</c> (колонка есть, тип не проверяем). Нелитеральное имя колонки
    /// (<c>Добавить(Имя)</c>) снимает полноту набора
    /// (<see cref="_tableColumnsClosed"/>): какие колонки появятся — неизвестно.
    /// </summary>
    private void RecordTableColumnHint(CallExprAst c, Scope scope)
    {
        if (c.Target is not MemberAccessExprAst call) return;
        if (call.Target is not MemberAccessExprAst columns) return;
        if (!columns.Member.Equals("Колонки", StringComparison.OrdinalIgnoreCase)) return;
        if (columns.Target is not IdentifierExprAst tableId) return;
        if (!IsTableOfValuesVar(tableId.Name, scope)) return;

        // `ТЗ.Колонки.Очистить()` — колонок не осталось.
        if (call.Member.Equals("Очистить", StringComparison.OrdinalIgnoreCase)
            && c.Arguments.Count == 0)
        {
            if (_tableColumns.TryGetValue(tableId.Name, out var cleared))
                cleared.Clear();
            return;
        }

        int nameIndex, typeIndex;
        if (call.Member.Equals("Добавить", StringComparison.OrdinalIgnoreCase))
        {
            nameIndex = 0; typeIndex = 1;
        }
        else if (call.Member.Equals("Вставить", StringComparison.OrdinalIgnoreCase))
        {
            nameIndex = 1; typeIndex = 2;
        }
        else if (call.Member.Equals("Удалить", StringComparison.OrdinalIgnoreCase))
        {
            // Удаление — по индексу (Колонки.Удалить(Индекс: Число)): какую
            // колонку убрали, по коду не понять → полнота набора снимается.
            _tableColumnsClosed.Remove(tableId.Name);
            return;
        }
        else return;

        if (c.Arguments.Count <= nameIndex) return;
        if (StringLiteralContent(c.Arguments[nameIndex]) is not { } rawName)
        {
            _tableColumnsClosed.Remove(tableId.Name);
            return;
        }
        var columnName = rawName.Trim();
        if (columnName.Length == 0) return;

        var columnType = c.Arguments.Count > typeIndex
            ? ResolveTypeDescription(c.Arguments[typeIndex])
            : null;

        if (!_tableColumns.TryGetValue(tableId.Name, out var columnsMap))
            _tableColumns[tableId.Name] = columnsMap = new(StringComparer.OrdinalIgnoreCase);
        columnsMap[columnName] = columnType ?? Type.Unknown;
    }

    /// <summary>
    /// P2-8: таблица значений, переданная аргументом в вызов, может быть изменена
    /// изнутри (добавлены/удалены колонки) — набор колонок перестаёт быть полным,
    /// чтобы не давать ложных «колонка не найдена».
    /// </summary>
    private void MarkTablesEscaped(IReadOnlyList<ExprAst?> args)
    {
        if (_tableColumnsClosed.Count == 0) return;
        foreach (var arg in args)
            if (arg is IdentifierExprAst id)
                _tableColumnsClosed.Remove(id.Name);
    }

    /// <summary>
    /// Переменная — «динамическая» <c>ТаблицаЗначений</c> без схемы (колонки
    /// выводятся flow-подсказками P2-8). <c>ТаблицаЗначений&lt;Record&gt;</c>
    /// (<see cref="ValueTableType"/>) сюда не попадает намеренно: у неё схема
    /// статическая, flow-подсказки (и «не имеет колонки») не нужны — проверки
    /// идут через Record-поля схемы.
    /// </summary>
    private bool IsTableOfValuesVar(string name, Scope scope)
        => scope.Lookup(name)?.Type is NamedType nt
            && nt.QualifiedName.Equals("ТаблицаЗначений", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// P2-8: переменная-таблица, которой принадлежит строка:
    /// <c>ТЗ.Добавить()</c> / <c>ТЗ.Вставить(i)</c> / <c>ТЗ.Получить(i)</c> / <c>ТЗ[i]</c>.
    /// <c>null</c> — выражение не порождает строку таблицы значений.
    /// </summary>
    private string? TryGetTableOwnerOfRowExpr(ExprAst expr, Scope scope)
    {
        IdentifierExprAst? tableId = null;
        switch (expr)
        {
            case CallExprAst { Target: MemberAccessExprAst { Target: IdentifierExprAst id } m }
                when IsTableRowProducer(m.Member):
                tableId = id;
                break;
            case IndexAccessExprAst { Target: IdentifierExprAst idxTarget }:
                tableId = idxTarget;
                break;
        }
        if (tableId is null) return null;
        return IsTableOfValuesVar(tableId.Name, scope) ? tableId.Name : null;
    }

    private static bool IsTableRowProducer(string member)
        => member.Equals("Добавить", StringComparison.OrdinalIgnoreCase)
            || member.Equals("Вставить", StringComparison.OrdinalIgnoreCase)
            || member.Equals("Получить", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Тип колонки строки таблицы значений (<c>Стр.Сумма</c>), если известен.
    /// Колонка с нераспознанным типом (<c>Type.Unknown</c>) — <c>null</c>: тип
    /// не подсказываем, member lookup идёт обычным путём.
    /// </summary>
    private Type? TryGetColumnType(string rowVariable, string columnName)
    {
        if (!_rowOwners.TryGetValue(rowVariable, out var tableVar)) return null;
        if (!_tableColumns.TryGetValue(tableVar, out var columns)) return null;
        return columns.TryGetValue(columnName, out var t) && t is not UnknownType ? t : null;
    }

    /// <summary>
    /// P2-15a: подстановка схемы строки в сигнатуру метода <c>ТаблицаЗначений</c>.
    /// В <c>platform-types.json</c> методы описаны через <c>СтрокаТаблицыЗначений</c>
    /// и <c>ТаблицаЗначений</c>; для <c>ТаблицаЗначений&lt;Record&gt;</c> это
    /// <see cref="ValueTableType.Row"/> и сама таблица (схема сохраняется:
    /// <c>ТЗ.Скопировать().Добавить()</c> — тоже строка-схема).
    /// </summary>
    private static FunctionType SubstituteValueTableSchema(FunctionType fn, ValueTableType table)
    {
        static Type Map(Type t, ValueTableType table) => t switch
        {
            NamedType nt when nt.QualifiedName.Equals(
                "СтрокаТаблицыЗначений", StringComparison.OrdinalIgnoreCase) => table.Row,
            NamedType nt when nt.QualifiedName.Equals(
                "ТаблицаЗначений", StringComparison.OrdinalIgnoreCase) => table,
            _ => t,
        };

        return fn with
        {
            Parameters = fn.Parameters.Select(p => Map(p, table)).ToArray(),
            Return = Map(fn.Return, table),
        };
    }

    /// <summary>
    /// P2-15b: подстановка схемы в сигнатуру метода <c>ВыборкаИзРезультатаЗапроса</c>.
    /// В <c>platform-types.json</c> методы описаны без схемы (возврат
    /// <c>ВыборкаИзРезультатаЗапроса</c> у <c>Выбрать()</c> и т.п.); у выборки со
    /// схемой такой возврат — выборка с той же схемой
    /// (<c>Выборка.Выбрать()</c> — группировки, схема та же). Поля выборки и так
    /// разрешаются по схеме в <c>TypeOfMemberAccess</c>.
    /// </summary>
    private static FunctionType SubstituteQuerySelectionSchema(
        FunctionType fn, QuerySelectionType selection)
    {
        static Type Map(Type t, QuerySelectionType selection) => t switch
        {
            NamedType nt when nt.QualifiedName.Equals(
                "ВыборкаИзРезультатаЗапроса", StringComparison.OrdinalIgnoreCase) => selection,
            // P2-15i: `Владелец()` выборки возвращает сам результат запроса — у
            // выборки со схемой он тоже со схемой.
            NamedType nt when nt.QualifiedName.Equals(
                QueryResultType.RegistryName, StringComparison.OrdinalIgnoreCase) =>
                new QueryResultType(selection.Row),
            _ => t,
        };

        return fn with
        {
            Parameters = fn.Parameters.Select(p => Map(p, selection)).ToArray(),
            Return = Map(fn.Return, selection),
        };
    }

    /// <summary>
    /// P2-15i: подстановка схемы в сигнатуру метода <c>РезультатЗапроса&lt;Record&gt;</c>.
    /// В реестре <c>Выбрать()</c> возвращает <c>ВыборкаИзРезультатаЗапроса</c>,
    /// <c>Выгрузить()</c> — union <c>ТаблицаЗначений | ДеревоЗначений</c>; у
    /// результата со схемой возврат специализируется
    /// (<see cref="QuerySchemaMap.MapResult"/>), а вид <c>Выгрузить()</c> зависит от
    /// вида обхода (см. <see cref="UnloadResultTypeOf"/>).
    /// </summary>
    private static FunctionType SubstituteQueryResultSchema(
        FunctionType fn, QueryResultType result, string member, IReadOnlyList<ExprAst?> args)
    {
        var mapped = QuerySchemaMap.MapResult(fn, result);
        if (!member.Equals("Выгрузить", StringComparison.OrdinalIgnoreCase))
            return mapped;
        return UnloadResultTypeOf(args, result) is { } unloaded
            ? mapped with { Return = unloaded }
            : mapped;
    }

    /// <summary>
    /// P2-15i: тип результата <c>Выгрузить(ТипОбхода)</c> у <c>РезультатЗапроса&lt;Record&gt;</c>.
    /// <c>ОбходРезультатаЗапроса.ПоГруппировкам</c> (и <c>…СИерархией</c>) — дерево со
    /// схемой, <c>Прямой</c> или без аргумента — таблица со схемой. Литеральных типов
    /// у перечислений нет (R7 — только строки), поэтому вид обхода — синтаксическая
    /// проверка аргумента, а не вывод значения. Нелитеральный аргумент (вид обхода
    /// из переменной) — <c>null</c>: остаётся динамика из реестра
    /// (<c>ТаблицаЗначений | ДеревоЗначений</c>). Union схем отдавать нельзя: доступ
    /// к члену на union в языке запрещён («сначала сузьте тип»).
    /// </summary>
    private static Type? UnloadResultTypeOf(IReadOnlyList<ExprAst?> args, QueryResultType result)
    {
        if (args.Count == 0) return new ValueTableType(result.Row);

        if (args[0] is not MemberAccessExprAst
            {
                Target: IdentifierExprAst { Name: var enumName },
                Member: var member,
            }
            || !enumName.Equals("ОбходРезультатаЗапроса", StringComparison.OrdinalIgnoreCase))
            return null;

        if (member.Equals("ПоГруппировкам", StringComparison.OrdinalIgnoreCase)
            || member.Equals("ПоГруппировкамСИерархией", StringComparison.OrdinalIgnoreCase))
            return new TreeValueType(result.Row);

        if (member.Equals("Прямой", StringComparison.OrdinalIgnoreCase))
            return new ValueTableType(result.Row);

        return null;
    }

    /// <summary>
    /// P2-15i: Record-схема контейнеров дерева значений — самого дерева, его
    /// строки и коллекции строк. <c>null</c> — тип не про дерево.
    /// </summary>
    private static RecordType? TreeSchemaRowOf(Type t) => t switch
    {
        TreeValueType tree => tree.Row,
        TreeRowType row => row.Row,
        TreeRowCollectionType rows => rows.Row,
        _ => null,
    };

    /// <summary>
    /// P2-16c: подстановка вида в сигнатуру метода коллекции объектов метаданных.
    /// В справке 1С <c>Получить(i)</c>, <c>Найти(Имя)</c>, <c>Индекс(Описание)</c>
    /// описаны через union всех видов (<c>ОбъектМетаданных.Справочник |
    /// ОбъектМетаданных.Документ | …</c>); у коллекции одного вида (<c>Метаданные.Справочники</c>)
    /// и аргумент, и результат — её элемент (<c>ОбъектМетаданных.Справочник</c>).
    /// </summary>
    private static FunctionType SubstituteMetadataCollectionElement(
        FunctionType fn, MetadataCollectionType collection)
    {
        static bool IsAnyMetadataObject(Type t) => t switch
        {
            NamedType nt => MetadataObjectTypes.IsBase(nt.QualifiedName)
                || MetadataObjectTypes.IsKindRegistryName(nt.QualifiedName),
            UnionType u => u.Alternatives.Count > 0 && u.Alternatives.All(IsAnyMetadataObject),
            _ => false,
        };

        static Type Map(Type t, MetadataCollectionType collection)
            => IsAnyMetadataObject(t) ? collection.ElementType : t;

        return fn with
        {
            Parameters = fn.Parameters.Select(p => Map(p, collection)).ToArray(),
            Return = Map(fn.Return, collection),
        };
    }

    /// <summary>
    /// Имена объектов конфигурации данного вида (<c>CommonPicture</c>, <c>StyleItem</c>)
    /// из <c>Configuration.xml</c> — для completion «библиотек значений» глобального
    /// контекста: <c>БиблиотекаКартинок.</c> → предопределённые картинки платформы +
    /// общие картинки конфигурации. Пусто — метаданных нет или таких объектов нет.
    /// </summary>
    public IReadOnlyCollection<string> GetConfigurationNames(string kind)
        => _projectContext?.Metadata?.GetConfigurationNames(kind) ?? Array.Empty<string>();

    /// <summary>
    /// P2-16c: имена объектов конфигурации данного вида (<c>Catalog</c>, <c>Document</c>,
    /// ...) из выгрузки метаданных — для completion <c>Метаданные.Справочники.|</c>.
    /// Пусто — метаданных нет или таких объектов нет.
    /// </summary>
    public IReadOnlyCollection<string> GetMetadataEntityNames(string kind)
        => _projectContext?.Metadata?.GetEntityNames(kind) ?? Array.Empty<string>();

    /// <summary>
    /// P2-8b: колонки строки таблицы значений для LSP-запросов (completion после
    /// <c>Стр.|</c>). <paramref name="expr"/> — либо строка-переменная
    /// (<c>Стр = ТЗ.Добавить()</c>, переменная цикла <c>Для Каждого Стр Из ТЗ</c>),
    /// либо выражение-производитель строки (<c>ТЗ.Добавить()</c>, <c>ТЗ.Вставить(i)</c>,
    /// <c>ТЗ.Получить(i)</c>, <c>ТЗ[i]</c>).
    ///
    /// Берётся снимок функции, в которой стоит <paramref name="scope"/>
    /// (см. <see cref="SaveTableSnapshot"/>): flow-словари к моменту LSP-запроса
    /// уже описывают другую функцию. Flow-insensitive: колонки, добавленные в
    /// функции после этой точки, тоже попадут в подсказку.
    ///
    /// <c>null</c> — не строка таблицы значений либо колонки неизвестны.
    /// Значение <see cref="UnknownType"/> в карте — «колонка есть, тип не задан».
    /// </summary>
    public IReadOnlyDictionary<string, Type>? TryGetRowColumns(Scope? scope, ExprAst? expr)
    {
        if (scope is null || expr is null) return null;

        string? rowVariable = expr is IdentifierExprAst id ? id.Name : null;
        string? tableName = expr switch
        {
            CallExprAst { Target: MemberAccessExprAst { Target: IdentifierExprAst tableVar } m }
                when IsTableRowProducer(m.Member) => tableVar.Name,
            IndexAccessExprAst { Target: IdentifierExprAst indexed } => indexed.Name,
            _ => null,
        };
        if (rowVariable is null && tableName is null) return null;

        for (var s = scope; s is not null; s = s.Parent)
        {
            if (!_tableSnapshots.TryGetValue(s, out var snapshot)) continue;

            if (rowVariable is not null)
            {
                if (!snapshot.RowOwners.TryGetValue(rowVariable, out var owner)) return null;
                return snapshot.TableColumns.TryGetValue(owner, out var rowColumns)
                    ? rowColumns
                    : null;
            }
            return snapshot.TableColumns.TryGetValue(tableName!, out var tableColumns)
                ? tableColumns
                : null;
        }
        return null;
    }

    // ───────────── Member access ─────────────

    /// <summary>
    /// P2-8: тип, описанный выражением-<c>ОписаниеТипов</c>:
    /// <c>Новый ОписаниеТипов("Число", ...)</c> — по строке типов; переменная,
    /// которой ранее присвоили такое описание — из <see cref="_typeDescriptions"/>.
    /// <c>null</c> — не описание типа или тип не распознан (динамика).
    /// </summary>
    private Type? ResolveTypeDescription(ExprAst? expr)
    {
        switch (expr)
        {
            case null:
                return null;
            case IdentifierExprAst id:
                return _typeDescriptions.TryGetValue(id.Name, out var t) ? t : null;
            case NewExprAst { TypeName: not null } ne
                when ne.TypeName.ToString().Equals("ОписаниеТипов", StringComparison.OrdinalIgnoreCase):
                return DescriptionFromTypesString(ne.Arguments.Count > 0 ? ne.Arguments[0] : null);
            default:
                return null;
        }
    }

    /// <summary>
    /// Строка описания типов 1С (<c>"Число"</c>, <c>"Строка(10)"</c>,
    /// <c>"СправочникСсылка.Номенклатура, Строка"</c>) → <see cref="Type"/>.
    /// Квалификаторы (<c>(10)</c>, <c>(15, 2)</c>) отбрасываются. Неизвестный
    /// сегмент → <c>null</c>: описание не разбираем, чтобы не давать ложных
    /// предупреждений о несовместимости.
    /// </summary>
    private static Type? DescriptionFromTypesString(ExprAst? expr)
    {
        if (StringLiteralContent(expr) is not { } text) return null;

        var parts = StripParens(text)
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;

        var types = new List<Type>(parts.Length);
        foreach (var part in parts)
        {
            if (MapDescriptionTypeName(part) is not { } t) return null;
            types.Add(t);
        }
        return UnionType.Normalize(types);
    }

    /// <summary>Убирает содержимое скобок (<c>"Число(15, 2)"</c> → <c>"Число"</c>).</summary>
    private static string StripParens(string text)
    {
        if (text.IndexOf('(') < 0) return text;
        var sb = new StringBuilder(text.Length);
        var depth = 0;
        foreach (var ch in text)
        {
            if (ch == '(') { depth++; continue; }
            if (ch == ')') { if (depth > 0) depth--; continue; }
            if (depth == 0) sb.Append(ch);
        }
        return sb.ToString();
    }

    /// <summary>Имя типа из строки описания типов → <see cref="Type"/> (или <c>null</c>).</summary>
    private static Type? MapDescriptionTypeName(string name)
    {
        switch (name.ToLowerInvariant())
        {
            case "число": return Type.Number;
            case "строка": return Type.String;
            case "булево": return Type.Boolean;
            case "дата": return Type.Date;
            case "неопределено": return Type.Undefined;
            case "null": return Type.Null;
        }

        // СправочникСсылка.X / ДокументСсылка.X / ... — ссылочные типы платформы.
        if (PlatformTypeFactory.IsPlatformRefType(name)) return TypeConversion.FromName(name);

        // Прочие известные платформенные типы (ТаблицаЗначений, Структура, ...).
        if (PlatformTypeRegistry.TryGet(name, out _)) return new NamedType(name);

        return null;
    }

    /// <summary>Содержимое строкового литерала без кавычек (<c>"Число"</c> → <c>Число</c>).</summary>
    private static string? StringLiteralContent(ExprAst? expr)
    {
        if (expr is not LiteralExprAst { Kind: LiteralKind.String, Value: string raw }) return null;
        var s = raw;
        if (s.Length >= 2 && s[0] == '"' && s[^1] == '"') s = s[1..^1];
        return s;
    }


    private Type TypeOfMemberAccess(MemberAccessExprAst m, Scope scope)
    {
        if (m.Safe) return TypeOfSafeMemberAccess(m, scope);
        return TypeOfMemberAccessCore(m, scope, targetOverride: null);
    }

    /// <summary>
    /// P3-21: <c>X?.Член</c> — опциональная цепочка. Если <c>X</c> может быть
    /// <c>Неопределено</c>, доступ идёт по суженному типу <c>X</c> (без
    /// <c>Неопределено</c>), а результат — «тип члена | Неопределено». Если
    /// <c>Неопределено</c> невозможно — тип просто член (линтер подскажет, что
    /// <c>?.</c> лишний). <c>Неопределено?.Член</c> — всегда <c>Неопределено</c>.
    /// </summary>
    private Type TypeOfSafeMemberAccess(MemberAccessExprAst m, Scope scope)
    {
        var raw = TypeOf(m.Target, scope);
        if (raw is UnknownType) return Type.Unknown;

        var canBeUndefined = IsCompatible(raw, Type.Undefined);
        var narrowed = WithoutUndefined(raw);
        if (narrowed is PrimitiveType { Kind: PrimitiveKind.Undefined }) return Type.Undefined;

        var member = TypeOfMemberAccessCore(m, scope, narrowed);
        if (member is UnknownType) return Type.Unknown;
        return canBeUndefined
            ? UnionType.Normalize(new[] { member, Type.Undefined })
            : member;
    }

    /// <summary>
    /// Ядро доступа к члену. <paramref name="targetOverride"/> — уже вычисленный
    /// (и для <c>?.</c> — суженный) тип <c>m.Target</c>: при нём специальные
    /// случаи (<c>Справочники.X</c>, перечисления, модули, narrowing пути) не
    /// применяются.
    /// </summary>
    private Type TypeOfMemberAccessCore(MemberAccessExprAst m, Scope scope, Type? targetOverride)
    {
        if (targetOverride is null)
        {
        // P2-11: Справочники.X / Документы.X / Перечисления.X.
        // Справочники — не переменная в scope, это platform-root; без этого
        // TypeOf(Справочники) вернул бы Unknown и member access провалился.
        if (m.Target is IdentifierExprAst { Name: var rootName }
            && scope.Lookup(rootName) is null
            && PlatformTypeFactory.IsManagerRoot(rootName))
        {
            var manager = PlatformTypeFactory.ResolveManager(rootName, m.Member);
            // P-16: `<Вид>Менеджер.X` — тип, в который вливаются экспортные методы
            // модуля менеджера (`AddMetadataModuleMethods`). Без обогащения
            // `Справочники.X.|` (completion/signature help) не видел своих методов:
            // в позиции вызова их добавлял `TypeOfCall`, а в member access — нет.
            if (manager is not null) return EnrichWithMetadata(manager);
        }

        // Системные перечисления: `ДопустимыйЗнак.Неотрицательный`. Имя
        // перечисления — не переменная, поэтому TypeOf(IdentifierExprAst) дал бы
        // Unknown (плюс «переменная не определена»). В platform-types.json
        // перечисления — class без методов, у которого все свойства имеют тип
        // самого перечисления (PlatformTypeRegistry.IsEnumLike).
        if (m.Target is IdentifierExprAst enumId
            && scope.Lookup(enumId.Name) is null
            && PlatformTypeRegistry.TryGet(enumId.Name, out var enumInfo)
            && PlatformTypeRegistry.IsEnumLike(enumInfo))
        {
            if (enumInfo.Properties.TryGetValue(m.Member, out var enumValueType))
                return TypeConversion.FromName(enumValueType);
            TypeErrorOrWarn(MemberSpan(m),
                $"Системное перечисление '{enumInfo.Name}' не имеет значения '{m.Member}'.", DiagnosticCodes.UnknownMember);
            return Type.Unknown;
        }

        // Ссылка на член чужого модуля в позиции значения: `Применить(А.Удвоить, 5)`,
        // `Ф = А.Удвоить`, `[А.Удвоить]`, `ДляКаждого ... [А.Проверить]`. Возвращаем
        // сигнатуру функции, чтобы аргумент проверился по типу; lowering превратит
        // ссылку в лямбду-делегат (FunctionReferencePass). Record здесь — не
        // значение: создаётся только через `Новый`.
        if (m.Target is IdentifierExprAst modRef && IsProjectModuleName(modRef.Name, scope))
        {
            if (ResolveModuleMembers(modRef.Name) is { } members
                && members.TryGetValue(m.Member, out var memberType))
            {
                if (memberType is FunctionType memberFn) return memberFn;
                TypeErrorOrWarn(MemberSpan(m),
                    $"'{modRef.Name}.{m.Member}' — это тип (Record), а не функция: " +
                    $"значение создаётся через 'Новый {modRef.Name}.{m.Member}(...)'.", DiagnosticCodes.NotCallable);
                return Type.Unknown;
            }

            // Модуль известен из манифеста, но не загрузился (ошибка разбора):
            // в symbol table его нет — ошибка принадлежит самому модулю (P2-13).
            if (_projectContext?.ByName.ContainsKey(modRef.Name) == true)
                Error(MemberSpan(m),
                    $"Функция '{m.Member}' в модуле '{modRef.Name}' не экспортная.", DiagnosticCodes.NotExported);
            return Type.Unknown;
        }

        // Narrowing пути: `X.Поле` (или `X.Поле.Поле2`) сужено guard'ом в текущем
        // scope (`X.Поле <> Неопределено`, `ЭтоТипЗнч(X.Поле, T)`,
        // `ТипЗнч(X.Поле) = Тип("…")`). Берём суженный тип как есть: исходный
        // тип пути (часто union) только помешал бы проверке существования члена.
        if (PathText(m) is { } narrowedPath
            && scope.Lookup(narrowedPath)?.Type is { } narrowedType)
            return narrowedType;
        }

        var target = targetOverride ?? TypeOf(m.Target, scope);

        // P2-8: колонка строки таблицы значений, известная из
        // `ТЗ.Колонки.Добавить("Имя", ОписаниеТипов(...))`: `Стр = ТЗ.Добавить();
        // Стр.Сумма` → тип колонки. Без этого — wildcard-свойство
        // `<Имя колонки>: Любое` (Unknown) и присваивание не проверялось.
        if (m.Target is IdentifierExprAst rowVar
            && TryGetColumnType(rowVar.Name, m.Member) is { } knownColumnType)
            return knownColumnType;

        // P2-11: NamedType("СправочникСсылка.X") — self-ref из кэша
        // (внутри BuildXxx) или поле `Ссылка` manager'а. Разворачиваем
        // в RecordType для member lookup.
        if (target is NamedType pnt && PlatformTypeFactory.IsPlatformRefType(pnt.QualifiedName))
        {
            if (PlatformTypeFactory.ResolvePlatformType(pnt.QualifiedName) is { } resolved)
                target = resolved;
        }

        target = EnrichWithMetadata(target);

        // R4: именованный тип прозрачен для доступа к членам — работаем с базовым типом.
        if (target is NamedTagType brandTarget)
        {
            target = EnrichWithMetadata(brandTarget.Base);
        }

        // R7: литеральный тип прозрачен для доступа к членам — база (Строка).
        if (target is LiteralType literalTarget)
            target = EnrichWithMetadata(literalTarget.Base);

        if (target is TypeVarType tv)
        {
            if (tv.Bound is null)
            {
                TypeErrorOrWarn(MemberSpan(m),
                    $"Доступ к члену '{m.Member}' на обобщённом параметре без bound. " +
                    $"Добавьте bound (например, '<{tv.Name}: RecordName>').", DiagnosticCodes.GenericWithoutBound);
                return Type.Unknown;
            }
            target = tv.Bound;
        }

        if (target is UnionType)
        {
            TypeErrorOrWarn(MemberSpan(m),
                $"Доступ к члену '{m.Member}' на union-типе '{target}'. " +
                "Сначала сузьте тип (narrowing через 'ЭтоТипЗнч' " +
                "либо объявите конкретный тип).", DiagnosticCodes.NeedsNarrowing);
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
                    $"или 'Для Каждого ... '.", DiagnosticCodes.InvalidMemberAccess);
                return Type.Unknown;
            }

            TypeErrorOrWarn(MemberSpan(m),
                $"Табличная часть '{tt.Name}' не имеет поля или метода '{m.Member}'.", DiagnosticCodes.UnknownMember);
            return Type.Unknown;
        }

        // P2-15b: ВыборкаИзРезультатаЗапроса<Record> — поля выборки это поля
        // Record-схемы (колонки запроса), плюс методы платформенной выборки
        // (`Выборка.Следующий` без вызова — значение-функция, редко).
        if (target is QuerySelectionType qs)
        {
            var schemaField = qs.Row.GetField(m.Member);
            if (schemaField is not null) return schemaField.Type;

            if (PlatformTypeRegistry.TryGet("ВыборкаИзРезультатаЗапроса", out var qsInfo)
                && qsInfo.Methods.TryGetValue(m.Member, out var qsMethod))
                return qsMethod.Type;

            var qsMsg = $"Выборка запроса (схема '{qs.Row.Name}') не имеет поля '{m.Member}'.";
            if (_strict) Error(MemberSpan(m), qsMsg, DiagnosticCodes.UnknownMember);
            else Warn(MemberSpan(m), qsMsg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
            return Type.Unknown;
        }

        // P2-15i: РезультатЗапроса<Record> — свойства и методы платформенного
        // результата запроса, возврат методов — со схемой (`Выбрать()` → выборка
        // со схемой, `Владелец()` выборки → результат со схемой).
        if (target is QueryResultType queryResult)
            return ResolveSchemaContainerMember(m, QueryResultType.RegistryName,
                t => QuerySchemaMap.MapResult(t, queryResult),
                "Результат запроса", queryResult.Row.Name);

        // P2-15i: дерево значений по группировкам — свойства/методы платформенного
        // ДеревоЗначений; `Строки` — коллекция строк той же схемы, `Скопировать()` —
        // дерево со схемой, `ВыбратьСтроку()` — строка дерева со схемой.
        if (target is TreeValueType tree)
            return ResolveSchemaContainerMember(m, TreeValueType.RegistryName,
                t => QuerySchemaMap.MapTree(t, tree.Row),
                "Дерево значений", tree.Row.Name);

        // P2-15i: коллекция строк дерева — `Добавить()`/`Вставить(i)`/`Получить(i)`
        // дают строку дерева со схемой.
        if (target is TreeRowCollectionType treeRows)
            return ResolveSchemaContainerMember(m, TreeRowCollectionType.RegistryName,
                t => QuerySchemaMap.MapTree(t, treeRows.Row),
                "Коллекция строк дерева значений", treeRows.Row.Name);

        // P2-15i: строка дерева — поля Record-схемы (колонки) плюс реквизиты
        // строки дерева (`Родитель`, `Строки`, `Уровень()`, `Владелец()`).
        if (target is TreeRowType treeRow)
        {
            var treeField = treeRow.Row.GetField(m.Member);
            if (treeField is not null) return treeField.Type;

            // Родитель у корневой строки — Неопределено.
            if (m.Member.Equals("Родитель", StringComparison.OrdinalIgnoreCase))
                return treeRow.ParentType;

            return ResolveSchemaContainerMember(m, TreeRowType.RegistryName,
                t => QuerySchemaMap.MapTree(t, treeRow.Row),
                "Строка дерева значений", treeRow.Row.Name);
        }

        // P2-16c: Метаданные.Справочники.Номенклатура — объект метаданных того вида,
        // которому принадлежит коллекция (см. ResolveMetadataCollectionMember).
        if (target is MetadataCollectionType metaCollection)
            return ResolveMetadataCollectionMember(metaCollection, m);

        if (target is RecordType rt)
        {
            var field = rt.GetField(m.Member);
            if (field is not null) return field.Type;

            var msg = $"Record '{rt.Name}' не имеет поля '{m.Member}'.";
            if (_strict) Error(MemberSpan(m), msg, DiagnosticCodes.UnknownMember);
            else Warn(MemberSpan(m), msg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
            return Type.Unknown;
        }

        // PlatformType: стандартные поля + пользовательские реквизиты.
        // HasUnknownFields — реквизит, известный только из metadata (P2-12):
        // Unknown без диагностики.
        if (target is PlatformType pt)
        {
            var field = pt.GetField(m.Member);
            if (field is not null) return field.Type;

            if (pt.HasUnknownFields) return Type.Unknown;

            var msg = $"Платформенный тип '{pt.Name}' не имеет поля '{m.Member}'.";
            if (_strict) Error(MemberSpan(m), msg, DiagnosticCodes.UnknownMember);
            else Warn(MemberSpan(m), msg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
            return Type.Unknown;
        }

        // Платформенные типы без параметров (Запрос, ТаблицаЗначений, Массив, Структура,
        // КоллекцияКолонокТаблицыЗначений, ...) в системе типов — NamedType/контейнер, а не
        // PlatformType. Их свойства берём из реестра (platform-types.json → `properties`),
        // как это уже сделано для методов в TypeOfCall. Без этого `ТЗ.Колонки` давало
        // Unknown → пустой completion после `ТЗ.Колонки.` и псевдо-unknown в strict-проверках.
        var platformName = NormalizeForPlatformLookup(target);
        if (platformName is not null)
        {
            // P2-16c: `Метаданные.Справочники` — коллекция объектов одного вида.
            // В справке 1С у всех коллекций корня один тип (КоллекцияОбъектовМетаданных
            // с элементами всех видов сразу), поэтому вид восстанавливается по имени
            // корня (MetadataKind.Root): иначе `...Справочники.Номенклатура` не отличить
            // от `...Документы.Номенклатура`.
            if (platformName.Equals(MetadataObjectTypes.ConfigurationTypeName,
                    StringComparison.OrdinalIgnoreCase)
                && MetadataKind.ByRoot(m.Member) is { } collectionKind
                && PlatformTypeRegistry.TryGet(platformName, out var configInfo)
                && configInfo.Properties.ContainsKey(m.Member))
            {
                return new MetadataCollectionType(collectionKind);
            }

            if (PlatformTypeRegistry.TryGet(platformName, out var ptInfo)
                && ptInfo.Properties.TryGetValue(m.Member, out var propertyTypeName))
            {
                return TypeConversion.FromName(propertyTypeName);
            }

            // «Библиотека значений» (БиблиотекаКартинок, ЦветаСтиля, WebЦвета, ...):
            // имя может быть не предопределённым платформой, а взятым из конфигурации
            // (`<CommonPicture>`, `<StyleItem>` в Configuration.xml).
            if (PlatformTypeRegistry.TryGetValueLibrary(platformName, out var library))
                return ResolveValueLibraryMember(library, m);

            // A1: у видов метаданных состав членов закрыт — опечатка `М.НетТакого`
            // диагностируется, а не превращается в молчаливый Unknown.
            ReportUnknownMetadataMember(platformName, m.Member, MemberSpan(m));
        }

        if (target is KeyAndValueType kv)
        {
            if (m.Member.Equals("Ключ", StringComparison.OrdinalIgnoreCase)) return kv.Key;
            if (m.Member.Equals("Значение", StringComparison.OrdinalIgnoreCase)) return kv.Value;
            var msg = $"Тип 'КлючИЗначение' не имеет поля '{m.Member}'.";
            if (_strict) Error(MemberSpan(m), msg, DiagnosticCodes.UnknownMember);
            else Warn(MemberSpan(m), msg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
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
        if (_strict) Error(MemberSpan(m), msg2, DiagnosticCodes.UnknownMember);
        else Warn(MemberSpan(m), msg2 + NonStrictSuffix, DiagnosticCodes.UnknownMember);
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
    /// P2-16c: член коллекции объектов метаданных одного вида
    /// (<c>Метаданные.Справочники.Номенклатура</c>). Состав такой коллекции —
    /// методы платформенной <c>КоллекцияОбъектовМетаданных</c> (<c>Найти</c>,
    /// <c>Получить</c>, <c>Количество</c>, <c>Индекс</c>) плюс имена объектов
    /// конфигурации этого вида, которые известны только из выгрузки
    /// (<see cref="MetadataIndex"/>). Поэтому неизвестное имя диагностируется
    /// только при наличии выгрузки: без неё имя может существовать в конфигурации
    /// (или прийти из расширения) — молчим, как для wildcard-реквизитов (P2-12).
    /// </summary>
    private Type ResolveMetadataCollectionMember(MetadataCollectionType collection, MemberAccessExprAst m)
    {
        var metadata = _projectContext?.Metadata;

        // Имя объекта конфигурации: `Метаданные.Справочники.Номенклатура`.
        if (metadata?.HasEntity(collection.Kind.Kind, m.Member) == true)
            return collection.ElementType;

        // Метод/свойство самой коллекции (без вызова — значение-функция, редко).
        if (PlatformTypeRegistry.TryGet(MetadataCollectionType.RegistryName, out var info))
        {
            if (info.Methods.TryGetValue(m.Member, out var method))
                return method.Type;
            if (info.Properties.TryGetValue(m.Member, out var propertyTypeName))
                return TypeConversion.FromName(propertyTypeName);
        }

        if (metadata is null)
            return collection.ElementType;

        var msg = $"В конфигурации нет {collection.Kind.Genitive} '{m.Member}' "
                + $"(коллекция '{collection.Kind.Root}').";
        if (_strict) Error(MemberSpan(m), msg, DiagnosticCodes.UnknownMember);
        else Warn(MemberSpan(m), msg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
        return collection.ElementType;
    }

    /// <summary>
    /// P2-15i: член контейнера со схемой, описанного в реестре платформы под
    /// непараметризованным именем (<c>РезультатЗапроса</c>,
    /// <c>ДеревоЗначений</c>, <c>СтрокаДереваЗначений</c>,
    /// <c>КоллекцияСтрокДереваЗначений</c>): свойства и методы берутся из реестра,
    /// схема подставляется в их типы (<paramref name="map"/>). Состав членов
    /// платформенного типа закрыт, поэтому неизвестное имя — диагностика.
    /// </summary>
    private Type ResolveSchemaContainerMember(
        MemberAccessExprAst m, string registryName, Func<Type, Type> map,
        string subject, string schemaName)
    {
        if (PlatformTypeRegistry.TryGet(registryName, out var info))
        {
            if (info.Properties.TryGetValue(m.Member, out var propertyTypeName))
                return map(TypeConversion.FromName(propertyTypeName));
            if (info.Methods.TryGetValue(m.Member, out var method))
                return map(method.Type);
        }

        var msg = $"{subject} (схема '{schemaName}') не имеет поля '{m.Member}'.";
        if (_strict) Error(MemberSpan(m), msg, DiagnosticCodes.UnknownMember);
        else Warn(MemberSpan(m), msg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
        return Type.Unknown;
    }

    /// <summary>
    /// A1/P2-16c: неизвестный член вида метаданных (<c>М.НетТакого</c>), базового
    /// типа <c>ОбъектМетаданных</c> или корня <c>Метаданные</c> — диагностика.
    /// У прочих <c>NamedType</c> из реестра (<c>Запрос</c>, <c>Массив</c>,
    /// <c>Структура</c>) состав открыт (реквизиты конфигурации, произвольные ключи),
    /// поэтому там неизвестный член по-прежнему молчит; у вида метаданных он закрыт:
    /// члены берутся из справки 1С, а вид, который их не имеет, — это опечатка или
    /// неверный вид. У корня так же закрыт состав коллекций: <c>Метаданные.Справочник</c>
    /// вместо <c>Метаданные.Справочники</c> — опечатка, а не динамика.
    ///
    /// Для базового <c>ОбъектМетаданных</c> членов ещё меньше — только общие для
    /// видов, поэтому подсказка отсылает к сужению типа.
    /// </summary>
    private void ReportUnknownMetadataMember(string platformName, string member, SourceSpan span)
    {
        var isBase = MetadataObjectTypes.IsBase(platformName);
        var isConfig = platformName.Equals(
            MetadataObjectTypes.ConfigurationTypeName, StringComparison.OrdinalIgnoreCase);
        if (!isBase && !isConfig && !MetadataObjectTypes.TryGetKind(platformName, out _))
            return;

        var msg = platformName switch
        {
            _ when isBase =>
                $"Тип '{MetadataObjectTypes.BaseName}' не имеет члена '{member}': "
                + "у него только члены, общие для всех видов. Уточните вид аннотацией "
                + $"(например, '{MetadataObjectTypes.BaseName}.Справочник').",
            _ when isConfig =>
                $"У 'Метаданные' нет коллекции '{member}': имена коллекций — как в справке 1С "
                + "('Справочники', 'Документы', 'РегистрыСведений', ...).",
            _ => $"Вид метаданных '{platformName}' не имеет члена '{member}'.",
        };

        if (_strict) Error(span, msg, DiagnosticCodes.UnknownMember);
        else Warn(span, msg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
    }

    /// <summary>
    /// Обращение к значению «библиотеки значений» (<c>БиблиотекаКартинок</c>,
    /// <c>ЦветаСтиля</c>, <c>WebЦвета</c>), имени которого нет среди предопределённых
    /// платформой. Тип значения фиксирован: <c>Картинка</c>, <c>Цвет</c>, <c>Строка</c>.
    ///
    /// Библиотека с именами из конфигурации (<c>MetadataKind</c> — <c>CommonPicture</c>
    /// или <c>StyleItem</c>) — набор открыт: имена приходят из метаданных (и расширений),
    /// поэтому неизвестное имя не диагностируем. Закрытая платформой библиотека
    /// (<c>WebЦвета</c>, <c>Символы</c>) — полный список имён известен, неизвестное
    /// имя диагностируется так же, как неизвестное значение перечисления.
    /// </summary>
    private Type ResolveValueLibraryMember(ValueLibraryInfo library, MemberAccessExprAst m)
    {
        if (library.MetadataKind is null)
            TypeErrorOrWarn(MemberSpan(m),
                $"Библиотека значений '{library.Name}' не имеет значения '{m.Member}'.", DiagnosticCodes.UnknownMember);
        return TypeConversion.FromName(library.ValueType);
    }

    // ───────────── Index access ─────────────

    private Type TypeOfIndex(IndexAccessExprAst ix, Scope scope)
    {
        var target = TypeOf(ix.Target, scope);
        // R3: кортеж — тип элемента по литеральному индексу (`Т[0]`).
        if (target is TupleType tuple) return TypeOfTupleIndex(tuple, ix, scope);
        if (target is ArrayType at) return at.Element;
        // P2-12b: TS[i] → тип строки.
        if (target is TableType tt) return tt.RowType;
        // P2-15a: ТЗ[i] на ТаблицаЗначений<Record> → строка-схема (Record).
        if (target is ValueTableType vt) return vt.Row;
        // P2-15b: ВыборкаИзРезультатаЗапроса<Record>[i] → строка-схема
        // (доступ по индексу у выборки есть в platform-types.json → indexAccess).
        if (target is QuerySelectionType qst) return qst.Row;
        // P2-15i: Дерево.Строки[i] → строка дерева со схемой. У самой строки
        // дерева индекс даёт значение колонки (порядок колонок схемой не задан) —
        // остаётся «Любое».
        if (target is TreeRowCollectionType treeRowsIndex) return treeRowsIndex.ElementType;
        // P2-16c: Метаданные.Справочники[i] → объект метаданных этого вида
        // (indexAccess у КоллекцияОбъектовМетаданных есть в platform-types.json).
        if (target is MetadataCollectionType metaCollectionIndex) return metaCollectionIndex.ElementType;
        if (target is UnionType)
        {
            TypeErrorOrWarn(ix.Span,
                $"Индексация union-типа '{target}'. " +
                "Сначала сузьте тип (narrowing через 'ЭтоТипЗнч' " +
                "либо объявите конкретный тип).", DiagnosticCodes.NeedsNarrowing);
        }
        return Type.Unknown;
    }

    /// <summary>
    /// R3: <c>Кортеж&lt;A, B&gt;[0]</c>. Литеральный индекс даёт точный тип
    /// элемента и проверяется на диапазон; не-литеральный — динамика (в рантайме
    /// это обычный Массив), кроме случая, когда все элементы одного типа.
    /// </summary>
    private Type TypeOfTupleIndex(TupleType tuple, IndexAccessExprAst ix, Scope scope)
    {
        if (ix.Index is LiteralExprAst { Kind: LiteralKind.Number } lit
            && int.TryParse(lit.Value?.ToString(), out var index))
        {
            if (index < 0 || index >= tuple.Arity)
            {
                TypeErrorOrWarn(ix.Span,
                    $"Индекс {index} вне диапазона кортежа '{tuple}': элементов {tuple.Arity}.", DiagnosticCodes.InvalidIndex);
                return Type.Unknown;
            }
            return tuple.Elements[index];
        }

        TypeOf(ix.Index, scope);
        return tuple.Elements.Distinct().Count() == 1 ? tuple.Elements[0] : Type.Unknown;
    }

    // ───────────── Calls ─────────────

    private Type TypeOfCall(CallExprAst c, Scope scope)
    {
        // Trailing dot (`Модуль.`, `X.`, `X.Поле.`) — incompleteAccess (P4-21a):
        // синтетический вызов без аргументов. Это не вызов, а недописанное
        // обращение: в BSL после точки обязано идти имя, поэтому диагностируем
        // (Error в любом режиме — как синтаксическая неполнота, а не
        // несовпадение типов). Тип — тип базы, чтобы не каскадить; ложных
        // «функция не найдена»/«must be created via Новый» при этом нет.
        if (c.Incomplete)
        {
            const string message = "Незавершённое обращение: после '.' ожидается имя члена.";
            if (!_diagnostics.Any(d => d.Span == c.Span && d.Message == message))
                Error(c.Span, message, DiagnosticCodes.InvalidDeclaration);
            return TypeOf(c.Target, scope);
        }

        // P2-8: мутаторы колонок таблицы значений (`ТЗ.Колонки.Добавить(...)`) —
        // регистрируем тип колонки по `ОписаниеТипов` (аналог P4-9 для массивов).
        RecordTableColumnHint(c, scope);
        // Таблица значений, переданная в вызов, может быть изменена изнутри
        // (колонки добавит вызываемая функция) — полнота набора снимается.
        MarkTablesEscaped(c.Arguments);

        // Record нельзя вызывать как функцию — только через `Новый`.
        // P1-6: Records — отдельное пространство имён, поэтому сначала ищем
        // значение (переменную/метод модуля): `X(...)` при одноимённых
        // `Функция X()` и `Рекорд X` — это вызов функции, а не ошибка.
        if (c.Target is IdentifierExprAst recId
            && LookupVariable(scope, recId.Name) is null
            && LookupFunction(scope, recId.Name) is null
            && ResolveRecordType(recId.Name, scope) is not null)
        {
            Error(c.Span,
                $"Record '{recId.Name}' создаётся только через 'Новый {recId.Name}(...)', " +
                "а не вызовом как функции.", DiagnosticCodes.NotARecord);
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        // 1. Интринсики
        if (c.Target is IdentifierExprAst intrId
            && IntrinsicRegistry.TryGet(intrId.Name, out var kind))
            return TypeOfIntrinsicCall(kind, c, scope);

        // 2. Cross-module: Модуль.Функция(args) — модуль из манифеста
        //    (обычный или external-декларация), если имя не затенено локальной
        //    переменной. Импортов в языке нет: видимость — по манифесту.
        if (c.Target is MemberAccessExprAst crossModule
            && crossModule.Target is IdentifierExprAst moduleId
            && IsProjectModuleName(moduleId.Name, scope))
            return HandleCrossModuleCall(moduleId.Name, crossModule.Member, c, scope);

        // 3. Платформенные функции 1С (СтрДлина, СтрШаблон, Год, ...)
        // Локальные функции выигрывают (проверены выше).
        if (c.Target is IdentifierExprAst platId
            && scope.Lookup(platId.Name) is null
            && PlatformFunctionRegistry.TryGet(platId.Name, out var pf))
        {
            // P3-22: у СтрШаблон плейсхолдеры %1…%10 — больше 10 подстановок
            // (в т.ч. из интерполированной строки `f"…"`) 1С не подставит.
            if ((platId.Name.Equals("СтрШаблон", StringComparison.OrdinalIgnoreCase)
                 || platId.Name.Equals("StrTemplate", StringComparison.OrdinalIgnoreCase))
                && c.Arguments.Count > TemplateMaxArgs + 1)
            {
                Error(c.Span,
                    $"В 'СтрШаблон' {c.Arguments.Count - 1} параметров, а плейсхолдеров " +
                    $"%1…%{TemplateMaxArgs} не больше {TemplateMaxArgs}: лишние не подставятся.", DiagnosticCodes.WrongArgCount);
            }
            return CheckFunctionCallArgs(pf.Type, c.Arguments, scope, c.Span,
                variadic: pf.Variadic, platform: PlatformCallInfo.From(pf));
        }

        // 4. Метод на объекте: X.M(args), в т.ч. `X?.M(args)` (P3-21): при `?.`
        // объект сужается (снимается `Неопределено`), а «| Неопределено» к
        // результату добавляет TypeOfCallWithSafety по флагу Safe.
        if (c.Target is MemberAccessExprAst m)
        {
            var objType = TypeOf(m.Target, scope);
            if (m.Safe)
            {
                objType = WithoutUndefined(objType);
                // `Неопределено?.М(...)` — вызова нет, результат Неопределено.
                if (objType is PrimitiveType { Kind: PrimitiveKind.Undefined }) return Type.Undefined;
            }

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
                        $"Добавьте bound (например, '<{tv.Name}: RecordName>').", DiagnosticCodes.GenericWithoutBound);
                    return Type.Unknown;
                }
                objType = tv.Bound;
            }

            if (objType is UnionType)
            {
                TypeErrorOrWarn(c.Span,
                    $"Вызов '{m.Member}' на union-типе '{objType}'. " +
                    "Сначала сузьте тип (narrowing через 'ЭтоТипЗнч' — P2-1.5, " +
                    "либо объявите конкретный тип).", DiagnosticCodes.NeedsNarrowing);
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
                        $"или 'Товары[0].{m.Member}'.", DiagnosticCodes.InvalidMemberAccess);
                    foreach (var a in c.Arguments)
                        if (a is not null) TypeOf(a, scope);
                    return Type.Unknown;
                }

                TypeErrorOrWarn(c.Span,
                    $"Табличная часть '{tt.Name}' не имеет метода '{m.Member}'.", DiagnosticCodes.UnknownMember);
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
                    Error(c.Span, $"Поле '{m.Member}' — не функция, его нельзя вызвать.", DiagnosticCodes.NotCallable);
                    return Type.Unknown;
                }

                var msg = $"Record '{rt.Name}' не имеет члена '{m.Member}'.";
                if (_strict) Error(c.Span, msg, DiagnosticCodes.UnknownMember);
                else Warn(c.Span, msg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            // PlatformType: стандартный метод платформы (не Record-сахар).
            if (objType is PlatformType platform)
            {
                var methodType = platform.GetMethod(m.Member);
                if (methodType is not null)
                    // P2-12: результат — тоже платформенный тип (`Обработки.X.Создать()`
                    // → `ОбработкаОбъект.X`), поэтому обогащаем его метаданными:
                    // `Обработки.X.Создать().Реквизит` типизирован.
                    return EnrichWithMetadata(
                        CheckFunctionCallArgs(methodType, c.Arguments, scope, c.Span,
                            platform: platform.GetMethodInfo(m.Member) is { } methodInfo
                                ? PlatformCallInfo.From(methodInfo)
                                : null));

                if (platform.GetField(m.Member) is not null)
                {
                    Error(c.Span, $"Поле '{m.Member}' не является функцией и не может быть вызвано.", DiagnosticCodes.NotCallable);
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
                if (_strict) Error(c.Span, msg, DiagnosticCodes.UnknownMember);
                else Warn(c.Span, msg + NonStrictSuffix, DiagnosticCodes.UnknownMember);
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
                    // Незаполненный плейсхолдер (`Массив`/`Соответствие` без параметров)
                    // → «Любое»: иначе `$Element` утекал в диагностики
                    // («Нельзя присвоить '$Element' в 'Number'»).
                    var subst = new Dictionary<string, Type>(StringComparer.Ordinal)
                    {
                        ["$Element"] = Type.Unknown,
                        ["$Key"] = Type.Unknown,
                        ["$Value"] = Type.Unknown,
                    };
                    if (objType is ArrayType at) subst["$Element"] = at.Element;
                    else if (objType is MapType mt) { subst["$Key"] = mt.Key; subst["$Value"] = mt.Value; }
                    fnType = (FunctionType)TypeUnifier.Substitute(fnType, subst);
                }

                // P2-15a: у ТаблицаЗначений<Record> строка и сама таблица — по
                // схеме: Добавить()/Вставить(i)/Получить(i)/Найти(...) → Row,
                // Скопировать()/СкопироватьКолонки() → та же схема.
                if (objType is ValueTableType schemaTable)
                    fnType = SubstituteValueTableSchema(fnType, schemaTable);

                // P2-15b: то же для выборки запроса — `Выбрать()` возвращает
                // выборку с той же Record-схемой.
                if (objType is QuerySelectionType schemaSelection)
                    fnType = SubstituteQuerySelectionSchema(fnType, schemaSelection);

                // P2-15i: у РезультатЗапроса<Record> `Выбрать()` отдаёт выборку со
                // схемой, `Выгрузить()` — таблицу или дерево (по виду обхода).
                if (objType is QueryResultType schemaResult)
                    fnType = SubstituteQueryResultSchema(
                        fnType, schemaResult, m.Member, c.Arguments);

                // P2-15i: дерево значений, его строка и коллекция строк — та же
                // схема в возврате (`Скопировать()`, `Добавить()`, `Владелец()`,
                // `ВыбратьСтроку()`).
                if (TreeSchemaRowOf(objType) is { } treeSchemaRow)
                    fnType = QuerySchemaMap.MapTree(fnType, treeSchemaRow);

                // P2-16c: у коллекции метаданных одного вида `Получить(i)`/`Найти(Имя)`
                // возвращают элемент этого вида, а не union всех видов.
                if (objType is MetadataCollectionType metaCollection)
                    fnType = SubstituteMetadataCollectionElement(fnType, metaCollection);

                return CheckFunctionCallArgs(fnType, c.Arguments, scope, c.Span,
                    overloads: platformMethod.Signatures.Count > 1 ? platformMethod.Signatures : null);
            }

            // A1: вызов несуществующего метода вида метаданных — ошибка.
            if (platformName is not null)
                ReportUnknownMetadataMember(platformName, m.Member, c.Span);

            var hasLambdaArg = HasLambdaArg(c);

            if (objType is StructType st)
            {
                if (st.Fields.TryGetValue(m.Member, out var fieldType))
                {
                    if (fieldType is FunctionType ft)
                        return CheckFunctionCallArgs(ft, c.Arguments, scope, c.Span);
                    Error(c.Span,
                        $"Поле '{m.Member}' не является функцией и не может быть вызвано.", DiagnosticCodes.NotCallable);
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
                        "Межмодульная функция высшего порядка не поддерживается в single-file компиляции. " +
                        "Если '{m.Member}' — интринсик или локальная HoF, используйте " +
                        "прямой вызов 'Метод(Объект, ...)'.", DiagnosticCodes.UnsupportedFeature);
                }
                else
                {
                    TypeErrorOrWarn(c.Span,
                        $"Структура не имеет метода '{m.Member}'. " +
                        "Объявите переменную как 'Перем X: Структура' для динамического доступа.", DiagnosticCodes.UnknownMember);
                }
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            if (hasLambdaArg)
            {
                TypeErrorOrWarn(c.Span,
                    $"Лямбда передана в '{m.Member}' на объекте типа '{objType}'. " +
                    "Межмодульная функция высшего порядка не поддерживается в single-file компиляции. " +
                    "Если '{m.Member}' — интринсик или локальная HoF, используйте " +
                    "прямой вызов 'Метод(Объект, ...)'.", DiagnosticCodes.UnsupportedFeature);
                foreach (var a in c.Arguments)
                    if (a is not null) TypeOf(a, scope);
                return Type.Unknown;
            }

            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        // 4.9. P2-13: вызов функции/процедуры, имя которой не резолвится ни в
        // scope, ни в импортах (cross-module), ни в платформенных функциях.
        // В 1С — runtime error «Процедура или функция не найдена».
        if (c.Target is IdentifierExprAst unknownFn
            && scope.Lookup(unknownFn.Name) is null
            && !PlatformTypeRegistry.IsKnownGlobalName(unknownFn.Name))
        {
            var fnMsg = $"Функция или процедура '{unknownFn.Name}' не найдена.";
            if (!_diagnostics.Any(d => d.Span == c.Span
                    && d.Message.StartsWith(fnMsg, StringComparison.Ordinal)))
                TypeErrorOrWarn(c.Span, fnMsg, DiagnosticCodes.UndefinedName);
            foreach (var a in c.Arguments)
                if (a is not null) TypeOf(a, scope);
            return Type.Unknown;
        }

        // 5. Прочие targets (лямбда, и т.п.)
        // P4-25: переменная с именем функции модуля (`Р = Р(...)`) вызов не
        // перехватывает — в 1С `Р(...)` всегда вызов метода (функций как значений
        // нет). Переменная с типом-функцией (лямбда) — перехватывает, её и зовём.
        if (c.Target is IdentifierExprAst calleeId
            && scope.Lookup(calleeId.Name)?.Type is not FunctionType
            && LookupFunction(scope, calleeId.Name)?.Type is FunctionType moduleFn)
        {
            _typeTable[c.Target.Span] = moduleFn;   // hover на имени вызова
            return CheckFunctionCallArgs(moduleFn, c.Arguments, scope, c.Span);
        }

        var targetType = TypeOf(c.Target, scope);
        // R1: `Ф(5)` где Ф — значение функционального типа: запоминаем span, чтобы
        // lowering переписал вызов в __typedbsl_invoke (в т.ч. когда тип выведен,
        // а не аннотирован: `Ф = А[0]`, `Ф = Фабрика(5)`). Имя функции модуля
        // (`Значение(5)`) — символ вида Function: это обычный вызов.
        if (c.Target is IdentifierExprAst valueCallee
            && targetType is FunctionType
            && scope.Lookup(valueCallee.Name)?.Kind is SymbolKind.Variable or SymbolKind.Parameter)
            _functionalCallTargets.Add(valueCallee.Span);
        if (targetType is not FunctionType targetFn)
        {
            foreach (var arg in c.Arguments)
                if (arg is not null) TypeOf(arg, scope);
            return Type.Unknown;
        }
        return CheckFunctionCallArgs(targetFn, c.Arguments, scope, c.Span);
    }

    /// <param name="platform">
    /// Сведения о платформенной сигнатуре из справки 1С (<c>platform-functions.json</c>,
    /// <c>platform-types.json</c>): имена/необязательность параметров и готовая
    /// строка сигнатуры. <c>null</c> — вызов пользовательской функции/метода (или
    /// метода Record'а). Нужны для двух вещей: подсказка с сигнатурой в ошибке типа
    /// аргумента (T-7) и правило «<c>Неопределено</c> в необязательном параметре
    /// платформы допустимо» (T-11).
    /// </param>
    /// <param name="overloads">
    /// Варианты перегруженной платформенной сигнатуры (P2-7h) — для вызовов, у
    /// которых нет <paramref name="platform"/>-сведений (методы из реестра
    /// <c>platform-types.json</c>). <c>null</c> — брать из
    /// <see cref="PlatformCallInfo.Overloads"/>.
    /// </param>
    private Type CheckFunctionCallArgs(
        FunctionType ft,
        IReadOnlyList<ExprAst?> args,
        Scope scope,
        SourceSpan callSpan,
        bool variadic = false,
        PlatformCallInfo? platform = null,
        IReadOnlyList<PlatformSignature>? overloads = null)
    {
        // P2-7h: перегруженная платформенная сигнатура (`Дата("20240101")` и
        // `Дата(2024, 1, 1)`). Вариант выбирается по числу и типам аргументов;
        // типы считаются один раз (как в `CheckConstructorArgs`) и дальше
        // переиспользуются — второй проход по аргументам дал бы дубли диагностик.
        IReadOnlyList<Type?>? argTypes = null;
        if ((overloads ?? platform?.Overloads) is { Count: > 1 } alternatives)
        {
            var types = new Type?[args.Count];
            for (var i = 0; i < args.Count; i++)
                if (args[i] is { } a) types[i] = TypeOf(a, scope);
            argTypes = types;

            var picked = PlatformOverloads.Pick(alternatives, types);
            var primary = platform?.Signature ?? alternatives[0].Signature;
            if (!string.Equals(picked.Signature, primary, StringComparison.Ordinal))
            {
                ft = new FunctionType(
                    picked.Params.Select(p => p.Type).ToArray(), ft.Return,
                    PlatformParameters.CountTrailingOptional(picked.Params));
                variadic = picked.Params.Count > 0 && picked.Params[^1].IsVariadic;
                if (platform is not null)
                    platform = platform with { Params = picked.Params, Signature = picked.Signature };
            }
        }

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
                            $"Параметр {i + 1} не может быть пропущен — нет значения по умолчанию.", DiagnosticCodes.MissingArgument);
                    continue;
                }

                Type argExpected;
                if (i < ft.Parameters.Count)
                    argExpected = ft.Parameters[i];
                else if (variadic && ft.Parameters.Count > 0)
                    argExpected = ft.Parameters[ft.Parameters.Count - 1];
                else
                    continue;   // extras ignored for non-variadic

                var argActual = argTypes is not null
                    ? argTypes[i]!
                    : TypeOf(arg, scope, argExpected);
                // T-11: «Неопределено» в необязательном параметре платформы — норма.
                if (IsUndefinedInPlatformOptional(argActual, i, platform)) continue;
                if (!TypeCompat.IsCompatible(argExpected, argActual))
                    TypeErrorOrWarn(arg.Span, WithPlatformSignature(
                        $"Аргумент {i + 1}: ожидается '{argExpected}', получено '{argActual}'.", platform), DiagnosticCodes.TypeMismatch);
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
                        $"Параметр {i + 1} не может быть пропущен — нет значения по умолчанию.", DiagnosticCodes.MissingArgument);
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

            // T-11: «Неопределено» в необязательном параметре платформы — норма.
            if (IsUndefinedInPlatformOptional(argActual, i, platform)) continue;

            if (TypeUnifier.TryUnifyInto(subst, argPattern, argActual))
                continue;

            // Откладываем union-параметры — попробуем после остальных.
            if (argPattern is UnionType)
            {
                deferred.Add((i, arg, argPattern));
                continue;
            }

            TypeErrorOrWarn(arg.Span, WithPlatformSignature(
                $"Аргумент {i + 1}: тип '{argActual}' не соответствует " +
                $"обобщённому параметру '{argPattern}'.", platform), DiagnosticCodes.TypeMismatch);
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
                ? $"Аргумент {i + 1}: не удаётся вывести тип из '{argActual}' — " +
                  $"union '{argPattern}' содержит несколько обобщённых параметров. " +
                  "Укажите их явно или измените сигнатуру."
                : $"Аргумент {i + 1}: тип '{argActual}' не соответствует " +
                  $"обобщённому параметру '{argPattern}'.";
            TypeErrorOrWarn(arg.Span, WithPlatformSignature(message, platform), DiagnosticCodes.TypeMismatch);
        }

        return TypeUnifier.Substitute(ft.Return, subst);
    }

    /// <summary>
    /// T-11: <c>Неопределено</c> в необязательном параметре платформенной
    /// сигнатуры — допустимый аргумент. В 1С так передают «не задано»:
    /// <c>ЗаписьЖурналаРегистрации("SL.Журнал", Важность, Неопределено,
    /// Неопределено, Комментарий)</c>. Для пользовательских функций правило не
    /// действует: там у параметра есть объявленный тип
    /// (<c>Функция Ф(А: Строка = "")</c> — <c>Неопределено</c> в <c>А</c>
    /// по-прежнему ошибка).
    /// </summary>
    private static bool IsUndefinedInPlatformOptional(Type argType, int index, PlatformCallInfo? platform)
    {
        if (platform is null || argType != Type.Undefined) return false;
        if (index >= platform.Params.Count) return false;
        return platform.Params[index].IsOptional;
    }

    /// <summary>
    /// T-7: к ошибке типа аргумента платформенного вызова добавляется сигнатура
    /// из справки 1С с именами параметров. Без неё
    /// «Аргумент 3: ожидается 'НаправлениеПоиска', получено 'Число'» не подсказывает,
    /// что начальная позиция — это 4-й параметр:
    /// <c>СтрНайти(Строка: Строка, ПодстрокаПоиска: Строка, НаправлениеПоиска:
    /// НаправлениеПоиска = СНачала, НачальнаяПозиция: Число = Неопределено,
    /// НомерВхождения: Число = 1): Число</c>.
    /// </summary>
    private static string WithPlatformSignature(string message, PlatformCallInfo? platform)
        => platform is null ? message : $"{message} Сигнатура: {platform.Signature}.";

    private Type TypeOfIntrinsicCall(IntrinsicKind kind, CallExprAst c, Scope scope)
    {
        // P2-3b: коллекция — не только `Массив<T>`, но и `Соответствие<K, V>`.
        // Тип элемента — тот же, что даёт `Для Каждого` по этой коллекции
        // (для карты — `КлючИЗначение{K, V}`), поэтому лямбда типизируется
        // без ручных аннотаций: `П.Ключ`, `П.Значение`.
        // Результат `Преобразовать`/`Фильтр` — всегда `Массив`: и inline-, и
        // runtime-хелперы кодогенератора собирают `Новый Массив` (типов в
        // кодогенераторе нет by design), поэтому тип карты не сохраняется —
        // `Фильтр(М, …)` даёт `Массив<КлючИЗначение{K, V}>`.
        var collectionType = c.Arguments.Count > 0 && c.Arguments[0] is { } arrArg
            ? TypeOf(arrArg, scope) : Type.Unknown;
        var elementType = collectionType switch
        {
            ArrayType at => at.Element,
            MapType mt => mt.ElementType,
            _ => Type.Unknown,
        };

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
                            $"Предикат Фильтр должен возвращать Булево, получено '{ft.Return}'", DiagnosticCodes.TypeMismatch);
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
                            $"Функция Свернуть должна возвращать '{initType}', получено '{ft.Return}'", DiagnosticCodes.TypeMismatch);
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
                            $"получено '{ft.Return}'", DiagnosticCodes.TypeMismatch);

                    return Type.Undefined;
                }
            case IntrinsicKind.EtoTipZnch:
                {
                    // Argument 1: любое выражение
                    if (c.Arguments.Count >= 1 && c.Arguments[0] is { } objArg)
                        TypeOf(objArg, scope);

                    // Argument 2: identifier Record'а (`Point`), квалифицированный
                    // Record (`A.Point`) ИЛИ строковое выражение
                    if (c.Arguments.Count >= 2 && c.Arguments[1] is { } nameArg)
                    {
                        if (nameArg is IdentifierExprAst id)
                        {
                            var rt = ResolveRecordType(id.Name, scope);
                            if (rt is null)
                            {
                                // P-2: union-алиас — не «неизвестное имя»: в рантайме
                                // у альтернатив разные маркеры типа, одной проверкой
                                // не обойтись. Проверяйте альтернативы по отдельности.
                                if (IsAliasTypeName(id.Name))
                                    Error(id.Span,
                                        $"Аргумент 2: '{id.Name}' — алиас типа, а не Record. " +
                                        "ЭтоТипЗнч проверяет конкретный Record — перечислите " +
                                        "альтернативы алиаса через 'Или' " +
                                        "(ЭтоТипЗнч(X, A) Или ЭтоТипЗнч(X, B)).", DiagnosticCodes.NotARecord);
                                // Платформенный тип (в том числе примитив) — не Record:
                                // у него нет маркера __typedbsl_type, поэтому ЭтоТипЗнч
                                // для него бессмыслен. Подсказываем рабочую форму.
                                else if (TypeConversion.FromName(id.Name) is PrimitiveType
                                    || PlatformTypeRegistry.TryGet(id.Name, out _))
                                    Error(id.Span,
                                        $"Аргумент 2: '{id.Name}' — платформенный тип, а не Record. " +
                                        "ЭтоТипЗнч проверяет только Record'ы (по маркеру типа " +
                                        "в структуре). Для платформенных типов используйте " +
                                        $"ТипЗнч(X) = Тип(\"{id.Name}\") — такую проверку " +
                                        "компилятор понимает как сужение (narrowing).", DiagnosticCodes.NotARecord);
                                else
                                    Error(id.Span,
                                        $"Аргумент 2: неизвестное имя '{id.Name}'. " +
                                        "Ожидается имя Record'а или строковый литерал.", DiagnosticCodes.TypeMismatch);
                            }
                            else
                            {
                                // Cross-module: имя "A.Point", текущий модуль ≠ "A" —
                                // RecordResolvePass перепишет identifier в литерал "A.Point"
                                RecordCrossModuleEtoTipZnch(id.Span, rt);
                                // Local — codegen EmitEtoTipZnch сам развернёт в литерал через _recordNames
                            }
                        }
                        else if (nameArg is MemberAccessExprAst ma
                            && ResolveTypeArg(ma, scope) is { } qualifiedRt)
                        {
                            // Квалифицированный cross-module Record (`A.Point`):
                            // аргумент должен стать литералом "A.Point" — иначе
                            // codegen эмитит `A.Point` как выражение (невалидный BSL).
                            RecordCrossModuleEtoTipZnch(ma.Span, qualifiedRt);
                        }
                        else
                        {
                            // Не имя Record'а — проверяем как выражение строкового типа
                            var argType = TypeOf(nameArg, scope, Type.String);
                            if (!TypeCompat.IsCompatible(Type.String, argType))
                            {
                                // Частая ошибка: `ЭтоТипЗнч(X, Тип("Массив"))` — во второй
                                // аргумент передают объект Тип. Указываем рабочую форму.
                                var hint = nameArg is CallExprAst
                                    { Target: IdentifierExprAst { Name: "Тип" or "Type" } }
                                    ? " Второй аргумент — имя Record'а; для платформенных " +
                                      "типов пишите 'ТипЗнч(X) = Тип(\"Массив\")' " +
                                      "(такую проверку компилятор понимает как сужение)."
                                    : "";
                                TypeErrorOrWarn(nameArg.Span,
                                    $"Аргумент 2: ожидается 'Строка' или имя Record'а, " +
                                    $"получено '{argType}'.{hint}", DiagnosticCodes.TypeMismatch);
                            }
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

        // P3-21: `А ?? Б` — значение по умолчанию: результат — сужение левой
        // части (без `Неопределено`) плюс правый операнд. Работает для любых
        // типов: `Неопределено` — штатное значение, а не ошибка типизации.
        if (b.Op == BinaryOp.Coalesce)
            return CoalesceType(l, r);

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
                "или не используйте операцию в generic-функции.", DiagnosticCodes.GenericWithoutBound);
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
            // P2-18: арифметика дат — `Дата + Число` и `Число + Дата` → Дата
            // (в 1С это обычный код: `ДатаОкончания = ДатаНачала + 3600`).
            if (IsDateArithmetic(lEff, rEff)) return Type.Date;
            if (lEff is PrimitiveType { Kind: PrimitiveKind.String }
                || rEff is PrimitiveType { Kind: PrimitiveKind.String })
                return Type.String;
            // P2-18: `Дата + Дата` — не число и не дата (в 1С падает в
            // рантайме). Раньше выражение молча деградировало в «Любое».
            if (IsDate(lEff) && IsDate(rEff))
            {
                Error(b.Span,
                    $"Оператор '+' не применим к двум датам: '{lEff}' и '{rEff}'. " +
                    "К дате прибавляется число секунд, разность дат — оператор '-'.", DiagnosticCodes.InvalidOperands);
                return Type.Unknown;
            }

            // TypeVar с bound, несовместимым с арифметикой (например, T: Point + 1).
            // Для non-TypeVar оставляем permissive-поведение (Unknown) — как было.
            if (l is TypeVarType || r is TypeVarType)
            {
                Error(b.Span,
                    $"Оператор '+' требует операнды Число или Строка, " +
                    $"получено '{lEff}' и '{rEff}'.", DiagnosticCodes.InvalidOperands);
            }
            return Type.Unknown;
        }

        if (lEff is UnknownType || rEff is UnknownType) return Type.Unknown;
        if (lEff is PrimitiveType { Kind: PrimitiveKind.Number }
            && rEff is PrimitiveType { Kind: PrimitiveKind.Number })
            return Type.Number;
        // P2-18: `Дата - Число` → Дата (сдвиг на секунды), `Дата - Дата` → Число
        // (разница в секундах). `Число - Дата`, `Дата - Булево` и прочее — ошибка.
        if (IsDate(lEff) && IsNumber(rEff)) return Type.Date;
        if (IsDate(lEff) && IsDate(rEff)) return Type.Number;
        Error(b.Span, $"Оператор '{b.Op}' требует операнды Число, " +
                      $"получено '{lEff}' и '{rEff}'.", DiagnosticCodes.InvalidOperands);
        return Type.Unknown;
    }

    /// <summary>
    /// P2-18: арифметика дат — <c>Дата + Число</c>, <c>Число + Дата</c>,
    /// <c>Дата - Число</c> → <c>Дата</c> (число — секунды, как в 1С).
    /// </summary>
    private static bool IsDateArithmetic(Type left, Type right)
        => IsDate(left) && IsNumber(right) || IsNumber(left) && IsDate(right);

    private static bool IsDate(Type t) => t is PrimitiveType { Kind: PrimitiveKind.Date };

    private static bool IsNumber(Type t) => t is PrimitiveType { Kind: PrimitiveKind.Number };

    /// <summary>
    /// Тип <c>А ?? Б</c> (P3-21): левая часть без <c>Неопределено</c> плюс
    /// правый операнд. <c>Число | Неопределено ?? 0</c> → <c>Число</c>,
    /// <c>Строка | Неопределено ?? "—"</c> → <c>Строка</c>,
    /// <c>Неопределено ?? "—"</c> → <c>Строка</c>. Проверяется только
    /// <c>Неопределено</c> (не <c>Null</c> — он в 1С отдельное значение).
    /// <c>Unknown</c> с любой стороны — <c>Unknown</c> (типизация затухает).
    /// </summary>
    private static Type CoalesceType(Type left, Type right)
    {
        if (left is UnknownType || right is UnknownType) return Type.Unknown;

        var alternatives = new List<Type>();
        if (left is UnionType union)
        {
            foreach (var alternative in union.Alternatives)
            {
                if (alternative is PrimitiveType { Kind: PrimitiveKind.Undefined }) continue;
                alternatives.Add(alternative);
            }
        }
        else if (left is not PrimitiveType { Kind: PrimitiveKind.Undefined })
        {
            alternatives.Add(left);
        }

        if (alternatives.Count == 0) return right;   // `Неопределено ?? Б` → тип Б
        alternatives.Add(right);
        return UnionType.Normalize(alternatives);
    }

    /// <summary>Плейсхолдеров у <c>СтрШаблон</c> — <c>%1…%10</c> (P3-22).</summary>
    private const int TemplateMaxArgs = 10;

    /// <summary>
    /// P3-21: вызов с опциональной цепочкой — <c>X?.М(...)</c>. По флагу
    /// <c>Safe</c> к результату добавляется <c>Неопределено</c>, если <c>X</c>
    /// мог быть <c>Неопределено</c> (сам доступ по суженному типу делает
    /// <see cref="TypeOfCall"/>).
    /// </summary>
    private Type TypeOfCallWithSafety(CallExprAst c, Scope scope)
    {
        var result = TypeOfCall(c, scope);
        if (result is UnknownType) return result;
        if (c.Target is not MemberAccessExprAst { Safe: true } safeTarget) return result;

        var raw = TryGetType(safeTarget.Target.Span);
        if (raw is null || !IsCompatible(raw, Type.Undefined)) return result;
        return UnionType.Normalize(new[] { result, Type.Undefined });
    }

    /// <summary>
    /// Тип без <c>Неопределено</c>: у union убирается альтернатива
    /// <c>Неопределено</c> (<c>Число | Неопределено</c> → <c>Число</c>). Если
    /// <c>Неопределено</c> — единственный тип, возвращается
    /// <see cref="Type.Undefined"/> (вызывающий решает, что с ним делать).
    /// </summary>
    private static Type WithoutUndefined(Type type)
    {
        if (type is not UnionType union) return type;

        var alternatives = new List<Type>();
        foreach (var alternative in union.Alternatives)
        {
            if (alternative is PrimitiveType { Kind: PrimitiveKind.Undefined }) continue;
            alternatives.Add(alternative);
        }
        if (alternatives.Count == 0) return Type.Undefined;
        return UnionType.Normalize(alternatives);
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
