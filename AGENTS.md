# AGENTS.md

Ориентация для ИИ-агентов (и новых разработчиков). Цель — за минуту понять, что
это за проект, как его собирать и где что лежит. Дополняет (не заменяет) README
и ARCHITECTURE.

## 1. Что это

**TypedBSL** — транспилятор расширенного языка TypedBSL в обычный BSL (язык
1С:Предприятие). TypedBSL добавляет статическую типизацию, лямбды, generics,
union-типы, pattern matching, records и синтаксический сахар (inline-массивы и
структуры). Результат — обычный BSL, работающий на штатной платформе 1С.

C# / .NET 8. Язык исходников и комментариев — русский.

## 2. Команды

```bash
dotnet build -c Debug          # сборка (регенерирует ANTLR-парсер из .g4)
dotnet test  -c Debug          # тесты (~840 тестов, 2 проекта)
```

Тесты — главный «контракт»: рефакторинг безопасен, пока `dotnet test` зелёный.
Тесты используют точный текст генерируемого BSL — при изменении кодогенерации
их нужно обновлять осознанно.

## 3. Карта кода

Подробная карта — в `ARCHITECTURE.md`. Кратко:

| Папка | Что делает |
|---|---|
| `src/TypedBsl.Compiler` | Ядро: парсинг → семантика → lowering → кодогенерация. |
| `src/TypedBsl.Cli` | CLI `typedbsl` (single-file и project-режимы). |
| `src/TypedBsl.Testing` | Тестовый фреймворк TypedBSL (`Утверждения.tbsl`, `Тесты.tbsl` — вшиты ресурсами) и общий прогон: `TestProjectRunner`, `TestDiscovery`, `TestOutputParser`, `OneScriptTestLayout`, `OscriptLocator`. Им пользуются `typedbsl test` (CLI) и LSP-сервер (Test Explorer в VS Code). |
| `src/TypedBsl.LanguageServer` | LSP-сервер (diagnostics, completion, hover, signature help, folding). |
| `src/TypedBsl.Playground` | WASM-демо (Blazor). |
| `tests/TypedBsl.Tests` | Тесты компилятора (юнит + pipeline). |
| `tests/TypedBsl.LanguageServer.Tests` | Тесты LSP. |
| `vscode-extension` | Расширение VS Code (TypeScript). |

Внутри компилятора (`src/TypedBsl.Compiler`):

- `Ast/` — узлы AST (чистые данные, без логики).
- `AstBuilder.cs` (корень) — дерево ANTLR → AST.
- `Semantics/Types/` — определения типов (`Type`, `RecordType`, `StructType`, `ArrayType`, `MapType`, `TableType`, `PlatformType`, `UnionType`, `TypeVarType`).
- `Semantics/Analysis/` — `SemanticAnalyzer` (типизация), `FreeVarCollector`, `Defunctionalizer`.
- `Semantics/Platform/` — платформенные данные 1С из JSON.
- `Semantics/Metadata/` — метаданные из выгрузки 1С: Designer (`Configuration.xml`
  + папки видов, `MetadataLoader`) и EDT (`src/Configuration/Configuration.mdo`,
  `MetadataEdtLoader`) — индекс один.
- `Semantics/Query/` — запросы для LSP (тип в позиции, completion).
- `Compilation/Passes/` — проходы над модулем (`IAstPass`).
- `Compilation/Project/` — проходы над проектом (`IProjectPass`).
- `Lowering/` — понижение сахара (`RecordDesugar`, `LetDesugar`, лямбды и т.д.).
- `Codegen/` — `BslCodeGenerator` (AST → BSL-текст).
- `Grammar/` — `BSLLexer.g4` / `BSLParser.g4` (ANTLR).

## 4. Ключевые термины

- **BSL** — базовый язык 1С. **TypedBSL** — надстройка, которую мы транспилируем.
- **Record** (user-record) — пользовательский тип, сахар над «Соответствием»,
  с методами и `this`. **`RecordType`** — его представление в системе типов.
