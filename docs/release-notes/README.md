# Release notes TypedBSL

Notes по версиям — файлы `vX.Y.Z-beta.md` в этой папке. Тело GitHub Release
берётся из `docs/release-notes/<тег>.md` (`.github/workflows/release.yml`,
шаг «Determine release notes path»), поэтому имя файла = имя тега.

## Процесс

1. Notes пишутся руками в `docs/release-notes/vX.Y.Z-beta.md` — по шаблону ниже.
2. Черновик собирается из двух источников: строки ✅ в `docs/backlog.md` за
   период + `git log <предыдущий тег>..HEAD` (коммиты вида `docs:`/`feat:` дают
   кандидатов в строки notes). Так закрытые пункты не теряются.
3. Правило: **закрытый пункт backlog'а = строка в notes** — в разделе по теме
   (язык/LSP/исправления), а в `docs/backlog.md` у пункта ставится ✅.
4. Notes — **самостоятельный документ**: читатель не обязан открывать backlog;
   пустые разделы не оставляем (нет изменений в теме — раздела нет).

## Шаблон `vX.Y.Z-beta.md`

```markdown
# TypedBSL vX.Y.Z-beta

Изменения после vA.B.C-beta.

> Черновик: пункты добавляются по мере реализации этапов (см. `docs/backlog.md`).

## Язык

### <подраздел: Коллекции / Комментарии / Records / …>

- **<что нового>** — что видит пользователь, короткий пример кода, ограничения.

## Типы

(только если менялась система типов; иначе раздел не пишем)

## LSP / VS Code

- **<что нового>** — поведение в редакторе, названия настроек `typedbsl.*`.

## Производительность

## Пакет расширения

## Исправления

## Документация

## Ограничения

Полный список — в [docs/limitations.md](../limitations.md). Новое:
```

## Чек-лист релиза

1. `dotnet build -c Debug`, `dotnet test -c Debug` (оба тестовых проекта) —
   зелёные; `npm run compile` в `vscode-extension/`.
2. `docs/release-notes/vX.Y.Z-beta.md` заполнен по шаблону (без пустых
   разделов); в `docs/backlog.md` — дорожная карта, статусы пунктов; «Актуально
   на» в `docs/backlog.md` и `docs/limitations.md`.
3. Версию в `vscode-extension/package.json` руками не поднимать: `release.yml`
   синхронизирует её с тегом (`npm version <числовая часть тега>
   --no-git-tag-version`: `v0.9.0-beta` → `0.9.0`, потому что Marketplace
   принимает только `major.minor.patch`) и пакует `.vsix` с `--pre-release`
   для `beta`/`alpha`.
4. Тег `vX.Y.Z-beta` → push (или `workflow_dispatch` с полем `tag`).
5. Проверить артефакты релиза: CLI — 3 архива (win-x64 `.zip`, linux-x64
   `.tar.gz`, osx-arm64 `.tar.gz`), VSIX — 4 (`win32-x64`, `linux-x64`,
   `darwin-x64`, `darwin-arm64`); релиз сразу помечен «Latest» (`make_latest`
   в workflow; пометки pre-release у релиза нет — GitHub не позволяет
   pre-release быть последним).
6. Открыть релиз: тело = notes, ссылки рабочие.

## Текущие версии

- [v0.12.0-beta](v0.12.0-beta.md) — черновик (в работе)
- [v0.11.0-beta](v0.11.0-beta.md)
- [v0.10.0-beta](v0.10.0-beta.md)
- [v0.9.0-beta](v0.9.0-beta.md)
- [v0.8.0-beta](v0.8.0-beta.md)
- [v0.7.0-beta](v0.7.0-beta.md)
- [v0.6.0-beta](v0.6.0-beta.md)
- [v0.5.0-beta](v0.5.0-beta.md)
- [v0.4.0-beta](v0.4.0-beta.md)
- [v0.3.0-beta](v0.3.0-beta.md)
- [v0.2.0-beta](v0.2.0-beta.md)
- [v0.1.0-beta](v0.1.0-beta.md)
