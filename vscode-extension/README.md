# TypedBSL for VS Code

Language support для `.tbsl` файлов: hover, completion, diagnostics.

## Требования

Language Server публикуется **self-contained** (`.NET Runtime` не требуется).
Бинарники лежат в `bin/<target>/`, где `<target>` — платформа VS Code
(`win32-x64`, `linux-x64`, `darwin-x64`, `darwin-arm64`).

## Локальная разработка (отладка)

Для запуска F5 достаточно собрать сервер под свою платформу (self-contained,
в `bin/<target>/`). F5 нажимается в окне с корнем репозитория — конфигурация
`.vscode/launch.json` подставляет `--extensionDevelopmentPath=vscode-extension`
(если запустить отладку с путём разработки, равным корню, VS Code примется
сканировать все подпапки и пожалуется на `docs/package.json` — это манифест
VitePress, а не расширения):

```bash
# Windows
dotnet publish ../src/TypedBsl.LanguageServer -c Debug -r win-x64 --self-contained true -p:PublishSingleFile=true -o bin/win32-x64
# Linux
dotnet publish ../src/TypedBsl.LanguageServer -c Debug -r linux-x64 --self-contained true -p:PublishSingleFile=true -o bin/linux-x64
# macOS
dotnet publish ../src/TypedBsl.LanguageServer -c Debug -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o bin/darwin-arm64

npm ci
npm run compile
```

`-r <rid>` и `--self-contained` обязательны: `extension.ts` запускает бинарник
`bin/<target>/TypedBsl.LanguageServer[.exe]`, а не `dotnet bin/...dll`.

## Сборка расширения

Один `.vsix` на платформу (через `--target` + кастомный `.vscodeignore`,
исключающий чужие `bin/<target>/`):

```bash
# self-contained сервер под все платформы (папки — vsce-таргеты)
dotnet publish ../src/TypedBsl.LanguageServer -c Release -r win-x64   --self-contained true -p:PublishSingleFile=true -o bin/win32-x64
dotnet publish ../src/TypedBsl.LanguageServer -c Release -r linux-x64 --self-contained true -p:PublishSingleFile=true -o bin/linux-x64
dotnet publish ../src/TypedBsl.LanguageServer -c Release -r osx-x64   --self-contained true -p:PublishSingleFile=true -o bin/darwin-x64
dotnet publish ../src/TypedBsl.LanguageServer -c Release -r osx-arm64 --self-contained true -p:PublishSingleFile=true -o bin/darwin-arm64

npm ci
npm run compile

# упаковка per-platform
targets="win32-x64 linux-x64 darwin-x64 darwin-arm64"
for target in $targets; do
  {
    cat .vscodeignore
    echo ".vscodeignore.*"
    for other in $targets; do
      [ "$other" = "$target" ] || echo "bin/$other/**"
    done
  } > ".vscodeignore.$target"
  npx @vscode/vsce package --target "$target" --ignoreFile ".vscodeignore.$target" \
    --out "typedbsl-$target.vsix"
done
```

## Публикация (VS Code Marketplace)

Публикует CI: job `publish-vscode-extension` в `.github/workflows/release.yml`
после сборки `.vsix` берёт их артефактом и отдаёт `@vscode/vsce publish
--packagePath` (по одному пакету на платформу). Нужен секрет репозитория
`VSCE_PAT` — токен из Azure DevOps (организация из `publisher` в
`package.json`, scope *Marketplace → Manage*). Без секрета job не падает:
пишет предупреждение и пропускает публикацию.

Версию пакета CI синхронизирует с тегом (`npm version "${RELEASE_TAG#v}"
--no-git-tag-version`), пометка pre-release — из имени тега (`*beta*`/`*alpha*`
→ `--pre-release`). Вручную то же самое:

```bash
npx @vscode/vsce publish --packagePath typedbsl-win32-x64.vsix   # VSCE_PAT в окружении
```

## Возможности

### Манифест проекта (`typedbsl.json`)

