# Правила линтера TypedBSL (`--lint`)

Реестр: что уже реализовано, что в пуле идей и откуда взяты аналоги.

Актуально на: **v0.6.0-beta**.

## Как устроено

- Включается флагом `--lint` (CLI, single-file и project-режим) и
  `CompilationPipeline.CreateWithLint()`. В LSP пока не включается (P4-14).
- Реализация: `src/TypedBsl.Compiler/Semantics/Analysis/SemanticAnalyzer.Lint.cs`
  (правила 1–6 и 18: возвраты, generic-параметры, циклы, недостижимый код) и
  `SemanticAnalyzer.LintSmells.cs` (правила 7–17: code smells по узлам AST, обход
  через `AstQuery.ChildrenOf`; структурное сравнение — `AstFingerprint.cs`).
- У каждой диагностики линтера есть стабильный код (`Diagnostic.Code`, kebab-case)
  из `Semantics/Analysis/LintRuleCodes.cs` — по нему работает подавление
  управляющими комментариями (см. ниже).
- Подавление: `Compilation/LintSuppressions.cs`, применяется в
  `SemanticAnalyzePass` (нужен `PassContext.SourceText`; без исходника — no-op).
  Комментарии читаются лексером (`Compilation/SourceComments.cs`), а не поиском
  `//` по тексту — «комментарий» внутри строкового литерала не сработает.
- Тесты: `tests/TypedBsl.Tests/LintRulesTests.cs`, `LintSuppressionTests.cs`,
  `ReturnFlowTests.cs`.
- Реестр ведётся вручную: новое правило = код в `LintRuleCodes` + строка здесь +
  тест + обновлённое описание `--lint` в `README.md`.

## Модель severity

| Severity | Когда применять | Пример |
|---|---|---|
| Error | гарантированный баг, нарушение soundness | `Функция` объявляет `: Число`, но `Возврат` нет |
| TypeErrorOrWarn | типизация: Warning, в `--strict` — Error | (lint-правила пока не используют, см. P4-14a) |
| Warning | code smell, не блокер | `X = X;`, пустой `Исключение` |

## Реализованные правила

| # | Правило | Код | Severity | Что ловит | Аналоги |
|---|---|---|---|---|---|
| 1 | Неиспользуемый generic-параметр | `unused-type-param` | Warning | `Функция А<Б>()` — `<Б>` не встречается в сигнатуре | — |
| 2 | Функция без типа возврата | `missing-return-annotation` | Warning | `Функция А() … КонецФункции` без `: Тип` | ESLint `noImplicitAny` (по духу) |
| 3 | Объявлен возврат, но нет `Возврат` | `missing-return` | Error | `Функция А(): Число КонецФункции`, не все пути возвращают | BSL LS `AllFunctionPathMustHaveReturn` |
| 4 | `Прервать`/`Продолжить` вне цикла | `break-outside-loop`, `continue-outside-loop` | Error | рантайм-ошибка в 1С | — |
| 5 | Недостижимый код | `unreachable-code` | Warning | оператор после `Возврат`/`ВызватьИсключение`/`Прервать`/`Продолжить` в том же блоке | ESLint `no-unreachable`; BSL LS `UnreachableCode` |
| 6 | Функция без `Возврат X` | `missing-return-value` | Warning | `Функция` без `Возврат <значение>` (вернёт `Неопределено`) | BSL LS `FunctionShouldHaveReturn` |
| 7 | Константное условие | `constant-condition` | Warning | `Если Истина`/`Если Ложь`, `ИначеЕсли Истина`, `?(Истина, …)`, `Пока Ложь`, `Пока Истина` без выхода из цикла | ESLint `no-constant-condition` |
| 8 | Присваивание самому себе | `self-assign` | Warning | `X = X;` | ESLint `no-self-assign`; BSL LS `SelfAssign` |
| 9 | Сравнение с самим собой | `self-compare` | Warning | `Если X = X Тогда`, `X <> X`, `X < X` | ESLint `no-self-compare`; PVS-Studio V3001; BSL LS `IdenticalExpressions` |
| 10 | Пустой обработчик исключения | `empty-except` | Warning | `Попытка … Исключение КонецПопытки;` | BSL LS `EmptyCodeBlock`; стандарт 1С «Обработка исключений» |
| 11 | Двойное отрицание | `double-negation` | Warning | `Не (Не X)` (грамматика допускает один `Не`, поэтому только со скобками) | BSL LS `DoubleNegatives` |
| 12 | Вложенный `Если` в `Иначе` | `lonely-if` | Warning | `Иначе` + единственный оператор `Если` вместо `ИначеЕсли` | ESLint `no-lonely-if` |
| 13 | Лишний `Возврат` в конце процедуры | `useless-return` | Warning | `… Возврат; КонецПроцедуры` | ESLint `no-useless-return` |
| 14 | Дублирующееся условие `ИначеЕсли` | `duplicate-condition` | Warning | `Если X Тогда … ИначеЕсли X Тогда …` — ветка недостижима (сравнение структурное, регистронезависимое) | ESLint `no-dupe-else-if`; BSL LS `IfElseDuplicatedCondition` |
| 15 | Одинаковые ветки `Если` | `duplicate-branch` | Warning | `Если X Тогда A; Иначе A;` — совпадающий код веток `Если`/`ИначеЕсли`/`Иначе` | PVS-Studio V3004; BSL LS `IfElseDuplicatedCodeBlock` |
| 16 | Дублирующаяся альтернатива union-типа | `duplicate-alternative` | Warning | `Число \| Число` в аннотации типа (`UnionType.Normalize` молча выбрасывает дубль) | — |
| 17 | `СтрШаблон`: плейсхолдеры vs аргументы | `str-template-args` | Warning | `СтрШаблон("%1 %2", А)` — не хватает аргумента, `СтрШаблон("%1", А, Б)` — лишний | PVS-Studio V3025; BSL LS `IncorrectUseOfStrTemplate` |
| 18 | Generic-параметр не выводится из аргументов | `uninferable-type-param` | Warning | `Функция Ф<Т>(): Т` — `Т` только в типе возврата: вызов его не выведет | — |

