using TypedBsl.Compiler.Semantics.Analysis;

namespace TypedBsl.Compiler.Semantics;

/// <summary>
/// P4-30: коды диагностик компилятора (<see cref="Diagnostic.Code"/>) — стабильные
/// kebab-case ключи-имена, как у линтера (<see cref="LintRuleCodes"/>: у него
/// коды не меняются и остаются в своём реестре) и как принято в BSL Language
/// Server / ESLint.
///
/// Код — публичный контракт: он попадает в LSP (<c>code</c> и
/// <c>codeDescription.href</c>), в вывод CLI и в отчёты CI, на него ссылаются
/// управляющие комментарии и быстрые исправления. Меняется только добавлением:
/// строки существующих кодов не переименовываются, текст сообщения — как удобно.
///
/// Новый код = новая константа здесь + строка в <c>docs/diagnostics.md</c>.
/// Таблица в документации — источник для <see cref="DocumentationUrlFor"/>.
/// </summary>
public static class DiagnosticCodes
{
    /// <summary>Корень раздела документации: <c>docs/diagnostics.md</c>.
    /// Полный адрес — чтобы ссылка открывалась и из редактора, и из CI-логов.</summary>
    public const string DocumentationUrl = "https://github.com/zerobig/TypedBSL/blob/main/docs/diagnostics.md";

    // --- Объявления: псевдонимы, Record'ы, структуры, переменные -------------

    /// <summary>Объявление синтаксически не то, что ожидается
    /// (<c>Псевдоним</c> без имени, незавершённое обращение к члену).</summary>
    public const string InvalidDeclaration = "invalid-declaration";

    /// <summary>Имя уже занято: второй тип, поле, метод, параметр, переменная.</summary>
    public const string DuplicateName = "duplicate-name";

    /// <summary>Имя зарезервировано языком (<c>ЭтотОбъект</c>, <c>Self</c>,
    /// имена генератора <c>__typedbsl_*</c>).</summary>
    public const string ReservedName = "reserved-name";

    /// <summary>В литерале структуры один ключ указан дважды.</summary>
    public const string DuplicateStructKey = "duplicate-struct-key";

    /// <summary>Циклическое определение псевдонима типа (<c>Псевдоним А = Б; Псевдоним Б = А;</c>).</summary>
    public const string CyclicAlias = "cyclic-alias";

    /// <summary>Поле Record'а объявлено без типа.</summary>
    public const string MissingFieldType = "missing-field-type";

    /// <summary>Поле Record'а объявлено после методов/record'ов.</summary>
    public const string RecordFieldOrder = "record-field-order";

    /// <summary><c>Self</c> (тип Record'а) вне объявления Record'а.</summary>
    public const string SelfTypeOutsideRecord = "self-type-outside-record";

    /// <summary>Значение по умолчанию не совпадает с типом параметра/поля.</summary>
    public const string DefaultValueMismatch = "default-value-mismatch";

    /// <summary><c>Возврат;</c> в функции, объявившей тип возврата.</summary>
    public const string ReturnWithoutValue = "return-without-value";

    /// <summary><c>Возврат Значение;</c> в процедуре (без типа возврата).</summary>
    public const string ReturnWithValue = "return-with-value";

    /// <summary>Ожидался Record, а пришёл другой тип (приведения, паттерны,
    /// <c>Новый</c>, правая часть псевдонима).</summary>
    public const string NotARecord = "not-a-record";

    /// <summary>Значение нельзя перебрать в <c>Для Каждого</c>.</summary>
    public const string NotIterable = "not-iterable";

    // --- Типы, имена, члены ---------------------------------------------------

    /// <summary>Тип с таким именем не объявлен и не известен платформе.</summary>
    public const string UnknownType = "unknown-type";

    /// <summary>Имя не найдено: переменная, функция, перечисление модуля.</summary>
    public const string UndefinedName = "undefined-name";

    /// <summary>У типа нет такого поля, метода, колонки или члена метаданных.</summary>
    public const string UnknownMember = "unknown-member";

    /// <summary>Член есть, но доступ к нему так не пишется (колонка результата
    /// запроса, обращение к члену не-объекта).</summary>
    public const string InvalidMemberAccess = "invalid-member-access";

    /// <summary>Тип значения не совпадает с ожидаемым (присваивание, аргумент,
    /// возврат, литерал, элемент коллекции).</summary>
    public const string TypeMismatch = "type-mismatch";

    /// <summary>Оператор (бинарный/унарный) не применим к этим операндам.</summary>
    public const string InvalidOperands = "invalid-operands";

    /// <summary>Выражение не вызывается: не функция, а значение/тип.</summary>
    public const string NotCallable = "not-callable";

    /// <summary>Процедуру используют как значение (она ничего не возвращает).</summary>
    public const string ProcedureAsValue = "procedure-as-value";

    /// <summary>Не то число аргументов вызова/конструктора/параметров типа.</summary>
    public const string WrongArgCount = "wrong-arg-count";

    /// <summary>Обязательный аргумент пропущен.</summary>
    public const string MissingArgument = "missing-argument";