Файл `typedbsl.json` (манифест проекта, см. [корневой README](https://github.com/zerobig/TypedBSL#readme) →
«Project mode») проверяется JSON-схемой расширения
(`schemas/typedbsl.schema.json`, подключена через `contributes.jsonValidation`):
опечатки в именах полей и неизвестные значения `kind` подсвечиваются как ошибки,
поля и значения `kind` дополняются, по hover видно описание поля (с примерами).
Схема синхронизирована с `ProjectManifest`/`ModuleEntry` — расхождение ловит тест
`ProjectManifestSchemaTests`.

### Несколько проектов в рабочей области

Один сервер обслуживает окно целиком, поэтому проектов `typedbsl.json` в окне
может быть сколько угодно (например, приложение и библиотека, или несколько
папок-репозиториев в мульти-окне):

- **проект файла** — ближайший `typedbsl.json` вверх по дереву каталогов (как
  `tsconfig.json` в TypeScript): вложенный проект владеет своими файлами, и
  родительский манифест их не забирает (`typedbsl --init` пропускает каталоги
  со своим `typedbsl.json`; если такой файл всё же вписан в манифест родителя —
  предупреждение загрузки);
- **проекты окна** — манифесты папок окна (расширение обходит папки до 4
  уровней вглубь, пропуская `bin`, `obj`, `node_modules` и точечные каталоги и
  передаёт список серверу в `initializationOptions`), плюс проект, в котором
  открыт файл, плюс изменения на диске (`typedbsl.json` создан/изменён/удалён —
  `workspace/didChangeWatchedFiles`) и добавление/удаление папок окна. Проект
  глубже 4 уровней попадёт в списки после открытия файла из него;
- **Переход к символу (Ctrl+T)** идёт по всем проектам окна, контейнер символа —
  `«проект · модуль»` (например, `app · Core` и `lib · Core` не сливаются);
- **дерево тестов** — «проект → набор → кейсы»; Run All гоняет по одному прогону
  на проект, элемент проекта запускает все его наборы разом;
- **платформенные имена** (`Справочники.X` из метаданных) у каждого проекта свои:
  индекс строится по каталогу метаданных проекта (поле `metadata` манифеста или
  walk-up от него), проекты с разными выгрузками конфигураций не подмешивают имена
  друг другу.

### Редактирование

- **Hover** — тип выражения под курсором (с подсветкой слова), как quick info в TS/C#: на имени объявления — сигнатура функции/метода Record'а или заголовок объявления типа (`Рекорд Данные`, `Рекорд Полный = Расширить<Point, {Цвет: Строка}>`, `Псевдоним Состояние = Точка | Неопределено`), на имени типа в аннотации (`С: Данные`, `): Состояние`) — тот же заголовок объявления (как `interface`/`type` в позиции типа в TS, а не само имя типа), на значении — тип по имени (`Точка`), на поле в присваивании — тип поля (`Число`). Record'ы текущего модуля печатаются без префикса модуля (`Точка`), чужие — квалифицированно (`Типы.Точка`); длинный union сворачивается (`А | Б | В | Г | … (+1)`)
- **Completion** — после `.` члены типа; в выражении — locals/params/functions/Records; типы в правой колонке — по-русски (`Строка`, `Число`)
- **Signature help** — параметры вызова/конструктора (в т.ч. `Модуль.Ф(...)`)
- **Diagnostics** — ошибки компиляции (type mismatch, exhaustive, …); ошибки типов — `Error` (красное подчёркивание) при `typedbsl.strict: true` (по умолчанию). Линтер (35 правил, как `--lint` в CLI) включён по умолчанию (`typedbsl.lint`): сначала публикуются синтаксис и типы, а линтер досчитывается в отдельном потоке и публикуется поверх — поэтому не задерживает основные ошибки
- **Быстрые исправления (Quick Fix)** — лампочка на lint-диагностике (`Ctrl+.`): `Х = Х;` → удалить присваивание, лишний `Возврат;` → удалить строку, `ЭтотОбъект.Метод()` → `Метод()`, `5 < Х` → `Х > 5`, `Флаг = Истина` → `Флаг` (`= Ложь` → `Не Флаг`), `?(У, Истина, Ложь)` → `У`, сравнение с `Неопределено`, ставшее константой, → константа, неиспользуемый параметр лямбды → `_Имя`. Для любой lint-диагностики предлагается и подавление — вставка `// typedbsl-lint-disable-next-line <правило>` строкой выше. Правка привязана к диагностике, а не к тексту: подавленное комментарием правило лампочку не показывает
- **Шаблон bsldoc** — команда `TypedBSL: вставить шаблон bsldoc` (палитра команд или контекстное меню редактора): ставит над объявлением метода (функции/процедуры, в т.ч. метода `Рекорд`а) блок std453 — «Описание.», «Параметры:», «Возвращаемое значение:» — с именами и типами из сигнатуры и пустой строкой-комментарием `//` перед объявлением (пустые строки — `//` без хвостового пробела); описания — плейсхолдеры сниппета (Tab — к следующему), необязательные параметры помечаются `*`. Курсор может стоять в объявлении или в теле метода. Если bsldoc уже есть — команда не дублирует его

### Навигация

| Команда VS Code | Что делает |
|---|---|
| **Перейти к определению** (F12) | переменная → объявление (в т.ч. первое присваивание `X = …`), функция → `Функция`, Record → `Рекорд`, поле/метод → поле/метод Record'а, имя типа в аннотации → Record, `Модуль.Ф` → файл другого модуля проекта |
| **Показать определение** (Alt+F12) | Peek Definition — тот же ответ, врезка вместо перехода |
| **Перейти к объявлению** | то же, что «Перейти к определению» (прототипов в языке нет) |
| **Перейти к определению типа** | переменная/выражение → `Рекорд` его типа (у union — все Record-альтернативы) |
| **Найти все использования** (Shift+F12) | вхождения символа в модуле и (для функций/Records/их членов) в других модулях проекта |
| **Подсветка вхождений** | вхождения символа под курсором в текущем файле |
| **Переименовать символ** (F2) | переменные, параметры, функции, Records, поля/методы; для экспортируемых символов — во всех модулях проекта |
| **Структура файла** (Outline, breadcrumbs, Ctrl+Shift+O) | Records (с полями и методами), функции, переменные модуля |
| **Переход к символу в рабочей области** (Ctrl+T) | функции, Records и методы Records всех модулей всех проектов окна (контейнер — `проект · модуль`) |
| **Иерархия вызовов** | кто вызывает функцию и кого вызывает она (в т.ч. вызовы из других модулей) |
| **Расширить/сузить выделение** (Shift+Alt+→/←) | по синтаксическим конструкциям, а не по словам |
| **Inlay hints** | имена полей в `Новый Рекорд(…)`; выведенный тип неявных переменных — по настройке `typedbsl.inlayHints.variableTypes` (по умолчанию выключено) |
| **CodeLens** | «N использований» над функцией/Record'ом — клик открывает врезку References |

Ограничения навигации (переименование полей в производных схемах, платформенные
типы, несохранённые модули и т.п.) — в [docs/limitations.md](https://github.com/zerobig/TypedBSL/blob/main/docs/limitations.md).

### Тесты (панель Testing)

Дерево «проект → набор → кейсы» в панели **Testing** (Test Explorer):

- проекты — `typedbsl.json` папок окна (см. «Несколько проектов в рабочей
  области» выше), наборы — модули `Тесты<...>.tbsl` проектов рабочей области,
  кейсы — вызовы `Тесты.Кейс("Имя", …)` под заголовком `Тесты.Набор("Имя")`;
  список строится по AST (без компиляции), поэтому появляется сразу и
  обновляется при сохранении `.tbsl`, при появлении/изменении/удалении
  `typedbsl.json` и при смене папок окна;
- клик по кейсу (`Go to test`) открывает вызов `Тесты.Кейс(...)` в исходнике,
  провал кликабелен в самом кейсе и показывает текст ошибки;
- из кода тоже можно запускать: над `Тесты.Кейс("Имя", …)` — CodeLens
  «▷ Запустить кейс», над `Тесты.Набор("Имя")` — «▷ Запустить набор» (тот же
  прогон, что из дерева, результат красится в панели Testing и в редакторе);
  линзы есть только у модулей-наборов `Тесты<...>` внутри проекта (без
  `typedbsl.json` запускать нечего);
- прогон — тот же `typedbsl test` (компиляция проекта с фреймворком и запуск
  сценариев OneScript): можно запустить проект (все его наборы), набор или один
  кейс; Run All — по одному прогону на проект; вывод сценария — в разделе Output
  прогона; отмена — убивает `oscript`;
- требуется установленный [OneScript](https://oscript.io) 2.x (`oscript` в
  `PATH`, либо путь в настройке `typedbsl.oscriptPath`).

## Демо

Записано в VS Code с этим расширением; сценарии и как переснять —
[docs/demo/README.md](https://github.com/zerobig/TypedBSL/blob/main/docs/demo/README.md).

**`ТаблицаЗначений<Record>`: схема, completion, ошибка типа**

![ТаблицаЗначений<Record>](https://github.com/zerobig/TypedBSL/raw/main/docs/demo/01-typed-value-table.gif)

**`Выбор`: сужение union в ветке и исчерпывающая проверка**

![Pattern matching](https://github.com/zerobig/TypedBSL/raw/main/docs/demo/02-pattern-matching.gif)

**Навигация и рефакторинг через границу модуля (`F12` / `F2` / `Shift+F12`)**

![Навигация между модулями](https://github.com/zerobig/TypedBSL/raw/main/docs/demo/03-navigation.gif)

**Test Explorer: дерево кейсов, прогон и вердикты**

![Test Explorer](https://github.com/zerobig/TypedBSL/raw/main/docs/demo/04-test-explorer.gif)

## Настройки

| Настройка | По умолчанию | Что делает |
|---|---|---|
| `typedbsl.inlayHints.variableTypes` | `false` | Inlay hint с выведенным типом неявной переменной (`X = 5` → `X: Число`). По умолчанию выключено: длинные generic-типы (`ТаблицаЗначений<…>`) перекрывают код, а тип и так виден в hover. Имена полей `Новый Рекорд(…)` показываются всегда. |
| `typedbsl.strict` | `true` | Строгий режим проверок типов (как `--strict` в CLI): несовместимость типов — ошибка (`Error`, красное подчёркивание), а не предупреждение. `false` — жёлтые предупреждения с пометкой «нестрогий режим»: для миграции нетипизированного кода 1С. |
| `typedbsl.lint` | `true` | Проверки корректности (как `--lint` в CLI): 35 правил — функция без типа возврата, объявленный возврат без `Возврат`, недостижимый код, пустой `Исключение`, сравнение с самим собой, bsldoc у экспортных методов и методов `Рекорд`ов и др. (реестр — [docs/lint-rules.md](https://github.com/zerobig/TypedBSL/blob/main/docs/lint-rules.md)). Считается вторым заходом в отдельном потоке, поверх диагностик синтаксиса и типов, поэтому их появление не задерживает. |
| `typedbsl.oscriptPath` | `""` | Путь к `oscript` (OneScript 2.x) для прогона тестов в панели Testing. Пусто — поиск в `PATH` (как у `typedbsl test`). |

Настройка передаётся серверу в `initializationOptions` при старте и через
`workspace/didChangeConfiguration` при изменении; уже показанные подсказки
обновляются при следующей правке/прокрутке (или после перезапуска окна).

## Лицензия

MIT — текст лицензии в [LICENSE](https://github.com/zerobig/TypedBSL/blob/main/vscode-extension/LICENSE)
(и в корне репозитория: [LICENSE](https://github.com/zerobig/TypedBSL/blob/main/LICENSE)).

