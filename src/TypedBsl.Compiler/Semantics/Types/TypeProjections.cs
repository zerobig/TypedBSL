using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// R2: проекции типов — type-level операции над generic-обёрткой и Record'ом.
/// Ориентир — mapped types TypeScript в минимальном объёме: HKT и условных
/// типов в языке нет, поэтому обёртка передаётся ИМЕНЕМ (как имена полей
/// строковыми литералами в <see cref="DerivedRecords"/>), а не выражением типа.
///
/// <list type="bullet">
/// <item><c>Внутри&lt;Обёртка&lt;T&gt;&gt;</c> → <c>T</c>. Единственный способ
/// достать параметр из инстанса: <c>typeof</c> в позиции типа нет, а имя
/// параметра функции к обёртке отношения не имеет
/// (<c>Внутри&lt;Схема&lt;Число&gt;&gt;</c> → <c>Число</c>; работает и для
/// контейнеров: <c>Внутри&lt;Массив&lt;Число&gt;&gt;</c> → <c>Число</c>).</item>
/// <item><c>ПоляВ&lt;Обёртка, Record&gt;</c> → Record с тем же набором полей,
/// но тип каждого поля завёрнут: <c>Имя: Обёртка&lt;Строка&gt;</c>. Поля-записи
/// разворачиваются РЕКУРСИВНО: <c>Адрес: Адрес</c> →
/// <c>Адрес: Обёртка&lt;ПоляВ&lt;Обёртка, Адрес&gt;&gt;</c>. Рекурсия
/// останавливается на повторе имени Record'а в цепочке вложенности
/// (самоссылающиеся Record'ы) и на generic-инстансах (не разворачиваются).</item>
/// </list>
///
/// Результат <c>ПоляВ</c> — номинальный <see cref="RecordType"/> с каноническим
/// именем (<c>ПоляВ&lt;Необязательно, Товар&gt;</c>), как у производных Record'ов:
/// совместимость работает по уже существующим правилам, а с исходным Record'ом
/// результат несовместим (Record'ы номинальны) — это и нужно: «схема с
/// обёрнутыми полями» ≠ «данные».
///
/// Резолв — в <see cref="TypeRefResolver.ResolveNamed"/> (одна точка для всех
/// трёх мест: семантика, семантика с records, символы проекта).
/// </summary>
public static class TypeProjections
{
    public const string FieldsIn = "ПоляВ";
    public const string Inner = "Внутри";

    private static readonly string[] Projections = { FieldsIn, Inner };