    /// <summary>Индекс за границами кортежа/массива известной длины.</summary>
    public const string InvalidIndex = "invalid-index";

    /// <summary>Обращение к члену union-типа без сужения (<c>Если ТипЗнч(X) = …</c>).</summary>
    public const string NeedsNarrowing = "needs-narrowing";

    /// <summary>Операция над параметром типа без ограничения (<c>где T: …</c>).</summary>
    public const string GenericWithoutBound = "generic-without-bound";

    /// <summary>Обращение к неэкспортному имени другого модуля.</summary>
    public const string NotExported = "not-exported";

    // --- Pattern matching -----------------------------------------------------

    /// <summary><c>Выбор</c> без <c>Иначе</c> покрывает не все типы значения.</summary>
    public const string NonExhaustiveMatch = "non-exhaustive-match";

    /// <summary>Ветка <c>Когда</c> недостижима: предыдущие уже покрыли тип.</summary>
    public const string UnreachablePattern = "unreachable-pattern";

    /// <summary>Паттерн неприменим: тип не Record, тип не сужает значение,
    /// литерал не совпадает с типом выражения.</summary>
    public const string InvalidPattern = "invalid-pattern";

    // --- Контекст выполнения и директивы --------------------------------------

    /// <summary>Директива (<c>&amp;НаСервере</c>, …) недопустима в этом контексте.</summary>
    public const string DirectiveNotAllowed = "directive-not-allowed";

    /// <summary>Вызов метода, недоступного из этого контекста (клиент → сервер).</summary>
    public const string CrossContextCall = "cross-context-call";

    /// <summary><c>Ждать</c> вне асинхронной функции.</summary>
    public const string AwaitOutsideAsync = "await-outside-async";

    /// <summary><c>Ждать</c> там, где платформа его не поддерживает.</summary>
    public const string WaitNotSupported = "wait-not-supported";

    /// <summary><c>ЭтотОбъект</c> недоступен в этом виде модуля.</summary>
    public const string ThisObjectUnavailable = "this-object-unavailable";

    // --- Понижение сахара и кодогенерация -------------------------------------

    /// <summary>Конструкция не поддерживается компилятором в этой позиции
    /// (spread в неподходящем месте, ссылка на функцию, лямбда в межмодульной
    /// функции высшего порядка).</summary>
    public const string UnsupportedFeature = "unsupported-feature";

    /// <summary>Сгенерированное имя (<c>__typedbsl_*</c>) уже занято в модуле.</summary>
    public const string GeneratedNameConflict = "generated-name-conflict";

    // --- Проект, манифест, пакеты, служебное ----------------------------------

    /// <summary>Синтаксическая ошибка (парсер).</summary>
    public const string SyntaxError = "syntax-error";

    /// <summary>Манифест проекта (<c>typedbsl.json</c>) не найден.</summary>
    public const string ManifestNotFound = "manifest-not-found";

    /// <summary>Манифест проекта не читается или не по схеме.</summary>
    public const string ManifestInvalid = "manifest-invalid";

    /// <summary>Модуль, указанный в манифесте (или пакете), не найден на диске.</summary>
    public const string ModuleNotFound = "module-not-found";

    /// <summary>У модуля в манифесте не указано имя.</summary>
    public const string ModuleNameMissing = "module-name-missing";

    /// <summary>Неизвестный вид модуля (<c>kind</c> манифеста).</summary>
    public const string ModuleKindUnknown = "module-kind-unknown";

    /// <summary>Два модуля проекта с одним именем.</summary>
    public const string ModuleDuplicateName = "module-duplicate-name";

    /// <summary>Имя модуля конфликтует с существующим именем/типом.</summary>
    public const string ModuleNameConflict = "module-name-conflict";

    /// <summary>Имя модуля зарезервировано генератором (диспетчер, рантайм).</summary>
    public const string ModuleNameReserved = "module-name-reserved";

    /// <summary>Вид объекта метаданных (<c>objectKind</c>) не распознан.</summary>
    public const string ManagerKindUnrecognized = "manager-kind-unrecognized";

    /// <summary>Внешняя декларация (<c>.d.tbsl</c>) содержит тела — их там быть не должно.</summary>
    public const string ExternalModuleHasCode = "external-module-has-code";

    /// <summary>Вложенный проект: манифест внутри проекта.</summary>
    public const string NestedProject = "nested-project";

    /// <summary>Каталог метаданных из манифеста не найден.</summary>
    public const string MetadataPathNotFound = "metadata-path-not-found";

    /// <summary>Поле <c>provides.metadata</c> не по правилам вклада: пусто, путь
    /// вне папки проекта/пакета (<c>..</c>, абсолютный) или в папке вклада лежит
    /// <c>Configuration.xml</c> (вклад — это объекты, а не конфигурация).</summary>
    public const string MetadataContributionInvalid = "metadata-contribution-invalid";

    /// <summary>Папка вклада метаданных (<c>provides.metadata</c>) не найдена.</summary>
    public const string MetadataContributionNotFound = "metadata-contribution-not-found";

