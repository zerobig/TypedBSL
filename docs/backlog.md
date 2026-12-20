# Backlog TypedBSL

Актуально на: **v0.3.0-beta**. Приоритеты: **P1** — блокер, **P2** — система типов
(v0.4.0), **P3** — ergonomics (v0.5.0), **P4** — техдолг, **P5** — инструменты и
производительность, **P6** — опционально.

> **Пункты backlog'а — наброски, а не решения.** Формулировка и предложенное
> решение в каждой строке — это гипотеза, а не обязательство. Идея попадает в
> план только после двух барьеров: (1) сверка с аналогами в C#/TypeScript,
> (2) оценка влияния на развитие проекта в целом. Конкретный синтаксис/формат
> (например, `.d.tbsl`) фиксируется при реализации, а не в backlog'е.

## Дорожная карта

| Этап | Цель | Ключевые пункты |
|---|---|---|
| **v0.4.0** | Закрыть дыры в системе типов | P2-7, P2-3b, P2-1f+P2-2y, P2-4, P2-5, P2-6, P2-2b…f, P2-10, P2-8, E1–E3 |
| **v0.5.0** | Ergonomics, записи, interop | P3-2, P3-8, P3-7, P3-6, P3-5, P3-14, P3-13, P3-16, P3-1, P3-9, E4–E7 |
| **Tooling** | LSP, source map, VS Code | P4-3, P4-16, P4-19, P4-17, P4-18, P4-21c/d, P5-2, P5-3, P5-4, P5-5 |
| **Scale** | Производительность на больших проектах | P5-6…9, P5-14, P5-18, P6-2, P6-4 |

### Обоснование приоритетов

1. **P2-7** (generic-сигнатуры платформенных методов) — крупнейшая дыра в
   soundness: `M.Получить(k)` / `A.Получить(i)` / `A.Добавить(x)` возвращают
   `Любое`/`Unknown`, вынуждая к кастам. Затрагивает каждый `Соответствие` и
   `Массив` с generic-типом.
2. **P2-4** (методы Records в `&НаКлиенте`) — реальный блокер: клиентские модули
   1С повсеместны, а Records с методами сейчас эмитятся только в серверном
   контексте (работают лишь конструкторы).
3. **P2-1f/P2-2y** (narrowing платформенных типов) — `Запрос | Массив` и т.п.
   union'ы не сужаются, т.к. `ЭтоТипЗнч` смотрит маркер `__typedbsl_type`, который
   есть только у Records.
4. **P2-3b/P2-2b…f** — эргономика (intrinsics на `MapType`, guards/bind/destructuring
   в `Выбор`) — не блокеры, но сильно влияют на читаемость.
5. **P3-2** (async-лямбды) — `Ждать` централен для 1С; сейчас запрещён в
   escape-лямбдах.
6. **E1–E3** (внешние декларации `.d.tbsl`) — interop с легаси: сегодня любой вызов
   общего модуля конфигурации (`_JSON.ИзСтроки(...)`, `ОбщегоНазначения.…`) —
   `Unknown`, типизация затухает на границе с легаси.

## Вычеркнуто (реализовано в v0.2.0–v0.3.0)

Сверено с release-notes и кодом. Подробности — в `docs/release-notes/`.

- **P1-1** Bounds generics `<T: Число>` — v0.2.0.
- **P1-2** Leading-комментарии сохраняются — v0.2.0.
- **P1-3** Self-recursive методы (`A.M().M()`) — fixpoint, v0.3.0.
- **P1-4** Cross-module Records в полях — v0.2.0/v0.3.0.
- **P1-5** Qualified type names `A.Point` в аннотациях — v0.3.0.
- **P2-1/P2-1a** Union-типы + narrowing (`ЭтоТипЗнч`) — v0.3.0.
- **P2-1d** Narrowing в ternary — v0.3.0.
- **P2-1e** Narrowing `X <> Неопределено` / `X = Неопределено` / `X <> Null` / `X = Null` — v0.3.0.
- **P2-2** `Выбор`/`Когда`/`Иначе`/`КонецВыбора` + exhaustive checking — v0.3.0.
- **P2-2x** Reachability литералов (два `Когда 0` — ошибка) — v0.3.0.
- **P2-3** `Соответствие<K, V>` (парсинг, `MapType`, `Для Каждого Пара`) — v0.3.0.
- **P2-11** Platform type inference без метаданных (теперь через `PlatformType`,
  не `RecordType`; `HasUnknownFields` переехал на `PlatformType`) — v0.3.0.
- **P2-11a** Root completion `Справочники.` → имена (`KnownPlatformNames`) — v0.3.0.
- **P3-10** `ЭтоТипЗнч(p, A.Point)` (qualified guard) — v0.3.0.
- **P3-15** `Неопределено` / `Null` как имя типа — v0.3.0.
- **P4-21b** Dummy-preprocess для completion после `.` — v0.3.0.
- **P4-26** Debug-логи из LSP убраны — v0.3.0.
- **P5-17** Кэш `PlatformTypeFactory` (`ConcurrentDictionary`) — v0.3.0.

## P1 — блокеры

| # | Пункт | Комментарий |
|---|---|---|
| P1-3b | **Self-recursive field types** | `Record A(Inner: A)` — `Inner` резолвится в `NamedType("A")` вместо `RecordType(A, …)`: при построении полей A сам A ещё не готов. Нужен отдельный fixpoint для полей (по образцу P1-3 для методов). |
| P1-6 | **Record и функции — разные пространства имён** | Сейчас `Scope` — один словарь на имя (`Semantics/Symbol.cs`: `TryDeclare` = `TryAdd`), поэтому `Рекорд X(...)` + `Функция X()` в одном модуле → `Duplicate function 'X'` (`SemanticAnalyzer.CollectModuleDeclarations`), `Рекорд X` + `Перем X` → `Duplicate module variable 'X'`, а одноимённый параметр/переменная затеняет Record в `Новый X(...)` (`ResolveRecordType` идёт через `scope.Lookup`). Разнести type-namespace (Records) и value-namespace, как в TS/Rust (`interface Point {}` + `function Point()`): `Scope` — отдельный словарь для `SymbolKind.Record` (`TryDeclareType`/`LookupType`), `ResolveRecordType`/`ResolveTypeRef` идут в него, `TypeOfCall` сначала ищет значение (функцию) и только потом ругается «must be created via `Новый …`»; `ProjectSymbolTable` — отдельные map'ы функций и Records (`ResolveQualified(module, name, kind)`); LSP hover/completion/semantic tokens — различать по позиции (`SymbolKind.Record` уже прокинут). В BSL-выводе конфликта нет: конструктор — `__typedbsl_record_X(...)`, тип в `ЭтоТипЗнч` — строка (`BslCodeGenerator.EmitNew`/`EmitEtoTipZnch`). До реализации — обход в `docs/limitations.md` («Ограничения Records»). |

