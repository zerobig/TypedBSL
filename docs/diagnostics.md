# Коды диагностик TypedBSL

Справочник по `Diagnostic.Code`: у каждой диагностики компилятора и линтера есть
стабильный kebab-case код. По нему диагностику находят, фильтруют и подавляют —
не завися от текста сообщения.

## Зачем код

- **Стабильность.** Текст сообщения — для человека, код — контракт: сообщение
  можно уточнять, код — нет (только добавлять). Переименование кода — ломающее
  изменение.
- **Навигация.** LSP отдаёт код в `Diagnostic.code`, а ссылку на описание — в
  `codeDescription.href` (`…#<код>` — раздел этого файла).
- **CI.** В выводе CLI код печатается в квадратных скобках, поэтому правило CI
  пишется по коду, а не по тексту: `grep -F '[type-mismatch]' build.log`.
- **Подавление.** Управляющие комментарии линтера ссылаются на код:
  `// typedbsl-lint-disable-next-line self-assign` (см. `docs/lint-rules.md`).

## Где виден код

| Где | Как |
|---|---|
| CLI, одиночный файл | `Ошибка [type-mismatch] (5:10): Нельзя присвоить 'Строка' в 'Число'.` |
| CLI, проект | `Ошибка [type-mismatch] (src/Модуль.tbsl:5:10): …` |
| LSP (VS Code) | `code` = `type-mismatch`, `codeDescription.href` → раздел этого файла |
| Playground | серая метка кода рядом с сообщением, `code` у маркера Monaco |
| Отчёты CI | та же строка CLI: `grep -F '[<код>]'` |

Реестры в коде: `src/TypedBsl.Compiler/Semantics/DiagnosticCodes.cs` (коды
компилятора, разделы ниже — в том же порядке) и
`Semantics/Analysis/LintRuleCodes.cs` (правила линтера). Новый код = константа в
реестре + строка в этом файле (полноту проверяет тест `DiagnosticCodesTests`).

## Как читать таблицы

- **Severity.** `Error` — ошибка; `Error / Warning` — в строгом режиме (по
  умолчанию: `--strict` в CLI, `typedbsl.strict` в редакторе) ошибка, без него —
  предупреждение с пометкой «нестрогий режим» (миграция нетипизированного кода
  1С). Коды линтера почти все `Warning`: это code smells, а не блокеры.
- **Пример** — минимальный фрагмент, который ловит код; стрелка `→` в
  комментарии показывает, что именно не так.

## Объявления: псевдонимы, Record'ы, структуры, переменные

| Код | Severity | Что значит | Пример |
|---|---|---|---|
| <a id="invalid-declaration"></a>`invalid-declaration` | Error | Объявление не по форме: у `Псевдоним`а нет имени, незавершённое обращение к члену | `Псевдоним = Число;` |
| <a id="duplicate-name"></a>`duplicate-name` | Error / Warning | Имя уже занято в этой области: второй тип, поле, метод, параметр, переменная | `Перем X: Число; Перем X: Строка;` |
| <a id="reserved-name"></a>`reserved-name` | Error | Имя зарезервировано языком или генератором (`ЭтотОбъект`, `Self`, `__typedbsl_*`) | `Перем ЭтотОбъект;` |
| <a id="duplicate-struct-key"></a>`duplicate-struct-key` | Error | В литерале структуры один ключ указан дважды | `С = {А: 1, А: 2};` |
| <a id="cyclic-alias"></a>`cyclic-alias` | Error | Псевдоним типа определён сам через себя | `Псевдоним А = Б; Псевдоним Б = А;` |
| <a id="missing-field-type"></a>`missing-field-type` | Error | Поле `Record`а объявлено без типа | `Рекорд Т(Номер)` |
| <a id="record-field-order"></a>`record-field-order` | Error | Поле `Record`а объявлено после методов | `Рекорд Т(Номер: Строка, Функция Ф() КонецФункции, Сумма: Число)` |
| <a id="self-type-outside-record"></a>`self-type-outside-record` | Error | `Self`/`ЭтотТип` — тип Record'а — вне объявления Record'а | `Функция Ф(): Self` |
| <a id="default-value-mismatch"></a>`default-value-mismatch` | Error / Warning | Значение по умолчанию не того типа, что параметр или поле | `Функция Ф(Х: Число = "а")` |
| <a id="return-without-value"></a>`return-without-value` | Error | `Возврат;` в функции — в 1С это синтаксическая ошибка | `Функция Ф(): Число Возврат; КонецФункции` |
| <a id="return-with-value"></a>`return-with-value` | Error | `Возврат <значение>;` в процедуре | `Процедура П() Возврат 5; КонецПроцедуры` |
| <a id="not-a-record"></a>`not-a-record` | Error / Warning | Ожидался Record, а пришёл другой тип (`ПоляВ`, `Расширить`, `Новый`, паттерн) | `Расширить<Число>` |
| <a id="not-iterable"></a>`not-iterable` | Error | Значение нельзя перебрать в `Для Каждого` | `Для Каждого Элемент Из 5 Цикл` |