    /// <summary>Во вкладе метаданных нет ни одного объекта известных видов.</summary>
    public const string MetadataContributionEmpty = "metadata-contribution-empty";

    /// <summary>Объект конфигурации с тем же (вид, имя) уже есть в другом
    /// источнике, а <c>uuid</c> не совпал.</summary>
    public const string MetadataContributionConflict = "metadata-contribution-conflict";

    /// <summary>Во вкладе метаданных лежат модули <c>.bsl</c> (<c>Ext/*.bsl</c>):
    /// они не читаются — код модулей берётся из модулей проекта (пакета).</summary>
    public const string MetadataContributionCode = "metadata-contribution-code";

    /// <summary>Тип реквизита (XML метаданных) ссылается на объект, которого нет
    /// в конфигурации: <c>cfg:CatalogRef.Номенклатура</c>, когда справочник
    /// переименован или удалён (PKG-7h). Ссылки в выгрузке Designer — по имени,
    /// поэтому переименование объекта делает их битыми.</summary>
    public const string MetadataReferenceNotFound = "metadata-reference-not-found";

    /// <summary>Два модуля пишут в один и тот же выходной файл.</summary>
    public const string OutputFileConflict = "output-file-conflict";

    /// <summary>Запись зависимости (<c>packages</c> манифеста) не по схеме.</summary>
    public const string DependencyInvalid = "dependency-invalid";

    /// <summary>Зависимости не зафиксированы (нет записи в lock-файле).</summary>
    public const string DependencyNotLocked = "dependency-not-locked";

    /// <summary>Пакет зависимости не установлен (нет каталога).</summary>
    public const string DependencyNotInstalled = "dependency-not-installed";

    /// <summary>Зависимость указана транзитивно (пакетом, а не манифестом).</summary>
    public const string DependencyTransitive = "dependency-transitive";

    /// <summary>Управляющий комментарий ссылается на неизвестный код правила.</summary>
    public const string UnknownLintRule = "unknown-lint-rule";

    /// <summary>Управляющий комментарий (<c>// typedbsl-…</c>) не распознан.</summary>
    public const string ControlComment = "control-comment";

    /// <summary>bsldoc-комментарий ни к чему не относится (висячий).</summary>
    public const string OrphanComment = "orphan-comment";

    /// <summary>Внутренняя ошибка компилятора (недостижимое состояние).</summary>
    public const string InternalError = "internal-error";

    /// <summary>Все коды не-линтера (порядок — как в <c>docs/diagnostics.md</c>).
    /// Коды линтера — <see cref="LintRuleCodes.All"/>.</summary>
    public static readonly IReadOnlyList<string> All = new[]
    {
        InvalidDeclaration,
        DuplicateName,
        ReservedName,
        DuplicateStructKey,
        CyclicAlias,
        MissingFieldType,
        RecordFieldOrder,
        SelfTypeOutsideRecord,
        DefaultValueMismatch,
        ReturnWithoutValue,
        ReturnWithValue,
        NotARecord,
        NotIterable,
        UnknownType,
        UndefinedName,
        UnknownMember,
        InvalidMemberAccess,
        TypeMismatch,
        InvalidOperands,
        NotCallable,
        ProcedureAsValue,
        WrongArgCount,
        MissingArgument,
        InvalidIndex,
        NeedsNarrowing,
        GenericWithoutBound,
        NotExported,
        NonExhaustiveMatch,
        UnreachablePattern,
        InvalidPattern,
        DirectiveNotAllowed,
        CrossContextCall,
        AwaitOutsideAsync,
        WaitNotSupported,
        ThisObjectUnavailable,
        UnsupportedFeature,
        GeneratedNameConflict,
        SyntaxError,
        ManifestNotFound,
        ManifestInvalid,
        ModuleNotFound,
        ModuleNameMissing,
        ModuleKindUnknown,
        ModuleDuplicateName,
        ModuleNameConflict,
        ModuleNameReserved,
        ManagerKindUnrecognized,
        ExternalModuleHasCode,
        NestedProject,
        MetadataPathNotFound,
        MetadataContributionInvalid,
        MetadataContributionNotFound,
        MetadataContributionEmpty,
        MetadataContributionConflict,
        MetadataContributionCode,
        MetadataReferenceNotFound,
        OutputFileConflict,
        DependencyInvalid,
        DependencyNotLocked,
        DependencyNotInstalled,
        DependencyTransitive,
        UnknownLintRule,
        ControlComment,
        OrphanComment,
        InternalError,
    };

    /// <summary>Известен ли код: код не-линтера или код правила линтера
    /// (<see cref="LintRuleCodes.IsKnown"/>).</summary>
    public static bool IsKnown(string? code)
        => code is not null && (All.Contains(code) || LintRuleCodes.IsKnown(code));

    /// <summary>Адрес описания кода в <c>docs/diagnostics.md</c> — для
    /// <c>codeDescription.href</c> в LSP.</summary>
    public static string DocumentationUrlFor(string code) => $"{DocumentationUrl}#{code}";
}