    /// <summary>Имя в позиции типа — проекция?</summary>
    public static bool IsProjection(string name)
        => Projections.Any(p => name.Equals(p, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Имя — каноническое имя результата проекции (<c>ПоляВ&lt;...&gt;</c>)?
    /// Схема целиком в имени, поэтому <see cref="RecordType.ToString"/> не
    /// дописывает список полей (как у <see cref="DerivedRecords.IsDerivedName"/>).
    /// </summary>
    public static bool IsProjectionName(string name)
        => name.StartsWith(FieldsIn + "<", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// Строит проекцию. Вызывать только после <see cref="IsProjection"/>.
    /// <paramref name="resolve"/> — резолвер аргумента-типа,
    /// <paramref name="onError"/> — диагностика (severity выбирает вызывающий);
    /// аргументы — span, сообщение, код (<see cref="DiagnosticCodes"/>).
    ///
    /// Возвращает <see cref="Type.Unknown"/> для «Любое» и generic-параметра
    /// (динамика, без диагностики — gradual, как у производных Record'ов).
    /// </summary>
    public static Type Resolve(
        NamedTypeRef named,
        Func<TypeRef, Type> resolve,
        Action<SourceSpan, string, string> onError)
        => named.Name.ToString().Equals(Inner, StringComparison.OrdinalIgnoreCase)
            ? ResolveInner(named, resolve, onError)
            : ResolveFieldsIn(named, resolve, onError);

    // ───────────── Внутри<Обёртка<T>> ─────────────

    private static Type ResolveInner(
        NamedTypeRef named,
        Func<TypeRef, Type> resolve,
        Action<SourceSpan, string, string> onError)
    {
        var args = named.TypeArgsOrEmpty;
        if (args.Count != 1)
        {
            onError(named.Span,
                $"'Внутри' требует ровно один аргумент: Внутри<Обёртка<T>> (передано: {args.Count}).",
                DiagnosticCodes.WrongArgCount);
            return Type.Unknown;
        }

        var argType = resolve(args[0]);
        switch (argType)
        {
            case UnknownType or TypeVarType:
                return Type.Unknown;                      // динамика
            case RecordType { TypeArgs: { Count: 1 } typeArgs }:
                return typeArgs[0];
            case ArrayType at:
                return at.Element;
            case RecordType { IsGeneric: true, TypeArgs: null }:
                // Сырая схема обёртки без аргументов — параметр не выбран.
                return Type.Unknown;
            default:
                onError(args[0].Span,
                    "'Внутри' применимо к типу с одним параметром типа " +
                    $"(например, Внутри<Схема<Число>>), а не к '{argType}'.",
                    DiagnosticCodes.TypeMismatch);
                return Type.Unknown;
        }
    }

    // ───────────── ПоляВ<Обёртка, Record> ─────────────

    private static Type ResolveFieldsIn(
        NamedTypeRef named,
        Func<TypeRef, Type> resolve,
        Action<SourceSpan, string, string> onError)
    {
        var args = named.TypeArgsOrEmpty;
        if (args.Count != 2)
        {
            onError(named.Span,
                "'ПоляВ' требует ровно два аргумента: ПоляВ<Обёртка, Record> " +
                $"(передано: {args.Count}).",
                DiagnosticCodes.WrongArgCount);
            return Type.Unknown;
        }

        var wrapperType = resolve(args[0]);
        RecordType wrapper;
        switch (wrapperType)
        {
            case RecordType { IsGeneric: true, TypeArgs: null } w when w.TypeParams?.Count == 1:
                wrapper = w;
                break;
            case UnknownType or TypeVarType:
                return Type.Unknown;                      // динамика
            default:
                onError(args[0].Span,
                    "Первый аргумент 'ПоляВ' — имя обёртки с одним параметром типа " +
                    $"(например, ПоляВ<Необязательно, Товар>), а не '{wrapperType}'.",
                    DiagnosticCodes.TypeMismatch);
                return Type.Unknown;
        }

        var sourceType = resolve(args[1]);
        if (sourceType is UnknownType or TypeVarType) return Type.Unknown;
        if (sourceType is not RecordType source)
        {
            onError(args[1].Span,
                $"'ПоляВ' применимо только к Record'у, а '{sourceType}' — не Record.",
                DiagnosticCodes.NotARecord);
            return Type.Unknown;
        }

        var chain = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { source.Name };
        return Project(source, wrapper, chain, onError);
    }

    /// <summary>
    /// Обёрнутый Record: каждое поле <c>Имя: T</c> → <c>Имя: Обёртка&lt;T'&gt;</c>,
    /// где <c>T'</c> — рекурсивно спроецированный вложенный Record или сам <c>T</c>.
    /// </summary>
    private static RecordType Project(
        RecordType source,
        RecordType wrapper,
        HashSet<string> chain,
        Action<SourceSpan, string, string> onError)
    {
        var fields = new List<RecordField>(source.Fields.Count);
        foreach (var f in source.Fields)
            fields.Add(new RecordField(f.Name, WrapField(f.Type, wrapper, chain, onError)));

        var name = $"{FieldsIn}<{wrapper.Name}, {source.Name}>";
        return new RecordType(name, fields, Methods: null);
    }

    private static Type WrapField(
        Type fieldType,
        RecordType wrapper,
        HashSet<string> chain,
        Action<SourceSpan, string, string> onError)
    {
        var inner = fieldType;

        // Вложенный Record разворачиваем рекурсивно. Останавливаемся:
        //   - на generic-инстансе/сырой схеме (параметры не сохранить в имени);
        //   - на имени, которое уже есть в цепочке (самоссылающийся Record);
        //   - на результате проекции (повторное оборачивание не нужно).
        if (fieldType is RecordType nested
            && !nested.IsGeneric
            && nested.TypeArgs is null
            && !IsProjectionName(nested.Name)
            && chain.Add(nested.Name))
        {
            inner = Project(nested, wrapper, chain, onError);
            chain.Remove(nested.Name);
        }

        return wrapper.Instantiate(new[] { inner }) ?? fieldType;
    }
}