## Типы, имена, члены

| Код | Severity | Что значит | Пример |
|---|---|---|---|
| <a id="unknown-type"></a>`unknown-type` | Error | Тип с таким именем не объявлен и не известен платформе | `Перем Х: НетТакогоТипа;` |
| <a id="undefined-name"></a>`undefined-name` | Error / Warning | Имя не найдено: переменная, функция, перечисление модуля | `Сообщить(НеОбъявленная);` |
| <a id="unknown-member"></a>`unknown-member` | Error / Warning | У типа нет такого поля, метода, колонки или члена метаданных | `Сообщить(З.Клиен);` → поле `Клиент` |
| <a id="invalid-member-access"></a>`invalid-member-access` | Error / Warning | Член есть, но так к нему не обращаются: колонка табличной части — только через строку, обращение к члену не-объекта | `ТЧ.Цена` → `ТЧ[0].Цена` |
| <a id="type-mismatch"></a>`type-mismatch` | Error / Warning | Тип значения не совпадает с ожидаемым: присваивание, аргумент, возврат, поле, элемент коллекции | `Сумма: Число = "много";` |
| <a id="invalid-operands"></a>`invalid-operands` | Error | Оператор не применим к этим операндам | `"а" - 1` |
| <a id="not-callable"></a>`not-callable` | Error / Warning | Выражение не вызывается: это значение, поле или тип, а не функция | `З.Номер()` |
| <a id="procedure-as-value"></a>`procedure-as-value` | Error | Процедуру используют как значение — нужна функция | `Применить(Логировать, 5)` |
| <a id="wrong-arg-count"></a>`wrong-arg-count` | Error / Warning | Не то число аргументов вызова, конструктора или параметров типа; аргументов короче обязательной части; элемент кортежа не того типа | `Заказ("1")` → полей 3 |
| <a id="missing-argument"></a>`missing-argument` | Error | Обязательный аргумент пропущен | `Новый Структура(, Истина)` |
| <a id="invalid-index"></a>`invalid-index` | Error / Warning | Индекс за границами кортежа или массива известной длины | `К[5]` у `Кортеж<Число, Строка>` |
| <a id="needs-narrowing"></a>`needs-narrowing` | Error / Warning | Обращение к члену union-типа без сужения (`ЭтоТипЗнч`, `Выбор`) | `З.Клиент`, где `З: Заказ \| Неопределено` |
| <a id="generic-without-bound"></a>`generic-without-bound` | Error / Warning | Операция над параметром типа без ограничения (`<Т: …>`) | `Функция Ф<Т>(Х: Т): Т Х.Поле` |
| <a id="not-exported"></a>`not-exported` | Error | Обращение к неэкспортному имени другого модуля | `А.Внутренняя()` |

## Pattern matching

| Код | Severity | Что значит | Пример |
|---|---|---|---|
| <a id="non-exhaustive-match"></a>`non-exhaustive-match` | Error | `Выбор` без `Иначе` покрывает не все типы значения | `Выбор С Когда Заказ => … КонецВыбора` |
| <a id="unreachable-pattern"></a>`unreachable-pattern` | Error | Ветка `Когда` недостижима: тип уже покрыт предыдущими | `Когда Заказ => … Когда Заказ => …` |
| <a id="invalid-pattern"></a>`invalid-pattern` | Error | Паттерн неприменим: тип не Record, не сужает значение, литерал не того типа | `Когда 5 => …` по `Строка` |

## Контекст выполнения и директивы

