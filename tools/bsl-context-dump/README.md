# bsl-context-dump

Генератор артефактов платформы 1С для TypedBSL:
`src/TypedBsl.Compiler/Semantics/Platform/platform-types.json` и
`platform-functions.json` (схема **v3**).

Источник данных — модель [1c-syntax/bsl-context](https://github.com/1c-syntax/bsl-context),
которая читает справку платформы (hbk) из каталога установки 1С. Заменяет
`tools/hbk-converter` (OneScript-парсер hbk). Обоснование перехода, схема v3 и
план миграции — `docs/experiments/platform-data-bsl-context.md`.

## Что нужно

* **JDK ≥ 21** (классы bsl-context собраны под Java 21, major 65). Собирать
  bsl-context из исходников не нужно — берётся опубликованный jar.
* **Установленная платформа 1С** (каталог `bin` с `*.hbk`), например
  `C:\Program Files\1cv8\8.5.1.1302\bin`.

## Зависимости

Положить в `tools/bsl-context-dump/lib/` (каталог в `.gitignore`), с Maven Central:

| Артефакт | Версия |
|---|---|
| `io.github.1c-syntax:bsl-context` | `0.11.0` |
| `io.github.1c-syntax:bsl-help-toc-parser` | `0.2.1` |
| `io.github.1c-syntax:antlr4` | `0.3.0` |
| `io.github.1c-syntax:utils` | `0.6.3` |
| `commons-io:commons-io` | `2.21.0` |
| `org.jsoup:jsoup` | `1.18.3` |

```powershell
$lib = 'tools\bsl-context-dump\lib'
New-Item -ItemType Directory -Force -Path $lib | Out-Null
@(
  'io/github/1c-syntax/bsl-context/0.11.0/bsl-context-0.11.0.jar'
  'io/github/1c-syntax/bsl-help-toc-parser/0.2.1/bsl-help-toc-parser-0.2.1.jar'
  'io/github/1c-syntax/antlr4/0.3.0/antlr4-0.3.0.jar'
  'io/github/1c-syntax/utils/0.6.3/utils-0.6.3.jar'
  'commons-io/commons-io/2.21.0/commons-io-2.21.0.jar'
  'org/jsoup/jsoup/1.18.3/jsoup-1.18.3.jar'
) | ForEach-Object {
  Invoke-WebRequest -Uri "https://repo1.maven.org/maven2/$_" -OutFile (Join-Path $lib (Split-Path $_ -Leaf))
}
```

## Сборка и запуск

Из корня репозитория (компиляция — в `out/`, он в `.gitignore`):

```powershell
javac -encoding UTF-8 -cp "tools\bsl-context-dump\lib\*" -d tools\bsl-context-dump\out tools\bsl-context-dump\Dumper.java

java '-Dfile.encoding=UTF-8' -cp "tools\bsl-context-dump\lib\*;tools\bsl-context-dump\out" Dumper `
  "C:\Program Files\1cv8\8.5.1.1302\bin" "src\TypedBsl.Compiler\Semantics\Platform"
```

Разбор hbk занимает ~5–6 с. В конце печатается отчёт (сколько типов, членов,
пропусков) — он же показывает, если при обновлении bsl-context поменялась
структура данных:

```
platform: 8.5.1.1302 (bsl-context 0.11.0)
types: class=1444 collection=305 enum=714 (values=3618)
skipped: primitive=9 keyword=67 duplicates=6 empty=0 merged contexts=4
members: methods=6694 properties=10222 events=663 constructors=444 formParameters=118
generic contexts: 121
```

## Что делает нормализация

Данные bsl-context не годятся в артефакт «как есть» — генератор приводит их к
виду, который понимает компилятор:

* **`#&^@^%&*^#N`** в конце имени (дубли в справке: `Активизировать#&^@^%&*^#1`) —
  суффикс снимается, дубль по имени схлопывается.
* **`ОбъектМетаданных: Справочник`** → `ОбъектМетаданных.Справочник`: двоеточие
  грамматикой TypedBSL не допускается (вид объекта метаданных пишется через точку).
  Правило применяется и к типам внутри сигнатур.
* **HTML-энтити** (`&lt;Имя справочника&gt;`) — раскрываются, в артефакте
  плейсхолдеры записаны как есть: `СправочникСсылка.<Имя справочника>`.
* **Пустые типы** — свойства без типа пишутся как `Любое`, возвраты без значения —
  как `Неопределено` (как и раньше в артефакте).
* **Конструкторы** — в справке у конструктора нет имени, генератор подставляет имя
  типа (`Новый ТаблицаЗначений(...)`).
* **Одноимённые контексты склеиваются** (4 случая: `ЭлементыФормы` — коллекция и
  класс, `ИспользованиеТекущейСтроки` — два перечисления, `Расширение элементов
  управления, расположенных в форме` — пустышка и полный контекст).

`Произвольный` («любой тип» у bsl-context) остаётся как есть: в системе типов
TypedBSL он наравне с `Любое` даёт «Любое» (`Type.MapNamed`).

## Чего генератор не делает

* Не пишет `platform-query.json` (таблицы/поля/элементы запросов) — отдельная
  задача (шаг 6 в §8 плана).
* Не правит `platform-overrides.json` — это ручной слой политики TypedBSL
  (сужения типов, generic-плейсхолдеры `$Element`/`$Key`/`$Value`, переменные
  модуля формы). Правило для записи в оверрайд: объяснить, почему данных 1С
  недостаточно.
* Не поддерживает старый путь через hbk: `tools/hbk-converter` удалён в
  v0.9.0-beta — источник данных только `bsl-context`.