## P2 — система типов (v0.4.0)

| # | Пункт | Комментарий |
|---|---|---|
| P2-7 | ✅ **Generic-сигнатуры платформенных методов** | `M.Получить(k): V`, `A.Получить(i): T`, `A.Добавить(x): T`, `M.Вставить(k, v)`. Плейсхолдеры `$Element`/`$Key`/`$Value` в `platform-overrides.json` (по образцу `$RowType`), разворачиваются в `PlatformTypeRegistry.ResolveTypeName` + подстановка в `TypeOfCall`. |
| P2-7a | ✅ **Platform-методы: имена параметров + русские имена типов в LSP** | `PlatformType` несёт `MethodInfo` (`PlatformMethod`). Signature help показывает `ИмяРеквизита: Строка, ЗначениеРеквизита: Любое`, а не `a0: String, a1: ?`. |
| P2-7b | ✅ **Свойства платформенных типов в completion** | `Запрос.` → `Текст`, `Параметры`, ... (`TypeMembers.PlatformMembersOf` показывает `PlatformTypeInfo.Properties`, не только `Methods`). Системная проблема: `properties` из `platform-types.json` не попадали в completion. |
| P2-7c | ✅ **Типизация свойств платформенных типов** | `ТЗ.Колонки` → `КоллекцияКолонокТаблицыЗначений`, `Запрос.Текст` → `Строка`: `TypeOfMemberAccess` ищет член в `PlatformTypeRegistry.Properties` для `NamedType`/контейнеров (`NormalizeForPlatformLookup`) — как уже делал `TypeOfCall` для методов. Из-за `Unknown` пустел completion после `ТЗ.Колонки.` и не работал signature help на цепочке. Попутно: wildcard-ключи (`&lt;Имя поля&gt;`) не попадают в completion, а у платформенных сигнатур заполняется `FunctionType.OptionalCount` — пропуск optional-аргумента (`ТЗ.Колонки.Добавить("Цена", , "Цена", 10)`) больше не даёт ложной ошибки. |
| P2-7d | ✅ **Конструкторы платформенных типов + системные перечисления** | `PlatformTypeRegistry` грузит `constructors` (`platform-overrides.json` → `types.<Имя>.constructors`, модель `<Имя>(Парам: Тип = Значение)`): `TypeOfNew` проверяет аргументы (`Новый ОписаниеТипов("Число", Новый КвалификаторыЧисла(10, 0, ДопустимыйЗнак.Неотрицательный))` — без ложных ошибок, `Новый ОписаниеТипов(5)` — Error), LSP signature help показывает сигнатуру конструктора (`AstQuery.FindDeepestNewAtPosition`, `NewExprAst.ArgumentSeparators` — активный параметр с учётом пропусков; для Records — поля). Системные перечисления распознаются эвристикой `PlatformTypeRegistry.IsEnumLike` (нет методов, все свойства — сам тип): `ДопустимыйЗнак.Неотрицательный` типизируется как `NamedType("ДопустимыйЗнак")` (раньше `Unknown` + «переменная не определена»), completion `ДопустимыйЗнак.` отдаёт значения, неизвестное значение — диагностика. Побочно: `CheckStmt` получил `BlockStmtAst`/`LetStmtAst`/`VarDeclStmtAst` (block-лямбды с `let` и прямой вызов `Analyze` без `LetDesugarPass`). |
| P2-7e | ✅ **Библиотеки значений (`БиблиотекаКартинок`) — не перечисления** | В `platform-types.json` значения `БиблиотекаКартинок` (297), `WebЦвета` (146), `ЦветаСтиля`/`ШрифтыСтиля`/`РамкиСтиля`, `WindowsЦвета`, `WindowsШрифты`, `ЦветаПалитры`, `Символы` самотипизированы (статьи hbk «Значения» без «Типа:» — конвертер берёт `Parent`), из-за чего `IsEnumLike` считал их системными перечислениями: `БиблиотекаКартинок.AppStore` (общая картинка конфигурации) давало Error «Системное перечисление … не имеет значения». Теперь `platform-overrides.json → valueLibraries` (`valueType` + `metadataKind`) задаёт реальный тип значения (`Картинка`, `Цвет`, `Шрифт`, `Рамка`, `Строка`) и вид объектов конфигурации; `ApplyOverrides` переписывает значения свойств, `IsEnumLike` для них false. `БиблиотекаКартинок` = предопределённые картинки платформы + общие картинки конфигурации (`<CommonPicture>` в `Configuration.xml` → `MetadataLoader.LoadConfigurationNames` → `MetadataIndex.GetConfigurationNames`), `*Стиля` — плюс `<StyleItem>`. Имя библиотеки — квалификатор (`PlatformTypeRegistry.IsValueQualifier`): `ResolveIdentifierType` возвращает `NamedType`, голое `БиблиотекаКартинок` больше не «переменная не определена». `TypeOfMemberAccess`: неизвестное имя открытой библиотеки → значение того же типа без диагностики (`ResolveValueLibraryMember`), закрытой (`metadataKind` нет) → Error/Warning. Completion `БиблиотекаКартинок.` — значения как `Field` (`TypeInfoProvider.ValueLibraryMembers`) + объекты конфигурации. Тесты: `PlatformTypeSemanticTests`, `PlatformTypeRegistryTests`, `MetadataIntegrationTests`, `MetadataLoaderTests`, `QueryTests`, `CompletionTests`. |
| P2-3b | **Intrinsics на `MapType`** | `.Преобразовать(pair => …)`, `.Фильтр(…)`, `.Свернуть(…)` на `Соответствие<K, V>` (сейчас — только `Для Каждого` + аккумулирование в `Массив`). |
| P2-1f | ✅ **Platform-type narrowing** | `ТипЗнч(X) = Тип("Запрос")` / `<>` распознаётся в `MatchTypeGuard` → сужение до `NamedType`/`PlatformType`/primitive. |
| P2-1g | ✅ **Narrowing в compound condition (`И`/`ИЛИ`) и полей** | Правая часть `И`/`ИЛИ` видит сужение от левой (`TypeOfBinary` → `MatchTypeGuard` + `NarrowScope`; для `ИЛИ` guard инвертируется). Then-ветка compound `И` сужается по всем guard'ам цепочки (`CollectAndGuards` + `ApplyGuardChain`). Narrowing полей: `X.Поле <> Неопределено` сужает поле (`MatchTypeGuard` распознаёт `MemberAccessExprAst`, путь `X.Поле` → `ResolveTypeByName` + `ApplyFieldNarrowing`). Cross-module: `ProjectSymbolTable.Build` резолвит и не-Экспорт Records (тип поля Экспорт-рекорда). Trailing dot `X.Поле.` (incomplete) — member access, не вызов (`TypeOfCall` с пустыми аргументами возвращает тип поля). Аналог control-flow в C#/TS. |
| P2-1i | ✅ **Narrowing после «Если» и присваиванием** | Объявил `X: Структура \| Массив \| Неопределено`, ранний выход `Если X = Неопределено Тогда Возврат; КонецЕсли;`, затем `Если ТипЗнч(X) = Тип("Структура") Тогда X = Новый Массив; … КонецЕсли;` — и дальше `X.Количество()`. Раньше: (1) сужение не выходило за пределы ветки (после «Если» снова union), (2) присваивание проверялось по **суженному** типу (`Cannot assign 'Массив' to 'Структура'`), (3) присваивание не обновляло flow-тип. Теперь control-flow как в TS/C#: `CheckIf` считает выходные состояния ветвей и join (`AlwaysTerminates` → ветвь с `Возврат`/`ВызватьИсключение` в join не участвует, её guard инвертируется; неявное «Иначе» получает комплементы guard'ов; join — union типов ветвей, `Unknown` в любой ветви — не сужаем), `CheckBlock` материализует сужения в `NarrowScope` для последующих операторов блока, `CheckAssignment` проверяет совместимость по **объявленному** типу (`LookupDeclaredVariable` в обход `NarrowScope`) и возвращает сужение `X = valueType`. Консервативно: состояния `Попытка`/циклов наружу не выходят. 10 тестов в `UnionNarrowingTests`. |
| P2-1h | ✅ **Тип параметра из значения по умолчанию** | `Знач X = 1` → `X: Число` (без аннотации). `ResolveParamType` в `SemanticAnalyzer` (через `TypeOf(DefaultValue)`) и `ResolveDefaultValueType` в `ProjectSymbolTable.Build` (константы-литералы для cross-module сигнатур). Явная аннотация выигрывает над default. Валидация совместимости: `Знач В: Строка = 1` → ошибка (`CheckParamDefaultValue`). Пропуск не-optional параметра (`А(, 1)`) → ошибка (`FunctionType.OptionalCount` + `CheckFunctionCallArgs`). |
| P2-2y | **Platform-types в patterns** | `Когда Запрос => …` для `X: Запрос \| Массив`. Требует `ТипЗнч(X) = Тип("Запрос")` в desugar. |
| P2-4 | **Client-context record methods** | Методы Records в `&НаКлиенте` (сейчас работают только конструкторы, helper'ы эмитятся в серверный контекст). Fixpoint по контекстам, per-context helpers. |
| P2-5 | **Cross-module field-functions** | `H.F(args)` где `H` — field из другого модуля. |
| P2-6 | **Spread сохраняет nominal identity** | `{...p, Z: 3}` где `p: Record` — компилятор теряет nominal, результат — `StructType` без маркера. |
| P2-10 | **`Record` с generic-полями** | `Record Pair<T>(First: T, Second: T)`. |
| P2-8 | **`ТаблицаЗначений` + overload** | По аналогии с `Соответствие`. |
| P2-8a | ✅ **Flow-вывод типов колонок `ТаблицаЗначений`** | `ТЗ.Колонки.Добавить("Сумма", ОписаниеТипов(...))` (и `Вставить`) регистрирует тип колонки (`_tableColumns`), `Стр = ТЗ.Добавить()`/`Вставить`/`Получить`/`ТЗ[i]` и `Для Каждого Стр Из ТЗ` — связь «строка → таблица» (`_rowOwners`), переменная с `Новый ОписаниеТипов("Число", …)` — описание типа (`_typeDescriptions`). По образцу P4-9 (`_arrayElementHints`): по имени переменной, без control-flow. `Стр.Сумма` получает тип колонки (вместо wildcard `<Имя колонки>: Любое`), присваивание несовместимого значения (`Стр.Сумма = ""`) — Error в strict / Warning в non-strict. **Присваивание в несуществующую колонку** — «Таблица значений 'ТЗ' не имеет колонки 'Сумма2'» (Error в strict / Warning в non-strict), когда набор колонок полон (`_tableColumnsClosed`: `Новый ТаблицаЗначений` в этой функции, литеральные имена колонок, без `Очистить`/`Удалить`, таблица не передавалась в вызовы и не алиасилась; `Колонки.Удалить` / нелитеральное имя / `ТЗ2 = ТЗ` снимают полноту). Строка описания типов разбирается best-effort (`"Число"`, `"Строка(10)"`, `"СправочникСсылка.X, Строка"`); непонятный сегмент → колонка с типом `Unknown` (есть, тип не проверяется). Чтение несуществующей колонки не диагностируется. Остальное — P2-15a (`ТаблицаЗначений<T>`). |
| P2-8b | ✅ **Completion колонок строки `ТаблицаЗначений`** | После `Стр.|` (`Стр = ТЗ.Добавить()`, переменная цикла `Для Каждого Стр Из ТЗ`, а также `ТЗ.Получить(i).`) кроме методов `СтрокаТаблицыЗначений` (`Владелец`, `Получить`, `Установить`) показываются известные колонки таблицы — как поля с «человеческим» типом в `detail`: `Число`/`Строка`/…, `Любой` — если тип колонки не задан/не распознан (`Type.Unknown`). Источник — `_tableColumns`/`_rowOwners` (P2-8a), но flow-словари к моменту LSP-запроса уже описывают последнюю функцию модуля, поэтому на конец каждой функции сохраняется снимок (`_tableSnapshots` по scope функции, `SaveTableSnapshot`), а `SemanticAnalyzer.TryGetRowColumns(scope, expr)` ищет его по цепочке scope'ов. Снимок flow-insensitive (как `_arrayElementHints`, P4-9): колонки, добавленные в функции ниже курсора, тоже попадают в подсказку. `MemberInfo.Detail` — явный текст для `CompletionItem.detail` (перекрывает `Signature`/`Type.ToString()`). Колонки-однофамильцы методов не дублируются. |
| P2-2b | **Guards в `Выбор`** | `Когда X > 0 И X < 18 => …` — явное условие после паттерна (`when`/`if` в C#/Rust). |
| P2-2c | **Or-patterns** | `Когда A \| B => …`. |
| P2-2d | **Bind в `Выбор`** | `Когда Ok как V => V.Value` — сахар над narrowing. |
| P2-2e | **Destructuring** | `Когда Ok {Value: v} => v` (синтаксис без `{}` — открытый вопрос). |
| P2-2f | **Nested patterns** | `Когда Ok(Point p) => …`. |
| P2-13 | ✅ **Неопределённые имена** | Вызов неразрешённой функции/процедуры (`Ф()` вне scope и платформенных функций) → «Функция или процедура 'Ф' не найдена»; обращение к неопределённой переменной (`НеОписаниеТипов` в аргументе `Колонки.Добавить`) → «Переменная 'X' не определена» (`ResolveIdentifierType`, `ReportUndefinedIdentifier`). Error в strict / Warning в non-strict (аналог TS2304 / CS0103 / E0425). Не срабатывает на глобалы платформы (`globals` в `platform-overrides.json`: `Метаданные`, `ПараметрыСеанса`, `ЭтотОбъект`, …, плюс корни менеджеров) и имена модулей проекта (манифест). Тип результата по-прежнему `Unknown` (permissive, каскада нет). Qualified `Модуль.Ф()` резолвится по манифесту (E3): аргументы и возврат проверяются, не-экспортная функция — ошибка «is not exported». Недописанное обращение (точка в конце: `Модуль.`, `X.Поле.`) — не вызов: `CallExprAst.Incomplete`, `TypeOfCall` возвращает тип базы, ложного «не найдена» нет. Completion после `Модуль.` — экспортируемые члены модуля (`ProjectSymbolTable.ExportedSymbols` → `ResolveModuleMembers` → `TypeInfoProvider`). Импортов в языке нет: директива `#Использовать` удалена (строка с ней — ошибка парсинга с подсказкой); неквалифицированный вызов чужого экспорта — «Функция или процедура 'Ф' не найдена», опечатка в имени модуля (нет в манифесте) — «Переменная 'X' не определена». |
| P2-14 | ✅ **`ОпределяемыйТип` (defined types)** | `ОпределяемыйТип.X` в аннотациях → union подтипов из метаданных: `MetadataLoader` грузит `DefinedTypes/*.xml` (подтипы — `<Type>` со всеми дочерними элементами, реально `<v8:Type>cfg:CatalogRef.X</v8:Type>`), `MetadataTypeMapper.MapTypeName` маппит `cfg:CatalogRef.X` → `СправочникСсылка.X`, `MetadataIndex.ResolveDefinedType` разворачивает рекурсивно (вложенные `ОпределяемыйТип.Y`, защита от циклов). Резолв в `SemanticAnalyzer.ResolveTypeRef` + `ProjectSymbolTable.Build.Resolve` + single-file fallback в LSP `ProjectLoader`. Completion `ОпределяемыйТип.` → имена из `Configuration.xml`. Ограничения — P2-14a. |
| P2-14a | **`ОпределяемыйТип`: metadata-реквизиты** | Резолв `ОпределяемыйТип.X` в реквизитах метаданных (`MetadataTypeMapper.MapSingle` → сейчас `Unknown`). Cross-module (сигнатуры exported в `ProjectSymbolTable.Build.Resolve`) и single-file (fallback в LSP `ProjectLoader`) уже резолвятся. |
| P2-15 | **Типизация результатов запросов (схема строки)** | `Запрос.Выполнить(): РезультатЗапроса` → `Выбрать(): ВыборкаИзРезультатаЗапроса` — платформенные типы с `HasUnknownFields: true`, поэтому `Выборка.Ссылка` → `Unknown` без диагностики: колонки зависят от данных. Фундамент — «схема строки» как параметр контейнеров (P2-15a); источники схемы — явный контракт (P2-15b), текст запроса (P2-15c), граф `СхемаЗапроса` (P2-15d), DSL (P2-15e). Направления взаимодополняющие: каждое — гипотеза (два барьера, см. AGENTS.md), а не обязательство. |
| P2-15a | ✅ **`ТаблицаЗначений<Record>`** (схема строки; `РезультатЗапроса<T>`/`ВыборкаИзРезультатаЗапроса<T>` — ещё нет) | Схема строки — `Record`: `ТаблицаЗначений<Данные>` → тип `ValueTableType(Row)` (`Semantics/Types/ValueTableType.cs`). Резолв — `SemanticAnalyzer.ResolveValueTableSchema` (из `ResolveTypeRef`/`ResolveTypeRefWithRecords`) и `ProjectSymbolTable.Build.Resolve` (схема едет через границу модуля); `Любое`/generic-параметр → динамика (обычная `NamedType("ТаблицаЗначений")`), не-Record (`Число`) → ошибка «должна быть Record'ом». Строка таблицы — сама схема: `ТЗ.Добавить()`/`Вставить(i)`/`Получить(i)`, `ТЗ[i]`, `Для Каждого Стр Из ТЗ` → Record (`SubstituteValueTableSchema` подставляет схему в сигнатуры методов `ТаблицаЗначений` из `platform-types.json`; `Скопировать()`/`СкопироватьКолонки()` возвращают таблицу с той же схемой). Колонки — поля схемы: `Стр.Поле` типизировано (Record-ветки `TypeOfMemberAccess`/`CheckFieldAssignment`), completion/hover полей (`TypeMembers`/`TypeInfoProvider`), на самой таблице — методы `ТаблицаЗначений` и `Колонки`. Совместимость (`TypeCompat`): `ТаблицаЗначений<X>` ↔ `ТаблицаЗначений` в обе стороны (gradual), схема↔схема — по совместимости Record'ов. Flow-подсказки P2-8a к схемным таблицам не применяются (схема статическая). Локальная `ТЗ = Новый ТаблицаЗначений` остаётся динамической (колонки создаются в рантайме), `ТЗ: ТаблицаЗначений<X> = Новый ТаблицаЗначений` схему сохраняет (динамика не сужает объявленный тип). Тесты — `ValueTableSchemaTests`, `CompletionTests`/`HoverTests`. Не сделано: сверка объявленной схемы с фактически добавленными колонками при `Возврат` (P2-15b), схемные контейнеры запросов (плейсхолдер `$Row`), методы строки `Владелец`/`Получить`/`Установить` на схемной строке (она — Record). Связано с P2-8 и P2-7. |
| P2-15b | **Явный контракт: `Record` как схема результата** (для `ТаблицаЗначений<Record>` уже работает — P2-15a; для выборок запросов — нет) | `Выборка: ВыборкаИзРезультатаЗапроса<СтрокаНоменклатуры> = Запрос.Выполнить().Выбрать()` — одна аннотация на весь результат вместо приведения на каждом обращении; схема дальше течёт сама (тип параметра/возврата/поля Record). Закрывает принципиально нетипизируемое: текст собран конкатенацией/`СтрШаблоном`. Если схема известна из текста (P2-15c) — сверять объявленную и выведенную (лишняя/недостающая колонка, несовместимый тип). |
| P2-15c | **Вывод схемы из текста запроса (best-effort)** | `Новый Запрос("…")` и `Запрос.Текст = <константная строка>` → разбор текста → схема → `scope.Shadow("Запрос", Запрос<Схема>)` (механика `Shadow` уже есть; нужен `LiteralKind.String` + декодер строк 1С и склейка литералов). Не полный валидатор языка запросов, а извлечение структуры (`ВЫБРАТЬ … ИЗ …` + список выборки) и резолв источников через `MetadataIndex` (реквизиты, ТЧ, измерения/ресурсы, перечисления, определяемые типы). Принцип: нет уверенного разбора или текст не константный → молча динамика, никаких диагностик. Максимальный эффект на существующий код 1С, но самая дорогая реализация (лексер строк + фрагмент языка запросов). |
| P2-15d | **`СхемаЗапроса`: типизация API и схемы из графа** | Семейство `СхемаЗапроса` (~60 типов) уже есть в `platform-types.json`: `ПакетЗапросов.Добавить(Тип) -> ЗапросВыбораСхемыЗапроса`, `Операторы`/`Источники`/`Колонки`/`Поля`/`Выражения`, `ПолучитьТекстЗапроса()`. Слой 1 — типы самого API (коллекции → `ОператорВыбратьСхемыЗапроса`, `ИсточникСхемыЗапроса`, `КолонкаСхемыЗапроса`). Слой 2 — вывод схемы результата из графа: `Источники.Добавить("Справочник.Номенклатура", "Номенклатура")` + `ВыбираемыеПоля.Добавить("Номенклатура.Ссылка", …)`. Ограничения: stateful-мутация (циклы/условия/передача в процедуру/алиасы `Пакет = Схема.ПакетЗапросов`) → вывод только для прямолинейного локального кода; имена источников и выражений всё равно строки. Плюс: не нужна грамматика языка запросов; минус: рантайм-объект платформы (8.3.13+). |
| P2-15e | **LINQ-подобный DSL поверх запросов (опционально, вне ядра)** | Запрос как выражение TypedBSL, полностью вычисляемое компилятором: схема выводится из самого построения, в BSL эмитится готовый текст запроса (нулевая рантайм-стоимость, независимость от версии платформы). Отличие от P2-15d: там билдер — рантайм-объект платформы, здесь DSL — часть TypedBSL. Цена: новый синтаксис + покрытие семантики языка запросов → отдельный проект, осмыслен только после P2-15a. |
| P2-15f | **Проверки текста запроса** | Когда текст разобран (P2-15c/d): опечатки имён метаданных, неизвестные параметры `&Имя`, типы в `УстановитьПараметр`. Только при уверенном разборе; Error в strict / Warning в non-strict. |

## E — Внешние декларации (.d.tbsl) — interop с легаси

Декларации без тел для общих модулей конфигурации (аналог `.d.ts` из TypeScript).
Позволяют один раз описать сигнатуры легаси-модуля (`_JSON`, `ОбщегоНазначения`) и
проверять вызовы, не переписывая сам модуль. Сейчас любой вызов такого модуля —
`Unknown`, типизация «затухает» на границе с легаси.

> ⚠️ **Набросок.** Решение по формату и подходу не финальное. Направление —
> `.d.tbsl` (по аналогии с TypeScript `.d.ts`), а не `.tbsd`. Детали прогоняются
> через два барьера (см. AGENTS.md).
>
> 📁 **Хранение.** `.d.tbsl` — артефакт только для компилятора/LSP: 1С их не
> загружает и не экспортирует. Поэтому хранить их **вне дерева конфигурации 1С** —
> в отдельной папке рядом с `typedbsl.json` (например, `extern/`), как `.d.ts` в
> `types/` (не в `node_modules`). Генератор (E7) пишет туда же — файлы не попадают
> в 1С и не теряются при выгрузке конфигурации.

### MVP (v0.4.0) — декларации вручную

| # | Пункт | Комментарий |
|---|---|---|
| E1 | ✅ **Манифест: `external` / `target`** | В `ModuleEntry` добавлены `external: bool` и `target: string?` (обратно совместимо). `name` обязан совпадать с `<Name>` объекта. |
| E2 | ✅ **Модуль-декларация (`.d.tbsl`)** | Флаг `External` на `ModuleInfo`. Пропуск codegen'а в `ProjectPipeline` (external-модуль не эмитится в BSL). Валидация в `LoadProjectPass`: external-модуль без top-level кода и без тел функций. |
| E3 | ✅ **Типизация `_JSON.Метод(...)` по декларации** | Модуль из манифеста (в т.ч. `external: true`) виден другим модулям по имени — импортов в языке нет, директива `#Использовать` удалена. `ProjectSymbolTable.Build` регистрирует `Экспорт`-функции всех модулей, `TypeOfCall` → `HandleCrossModuleCall` резолвит вызов по `ProjectSymbolTable` (аргументы и возврат проверяются). Модуль, которого нет в манифесте, — легаси-interop, `Unknown`. |

### Phase 2 (v0.5.0) — генератор из bsldoc

| # | Пункт | Комментарий |
|---|---|---|
| E4 | ✅ **CLI `--gen-extern` + извлечение сигнатур** | `ExternDeclarationGenerator`: читает BSL, берёт только `Экспорт` функции/процедуры; параметры, `Знач`, default — из сигнатуры. CLI: `typedbsl --gen-extern file.bsl [--out file.d.tbsl]`. |
| E5 | ✅ **bsldoc-парсер (std453)** | `BslDocParser`: `//Параметры:`/`//Parameters:`, `//Возвращаемое значение:`/`//Returns:`. Ведущие `*`, дефисы/em-dash, `,` и `\|`, `Массив из X`, `<Булево>`, `Дата (момент времени)`. |
| E6 | ✅ **Маппинг типов** | `BslDocTypeMapper`: словарь простых типов + `Массив из X` → `Массив<X>`, union через `,`/`\|`, metadata-тип по суффиксу через `PlatformTypeFactory.IsPlatformRefType`. `Любое`/`Произвольный` → без аннотации; прочее → unknown (в отчёт). Словарь пока static — вынести в JSON (E6a) при необходимости. |
| E7 | ✅ **Эмиттер `.d.tbsl` + отчёт** | Генерация `.d.tbsl` + отчёт о неизвестных типах (stderr). `--project` вместе с `--out` → идемпотентная регистрация в `typedbsl.json` (`ProjectManifest.RegisterExternalDeclaration`: находит запись по `file`, иначе добавляет; конфликт имени — ошибка). |

## P3 — ergonomics и записи (v0.5.0)

| # | Пункт | Комментарий |
|---|---|---|
| P3-2 | **Async lambdas** | `асинх x => { … }` с `Ждать`. |
| P3-8 | **Void-методы Record (`Процедура`)** | Сейчас только `Функция`. |
| P3-7 | **Default-значения полей Record** | `Record Point(X: Число = 0)`. |
| P3-6 | **Generic methods в Records** | `<T>` на методе. |
| P3-5 | **Явный return type в лямбде** | `(x: T): R => …` (сейчас контекстный вывод). |
| P3-14 | **Синтаксический сахар `T?`** | `T?` → `Union([T, Undefined])` в `AstBuilder`. |
| P3-13 | **`TypeOfTernary` возвращает union** | `?(cond, 5, "hi")` → `Union([Number, String])` (сейчас `Unknown`). Имеет смысл вместе с narrowing. |
| P3-16 | **`Новый Соответствие<K, V>`** | Generic type args в `Новый` (сейчас — только `Новый Соответствие` + аннотация). |
| P3-1 | **`Ждать` вне `Асинх` — валидация** | Парсер не ловит, runtime падает молча. |
| P3-9 | **Bilingual platform functions** | `StrLen` и т.п. — сейчас только русские имена. |
| P3-3 | **Records в `&НаСервереБезКонтекста`** | Конструкторы работают, методы — нет. |
| P3-4 | **`--module-type=command`** | Модули команд. |

## P4 — техдолг и housekeeping

| # | Пункт | Комментарий |
|---|---|---|
| P4-3 | **Унификация `ResolveTypeRef`** | Четыре копии (`SemanticAnalyzer.ResolveTypeRef`, `ResolveTypeRefWithRecords`, `ProjectSymbolTable.Build.Resolve`, `TypeConversion.FromRef`). При правке одной — grep остальные. |
| P4-16 | **Унификация списков pass'ов** | `CreateDefault`, `CreateWithRecheck`, `ProjectPipeline.ProcessModule` — три списка. Вынести в `BuildDefaultPasses(...)` / `BuildProjectPasses(...)`. |
| P4-19 | **Унификация visitor'ов обхода AST** | `CheckStmt` (эмитит диагностики) и `Walk*ToPosition` (LSP) — параллельные visitor'ы с почти идентичной структурой. Общий visitor с `visitChildren` + callback. |
| P4-17 | ✅ **Валидация итерируемости в `Для Каждого`** | `Для Каждого X Из 5` → `X: Unknown` без диагностики (в 1С — runtime error). Фикс: `IsDefinitelyNotIterable` (примитивы, Records, функции, платформенные ссылки/объекты) → Error; неизвестные типы — permissive. |
| P4-18 | **Span widening (пункт 3)** | `SpanOf(accessProperty)` = только `.Member`, `SpanOf(accessIndex)` = только `[i]`, без base. Фикс — `SpanOf(baseContext)` при `MemberAccess`/`IndexAccess`. |
| P4-20 | ✅ **Переменная цикла `Для X = A По B`** | В `CheckStmt` case `ForStmtAst` переменная не декларировалась → `X: Unknown`. Фикс: shadowing через `NarrowScope.Shadow(X, Type.Number, Variable)` — как у `Для Каждого` (C#-стиль). |
| P4-21c | **Diagnostics silent на incomplete** | `P.`, `F(`, `"` без `"` — не публиковать parse-error; debounce 300ms + эвристика «неполная последняя строка». |
| P4-21d | **Dummy для остальных incomplete** | `F(`, `Выбор` без веток, `"` без `"` — по жалобам. |
| P4-21a | **Tolerant AstBuilder при `Success=false`** | Hover/folding на `P.` без dummy. |
| P4-13 | **Дедупликация диагностик** | `SemanticAnalyzer` может выдавать одинаковые `(Span, Message)` дважды. Фильтровать в `Analyze` по `(Span, Message)` или на уровне коллектора. |
| P4-15 | **`ControlCommentApplyPass` в `ProjectPipeline.ProcessModule`** | Control comments (`//@…`) не применяются в multi-module. Проверить намеренность; синхронизировать списки (см. P4-16). |
| P4-4 | **Добить диагностики на русский** | В основном сделано; остались `[internal]`-сообщения на английском (by design) и единичные user-facing. Пройтись финально. |
| P4-1 | **Унификация free-vars** | 4 копии в `Defunctionalizer`, `LambdaMaterializer`, `BslCodeGenerator` → один `FreeVarCollector`. |
| P4-2 | **Унификация `Walk`/`WalkStmt`/`CollectFreeVars`** | ~400 строк в одном файле. |
| P4-5 | **`IntrinsicInlinePositions`** | Синхронизация таблицы в `EscapeAnalysis` + `Defunctionalizer`, рядом с регистрацией в `IntrinsicRegistry`. |
| P4-6 | **`--preserve-parens`** | Сохранять пользовательские скобки. |
| P4-7 | **`CompiledModule` в тестах** | Все `new CompiledModule(…)` с 4 аргументами (после `RelativePath`). |
| P4-8 | **`SemanticRecheck`** | Переосмыслить или удалить. |
| P4-9 | ✅ **`Новый Массив` + `Добавить(X)` → `ArrayType(X)`** | Flow analysis: `_arrayElementHints` (по имени переменной, union по мутаторам Добавить/Вставить/Установить). Мутаторы работают с «открытым» типом; вывод применяется при чтении (`Получить`, индексация, возврат). |
| P4-10 | **Валидация `platform-functions.json` в CI** | Тест на каждое `return`/`params`. |
| P4-11 | **Список зарезервированных слов в README** | `Raise`, `Function`, `If`, … |
| P4-12 | **Multiline-строки в отдельный lexer mode** | Устранит ограничение union-через-перенос. |
| P4-14 | **Линтер-правила** | ✅ Каркас `SemanticAnalyzer.Lint.cs` + 6 правил (unused type param → Warning, function без return type → Warning, declared return без `Возврат` → Error, function без `Возврат X` → Warning, `Прервать`/`Продолжить` вне цикла → Error, недостижимый код → Warning). `--lint` в single-file и project-режиме. Осталось: unused local/param (нужен collector идентификаторов), `--lint` в LSP. |
| P4-14a | **Lint: эскалация missing-return-annotation в strict** | Миграция к модели «strict = Error, без = Warning» вместо `--lint`: в `CheckMissingReturnAnnotation` заменить `Warn(...)` → `TypeErrorOrWarn(...)`. Затем обновить фикстуры, где `Функция` без `: Тип` (codegen-тесты + `Assert.Empty(diags)`-тесты), и поправить тест `Function_Without_Return_Annotation_Is_Warning_Even_In_Strict`. Разовый breaking change — делать отдельно, осознанно. |
| P4-14b | **Lint: «не все ветки возвращают»** | `CheckMissingReturn`/`CheckMissingReturnValue` находят любой `Возврат` (рекурсивно по веткам), но не проверяют, что все пути `Если`/`Выбор` завершаются `Возврат`. Функция с `Возврат` только в одной ветке типизируется, но может упасть в конец и вернуть `Неопределено`. Нужен полноценный control-flow. Связано с P4-24d. |
| P4-22 | **LSP: API OmniSharp 0.19.x + union-типы** | Чеклист в `docs/lsp-api.md`. |
| P4-23 | **tmLanguage: Unicode word boundaries** | `\b` в Oniguruma — только ASCII. |
| P4-24 | ✅ **Вывод типа возврата функции без аннотации** | `Функция А() … Возврат в; КонецФункции` → тип возврата = union типов всех `Возврат X` (`ApplyInferredReturnType` в `SemanticAnalyzer`). Обновляет тип в `_moduleScope`, поэтому вызовы (`Б = А()`) видят выведенный тип. Ограничения — P4-24a…d. |
| P4-24a | **Вывод типа возврата: cross-module** | `ApplyInferredReturnType` обновляет только локальный `_moduleScope`; exported функция без аннотации из другого модуля резолвится через `ProjectSymbolTable.Build` → `Unknown`. Нужен вывод в `ProjectSymbolTable` (fixpoint по модулям — по образцу P1-3). |
| P4-24b | ✅ **Вывод типа возврата: forward reference / self-recursive** | Тихий fixpoint-проход `InferReturnTypes` до основного `CheckFunction` (по образцу P1-3): `Б()` видит тип `А()`, объявленной **ниже** (обычный стиль 1С — служебные функции под экспортными). Обход чередует направление (первый проход — снизу вверх по тексту, второй — сверху вниз), сходимость по «тип не изменился», лимит — число функций + 1. `ApplyInferredReturnType` возвращает признак изменения и сохраняет `OptionalCount` сигнатуры. Диагностики тихого прохода отбрасываются (`_diagnostics.RemoveRange`), состояние основного прохода — с нуля (`ClearCheckState`). Саморекурсивные функции без аннотации выводятся (Unknown рекурсивного вызова не затирает найденный тип), взаимная рекурсия сходится за лимит итераций. |
| P4-24c | **Вывод типа возврата: голый `Возврат;`** | `Возврат;` (без значения) не попадает в union. В 1С возвращает `Неопределено` — включать его как `Неопределено` в union (`Возврат 1` + `Возврат;` → `Число \| Неопределено`). |
| P4-24d | **Вывод типа возврата: неполный control-flow** | `Если Условие Тогда Возврат 1; КонецЕсли;` — вывод даёт `Число`, но функция может упасть в конец и вернуть `Неопределено`. Анализ «все ветки возвращают»; если не все — добавлять `Неопределено` в union. Связано с P4-14b. |
| P4-25 | ✅ **Переменная с именем функции модуля** | В 1С позиция имени различает сущности: `Р = …` — присваивание переменной, `Р(…)` — вызов метода, поэтому `Р = Р(…)` (переменная + одноимённая функция, обычный стиль 1С/БСП) легально. Анализатор же искал имя для цели присваивания общим `Scope.Lookup` и находил символ-функцию → после P4-24b вывелся «Cannot assign 'Соответствие' to '(?, ?, ?) => Соответствие'» (до него мешал `Unknown`, маскировавший баг). Фикс: `Scope.LookupLocal` + `LookupVariable` / `LookupFunction` — в позиции переменной символ-функция не участвует (`CheckAssignment`, `CheckLet`, `VarDeclStmtAst`), в позиции вызова переменная-значение не перехватывает вызов (`TypeOfCall`, шаг 5), а переменная с типом-функцией (лямбда) — перехватывает. На верхнем уровне модуля затенять нечем → `Имя переменной/функции 'Р' совпадает с именем функции/переменной модуля.` Тесты — `ShadowingTests` (11). |

## P5 — инструменты и производительность

| # | Пункт | Комментарий |
|---|---|---|
| P5-2 | **Source map** (TBSL ↔ BSL ↔ runtime) | По образцу TS. |
| P5-3 | **DAP** (debug adapter поверх 1С) | VS Code ↔ DAP ↔ 1С. |
| P5-4 | **VS Code extension** | TextMate grammar для `.tbsl` + DAP клиент. |
| P5-4a | **VS Code extension: шаблон `tasks.json` + скрипт self-contained сборки LS** | Локальный `.vscode/` в `.gitignore` → preLaunchTask для отладки (self-contained publish `-r <RID> --self-contained -p:PublishSingleFile=true`) нельзя закоммитить. Вынести шаблон `.vscode.example/tasks.json`/`launch.json` в репозиторий и/или `scripts/build-ls.{ps1,sh}` под Windows/Linux/macOS. См. `vscode-extension/README.md` → «Локальная разработка (отладка)». |
| P5-5 | ✅ **Semantic tokens (LSP semantic highlighting)** | Имена типов vs переменных. `SemanticTokens.Compute` (`Semantics.Query`) обходит AST + `TypeRef`: `IdentifierExprAst` по scope → variable/parameter/function/record, `NamedTypeRef`/`NewExprAst.TypeNameSpan` → type, `FuncDeclAst.Name` → function, `RecordDeclAst.Name` → struct, `MemberAccessExprAst.Member` → property. В AST добавлены `NameSpan`/`TypeNameSpan`. LSP: `SemanticTokensHandler` (OmniSharp `SemanticTokensHandlerBase`), клиент vscode-languageclient объявляет capability автоматически (`SemanticTokensFeature`). |
| P5-6 | **Incremental reparse** | Для 1000+ модулей. |
| P5-7 | **Инкрементальный `ProjectSymbolTable`** | Пересобирать только затронутые модули (по зависимостям вызовов `Модуль.Метод(...)`; `#Использовать` в языке нет). |
| P5-8/P5-18 | **Параллельная диагностика модулей** | `Parallel.ForEach` в `ProjectPipeline`. |
| P5-9 | **Персистентный кэш** | AST/diagnostics с диска при перезапуске LSP. |
| P5-10/P5-19 | **Кэш Scope по позиции** | `Dictionary<SourceSpan, Scope>` в `CheckBlock`/`CheckStmt`. |
| P5-12 | **Type table — завершить покрытие** | `ParamAst.DefaultValue`; `TypeRef` (аннотации) — P5-11. |
| P5-14 | **LSP: incremental ProjectSymbolTable + didChange** | Debounce + version-tracking. |
| P5-15 | **LSP: rich hover — форматирование сложных типов** | Свёрнутое отображение: `RecordType` (`Name{fields}` → имя), `StructType` (`{...}`), `MapType` (`Соответствие<K, V>`) и большого `UnionType` (N альтернатив → «union из N типов» с раскрытием). Сейчас длинные union/вложенные типы в hover нечитаемы. |
| P5-16 | **LSP: folding остальных multiline** | Multiline вызовы, `Новый X(…)`, литералы. |
| P5-20 | ✅ **LSP: signature help для локальных и cross-module функций** | `Функция А(В: Число = 1)` → подсказка `А(В: Число = 1): …`; `Модуль.Ф()` → `ResolveCrossModuleSignature`. Компактные типы (`TypeDisplayName`): примитивы русскими, `Record` → имя, `Структура` → «Структура», `Соответствие`/`Массив` вложенно. `UnionType` → общий префикс выносится (`СправочникСсылка.<…>`), длинные имена обрезаются (`Truncate`), хвост → «… (+K)». Подсветка активного параметра: `ParameterInformation.Label` — range `[start, end)` в `Signature` (`BuildSignatureWithRanges`); активный параметр = число запятых до курсора (`CallExprAst.ArgumentSeparators` + `CountArgumentsBefore`) — корректно с пропусками `X(а,,,г)`. Default из `ParamAst.DefaultValue` (`DefaultText`). Default-значения для cross-module параметров не показываются. |
| P5-1 | **Span hygiene** | `BuildSpecialization` → `call.Span`, `__cap_N` → span захвата. |
| P5-22 | ✅ **`typedbsl --init` + поле `metadata` в манифесте** | `--init [--project <dir\|typedbsl.json>]` сканирует каталог на `*.tbsl`/`*.d.tbsl` (пропуск `bin`/`obj`/`generated`/`node_modules` и точечных каталогов) и дополняет `typedbsl.json` недостающими записями (`ProjectInitializer`, merge по `file`, идемпотентно): `name` — из control comment `--module-name=` либо из имени файла (`X.tbsl` → `X`, `X.d.tbsl` → `X`), `kind` — только из `--module-type=` (иначе не пишется), `external: true` для `.d.tbsl`; конфликт имён модулей — предупреждение + пропуск записи. `version` — версия формата манифеста (`ProjectManifest.CurrentVersion = 1`): новее — ошибка загрузки, отсутствие = 1. Новое необязательное поле `metadata` — путь к выгрузке конфигурации относительно каталога манифеста (вместо walk-up от `ManifestDirectory`): `ProjectContext.MetadataDirectory` → `LoadMetadataPass`, LSP `ProjectLoader.GetMetadataRoot` → `KnownPlatformNames`. `Serialize` больше не экранирует кириллицу (`UnsafeRelaxedJsonEscaping`). |
| P5-23 | ✅ **LSP: перечитывание манифеста при его изменении** | `ProjectLoader` держит в кэше штамп `typedbsl.json` (`LastWriteTimeUtc` + длина, снимается до загрузки) и перечитывает проект, как только файл изменился на диске (ручная правка, `typedbsl --init` в терминале, `git checkout`) — без didSave по `.tbsl` и без перезапуска сервера; didSave по-прежнему идёт через `Rebuild`. Событие `ProjectLoader.ProjectReloaded` (только при перечитывании, не при первичной загрузке; поднимается вне блокировки) → `DiagnosticsHandler`: `AnalysisCache.InvalidateAll()` (в `TypeInfoProvider` зашит старый `ProjectContext`) + `ScheduleAll()`. `KnownPlatformNames.EnsureInitialized` при смене корня метаданных (перечитанное поле `metadata`) пересобирает индекс с нуля (`ResetIndex`), а не дополняет старый. |

## P6 — опционально

| # | Пункт | Комментарий |
|---|---|---|
| P6-1 | **Iterable protocol** | `IEnumerable`-подобный для `ТаблицаЗначений`/`РезультатЗапроса`/`Соответствие`. |
| P6-2 | **DCE** | Удаление мёртвых runtime-версий HoF. |
| P6-3 | **Alias-анализ лямбд** | Extension INLINE. |
| P6-4 | **Chain-if → tree в диспетчере** | O(N) → O(log N). |

## Отложено

| # | Пункт | Почему |
|---|---|---|
| P2-9 | `Alias` (structural + functional) | `Record` покрывает; Alias нужен только для `(Структура) => Массив<Строка>`. |
| P3-12 | Alias generic | Только после unions. |
| P2-12 | **Metadata reading** | ✅ Читается выгрузка Designer (`Configuration.xml` + Catalogs/Documents/Enums/InformationRegisters/AccumulationRegisters/ChartsOfCharacteristicTypes): реквизиты, ТЧ, значения перечислений, измерения/ресурсы регистров, реквизиты ПВХ. Осталось: `ПланыСчетов`, `БизнесПроцессы`, `Задачи`; EDT (`*.mdo`, P5-21); `Метаданные`-рефлексия. Путь к выгрузке вне каталога проекта — поле `metadata` манифеста (P5-22). |