| Код | Severity | Что значит | Пример |
|---|---|---|---|
| <a id="directive-not-allowed"></a>`directive-not-allowed` | Error | Директива (`&НаСервере`, `&НаКлиенте`) недопустима в этом виде модуля | `&НаСервере` в модуле вида `client-common` |
| <a id="cross-context-call"></a>`cross-context-call` | Error | Вызов или ссылка на метод, недоступный из этого контекста (клиент → сервер) | `&НаКлиенте` берёт `&НаСервере`-функцию как значение |
| <a id="await-outside-async"></a>`await-outside-async` | Error | `Ждать` вне `Асинх`-метода (в том числе в модульном коде) | `Функция Ф() Ждать П(); КонецФункции` |
| <a id="wait-not-supported"></a>`wait-not-supported` | Error | `Ждать` в контексте, где платформа не умеет асинхронно | `Ждать` в `&НаКлиенте` |
| <a id="this-object-unavailable"></a>`this-object-unavailable` | Error | `ЭтотОбъект` там, где нет контекста формы или объекта | `ЭтотОбъект` в общем модуле |

## Понижение сахара и кодогенерация

| Код | Severity | Что значит | Пример |
|---|---|---|---|
| <a id="unsupported-feature"></a>`unsupported-feature` | Error / Warning | Конструкция не поддерживается компилятором в этой позиции: spread не в том месте, ссылка на функцию в межмодульной функции высшего порядка, лямбда там, где нужна ссылка | `…Массив` вне литерала массива |
| <a id="generated-name-conflict"></a>`generated-name-conflict` | Error | Сгенерированное имя (`__typedbsl_*`) уже занято в модуле | `Перем __typedbsl_map_0;` при лямбдах в модуле |

## Проект, манифест, пакеты, служебное

