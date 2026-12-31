using TypedBsl.Compiler.Ast;

namespace TypedBsl.Compiler.Semantics.Types;

/// <summary>
/// P2-15g: производные Record'ы — type-level конструкторы над полями Record'а
/// (ориентир — TypeScript <c>Omit</c>/<c>Pick</c> + пересечение; в C# аналога
/// нет, там только номинальное наследование record'ов):
///
/// <list type="bullet">
/// <item><c>БезПолей&lt;Point, "А"&gt;</c> — Omit: все поля, кроме перечисленных;</item>
/// <item><c>ТолькоПоля&lt;Point, "А", "Б"&gt;</c> — Pick: только перечисленные;</item>
/// <item><c>Расширить&lt;Point, {Цвет: Строка}&gt;</c> / <c>Расширить&lt;Point, Размер&gt;</c>
/// — Extend/Merge: поля первого Record'а плюс поля второго аргумента (Record
/// или inline-структура <c>{...}</c>); «переопределить поле» —
/// <c>Расширить&lt;БезПолей&lt;Point, "А"&gt;, {А: Дата}&gt;</c>.</item>
/// </list>
///
/// Результат — обычный <see cref="RecordType"/> с каноническим именем
/// (<c>БезПолей&lt;Point, "А"&gt;</c>), поэтому совместимость работает по уже
/// существующим правилам: две одинаково построенные производные совместимы
/// (имена совпадают), с исходным Record'ом — нет (Record'ы номинальны).
/// Методы не наследуются — только поля: схема <c>ТаблицаЗначений&lt;...&gt;</c>
/// работает с колонками, а не с методами.
///
/// Резолв вынесен сюда, потому что одни и те же аннотации разворачиваются в
/// трёх местах: <c>SemanticAnalyzer.ResolveTypeRef</c>,
/// <c>SemanticAnalyzer.ResolveTypeRefWithRecords</c> и
/// <c>ProjectSymbolTable.Build.Resolve</c> (схема едет через границу модуля).
/// Отличаются только резолвер аргументов и приёмник диагностик — они
/// передаются параметрами.
/// </summary>
public static class DerivedRecords
{
    public const string WithoutFields = "БезПолей";
    public const string OnlyFields = "ТолькоПоля";
    public const string Extend = "Расширить";

    private static readonly string[] Constructors = { WithoutFields, OnlyFields, Extend };

