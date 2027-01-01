# Менеджер пакетов TypedBSL: дизайн и план работ (v0.10.0-beta)

Статус: **реализовано в v0.10.0-beta** — чек-лист §8 закрыт целиком (шаги 1–11),
   включая каталог `zerobig/TypedBSL.registry` и первые опубликованные пакеты;
   выпуск `v0.10.0-beta` опубликован.
Дата решений: 2026-12-29. Целевой релиз: **v0.10.0-beta**.

Ключевые решения:

1. **Пакет — это исходники + манифест.** Модули пакета компилируются в проект
   потребителя: в результате одна общая `.cfe` (свой код + код библиотек), один
   диспетчер лямбд (суффикс проекта-потребителя). Отдельных `.cfe` на библиотеку
   не предполагается.
2. Модули пакета с `external: true` — по-прежнему **декларации** (`.d.tbsl`,
   не компилируются). Это пакеты-декларации чужого кода:
   `typedbsl-types-bsp`, `typedbsl-types-connector`, `typedbsl-types-s3-ssl`.
3. Версия пакета в каталоге прибита к **коммиту** (не к тегу) — теги в
   репозиториях-источниках могут быть любыми (`0.5.0`, `v1.0.0`).
4. Каталог пакетов — **отдельный репозиторий** `zerobig/TypedBSL.registry`
   (индекс + записи пакетов + CI-валидация публикаций через PR).
5. MVP включает оба способа подключения (это не флаг, а свойство модуля):
   исходники компилируются, декларации подключаются как внешние.

---

## 1. Что такое пакет

- Пакет = TypedBSL-проект (`typedbsl.json` + исходники) в git-репозитории,
  опционально в подкаталоге (`path`): `zod-1c` → `typedbsl/`,
  `typedbsl-types-bsp` → `bsp/` в репозитории `TypedBSL.types`.
- Публичная поверхность пакета — его модули, кроме служебных.
  Служебный модуль (пример, отладка) помечается в манифесте пакета
  `"publish": false` и потребителю не поставляется:

  ```json
  { "file": "common/ПримерОбщегоМодуляСервер.tbsl", "name": "ПримерОбщегоМодуляСервер",
    "kind": "server-common", "publish": false }
  ```

  Требуется для `TypedBSL.types` (там примеры попадали бы в проект потребителя)
  и для `zod-1c` (`Zod_Схема` — `object-module`, см. §9).

- Правило подключения модуля пакета в проект потребителя (без флагов):

  | Модуль пакета | Что делает компилятор потребителя |
  |---|---|
  | `external: true` | внешняя декларация (`ExternalModule`), не компилируется — типы для проверки |
  | обычный `.tbsl` | обычный модуль проекта: компилируется в общий вывод (одна `.cfe`) |
  | `publish: false` | пропускается |

- Не ставить рядом отдельное расширение с тем же пакетом (модули продублируются
  в конфигурации) — в документацию.
- `metadata` и `tests` пакета **игнорируются** (типы платформы берутся из
  `metadata` потребителя; чужой путь `../../TypedBSL.1c/SSL…xml` ломал бы загрузку).
  Свои объекты метаданных пакет приносит **вкладом** — поле `provides.metadata`
  (формат версии 3): папка с XML в раскладке выгрузки Designer без
  `Configuration.xml`, читается `MetadataLoader.LoadMerged` вместе с выгрузкой
  потребителя (PKG-7a/7b, см. `docs/packages.md` и
  `docs/design/drafts/package-metadata.md`).
- Модули пакета с `kind` не «общий модуль» (`object-module`, модули форм)
  требуют соответствующего объекта в конфигурации потребителя (`config-path`).
  Для библиотек их обычно исключают (`publish: false`) — решается при публикации
  конкретного пакета.
---

## 2. Форматы

### 2.1 `typedbsl.json` потребителя — формат версии 2

```json
{
  "version": 2,
  "name": "моя-конфигурация",
  "metadata": "../src",
  "dependencies": {
    "zod-1c": "^0.5.0",
    "typedbsl-types-bsp": "1.0.0",
    "zod-1c-local": { "path": "../zod-1c/typedbsl" }
  },
  "modules": [ ...как раньше... ],
  "tests": [ ...как раньше... ]
}
```

- `dependencies` — объект «имя пакета → спецификация»:
  - строка — диапазон версии: точная (`0.5.0`), `^0.5.0`, `~0.5.0`;
  - объект `{ "path": "../zod-1c/typedbsl" }` — локальный каталог (разработка
    библиотеки и её потребителя одновременно), в lock не попадает.
- `version`: `ProjectManifest.CurrentVersion` 1 → **2** (зависимости), затем → **3**
  (поле `provides`, PKG-7a — см. §2.5); загрузчик принимает 1, 2 и 3;
  `package add` пишет `DependenciesVersion = 2` (не 3: `provides` в манифесте
  потребителя не появляется). Смысл: старый `typedbsl` v0.9 на манифесте с
  `dependencies` падает с «Обновите typedbsl», а не молчит и не выдаёт потом
  «Переменная 'Zod' не определена».
- `modules[].publish` — новое опциональное поле (default `true`), имеет смысл,
  когда проект — пакет.

### 2.2 `typedbsl.lock.json` (коммитится)

```json
{
  "version": 1,
  "packages": {
    "zod-1c": {
      "requested": "^0.5.0",
      "version": "0.5.0",
      "source": {
        "type": "github",
        "repo": "zerobig/zod-1c",
        "path": "typedbsl",
        "commit": "3f28a59826e45e7c8f19ae59714a405c2c501eea"
      },
      "contentHash": "sha256:<hex>"
    }
  }
}
```

