# Архитектура TypedBSL

Карта проекта: где что лежит и за что отвечает. Цель — быстро вернуть понимание
проекта в целом и каждой его части.

## Проекты (`src/`)

| Проект | Назначение |
|---|---|
| `TypedBsl.Compiler` | Ядро: парсинг, семантика, lowering, кодогенерация. Не зависит от UI/LSP. |
| `TypedBsl.Testing` | Тестовый фреймворк и прогон в OneScript: `Утверждения.tbsl` + `Тесты.tbsl` (вшиты ресурсами), `TestProjectRunner` (общий для CLI и LSP), `TestDiscovery`, `TestOutputParser`, `OneScriptTestLayout`, `OscriptLocator`. |
| `TypedBsl.Cli` | Консольная утилита (`typedbsl`): single-file, project-режимы и `typedbsl test` (тонкая обёртка над `TestProjectRunner`). |
| `TypedBsl.LanguageServer` | LSP-сервер (diagnostics, completion, hover, signature help, folding, навигация: definition/references/rename/documentSymbol/callHierarchy/inlayHint/codeLens; Test Explorer: `typedbsl/tests/list` и `typedbsl/tests/run`; панель «Проект»: `typedbsl/projects/list`; превью BSL: `typedbsl/compile`; экспорт `.d.tbsl`: `typedbsl/project/export`; вклад метаданных: `typedbsl/metadata/add` и `typedbsl/metadata/kinds`). |
| `TypedBsl.Playground` | WASM-демо (Blazor): редактор + сгенерированный BSL. |

## Конвейер компиляции

```
исходник (.tbsl)
  │ BslParserService (ANTLR)  — текст → дерево разбора
  ▼
AstBuilder  — дерево разбора → AST (TypedBsl.Compiler.Ast)
  │
  ├─ Project mode: ProjectPipeline (Compilation/Project)
  │    LoadProject → LoadMetadata → ValidateRuntime → BuildProjectSymbols →
  │    per-module: CompilationPipeline → RuntimeModuleGenerator
  │
  └─ Single-file: CompilationPipeline (Compilation)
       Passes (Compilation/Passes): CommentCapture → ControlCommentApply →
         ResolveModuleContext → SemanticAnalyze → MatchDesugar → UfcsDesugar →
         SemanticRecheck → Defunctionalize → ContextValidate
       ↓
       Lowering (Lowering/): LetDesugar → SelfTypeSubstitute → RecordDesugar →
         InlineArray/Struct → RecordMethodCallDesugar → RecordResolve →
         EscapeAnalysis → RewriteHoFBodies → LambdaMaterializer
       ↓
       BslCodeGenerator (Codegen) — AST → BSL-текст
```

Ключевая идея: **всё в Compiler — это последовательность проходов над AST**.
Проходы двух видов:

- `IAstPass` (`Compilation/Passes/`) — трансформация одного модуля, производит
  `ModuleAst` + диагностики. Запускаются `CompilationPipeline`.
- `IProjectPass` (`Compilation/Project/`) — работают с целым проектом (несколько
  модулей), производят `ProjectPipelineResult`. Запускаются `ProjectPipeline`.

## Структура `TypedBsl.Compiler`

### Корень
`AstBuilder`, `BslParserService`, `ParseError`, `GeneratedNames`, `GlobalUsings` —
публичные «точки входа» компилятора. `GeneratedNames` — единый источник имён,
генерируемых в выходном BSL (`__typedbsl_*`).

### `Ast/` — узлы AST (чистые данные)
`Declarations`, `Expressions`, `Statements`, отдельные узлы (`LambdaExprAst`,
`CaseExprAst`, ...). Никакой логики — только структуры. `MethodContext`,
`SourceSpan` — служебные типы AST.