    /// <summary>Имя в позиции типа — конструктор производного Record'а?</summary>
    public static bool IsConstructor(string name)
        => Constructors.Any(c => name.Equals(c, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Имя — каноническое имя производного Record'а (<c>БезПолей&lt;...&gt;</c>,
    /// <c>ТолькоПоля&lt;...&gt;</c>, <c>Расширить&lt;...&gt;</c>)?
    ///
    /// Схема такого Record'а уже целиком в имени, поэтому
    /// <see cref="RecordType.ToString"/> не дописывает к нему список полей:
    /// иначе подсказка выглядела бы как
    /// <c>Расширить&lt;Point, {Цвет: Строка}&gt;{А: Число, Цвет: Строка}</c> —
    /// одни и те же поля дважды.
    /// </summary>
    public static bool IsDerivedName(string name)
        => Constructors.Any(c =>
            name.StartsWith(c + "<", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Строит производный Record. Вызывать только после <see cref="IsConstructor"/>.
    /// <paramref name="resolve"/> — резолвер аргумента-типа;
    /// <paramref name="onError"/> — диагностика (severity выбирает вызывающий:
    /// strict → Error, иначе Warning); аргументы — span, сообщение, код
    /// (<see cref="DiagnosticCodes"/>).
    ///
    /// Возвращает <see cref="Type.Unknown"/>, если производный тип не построен:
    /// после диагностики (ошибка в аннотации) либо молча — для «Любое» и
    /// generic-параметра (схема не выводится, gradual, как у
    /// <c>ТаблицаЗначений&lt;Любое&gt;</c>).
    /// </summary>
    public static Type Resolve(
        NamedTypeRef named,
        Func<TypeRef, Type> resolve,
        Action<SourceSpan, string, string> onError)
        => named.Name.ToString().Equals(Extend, StringComparison.OrdinalIgnoreCase)
            ? ResolveExtend(named, resolve, onError)
            : ResolveFieldSelection(named, resolve, onError);

    /// <summary><c>БезПолей&lt;Record, "А", ...&gt;</c> и <c>ТолькоПоля&lt;Record, "А", ...&gt;</c>.</summary>
    private static Type ResolveFieldSelection(
        NamedTypeRef named,
        Func<TypeRef, Type> resolve,
        Action<SourceSpan, string, string> onError)
    {
        var args = named.TypeArgsOrEmpty;
        var isOnly = named.Name.ToString().Equals(OnlyFields, StringComparison.OrdinalIgnoreCase);
        var ctor = isOnly ? OnlyFields : WithoutFields;

        if (args.Count == 0)
        {
            onError(named.Span, $"'{ctor}' требует Record и имя поля: {ctor}<Point, \"А\">.",
                DiagnosticCodes.WrongArgCount);
            return Type.Unknown;
        }

        if (!TryResolveSourceRecord(args[0], ctor, resolve, onError, out var source))
            return Type.Unknown;

        if (args.Count < 2)
        {
            onError(named.Span,
                $"'{ctor}' требует хотя бы одно имя поля: {ctor}<{source.Name}, \"А\">.",
                DiagnosticCodes.WrongArgCount);
            return Type.Unknown;
        }

        var requested = new List<string>(args.Count - 1);
        var ok = true;
        for (var i = 1; i < args.Count; i++)
        {
            if (args[i] is not StringLiteralTypeRef lit)
            {
                onError(args[i].Span,
                    $"Аргумент '{ctor}' — имя поля строковым литералом (например, \"А\"), а не тип.",
                    DiagnosticCodes.InvalidDeclaration);
                ok = false;
                continue;
            }

            var field = source.GetField(lit.Value);
            if (field is null)
            {
                onError(lit.Span, $"Record '{source.Name}' не имеет поля '{lit.Value}'.",
                    DiagnosticCodes.UnknownMember);
                ok = false;
                continue;
            }
            requested.Add(field.Name);   // каноническое имя поля из Record'а
        }
        if (!ok) return Type.Unknown;

        // Порядок полей результата и канонического имени — как в исходном
        // Record'е, а не как в аргументах: `БезПолей<Point, "Б", "А">` и
        // `БезПолей<Point, "А", "Б">` — один и тот же производный тип.
        var fields = new List<RecordField>(source.Fields.Count);
        var listed = new List<string>();
        foreach (var f in source.Fields)
        {
            var mentioned = requested.Any(r =>
                r.Equals(f.Name, StringComparison.OrdinalIgnoreCase));
            if (mentioned) listed.Add(f.Name);
            // БезПолей — оставляем неупомянутые поля; ТолькоПоля — упомянутые.
            if (mentioned == isOnly) fields.Add(f);
        }

        var name = $"{ctor}<{source.Name}, {QuoteNames(listed)}>";
        return new RecordType(name, fields, null);
    }

    /// <summary>
    /// <c>Расширить&lt;Record, {...}&gt;</c> / <c>Расширить&lt;Record, Record&gt;</c> —
    /// добавляет поля второго и последующих аргументов. Существующее поле с
    /// тем же именем — ошибка (замена типа — через <c>БезПолей</c> + <c>Расширить</c>).
    /// </summary>
    private static Type ResolveExtend(
        NamedTypeRef named,
        Func<TypeRef, Type> resolve,
        Action<SourceSpan, string, string> onError)
    {
        var args = named.TypeArgsOrEmpty;
        if (args.Count < 2)
        {
            onError(named.Span,
                "'Расширить' требует Record и поля расширения: " +
                "Расширить<Point, {Цвет: Строка}> или Расширить<Point, Размер>.",
                DiagnosticCodes.WrongArgCount);
            return Type.Unknown;
        }

        if (!TryResolveSourceRecord(args[0], Extend, resolve, onError, out var source))
            return Type.Unknown;

        var fields = new List<RecordField>(source.Fields);
        var argNames = new List<string>(args.Count - 1);
        var ok = true;

        for (var i = 1; i < args.Count; i++)
        {
            IReadOnlyList<RecordField> extra;
            string argName;
            var argType = resolve(args[i]);
            switch (argType)
            {
                case RecordType other:
                    extra = other.Fields;
                    argName = other.Name;
                    break;
                case StructType st when !st.HasUnknownFields:
                    extra = st.Fields.Select(kv => new RecordField(kv.Key, kv.Value)).ToList();
                    argName = TypeText.FormatStruct(st);
                    break;
                // «Любое» / generic-параметр / открытая структура: состав полей
                // неизвестен — молча динамика (gradual).
                case UnknownType or TypeVarType or StructType:
                    return Type.Unknown;
                default:
                    onError(args[i].Span,
                        "Аргумент 'Расширить' должен быть Record'ом или структурой {...}, " +
                        $"а не '{argType}'.",
                        DiagnosticCodes.TypeMismatch);
                    ok = false;
                    continue;
            }

            foreach (var f in extra)
            {
                if (fields.Any(x => x.Name.Equals(f.Name, StringComparison.OrdinalIgnoreCase)))
                {
                    onError(args[i].Span,
                        $"Поле '{f.Name}' уже есть в '{source.Name}': 'Расширить' добавляет только новые поля. " +
                        $"Для замены типа — Расширить<БезПолей<{source.Name}, \"{f.Name}\">, {{...}}>.",
                        DiagnosticCodes.DuplicateName);
                    ok = false;
                    continue;
                }
                fields.Add(f);
            }
            argNames.Add(argName);
        }

        if (!ok) return Type.Unknown;

        var name = $"{Extend}<{source.Name}, {string.Join(", ", argNames)}>";
        return new RecordType(name, fields, null);
    }

    /// <summary>
    /// Резолвит первый аргумент конструктора в исходный Record. <c>false</c> —
    /// тип не построен: либо динамика («Любое»/generic-параметр, без
    /// диагностики), либо не-Record (с диагностикой).
    /// </summary>
    private static bool TryResolveSourceRecord(
        TypeRef arg,
        string ctor,
        Func<TypeRef, Type> resolve,
        Action<SourceSpan, string, string> onError,
        out RecordType source)
    {
        source = null!;
        var resolved = resolve(arg);
        if (resolved is RecordType record)
        {
            source = record;
            return true;
        }
        if (resolved is UnknownType or TypeVarType) return false;

        onError(arg.Span, $"Первый аргумент '{ctor}' должен быть Record'ом, а не '{resolved}'.",
            DiagnosticCodes.NotARecord);
        return false;
    }

    private static string QuoteNames(IEnumerable<string> names)
        => string.Join(", ", names.Select(n => $"\"{n}\""));
}