- Lock — единственный источник истины для компилятора (компилятор **не ходит в
  сеть**): версия, коммит, каталог, хеш.
- `contentHash` — sha256 **канонического дерева** каталога пакета
  (отсортированные относительные пути + по-файловые sha256). Хеш zip-архива
  GitHub не годится: codeload-архивы у GitHub не байт-стабильны.

### 2.3 Каталог `zerobig/TypedBSL.registry`

```
index.json                       ← для search/list: name, latest, description, repository
packages/zod-1c.json             ← все версии пакета
packages/typedbsl-types-bsp.json
schemas/package-entry.schema.json
.github/workflows/validate.yml   ← проверка PR
README.md                        ← как опубликовать пакет
```

Запись `packages/zod-1c.json`:

```json
{
  "name": "zod-1c",
  "description": "Zod-подобная валидация схем для 1С",
  "repository": "https://github.com/zerobig/zod-1c",
  "versions": {
    "0.5.0": {
      "commit": "3f28a59826e45e7c8f19ae59714a405c2c501eea",
      "path": "typedbsl",
      "contentHash": "sha256:<hex>",
      "size": 512000,
      "files": 42
    }
  }
}
```

- Скачивание: `https://codeload.github.com/{owner}/{repo}/zip/{commit}`
  (без API-лимитов и без git на машине) → распаковать → взять поддерево `path`.
- Каталог неизменяем: опубликованную версию менять нельзя (CI проверяет diff и
  `contentHash`); ошибка исправляется новой версией.
- Кэш каталога: `%LOCALAPPDATA%/TypedBSL/registry/`, TTL 24 ч, `--refresh`,
  `--offline`.
- Источник каталога переопределяется: `--registry <dir|url>` или env
  `TYPEDBSL_REGISTRY` → корпоративные зеркала и **тесты без сети**.
- `index.json` генерируется CI из `packages/*.json` (одна точка правды).

### 2.4 Раскладка на диске у потребителя

```
<проект>/
  typedbsl.json                 ← в git
  typedbsl.lock.json            ← в git
  .typedbsl/packages/<name>/<version>/…   ← распакованный каталог пакета, в .gitignore
```

- Кэш скачанных архивов: `%LOCALAPPDATA%/TypedBSL/archives/<repo>@<commit>.zip`
  (чтобы не качать одно и то же в разных проектах).
- `.typedbsl/` должен попадать в `.gitignore` (дописывает `typedbsl --init`).

### 2.5 Вклад метаданных: `provides` (формат версии 3, PKG-7a/7b)

```json
{
  "version": 3,
  "name": "zod-1c",
  "metadata": "../../TypedBSL.1c/SSL",
  "provides": { "metadata": "metadata" },
  "modules": [ ... ]
}
```

- `provides` — объект, а не строка: следующие виды вкладов (формы, права)
  добавляются полями и не ломают уже написанные манифесты.
- `provides.metadata` — путь к папке объектов **внутри** папки проекта/пакета:
  раскладка выгрузки Designer (`Catalogs/*.xml`, `Documents/*.xml`, … — папки
  видов из `MetadataKind.All`), без `Configuration.xml` и без определяемых типов.
  `..` и абсолютный путь — ошибка (`metadata-contribution-invalid`).
- `metadata` (окружение) у пакета по-прежнему игнорируется: это разные поля и
  разные смыслы (окружение — где типизируется сам проект, вклад — что он
  приносит потребителю).
- Версия формата 3: манифест с `provides` под версией 1/2 — ошибка загрузки
  (`LoadProjectPass`), иначе старый typedbsl молча потерял бы объекты вклада.
  `ProjectManifest.DependenciesVersion` (2) остаётся для `package add`: он не
  добавляет `provides`.
- Читает и сливает `MetadataLoader.LoadMerged(startDirectory, contributions)`:
  корни по порядку — выгрузка потребителя → свой вклад → вклады пакетов.
  Объект с тем же `(Kind, Name)` и тем же `uuid` — тот же объект (потребитель
  уже выгрузил прошлую сборку), молча побеждает вклад; `uuid` другой или
  отсутствует — `metadata-contribution-conflict` (Error, обе стороны в тексте).
- Вклад приносит `ProjectContext.MetadataContributions` (`MetadataContribution`:
  абсолютный путь, путь из манифеста, подпись-источник для диагностик).
- Установка ≠ копирование (PKG-7c): объекты читаются из
  `.typedbsl/packages/<имя>/<версия>/…` на сборке; материализация — `CFG-2`.
- Вклад — только **свои** объекты (`provides.metadata`). Изменить существующий
  объект конфигурации он не может: совпадение `uuid` — замена объекта целиком, а
  заимствование/расширение (`ObjectBelonging=Adopted`) — отдельный пункт
  `PKG-7g` (типизация) + `CFG-3` (`.cfe`). Сам XML автор берёт из выгрузки
  Designer (рецепт — `docs/packages.md`, «Как автору сделать вклад»); генерация
  XML из `metadata.tbsl` — `PKG-7e`.
- LSP: `KnownPlatformNames` строит ключ индекса из каталога выгрузки **и**
  состава вкладов (`папка@время изменения`), поэтому проекты окна с одной
  выгрузкой и разными пакетами не делят один индекс имён
  (`ProjectLoader.GetMetadataSources`).

---

## 3. Компилятор: резолв зависимостей (`LoadProjectPass`)

Всё делает `LoadProjectPass` (его вызывают и `ProjectPipeline`, и LSP
`ProjectLoader` — значит зависимости работают везде одинаково).

1. Читаем `typedbsl.json` → `manifest.Dependencies`.
2. Читаем `typedbsl.lock.json`. Зависимость без lock-записи → `Error`:
   «не зафиксирована, выполните `typedbsl package install`».