- **PlatformType** — экземпляр платформенного объекта (`СправочникСсылка.X`,
  `ДокументОбъект.X`). Отделён от `RecordType` (не путать).
- **StructType / TableType** — структура (литерал `{...}`) и табличная часть.
- **Pass (проход)** — трансформация AST. `IAstPass` — по модулю, `IProjectPass` —
  по проекту. Lowering — тоже проходы.
- **Lowering** — замена сахара на примитивы (лямбды → helper-функции, record →
  структура с маркером `__typedbsl_type`).

## 5. Подводные камни (важно!)

1. **`Type` ≠ `System.Type`.** Семантический тип — `TypedBsl.Compiler.Semantics.Types.Type`.
   В компиляторе он доступен как `Type` через `GlobalUsings.cs` (глобальный алиас).
   `System.Type` использовать только по полному имени (см. `PassContext`).

2. **Имена генерируемого кода** (`__typedbsl_*`) — только через `GeneratedNames.cs`.
   Не хардкодить строки в кодогенераторе/lowering'е.

3. **Платформенные данные — из JSON, не из кода.**
   `platform-types.json` / `platform-functions.json` генерируются из справки 1С
   (hbk). Ручные правки — в `platform-overrides.json`. `PlatformTypeFactory`
   специализирует шаблоны `<Имя справочника>` → конкретную сущность.

4. **Циклическая зависимость разорвана намеренно.** `TypeConversion.MapNamed` не
   резолвит шаблонные имена (`<Имя справочника>`, HTML-экранированные
   `&lt;...&gt;`) в `PlatformType` — иначе `PlatformTypeRegistry.Load()` уходил бы
   в рекурсию.

5. **Грамматика — ANTLR.** Парсер регенерируется при сборке из `Grammar/*.g4`.
   Лексер case-insensitive (`options { caseInsensitive=true; }`), ключевые слова
   заданы парами русский|английский. Артефакты ANTLR (`Grammar/.antlr/`,
   `Grammar/antlr4.Core/`) — в `.gitignore`.

6. **namespace = папка.** Не создавать файл в папке X с namespace Y.

7. **Большие файлы** разбиваются на `partial`-классы с суффиксом по зоне
   (`SemanticAnalyzer.Expressions.cs` и т.п.), а не в один файл.

## 6. Как быстро разобраться в конкретной задаче

- «Где парсится синтаксис X?» → `Grammar/*.g4` → `AstBuilder.cs` → узел в `Ast/`.
- «Как проверяется тип выражения?» → `SemanticAnalyzer.Expressions.cs` (`TypeOf*`).
- «Как генерится BSL для конструкции?» → `BslCodeGenerator.cs`.
- «Как разворачивается сахар?» → соответствующий pass в `Lowering/` или `Compilation/Passes/`.
- «Откуда берётся метод платформенного типа?» → `Semantics/Platform/` + JSON.

## 7. Конвенции кода

- Язык комментариев — русский; термины (`Record`, `PlatformType`) — на языке домена.
- Имена типов/полей — как в 1С (`Число`, `Строка`, `СправочникСсылка`).
- Диагностики — через `Diagnostic` (с severity Error/Warning); `_strict` управляет
  строгостью.
- Файлы с BOM (UTF-8). Кириллица в исходниках — обычное дело.

## 8. Принятие решений (два барьера)

Любая идея/фича проходит через два барьера, прежде чем стать решением:

1. **Как это сделано у других** (C#, TypeScript, Rust) — сверяемся с устоявшимся
   дизайном, не изобретаем своё без причины.
2. **Как это отразится на проекте в целом** — влияние на конвейер, расширяемость,
   долговую нагрузку.

Следствие: пункты backlog'а (см. `docs/backlog.md`) — это **наброски**, а не
обязательства. Предложенный в наброске синтаксис/формат — гипотеза для проверки,
а не финальное решение. Пример: формат внешних деклараций — `.d.tbsl` (по аналогии
с TypeScript `.d.ts`), а не `.tbsd`.