Правило 7 для циклов сознательно мягче ESLint: `Пока Истина Цикл … Прервать;
КонецЦикла;` — обычный в 1С паттерн, Warning выдаётся только если выхода из цикла
нет вовсе (`Прервать` этого цикла, `Возврат`, `ВызватьИсключение`; `Возврат` внутри
лямбды выходом не считается).

Правила 14–16 сравнивают по смыслу, а не по тексту: `AstFingerprint` строит
канонический отпечаток узла без привязки к позициям, имена и ключи в нижнем
регистре (BSL регистронезависим), поэтому `X > 0` и `x > 0` — одно условие, а
`Сообщить("a")` в разных ветках — один и тот же код. Пустые ветки правило 15 не
сравнивает (их ловит `no-empty` из пула идей). Дубль в or-паттерне `Когда A | A`
правилом 16 не проверяется: это уже `Error` семантики («Недостижимый
паттерн/литерал»). Правило 17 смотрит только литеральный шаблон (константные
строки линтер не сворачивает), понимает `%1`…`%10` и экранирование `%%`;
`Формат` — пока в пуле идей (своя семантика плейсхолдеров, нужна отдельная проверка).
Правило 18 — про сигнатуру: если `Т` встречается только в типе возврата, вывести
его из фактических аргументов нельзя, а явного синтаксиса `Ф<Число>()` в языке нет.

## Управляющие комментарии (подавление правил)

Правило можно выключить в точке кода — по аналогии с ESLint
(`// eslint-disable-next-line`) и BSL Language Server (`// BSLLS:…-off`):

```bsl
// typedbsl-lint-disable-next-line self-assign
Х = Х;

Х = Х; // typedbsl-lint-disable-line self-assign

// typedbsl-lint-disable constant-condition
Если Истина Тогда
    …
КонецЕсли;
// typedbsl-lint-enable constant-condition
```

| Комментарий | Где действует |
|---|---|
| `// typedbsl-lint-disable-next-line <коды>` | следующая строка |
| `// typedbsl-lint-disable-line <коды>` | строка самого комментария (trailing) |
| `// typedbsl-lint-disable <коды>` | от строки комментария до парного `-enable` или до конца файла |
| `// typedbsl-lint-enable <коды>` | включает правило со следующей строки |

- Коды — из таблицы выше, через запятую и/или пробел; без списка или `*` — все
  правила.
- Причина — после `--`: `// typedbsl-lint-disable-next-line self-assign -- так задумано`.
- Ключевые слова и коды — без учёта регистра (`Self-Assign` = `self-assign`).
- Подавляются только lint-правила (диагностики с кодом из `LintRuleCodes`);
  ошибки типизации и синтаксиса — нет, даже под `// typedbsl-lint-disable` без
  списка правил.
- Неизвестный код (`self-asign`) — `Warning` с позицией комментария; правило при
  этом не считается подавленным (опечатка не «глушит» молча).
- Комментарии служебные: `CommentCapturePass` их пропускает, в BSL-вывод они не
  попадают (как и `// typedbsl --module-type=…`). `ControlCommentParser` их тоже
  не считает control comment'ами модуля.
- Подавление построчное: диагностика гасится, если её строка начала попадает в
  зону действия комментария (мультистрочная конструкция подавляется по строке
  `Функция`/`Если`/оператора, на которой стоит спан).

## Пул идей

Порядок — по отношению «польза / ложные срабатывания». Проверки, которых нет в
BSL Language Server (или которые есть только в ESLint / PVS-Studio), помечены
**[T]** — повод для нового синтаксиса TypedBSL.

### A. Надёжность (высокий приоритет, кандидаты на ближайшие итерации)