3. Для каждой записи ищем `.typedbsl/packages/<name>/<version>/typedbsl.json`.
   Каталога нет → `Error`: «Пакет 'zod-1c' 0.5.0 не установлен. Выполните:
   typedbsl package install». Диагностики прохода попадают в
   `ProjectContext.LoadDiagnostics` → редактор показывает их на `typedbsl.json`.
4. Модули пакета (кроме `publish: false`):
   - `external: true` → `ExternalModule` с `Target`/`ConfigPath` из записи;
   - иначе → обычный `ModuleInfo`: `Name`/`Kind`/`ConfigPath` из записи пакета,
     `FilePath` — файл внутри каталога пакета.
5. `path`-зависимость: каталог берётся напрямую из манифеста (lock не нужен).
6. Конфликт: имя модуля уже занято своим модулем или другим пакетом → `Error` с
   указанием источника («модуль 'Zod' пакета zod-1c 0.5.0 конфликтует с …»).
7. Модули из пакетов:
   - **не** линтуются (`Lint: false` — линтер автора работает в его репозитории);
   - **не** проверяются на «вложенный проект» (`FindNestedProject`: у пакета свой
     `typedbsl.json` в `.typedbsl/…` — это не ошибка);
   - видны в `--tree` и панели «Проект» LSP с указанием пакета/версии.
8. `ProjectContext` получает `Packages` (имя, версия, режим, каталог) — для
   `--tree`, панели LSP и сообщений.

### Точки правок

| Файл | Что |
|---|---|
| `Compilation/ProjectManifest.cs` | `CurrentVersion = 3`, `DependenciesVersion = 2`, `ProvidesVersion = 3`, `Dependencies`, `Provides` (`ProvidesSpec`), `ModuleEntry.Publish` |
| `Compilation/Project/ModuleInfo.cs` | `PackageRef?` (имя + версия) или `FromPackage` |
| `Compilation/Project/ProjectContext.cs` | `Packages`, `SetPackages`/`AddPackage` |
| `Compilation/Project/LoadProjectPass.cs` | шаг загрузки зависимостей (после модулей манифеста), `FindNestedProject` — исключение `.typedbsl/**` |
| `Compilation/Project/ProjectInitializer.cs` | скан `.tbsl` не заходит в `.typedbsl`; `.gitignore` += `.typedbsl/` |
| `Compilation/Project/ProjectPipeline.cs` | lint пропускается по `ModuleInfo.Lint` (у пакетов `false`) |
| `src/TypedBsl.Compiler/Packages/` (нов.) | `SemVer.cs`, `ContentHash.cs`, `PackageLayout.cs`, `LockFile.cs`, `PackageDependency.cs`, `DependencyResolver.cs` |
| `vscode-extension/schemas/typedbsl.schema.json` | `version.maximum: 2`, `dependencies`, `modules[].publish` |
| `tests/TypedBsl.Tests/ProjectManifestSchemaTests.cs` | синхронность схемы (упадёт сразу после правки модели) |

---

## 4. CLI (`typedbsl package <verb>`)

Отдельная ветка в `Program.cs` до `ArgumentParser` (как `test`), тонкий слой над
`src/TypedBsl.Packages`. Коды выхода: `0` — успех, `1` — ошибка резолва/сети/
конфликт, `2` — ошибка аргументов.

| Команда | Поведение |
|---|---|
| `package add <name>[@<version>]` | резолв по каталогу (без версии — последняя стабильная), запись в `dependencies` (`version: 2`), скачивание, запись lock; `--path <dir>` — локальная зависимость |
| `package install` (алиас `restore`) | по lock; lock отсутствует/расходится — пересобрать; `--locked` — падать, если нужны изменения (CI); `--force` — переустановить; `--offline` |
| `package remove <name>` | убрать из `dependencies`, lock, `.typedbsl/packages/<name>` |
| `package list` | имя, запрошенная версия, зафиксированная, режим (источники/декларации), последняя в каталоге; `--outdated` |
| `package search [query]` | по `index.json` |
| `package info <name>` | описание, репозиторий, версии |
| `package update [name…]` | пересборка lock в рамках объявленных диапазонов |
| `package publish [--version X] [--path <subdir>] [--out <file>]` | для авторов: коммит из `git`, проверки, `contentHash`, готовый `packages/<name>.json`; `--pr` + `GITHUB_TOKEN` — позже |

`package publish` (MVP, без PR-автоматики):
- корень git-репозитория и коммит — через `git` (`rev-parse --show-toplevel`,
  `rev-parse HEAD`), при отсутствии git — понятная ошибка;
- проверки: `typedbsl.json` в `path`, `name` задан, все `.tbsl` модулей
  разбираются (`BslParserService`), внешние декларации без тел;
- версия уже есть в `packages/<name>.json` с другим `commit`/`contentHash` →
  ошибка («опубликуйте новую версию»).

---

## 5. LSP и VS Code

| Место | Что |
|---|---|
| `LanguageServer/ProjectLoader.cs` | штамп кэша: `typedbsl.json` **+ `typedbsl.lock.json`** (иначе `install` без правки манифеста не инвалидирует кэш) |
| `LanguageServer/Program.cs`, `WorkspaceState.cs`, `ProjectsHandler.cs` | поиск проектов окна игнорирует `.typedbsl/**` (иначе пакет в `.typedbsl/packages/…` станет отдельным проектом) |
| `DiagnosticsHandler.cs` | без изменений: диагностики пакетных файлов публикуются по их реальным путям |
| `vscode-extension/schemas/typedbsl.schema.json` | `dependencies`, `publish`, `version ≤ 2` |
| Docs | `.typedbsl/` в `files.exclude`/`search.exclude` — по желанию, рекомендацией |