| Код | Severity | Что значит | Пример |
|---|---|---|---|
| <a id="syntax-error"></a>`syntax-error` | Error | Синтаксическая ошибка парсера: неожиданный токен, незакрытая скобка, пропущенный `;` | `Сообщить("а";` |
| <a id="manifest-not-found"></a>`manifest-not-found` | Error | Манифест проекта (`typedbsl.json`) не найден | `typedbsl --project` в каталоге без манифеста |
| <a id="manifest-invalid"></a>`manifest-invalid` | Error | Манифест не читается или не по схеме | битый JSON в `typedbsl.json` |
| <a id="module-not-found"></a>`module-not-found` | Error | Модуль, указанный в манифесте или пакете, не найден на диске | `"path": "src/Нет.tbsl"` |
| <a id="module-name-missing"></a>`module-name-missing` | Error | У модуля в манифесте не указано имя (и его не откуда взять) | запись без `"name"` и без `--module-name=` |
| <a id="module-kind-unknown"></a>`module-kind-unknown` | Error | Неизвестный вид модуля (`kind` манифеста) | `"kind": "form"` |
| <a id="module-duplicate-name"></a>`module-duplicate-name` | Error | Два модуля проекта с одним именем | две записи `"name": "ОбщегоНазначения"` |
| <a id="module-name-conflict"></a>`module-name-conflict` | Error | Имя модуля конфликтует с существующим именем или типом проекта | модуль назван как `Record` другого модуля |
| <a id="module-name-reserved"></a>`module-name-reserved` | Error | Имя модуля зарезервировано генератором (диспетчер, рантайм) | `"name": "__typedbsl_runtime"` |
| <a id="manager-kind-unrecognized"></a>`manager-kind-unrecognized` | Error | Вид объекта метаданных (`objectKind`) не распознан | `"objectKind": "РегистрСлужебный"` |
| <a id="external-module-has-code"></a>`external-module-has-code` | Error | Внешняя декларация (`.d.tbsl`) содержит тела — их там быть не должно | `Функция Ф(): Число Возврат 1; КонецФункции` в `.d.tbsl` |
| <a id="nested-project"></a>`nested-project` | Error | Внутри проекта лежит ещё один манифест | `typedbsl.json` в подкаталоге проекта |
| <a id="metadata-path-not-found"></a>`metadata-path-not-found` | Warning | Каталог выгрузки конфигурации из поля `metadata` не найден — реквизиты метаданных не типизируются | `"metadata": "src/Configuration.xml"` без файла |
| <a id="metadata-contribution-invalid"></a>`metadata-contribution-invalid` | Error | Поле `provides.metadata` не по правилам вклада: пусто, путь вне папки проекта/пакета (`..`, абсолютный) или в папке вклада лежит `Configuration.xml` | `"provides": { "metadata": "../ЧужаяВыгрузка" }` |
| <a id="metadata-contribution-not-found"></a>`metadata-contribution-not-found` | Error | Папка вклада метаданных (`provides.metadata`) не найдена | `"provides": { "metadata": "metadata" }` без каталога |
| <a id="metadata-contribution-empty"></a>`metadata-contribution-empty` | Warning | Во вкладе нет ни одного объекта известных видов: папка `Catalogs/`, `Documents/`, … пуста | `metadata/Catalogs/` без `*.xml` |
| <a id="metadata-contribution-conflict"></a>`metadata-contribution-conflict` | Error | Объект вклада конфликтует с объектом из выгрузки (или другого вклада): то же (вид, имя), но другой или отсутствующий `uuid` | `Catalogs/Справочник.Номенклатура.xml` пакета с чужим `uuid` |
| <a id="metadata-contribution-code"></a>`metadata-contribution-code` | Warning | В папке вклада лежат модули `.bsl` — они не читаются: код модулей даёт компилятор (модули проекта и пакета) | `metadata/Catalogs/Справочник.X/Ext/ObjectModule.bsl` |
| <a id="metadata-reference-not-found"></a>`metadata-reference-not-found` | Error | Тип в XML метаданных ссылается на объект, которого нет в конфигурации: ссылки выгрузки Designer записаны по имени, и переименование объекта делает их битыми | `<v8:Type>cfg:CatalogRef.Номенклатура</v8:Type>` после переименования справочника в `Товары` |
| <a id="output-file-conflict"></a>`output-file-conflict` | Error | Два модуля пишут в один и тот же выходной файл | два модуля с одинаковым именем файла в `--out-dir` |
| <a id="dependency-invalid"></a>`dependency-invalid` | Error | Запись зависимости (`packages` манифеста) не по схеме | `"packages": [{ "name": "x" }]` без `version` |
| <a id="dependency-not-locked"></a>`dependency-not-locked` | Error | Зависимость не зафиксирована в `typedbsl.lock.json` | пакет добавлен, `typedbsl install` не запускали |
| <a id="dependency-not-installed"></a>`dependency-not-installed` | Error | Пакет зависимости не установлен (нет каталога) | нет `packages/<имя>/` |
| <a id="dependency-transitive"></a>`dependency-transitive` | Error | Зависимость указана транзитивно — пакетом, а не манифестом | `"packages"` содержит имя пакета вместо своего модуля |
| <a id="unknown-lint-rule"></a>`unknown-lint-rule` | Warning | Управляющий комментарий ссылается на неизвестный код правила | `// typedbsl-lint-disable-next-line no-such-rule` |
| <a id="control-comment"></a>`control-comment` | Warning | Управляющий комментарий `// typedbsl-…` не распознан | `// typedbsl-disable-everything` |
| <a id="orphan-comment"></a>`orphan-comment` | Warning | bsldoc-комментарий ни к чему не относится (висячий) | `/** Описание */` перед пустой строкой и `КонецФункции` |
| <a id="internal-error"></a>`internal-error` | Error | Внутренняя ошибка компилятора (недостижимое состояние) | сбой инварианта — сообщение с просьбой сообщить о проблеме |

## Коды линтера

Коды правил (`LintRuleCodes`) — тоже `Diagnostic.Code`, поэтому они видны в LSP,
CLI и Playground и годятся для подавления (`// typedbsl-lint-disable-next-line
<код>`). Развёрнутое описание каждого правила (что ловит, аналоги, примеры) —
в [`docs/lint-rules.md`](lint-rules.md); здесь — только код → смысл и severity.

Почти все правила — `Warning`; `Error` помечены явно (нарушение soundness или
ограничение платформы, а не code smell).