### `Codegen/` — генерация BSL
`BslCodeGenerator` — AST → BSL-текст (helper'ы HoF, record-конструкторы, диспетчеры).
`IntrinsicRegistry` — таблица интринсиков (`Преобразовать` → Map, ...).

### `Compilation/` — конвейер компиляции
- `CompilationPipeline` — single-file конвейер.
- `IAstPass`, `PassContext`, `ModuleKind`, `ControlCommentParser`, `ProjectManifest`.
- `SourceComments` — чтение комментариев исходника лексером (общее для
  захвата комментариев и подавлений линтера); `LintSuppressions` — управляющие
  комментарии `// typedbsl-lint-disable…` (P4-14d).
- `Passes/` — `IAstPass`-проходы.
- `Project/` — проект: `ProjectPipeline`, `ProjectContext`, `ProjectSymbolTable`,
  `RuntimeModuleGenerator`, загрузка/валидация модулей.

### `Lowering/` — понижение AST (сахар → примитивы)
`LetDesugar`, `SelfTypeSubstitute` (P-6: Self-тип Record'а `ЭтотТип` → имя самого
Record'а, до семантики), `InlineArray/StructDesugar`, `RecordDesugar`/
`RecordMethodCallDesugar`/`RecordResolve`, `RecordAliasMaterialize` (поля
именованного производного Record'а `Рекорд Имя = <тип>` из семантики — в AST),
`EscapeAnalysis`, `RewriteHoFBodies`, `LambdaMaterializer`.

### `Semantics/` — типы, анализ, данные
- `Types/` — определения типов: `Type` (базовый + `PrimitiveType`, `NamedType`,
  `FunctionType`, `UnknownType`, `TypeConversion`), `RecordType`, `StructType`,
  `ArrayType`, `MapType`, `TableType`, `ValueTableType` (`ТаблицаЗначений<Record>`),
  `QuerySelectionType` (`ВыборкаИзРезультатаЗапроса<Record>`),
  `QueryResultType` (`РезультатЗапроса<Record>`, P2-15i), `TreeValueType`
  (`ДеревоЗначений<Record>`), `TreeRowType` (`СтрокаДереваЗначений<Record>`) и
  `TreeRowCollectionType` (`КоллекцияСтрокДереваЗначений<Record>`) — дерево по
  группировкам (P2-15i), `QuerySchemaMap` (подстановка схемы в типы методов
  контейнеров запроса),
  `MetadataCollectionType` (`КоллекцияОбъектовМетаданных<Вид>`, P2-16c),
  `PlatformType`, `UnionType`, `TypeVarType`,
  а также `TypeCompat` (совместимость), `TypeUnifier` и `DerivedRecords`
  (производные Record'ы: `БезПолей<Point, "А">`, `ТолькоПоля<Point, "А">`,
  `Расширить<Point, {Цвет: Строка}>` / `Расширить<Point, Размер>`).
- `Analysis/` — семантический анализ: `SemanticAnalyzer` (типизация выражений,
  member access, вызовы, narrowing), `FreeVarCollector` (свободные переменные),
  `Defunctionalizer` (специализация HoF), а также линтер (`LintRuleCodes`,
  `AstFingerprint`, `BsldocLint` — правило 33: bsldoc экспортных методов,
  проверяется проходом `BsldocLintPass` до `RecordDesugarPass`, т. к. нужен
  исходник).
- `Metadata/` — загрузка метаданных из выгрузки 1С (`MetadataLoader` — Designer
  XML либо EDT `.mdo`, `MetadataIndex`, `MetadataTypeMapper`).
- `Platform/` — платформенные данные 1С из JSON (`platform-types.json`,
  `platform-functions.json`, `platform-overrides.json`): `PlatformTypeRegistry`,
  `PlatformFunctionRegistry`, `PlatformTypeFactory` (шаблон-специализация).
- `Query/` — запросы для LSP: `TypeInfoProvider` (тип в позиции; `lint: true` — отдельный прогон правил линтера для фоновых диагностик LSP; `TypeInfoProvider.Navigation.cs` —
  переход к определению/типу, использования, переименование, иерархия вызовов),
  `NavigationIndex`/`NavigationIndexBuilder` (вхождения имён с целью, по исходному AST),
  `DocumentSymbols` (структура файла), `SelectionRanges`, `InlayHints`, `TypeMembers`
  (completion), `AstQuery`, `FoldingRanges`, `SignatureHelpData`.
- Инфраструктура (в корне): `Symbol` (scope/символы), `Diagnostic`,
  `CommentAttachments`, `BinaryOpPrecedence`, `CrossModuleRecordUsage`,
  `RecordMethodCallInfo`.

## Примечания

- Пространства имён соответствуют папкам. Семантический тип `Type` живёт в
  `Semantics/Types` и доступен как `Type` через `GlobalUsings.cs` (алиас,
  чтобы не конфликтовать с `System.Type`).
- `GeneratedNames.cs` — все `__typedbsl_*`-имена, чтобы не размазывать по коду.