---

## 6. Кодогенерация и рантайм: что меняется в поведении

- Суффикс рантайм-модулей (`__typedbsl_runtime_server_<суффикс>`) — от проекта
  **потребителя**: на выходе один диспетчер лямбд на всю сборку.
- `--out-dir` / выкладка в конфигурацию: модули пакетов эмитятся наравне со
  своими (`Zod.bsl`, `ZodЯдро.bsl`, …) → в конфигурации потребителя должны быть
  созданы общие модули с этими именами (внешняя часть процесса).
- `typedbsl test`: модули пакетов попадают в `lib/*.os` автоматически — тесты
  потребителя работают с кодом библиотек в рантайме (OneScript).
- `typedbsl --gen-extern`, `typedbsl --init`, `RegisterExternalDeclaration` — без
  изменений (ручной путь подключения деклараций остаётся).

---

## 7. Тесты (все — без сети)

| Файл (новый, `tests/TypedBsl.Tests/`) | Что проверяет |
|---|---|
| `SemVerTests.cs` | разбор, сравнение, диапазоны `^`/`~`, точная, pre-release, подсказка на путь (`PathHint`) |
| `ContentHashTests.cs` | детерминизм, порядок путей, вложенные каталоги, кириллица |
| `PackageLockTests.cs` | чтение/запись, `version`, неизвестные поля |
| `PackageRegistryTests.cs` | `index.json`/`packages/*.json`, локальный каталог-фикстура, `--registry <dir>` |
| `PackageInstallerTests.cs` | локальный каталог + zip-фикстура через `IPackageArchiveSource`, `contentHash` mismatch, `--offline`, идемпотентность, `--locked` |
| `ProjectDependenciesLoadTests.cs` | исходники пакета компилируются и вызываются, `external`-режим, `publish: false`, конфликт имён, пакет не установлен, `path`-зависимость, `metadata` пакета игнорируется, `Lint: false` |
| `ProjectMetadataContributionTests.cs`, `Semantics/MetadataContributionTests.cs` | PKG-7: вклад `provides.metadata` (слияние с выгрузкой, свой вклад + вклад пакета, совпадение/несовпадение `uuid`, путь с `..`, `Configuration.xml` во вкладе, `.bsl` во вкладе, пустой вклад, `provides` требует версии 3) |
| `KnownPlatformNamesTests.cs`, `ProjectLoaderTests.cs` (LSP) | имена объектов вклада в индексе имён, ключ индекса включает состав вкладов |
| `PackageCommandTests.cs` | разбор аргументов, коды выхода, `publish`-заготовка |
| `ProjectManifestDependenciesTests.cs` | разбор/сериализация `dependencies`, `publish`, версия 2 |
| LSP-тесты | штамп кэша по `typedbsl.lock.json`; discovery не видит `.typedbsl`; `ProjectInitializerTests` — `.gitignore` содержит `.typedbsl/` |

---

## 8. Пошаговый план работ (чек-лист)

- [x] **1. Backlog.** `docs/backlog.md`: строка дорожной карты `v0.10.0`,
      раздел «Скоуп v0.10.0-beta» (готовый текст — §10), актуальная версия в шапке.
- [x] **2. Манифест.** `ProjectManifest` (`CurrentVersion = 2`, `Dependencies`,
      `ModuleEntry.Publish`; версия 3 и `Provides` — PKG-7a, §2.5), `vscode-extension/schemas/typedbsl.schema.json`,
      `ProjectManifestSchemaTests`, `ProjectManifestDependenciesTests`.
      Попутно: `version` по умолчанию = `MinVersion` (1), поэтому старые проекты и
      `--init` дают v1, а v2 пишется только с `dependencies`; `.gitignore` —
      убрано широкое `[Pp]ackages/` (оно скрывало `src/TypedBsl.Compiler/Packages/`
      от git), добавлен `.typedbsl/`.
- [x] **3. Ядро модели** (`src/TypedBsl.Compiler/Packages/`): `SemVer`,
      `ContentHash`, `PackageLayout`, `LockFile`, `PackageDependency`,
      `DependencyResolver` (локальное чтение пакетов, `path`-зависимости,
      конфликты, коды ошибок) + `SemVerTests`, `ContentHashTests`, `PackageLockTests`,
      `DependencyResolverTests`.
      Решения, принятые при реализации:
      - зафиксированная в lock версия вне диапазона манифеста — **ошибка**
        («выполните `typedbsl package install`»), а не предупреждение: собирать
        конфигурацию на версии, которую проект уже не просит, — тихая поломка;
      - транзитивные зависимости пакета — **предупреждение** (не молчим);
      - `contentHash` — sha256 канонического дерева, переводы строк текстовых
        файлов нормализуются (CRLF → LF): иначе хеш расходится между архивом
        GitHub и рабочей копией Windows; фильтр `include` нужен автору пакета
        при подсчёте по `git ls-files`;
      - конфликты имён модулей (пакет ↔ пакет, пакет ↔ проект) проверяет
        `LoadProjectPass` (шаг 4): только у него есть имена всех модулей.