| Код | Severity | Что ловит |
|---|---|---|
| `unused-type-param` | Warning | generic-параметр не встречается в сигнатуре |
| `missing-return-annotation` | Warning | функция без `: Тип` |
| `missing-return` | Error | объявлен возврат, но не все пути возвращают |
| `break-outside-loop` | Error | `Прервать` вне цикла |
| `continue-outside-loop` | Error | `Продолжить` вне цикла |
| `unreachable-code` | Warning | оператор после `Возврат`/`ВызватьИсключение`/`Прервать`/`Продолжить` |
| `missing-return-value` | Warning | функция без `Возврат <значение>` (вернёт `Неопределено`) |
| `constant-condition` | Warning | `Если Истина`, `Пока Ложь`, `?(Истина, …)` |
| `self-assign` | Warning | `X = X;` |
| `self-compare` | Warning | `X = X`, `X <> X` |
| `empty-except` | Warning | пустой обработчик `Исключение` |
| `double-negation` | Warning | `Не (Не X)` |
| `lonely-if` | Warning | вложенный `Если` в `Иначе` вместо `ИначеЕсли` |
| `useless-return` | Warning | лишний `Возврат;` в конце процедуры |
| `duplicate-condition` | Warning | дублирующееся условие `ИначеЕсли` |
| `duplicate-branch` | Warning | одинаковые ветки `Если`/`ИначеЕсли`/`Иначе` |
| `duplicate-alternative` | Warning | `Число \| Число` в аннотации типа |
| `str-template-args` | Warning | `СтрШаблон`: плейсхолдеров и аргументов не поровну |
| `uninferable-type-param` | Warning | generic-параметр не выводится из аргументов вызова |
| `duplicate-case-branch` | Warning | одинаковые ветки `Выбор` |
| `redundant-null-comparison` | Warning | сравнение с `Неопределено`/`Null` у типа без `Неопределено` |
| `redundant-type-check` | Warning | `ЭтоТипЗнч` там, где тип уже известен |
| `compare-with-boolean` | Warning | `= Истина` / `= Ложь` вместо самого значения |
| `useless-ternary` | Warning | `?(Условие, Истина, Ложь)` |
| `nested-ternary` | Warning | тернарный оператор внутри тернарного |
| `param-reassign` | Warning | присваивание параметру метода |
| `empty-block` | Warning | пустой блок `Если`/цикла/`Попытка` |
| `redundant-object-access` | Warning | `ЭтотОбъект.Метод()` вместо `Метод()` |
| `yoda-conditions` | Warning | `5 = X` (константа слева) |
| `using-goto` | Warning | `Перейти` / метки |
| `unused-lambda-param` | Warning | неиспользуемый параметр лямбды (кроме `_`, `_Имя`) |
| `deep-nesting` | Warning | вложенность блоков больше 4 |
| `too-many-returns` | Warning | больше 5 `Возврат` в функции |
| `missing-bsldoc` | Warning | экспортный метод без bsldoc-комментария |
| `invalid-bsldoc` | Warning | bsldoc неполный (нет описания, «Параметры:», «Возвращаемое значение:») |
| `bsl-api-function-value` | Warning | экспортный метод принимает/возвращает `(…) => …` — из обычного BSL не вызвать |
| `explicit-any` | Warning | явный тип `Любое`/`Any` — типизация выключается |
| `module-var-in-common-module` | Error | `Перем` в общем модуле (платформа не примет) |
| `swallowed-exception` | Warning | исключение проглочено: обработчик не использует ошибку и не перевыбрасывает |
| `too-many-params` | Warning | больше 7 параметров у метода |
| `write-only-record-field` | Warning | поле неэкспортного Record'а только пишется |
| `redundant-extend` | Warning | `Расширить` без новых полей и методов |
| `redundant-coalesce` | Warning | `??` на типе без `Неопределено` |
| `redundant-safe-access` | Warning | `?.` на типе без `Неопределено` |
| `client-common-from-server` | Error | вызов клиентского общего модуля из серверного кода (платформа не примет) |

## Правила изменения реестра

1. Код — kebab-case (`^[a-z][a-z0-9]*(-[a-z0-9]+)*$`), без префиксов: в отчётах
   его и так видно по источнику.
2. Код не переименовывается и не удаляется — только добавляется (как правило
   линтера: на него ссылаются управляющие комментарии и конфигурации CI).
3. Новый код = константа в `DiagnosticCodes`/`LintRuleCodes` + строка в этом
   файле (или в `lint-rules.md` для правил линтера).
4. Коды, меняющие строгость по `--strict` (`Error / Warning` в таблицах),
   эмитятся через `TypeErrorOrWarn`/`TypeErrorOrWarnOnce` — не через прямой
   `Diagnostic` с зашитой severity.

## См. также

- [`docs/lint-rules.md`](lint-rules.md) — правила линтера подробно, управляющие
  комментарии и отключение правил.
- [`docs/limitations.md`](limitations.md) — что компилятор осознанно не
  проверяет.