| Правило | Что ловит | Аналоги |
|---|---|---|
| Одинаковые ветки `Выбор` | разные `Когда` с совпадающим телом (обобщение правила 15 на `Выбор`) | PVS-Studio V3004 |
| Лишнее сравнение с `Неопределено` | `X: Число` (в типе нет `Неопределено`) → `Если X = Неопределено Тогда` всегда ложь **[T]** | `@typescript-eslint/no-unnecessary-condition` |
| `ЭтоТипЗнч` по точному типу | `X: Число` → `ЭтоТипЗнч(X, Число)` всегда истина **[T]** | `@typescript-eslint/no-unnecessary-condition` |
| `Формат`: аргументы vs шаблон | `Формат("%1 %2", А)` — не хватает аргумента (у `СтрШаблон` уже правило 17) | PVS-Studio V3025; BSL LS `IncorrectUseOfStrTemplate` |
| `Попытка … Исключение` без обработки ошибки | тело `Исключение` не обращается к `ОписаниеОшибки()` / `ИнформацияОбОшибке()` и не пробрасывает `ВызватьИсключение` | стандарт 1С «Обработка исключений» |
| Неиспользуемая локальная переменная / параметр / локальный метод (отложено) | нужен collector идентификаторов: `Shadow` / `NarrowScope`, лямбды, деструктуризация `let`, переменные циклов, строковые ключи `Структура.Вставить("Ключ")` | ESLint `no-unused-vars`; BSL LS `UnusedLocalVariable`, `UnusedParameters`, `UnusedLocalMethod` |
| Противоречивый guard | `X: A`, затем `ЭтоТипЗнч(X, B)` — сужение невозможно (см. `docs/limitations.md`) **[T]** | — |

### B. Стиль и читаемость (низкий приоритет: шумно на существующем коде 1С)

| Правило | Что ловит | Аналоги |
|---|---|---|
| Сравнение с `Истина` / `Ложь` | `Если Флаг = Истина Тогда` | BSL LS `CompareWithBoolean` |
| Избыточный тернарник | `?(Условие, Истина, Ложь)`, вложенные `?(…)` **[T]** | BSL LS `UselessTernaryOperator`, `NestedTernaryOperator` |
| Присваивание параметру | `Процедура П(X: Число) X = X + 1;` | ESLint `no-param-reassign`; BSL LS `RewriteMethodParameter` |
| Пустой блок / лишняя `;` | `Если … Тогда КонецЕсли;` | ESLint `no-empty`; BSL LS `EmptyCodeBlock`, `EmptyStatement` |
| Магические числа и дубли строк | `44`, `"Документ.Продажа"` × 5 | BSL LS `MagicNumber`, `DuplicateStringLiteral` |
| `ЭтотОбъект.` в методах объекта | `ЭтотОбъект.Метод()` → `Метод()` | BSL LS `RedundantAccessToObject` |
| Yoda-условия | `Если 5 = X Тогда` | BSL LS `YodaConditions` |
| `Перейти` (goto) | метки и переходы | BSL LS `UsingGoto` |
| Сложность и длина | `CognitiveComplexity` / `CyclomaticComplexity`, `MethodSize`, `NestedStatements`, `TooManyReturns` | ESLint `complexity`, `max-lines-per-function` |
| Закомментированный код | мёртвые блоки в `//` | BSL LS `CommentedCode` |

### C. Специфика TypedBSL (новый синтаксис)

| Правило | Что ловит | Аналоги |
|---|---|---|
| `Выбор`: `Когда _` не последняя | wildcard-ветка делает следующие недостижимыми | ESLint `default-case`, `no-fallthrough` |
| `Выбор` без `Иначе` и без покрытия union | уже проверяет семантика (exhaustiveness) — линтеру не нужно | — |
| Лямбда: неиспользуемый параметр | `(X, Y) => X + 1`; соглашение — `_` для игнорируемых **[T]** | ESLint `no-unused-vars` (args) |
| `let`: неиспользуемая привязка деструктуризации | `let [A, B] = Пары();` — `B` не читается **[T]** | ESLint `no-unused-vars` |
| Record: поле, которое никогда не читается | объявлено в `record`, пишется, но не читается **[T]** | — |
| Record: `расширить` без новых полей/методов | `Расширить<A>` с тем же набором **[T]** | — |
| `Асинх`: `Ждать` в не-асинх контексте | правила появятся вместе с P3-2 | — |

### D. Вне области линтера компилятора

Проверки метаданных, форм, запросов, структуры модуля и форматирования — это
BSL Language Server (`Query*`, `NonStandardRegion`, `MissingSpace`, …), АПК и
EDT v8-code-style. См. также `docs/limitations.md`.

## Источники

- Стандарты разработки 1С и реестр диагностик (BSL LS, АПК, EDT v8-code-style):
  <https://v8std.ru/>.
- Диагностики BSL Language Server:
  <https://github.com/1c-syntax/bsl-language-server/tree/develop/docs/diagnostics>.
- ESLint: <https://eslint.org/docs/latest/rules/>,
  `@typescript-eslint`: <https://typescript-eslint.io/rules/>.
- PVS-Studio: <https://pvs-studio.com/en/docs/warnings/>.