- [x] **4. Загрузка в проект.** `LoadProjectPass` + `ProjectContext.Packages` +
      `ModuleInfo` (`PackageRef`, `Lint: false`), исключение `.typedbsl` из
      `FindNestedProject`, `ProjectInitializer` (скан + `.gitignore`),
      `ProjectDependenciesLoadTests`.
      Решения, принятые при реализации:
      - `PackageRef` — `record(Name, Version, Directory)` в `Packages/PackageRef.cs`;
        `Version = null` у `path`-зависимости, `DisplayName` — `"zod-1c 0.5.0"`
        либо просто имя; `ResolvedPackage.Ref` собирает его из разрешённых данных;
      - диагностики `DependencyResolver` попадают в результат `LoadProjectPass`
        (→ `ProjectContext.LoadDiagnostics`): отсутствие lock или каталога пакета
        видно в редакторе, а не только в консоли `package install`;
      - конфликт имён (`Error`, обе стороны названы): path-пакет печатается как
        `zod-1c (path:lib/zod)`; побеждает уже занятое имя (модуль проекта или
        пакет, обработанный раньше) — порядок зависимостей манифеста сохраняется;
      - `publish: false` — модуль пропускается; `external: true` — `External` +
        `FromPackage` (декларация `.d.tbsl` из пакета, `.bsl` не пишется);
      - вывод модулей пакета — плоско в `--out-dir` (`Zod.bsl`), а путь в
        сообщениях линта/ошибок — `"<пакет>/<путь внутри пакета>"`;
      - `ProjectInitializer.Initialize` дописывает `.typedbsl/` в `.gitignore`
        (создаёт файл с заголовком-комментарием, если не было; идемпотентно).
      Панель «Проект» (пакет и версия модуля) и сброс кэша по
      `typedbsl.lock.json` — шаг 7 (LSP); в CLI `--tree` — это дерево ANTLR
      одного файла, к списку модулей проекта оно отношения не имеет.
- [x] **5. Каталог и установка** (`src/TypedBsl.Packages/`): `RegistryClient`
      (index/entry, кэш, `--offline`, `--registry`), `PackageInstaller`
      (download → unzip → `path` → verify → атомарная замена → lock),
      `IPackageArchiveSource` (`GitHubArchiveSource`, локальный для тестов),
      `PackagePublisher`; `PackageRegistryTests`, `PackageInstallerTests`.
      Решения, принятые при реализации:
      - `index.json` — `{ "version": 1, "packages": { "<имя>": { latest,
        description, repository } } }`; запись `packages/<имя>.json` — ровно по
        §2.3. Незнакомые поля читатель каталога игнорирует (в отличие от lock:
        каталог обновляют независимо от версии клиента);
      - источник каталога: `--registry <dir|url>` → env `TYPEDBSL_REGISTRY` →
        `https://raw.githubusercontent.com/zerobig/TypedBSL.registry/main/`;
        всё, что не `http(s)://` и не `file://`, считается локальным каталогом
        (тесты без сети и корпоративные зеркала), `--offline` его не ломает;
      - кэш каталога — `%LOCALAPPDATA%/TypedBSL/registry/` (`index.json`,
        `packages/<имя>.json`), свежесть по mtime (TTL 24 ч), `--refresh` мимо
        кэша, `--offline` — только кэш; запись через временный файл;
      - архивы: `IPackageArchiveSource.GetArchive(repo, commit)` → путь к zip;
        `GitHubArchiveSource` — `codeload.github.com/<repo>/zip/<commit>` и кэш
        `%LOCALAPPDATA%/TypedBSL/archives/<owner>/<repo>@<commit>.zip`;
        `LocalArchiveSource` — `<dir>/<owner>/<repo>@<commit>.zip` (фикстуры
        тестов, зеркала);
      - версия из lock — источник истины, пока попадает в диапазон (`install`
        не поднимает версии молча); иначе версия выбирается по каталогу:
        максимальная подходящая, при наличии стабильных — только стабильные;
        `path`-зависимости в lock не пишутся;
      - `--locked` проверяется до любых записей: план сравнивается с lock по
        `requested`/`version`/`commit`/`repo`/`path`/`contentHash`;
      - `contentHash` сверяется с записью каталога до переноса; расхождение —
        ошибка, на диск ничего не ставится; несоответствие уже лежащего
        каталога — повод переустановить (кроме `--offline`);
      - атомарность: распаковка в `<имя>/.tmp-<guid>/`, затем staging
        `.new-<guid>/` и переименование `target` → `.old-<guid>` → `target`
        (`Directory.Move` в пределах тома); codeload кладёт всё в
        `<repo>-<commit>/`, поэтому пробуются и обёртка, и корень, `path`
        проверяется на выход за пределы архива;
      - лишнее удаляется: пакеты, выпавшие из lock, и старые версии пакета —
        из `.typedbsl/packages/`;
      - `PackagePublisher`: `git rev-parse` (корень и HEAD), `git status`
        (незакоммиченное в пакете — ошибка), `git ls-files -z` (что и попадает в
        архив; `include` для `ContentHash`), версия — `--version` или тег на
        HEAD (`v` отрезается), описание и репозиторий — из существующей записи,
        иначе из `git remote get-url origin` (ssh → https, `.git` отрезается);
        повтор с тем же содержимым идемпотентен, та же версия с другим — ошибка
        «опубликуйте новую версию»; версии в записи — по возрастанию SemVer;
      - `PackageEntry.Save`/`RegistryIndex.Save` создают каталог (запись кладётся
        в `packages/` каталога или в `--out`).
      Тесты: `PackageRegistryTests` (10), `PackageInstallerTests` (14),
      `PackagePublisherTests` (9, локальный временный git-репозиторий, без сети:
      коммит, тег, незакоммиченное, неразбираемый модуль, неизменяемость версии,
      порядок версий).
- [x] **6. CLI.** `src/TypedBsl.Cli/PackageCommand.cs` + `PackageArguments.cs`,
      ветка в `Program.cs`, справка; `PackageCommandTests`.
      Решения, принятые при реализации:
      - ветка `package` в `Program.cs` — до `ArgumentParser` (как `test`): у команды
        свои глаголы и свои коды выхода — 0 (успех), 1 (резолв/сеть/каталог/конфликт),
        2 (аргументы);
      - разбор аргументов — отдельный record (`PackageArguments.Parse`): глагол +
        позиционные; флаги в двух формах (`--flag value`, `--flag=value`); значение
        у булева флага — предупреждение, неизвестный флаг — ошибка аргументов;
      - `add` без версии — последняя стабильная версия каталога и диапазон
        `^<версия>` (чтобы `update` мог её поднять); `--path` пишется в манифест
        путём относительно каталога манифеста (проект переносят в репозитории;
        сам `--path` тоже считается от каталога манифеста, а не от текущего
        каталога процесса — иначе запуск с `--project` из другого каталога
        писал бы в манифест путь от текущего каталога, `PackageCommandTests.
        Add_With_Relative_Path_Resolves_Against_Project_Directory`) и
        установку не запускает — в lock path-зависимость не попадает;
        `version` манифеста поднимается до 2;
      - `list` — таблица «Имя / Запрошено / Зафиксировано / Последняя / Модули»
        (модули — «N источн., M декл.» по манифесту пакета, `publish: false` не
        в счёт); недоступный каталог — предупреждение и пустая колонка «Последняя»
        (при `--outdated` — ошибка: там без каталога ответа нет);
      - `update [имя…]` — пересборка lock в объявленных диапазонах через
        `InstallOptions.Update` (набор имён, для которых версия выбирается заново;
        остальные остаются как в lock);
      - `remove` — запись из `dependencies` (пустой словарь → поле убирается),
        из lock (lock без пакетов удаляется) и каталог `.typedbsl/packages/<имя>`;
      - `publish` — только локальная сборка записи (`PackagePublisher`): существующая
        запись каталога берётся через `RegistryClient.FindPackage` (нет записи —
        первая публикация, это не ошибка; каталог недоступен — предупреждение и
        сборка без уже опубликованных версий); JSON — в stdout или в `--out`;
        PR в каталог и его CI — шаг 8;
      - `RegistryClient.FindPackage` возвращает `null` и на 404 (файла нет), а не
        только для локального каталога: первая публикация не должна падать.
      - в ошибку разбора диапазона добавлена подсказка `VersionRange.PathHint`:
        если в спецификации написан путь (`path:../lib`, `../lib`), сообщение
        напоминает объект `{ "path": "…" }` и `package add <имя> --path <каталог>`
        (подключена в `PackageCommand`, `DependencyResolver`, `PackageInstaller`
        и `VersionRange.Parse`; тесты `Add_With_Path_As_Version_Hints_Object_Form`,
        `DependencyResolverTests.Path_Like_Range_Is_Error_With_Object_Form_Hint`).
      Тесты: `PackageCommandTests` (31: разбор аргументов, справка и коды выхода,
      сквозные add/install/list/remove/update/search/info и publish на локальном
      временном git-репозитории, в том числе отказ публиковать версию с уже
      занятым номером и другим содержимым; каталог — локальный, архивы —
      `LocalArchiveSource`).
- [x] **7. LSP.** штамп `ProjectLoader`, исключение `.typedbsl` из discovery,
      панель «Проект» (пакет/версия у модулей) + тесты.
      Решения, принятые при реализации:
      - штамп кэша `ProjectLoader` — манифест **и** `typedbsl.lock.json`
        (`CacheEntry` хранит обе пары mtime + размер): `package install`/`update`
        меняет только lock и `.typedbsl/packages/`, сам манифест не трогается —
        без lock в штампе установка была бы видна только после перезапуска
        сервера;
      - `.typedbsl/**` — кэш пакетов, а не проект: walk-up `FindManifest` его
        пропускает (файл пакета открывается в контексте потребителя — там его
        модули уже загружены `LoadProjectPass`, `DiagnosticsHandler` не менялся),
        `WorkspaceState` такой манифест в проекты окна не берёт (ни из
        `initializationOptions`, ни из didOpen, ни из watcher'а),
        `WatchedFilesHandler` пропускает события манифестов пакетов;
      - проверка пути — `PackageLayout.IsInsideCache` (сегмент `.typedbsl`,
        регистр не важен): один хелпер для компилятора и LSP;
      - в расширении `.typedbsl` исключён из `findFiles` (панель «Проект» и
        Test Explorer); `workspaceProjects.findProjectManifests` и так не заходит
        в каталоги с ведущей точкой;
      - панель «Проект»: `ProjectModuleDto.Package`/`PackageVersion` из
        `ModuleInfo.Package` (`PackageRef`), в дереве — в описании узла:
        `server-common · пакет zod-1c 0.5.0` (у `path`-зависимости версии нет).
      Тесты: `ProjectLoaderTests` (+2: перечитывание по lock, файл пакета —
      контекст потребителя), `PackageCacheDiscoveryTests` (2: проекты окна и
      didOpen), `ProjectsListTests` (+1: пакет и версия у модуля),
      `PackageLayoutTests` (9: `IsInsideCache`).
- [x] **8. Репозиторий каталога.** Создать `zerobig/TypedBSL.registry`:
      `index.json`, `packages/*.json`, `schemas/package-entry.schema.json`,
      `.github/workflows/validate.yml`, README (как опубликовать), шаблон PR.
      Заготовка готова (2026-12-30; локальный git-репозиторий `../TypedBSL.registry`
      рядом с TypedBSL, первый коммит «каркас каталога пакетов TypedBSL»):
      `scripts/build-index.mjs` (index.json из `packages/*.json`, без
      npm-зависимостей), `scripts/validate.mjs` (правила записи, неизменяемость
      опубликованных версий по base-ref PR — сравнение с базой напрямую, чтобы
      ловить и незакоммиченные правки; актуальность `index.json`;
      `--verify-hashes` — `contentHash` и число файлов по архиву коммита через
      codeload + `unzip`, `TYPEDBSL_ARCHIVE_BASE=file://…` для проверки без сети),
      `scripts/self-test.mjs` (порт `ContentHash.cs`/`SemVer.cs` сверен с
      эталонами, посчитанными компилятором), README, шаблон PR, `.gitattributes`
      (`eol=lf`).
      Сделано (30.12.2026): репозиторий создан и запушен
      (`https://github.com/zerobig/TypedBSL.registry`, ветка `main`); `validate.mjs`
      на 4 записях зелёный, `--verify-hashes` сверяет `contentHash` с архивами
      codeload; PR #1 (`typedbsl-types-*` 0.1.1) и PR #2 (`zod-1c` 0.6.0) смержены
      в `main`, `index.json` собирается `scripts/build-index.mjs`; клиент читает
      каталог по `DefaultRegistryUrl` (`raw.githubusercontent.com/…/main/`).
- [x] **9. Первые пакеты.**
      - `TypedBSL.types`: тег `v1.0.0`, `publish: false` примерам
        (`bsp/typedbsl.json`, `connector/typedbsl.json`), публикация
        `typedbsl-types-bsp`, `typedbsl-types-connector`, `typedbsl-types-s3-ssl`;
      - `zod-1c`: версия `0.5.0` на существующий тег/коммит, решить судьбу
        `Zod_Схема` (`publish: false` или требование объекта в конфигурации);
      - **обязательный ручной прогон**: тестовый проект с
        `dependencies: { "zod-1c": "0.5.0" }` — компилируется, `typedbsl test`
        проходит, модули `Zod*` есть в `--out-dir`.
      Сделано (30.12.2026): опубликованы `zod-1c` **0.6.0** (не 0.5.0: к релизу
      менеджера пакетов библиотека получила `0.6.0`) и `typedbsl-types-bsp`/
      `-connector`/`-s3-ssl` **0.1.1** (не 1.0.0 — версии идут от `0.x`;
      `bsp`/`connector` в `TypedBSL.types` помечены `publish: false` для примеров).
      Судьба `Zod_Схема` решена не по §9: модуль публикуется как есть
      (`kind: object-module`, `config-path: DataProcessor.Zod_Схема`), а README
      `zod-1c` требует создать обработку у потребителя — она и есть «второй
      файл» пакета: в `--out-dir` попадают `DataProcessors/Zod_Схема/Ext/ObjectModule.bsl`
      и остальные модули.
      Ручной прогон на `zod-1c 0.6.0` (проект-потребитель с `Zod.СтрогийОбъект()`):
      - `package add zod-1c` → `^0.6.0` в `dependencies`, `typedbsl.lock.json`
        (коммит `da257bcc…`, `contentHash sha256:ee373c6b…`), распаковка в
        `.typedbsl/packages/zod-1c/0.6.0` (53 файла); `install --locked` — «актуален»,
        `install --force` переустанавливает, `install --offline` работает по кэшу,
        `list` — `11 источн., 0 декл.`, `update` — «без изменений», `list --outdated`
        — «все пакеты актуальны», `remove` чистит манифест, lock и `.typedbsl/packages`;
      - сборка `--project` проходит без ошибок, в `--out-dir` — десять `Zod*.bsl`
        и `DataProcessors/Zod_Схема/Ext/ObjectModule.bsl` (все 11 модулей пакета,
        как в его манифесте); потребитель типизируется против `Zod` (facade) без
        метаданных обработки;
      - **`typedbsl test` в OneScript на этом проекте не проходит** — и не может:
        `Zod` (facade) зовёт `Обработки.Zod_Схема.Создать()`, а `Обработки` —
        глобальный контекст платформы, которого в OneScript нет (ошибка компиляции
        сценария `Неизвестный символ: Обработки`). Это ограничение рантайма, а не
        менеджера пакетов; в `docs/packages.md` и `tools/onescript/README.md`
        записано явно (сами тесты `zod-1c` по этой же причине не включают
        `Zod.tbsl`/`Zod_Схема.tbsl`). Рантайм-путь «модули пакета → `lib/*.os` →
        кейс» проверен отдельным проектом с `path`-пакетом платформонезависимого
        кода: `typedbsl test` зелёный (`Привет.Приветствие("пакет")`).
- [x] **10. Документация.** README (раздел «Пакеты»), `docs/packages.md`
      (пользовательская: установка, `dependencies`, `.typedbsl/`, ограничения),
      `docs/release-notes/v0.10.0-beta.md`, абзац в главе `docs/guide` про
      `.d.tbsl`, упоминание `.gitignore` в README `--init`.
      Решения, принятые при реализации:
      - `docs/packages.md` — глава верхнего уровня (рядом с `limitations.md` и
        `backlog.md`), в VitePress — пункт «Пакеты» в nav и обоих сайдбарах
        (`/guide/` и `/`), ссылка в обзоре руководства;
      - release-notes — черновик по шаблону (`release-notes/README.md`),
        помечен «в работе»: релиз v0.10.0-beta — шаг 11;
      - ссылки из docs на корневой README — абсолютным GitHub-URL: файл вне
        корня VitePress, `../README.md` даёт битую ссылку при `docs:build`
        (`ignoreDeadLinks: false`).
- [x] **11. Релиз.** `dotnet test` целиком зелёный; `release.yml` — без
      изменений (опционально: `PackAsTool` → `dotnet tool install -g typedbsl`,
      отдельным шагом).
      Проверки шага пройдены (30.12.2026): `dotnet test -c Debug` — 2478 тестов,
      0 провалов (`TypedBsl.Tests` 2179, `TypedBsl.LanguageServer.Tests` 299);
      `release.yml` правок не потребовал — тело релиза берётся из
      `docs/release-notes/${RELEASE_TAG}.md`, файл `v0.10.0-beta.md` на месте.
      Сам тег `v0.10.0-beta` и публикация релиза — за релизным процессом
      (push тега → `release.yml`: CLI под 3 RID, `.vsix` под 4 платформы).

---

## 9. Риски и ограничения

- **Имена модулей пакета глобальны** в конфигурации потребителя → конфликт имён
  это ошибка загрузки (с понятным сообщением), а не тихая перезапись.
- **`object-module` в пакете** (`zod-1c/Zod_Схема`, `config-path: DataProcessor.Zod_Схема`)
  требует объекта в конфигурации потребителя. Решение по умолчанию —
  `publish: false` в манифесте библиотеки; в документации — как включать такие
  модули осознанно.
- **Платформенные типы в коде библиотеки** проверяются по `metadata`
  потребителя: если у потребителя выгрузка другой версии платформы/БСП — возможны
  диагностики в файлах пакета. Ожидаемо; в сообщениях указывать файл пакета.
- **Дублирование**: если библиотека одновременно подключена как отдельное
  расширение (`.cfe`) и как пакет-исходник — общие модули продублируются. В
  документации: одно из двух.
- **Пути в диагностиках**: у модуля пакета `FilePath` — реальный
  (`.typedbsl/packages/zod-1c/0.5.0/src/Zod.tbsl`). Для читаемости в сообщениях
  компилятора/`--tree` показывать `<пакет>/src/Zod.tbsl`, где это уже делается
  через относительные пути (уточнить при реализации).
- **Сеть в тестах запрещена** — `IPackageArchiveSource` и `--registry <dir>`
  закладываются сразу.
- **Тегов в `TypedBSL.types` нет** — появятся при публикации (§8.9); каталог
  хранит коммит, поэтому подойдут и теги без `v`.
- **`dotnet tool`** — не входит в обязательный скоуп: CLI сейчас ставится
  `git clone` + `dotnet build`; упаковка в tool — отдельный маленький шаг (§8.11).

---

## 10. Готовый текст для `docs/backlog.md`

Строка в таблицу «Дорожная карта» (после строки `v0.9.0`):

````
| **v0.10.0** (план) | Менеджер пакетов: зависимости в `typedbsl.json`, каталог библиотек, `typedbsl package …` | Сделано: —; осталось: PKG-1…PKG-6 |
````

Новый раздел (рядом с `## E — Внешние декларации`):

````
## PKG — Пакеты и каталог библиотек (v0.10.0-beta)

Дизайн: [docs/design/packages.md](design/packages.md).

| № | Пункт | Что входит |
|---|---|---|
| PKG-1 | **Зависимости в `typedbsl.json`** (формат версии 2) | `dependencies` (диапазоны SemVer, `path`), `modules[].publish`, `typedbsl.lock.json`, JSON-схема и `ProjectManifestSchemaTests` |
| PKG-2 | **Резолв зависимостей в компиляторе** | `LoadProjectPass`: модули пакета-источника компилируются в проект потребителя (одна `.cfe`), `external` — как декларации; `publish: false`; конфликты имён; `metadata`/`tests` пакета игнорируются; линтер пакетов выключен |
| PKG-3 | **Каталог пакетов** `zerobig/TypedBSL.registry` | `index.json`, `packages/<name>.json` (версия → коммит, `path`, `contentHash`), схема записи, CI-валидация PR, неизменяемость версий |
| PKG-4 | **CLI `typedbsl package`** | `add`, `install` (`--locked`, `--offline`), `remove`, `list`, `search`, `info`, `update`, `publish` |
| PKG-5 | **Первые пакеты** | `zod-1c` 0.5.0, `typedbsl-types-bsp`/`-connector`/`-s3-ssl` 1.0.0; теги в репозиториях-источниках |
| PKG-6 | **LSP/UX** | инвалидация кэша по `typedbsl.lock.json`, `.typedbsl/**` вне discovery проектов, `.gitignore` в `--init`, панель «Проект» показывает пакет и версию модуля |
````

---

## 11. Что НЕ входит в v0.10.0-beta (кандидаты в v0.11+)

- Скачивание артефактов (`.cfe`/`.epf`) из GitHub Releases.
- Режим «только типы» для библиотеки-исходника (генерация `.d.tbsl` при
  установке через `TypedBslDeclarationGenerator`) — нужно, если библиотеку
  всё-таки захотят держать отдельным расширением.
- Публикация PR в каталог через API (`package publish --pr`, `GITHUB_TOKEN`).
- Диапазоны версий с `*`/`>=`, `yanked`-версии, транзитивные зависимости
  (сейчас: только прямые; у пакетов их пока нет).
- Собственный хостинг каталога/зеркала (кроме `--registry <url|dir>`).
- `dotnet tool`-упаковка CLI (отдельный маленький шаг, см. §8.11).
- ~~**Метаданные пакета как вклад в конфигурацию потребителя** (`provides.metadata`)~~ —
  сделано в v0.12.0-beta (PKG-7a/7b/7d, §2.5). Открытыми остались виды-значения
  (`PKG-7f`), сахар `metadata.tbsl` (`PKG-7e`), печать состава вклада в
  `typedbsl package add/install/list/info` (`PKG-7c`) и вклад **существующих**
  объектов — заимствовать и расширить (`PKG-7g`, вместе с `CFG-3`).
  Материализация вклада в
  дерево выгрузки — сборка конфигурации и расширения (`CFG-1…CFG-6`,
  `docs/design/drafts/config-build.md`).
