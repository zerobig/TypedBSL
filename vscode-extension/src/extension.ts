import * as path from 'path';
import * as vscode from 'vscode';
import {
    LanguageClient,
    LanguageClientOptions,
    ServerOptions,
    TransportKind,
} from 'vscode-languageclient/node';
import {
    bsldocInsertionLine,
    buildBsldocSnippet,
    findMethodDeclaration,
    hasBsldocAbove,
    parseSignature,
} from './bsldocTemplate';
import { registerBslPreview } from './bslPreview';
import { registerDeclarationExport } from './declarationExport';
import { registerMetadataAdd } from './metadataAdd';
import { registerMetadataEdit } from './metadataEdit';
import { registerProblemBadges } from './problemBadges';
import { registerProjectInit } from './projectInit';
import { registerProjectTree } from './projectTree';
import { registerTestExplorer } from './testExplorer';
import { findProjectManifests, isInsideFolder } from './workspaceProjects';

let client: LanguageClient | undefined;

/// Целевая платформа vsce (совпадает с папками в bin/ и --target в vsce package).
function platformTarget(): string {
    switch (process.platform) {
        case 'win32':
            return 'win32-x64';
        case 'linux':
            return 'linux-x64';
        case 'darwin':
            return process.arch === 'arm64' ? 'darwin-arm64' : 'darwin-x64';
        default:
            throw new Error(`Unsupported platform: ${process.platform}`);
    }
}

/// Путь к self-contained бинарнику language server'а.
function serverBinary(context: vscode.ExtensionContext): string {
    const name = process.platform === 'win32'
        ? 'TypedBsl.LanguageServer.exe'
        : 'TypedBsl.LanguageServer';
    return context.asAbsolutePath(path.join('bin', platformTarget(), name));
}

/// Настройка `typedbsl.inlayHints.variableTypes`: inlay hint с выведенным типом
/// неявной переменной (`X = 5` → `X: Число`). По умолчанию выключено —
/// длинные generic-типы (`ТаблицаЗначений<…>`) перекрывают код.
function inlayVariableTypes(): boolean {
    return vscode.workspace
        .getConfiguration('typedbsl')
        .get<boolean>('inlayHints.variableTypes', false);
}

/// Настройка `typedbsl.strict`: строгий режим проверок типов (как `--strict`
/// в CLI). По умолчанию включён — несовместимость типов в редакторе это
/// ошибка, а не предупреждение.
function strictTypeChecks(): boolean {
    return vscode.workspace
        .getConfiguration('typedbsl')
        .get<boolean>('strict', true);
}

/// Настройка `typedbsl.lint`: lint-правила (как `--lint` в CLI). По умолчанию
/// включены — сервер считает линтер вторым заходом в отдельном потоке, поверх
/// диагностик синтаксиса и типов, поэтому их появление не задерживается.
function lintEnabled(): boolean {
    return vscode.workspace
        .getConfiguration('typedbsl')
        .get<boolean>('lint', true);
}

/// Настройка `typedbsl.oscriptPath`: путь к `oscript` для прогона тестов из
/// Test Explorer. Пусто — поиск в PATH (как у `typedbsl test`).
function oscriptPath(): string {
    return vscode.workspace
        .getConfiguration('typedbsl')
        .get<string>('oscriptPath', '');
}

export function activate(context: vscode.ExtensionContext): void {
    // Self-contained сервер: бинарник лежит в bin/<rid>/, .NET Runtime не требуется.
    const serverOptions: ServerOptions = {
        command: serverBinary(context),
        args: [],
        transport: TransportKind.stdio,
        options: { cwd: context.extensionPath },
    };

    // Слежение за манифестом для synchronize.fileEvents (см. ниже): сам
    // vscode-languageclient поставит слушателей create/change/delete на этот
    // watcher и пришлёт серверу workspace/didChangeWatchedFiles.
    const manifestWatcher = vscode.workspace.createFileSystemWatcher('**/typedbsl.json');
    context.subscriptions.push(manifestWatcher);

    // Файлы метаданных (`*.xml` — выгрузка Designer и вклад проекта, `*.mdo` —
    // выгрузка EDT, PKG-7h): их правят не из `.tbsl`-редактора, поэтому ни
    // `didSave` модуля, ни watcher манифеста об изменениях не сообщают. События
    // идут серверу (перечитать метаданные проекта и пересканировать ссылки) и
    // дереву «Проект» (перестроить).
    const metadataWatcher = vscode.workspace.createFileSystemWatcher('**/*.{xml,mdo}');
    context.subscriptions.push(metadataWatcher);

    const clientOptions: LanguageClientOptions = {
        documentSelector: [{ scheme: 'file', language: 'typedbsl' }],
        // Начальные настройки сервера (см. TypedBslSettings на сервере) и
        // список проектов окна: один сервер обслуживает все папки окна, и
        // Ctrl+T / дерево тестов должны видеть все `typedbsl.json`, а не только
        // открытые файлы (WorkspaceState.Apply).
        initializationOptions: () => ({
            inlayHints: { variableTypes: inlayVariableTypes() },
            strict: strictTypeChecks(),
            lint: lintEnabled(),
            oscriptPath: oscriptPath(),
            projects: findProjectManifests(
                (vscode.workspace.workspaceFolders ?? []).map((f) => f.uri.fsPath)),
        }),
        synchronize: {
            // Диагностики/hover/completion — через LSP-запросы, не через
            // fileEvents (у нас textDocument/didChange — full sync).
            // Единственное исключение — манифест: typedbsl.json не .tbsl, didSave
            // по нему серверу не приходит, поэтому об его изменении (правка в
            // редакторе, `typedbsl --init` в терминале, git) клиент уведомляет
            // через workspace/didChangeWatchedFiles → сервер перечитывает проект
            // и переопубликовывает diagnostics открытых модулей, не дожидаясь
            // следующего запроса.
            fileEvents: manifestWatcher,
        },
    };

    client = new LanguageClient(
        'typedbsl',
        'TypedBSL Language Server',
        serverOptions,
        clientOptions
    );

    // CodeLens «N использований» (server → Command `typedbsl.showReferences`)
    // открывает врезку References: сервер присылает только позицию символа,
    // локации запрашиваются у сервера встроенной командой VS Code.
    context.subscriptions.push(
        vscode.commands.registerCommand(
            'typedbsl.showReferences',
            async (uri: string, line: number, character: number) => {
                const documentUri = vscode.Uri.parse(uri);
                const position = new vscode.Position(line, character);
                const locations =
                    (await vscode.commands.executeCommand<vscode.Location[]>(
                        'vscode.executeReferenceProvider', documentUri, position)) ?? [];
                await vscode.commands.executeCommand(
                    'editor.action.showReferences', documentUri, position, locations);
            }
        )
    );

    // Команда «TypedBSL: вставить шаблон bsldoc» (std453) над объявлением метода.
    context.subscriptions.push(
        vscode.commands.registerCommand('typedbsl.insertBsldoc', () => insertBsldoc())
    );

    // Живое изменение настроек: пересылаем серверу
    // workspace/didChangeConfiguration (формат DidChangeConfigurationParams).
    // Уже показанные подсказки обновятся при следующей правке/прокрутке.
    context.subscriptions.push(
        vscode.workspace.onDidChangeConfiguration((e) => {
            if (!e.affectsConfiguration('typedbsl.inlayHints.variableTypes')
                && !e.affectsConfiguration('typedbsl.strict')
                && !e.affectsConfiguration('typedbsl.lint')
                && !e.affectsConfiguration('typedbsl.oscriptPath')) return;
            client?.sendNotification('workspace/didChangeConfiguration', {
                settings: {
                    typedbsl: {
                        inlayHints: { variableTypes: inlayVariableTypes() },
                        strict: strictTypeChecks(),
                        lint: lintEnabled(),
                        oscriptPath: oscriptPath(),
                    },
                },
            }).catch(() => {
                // Сервер ещё не запущен — значение применится при старте.
            });
        })
    );

    // Смена папок окна: о новых проектах сервер узнаёт тем же каналом, что и об
    // изменении манифестов на диске (`workspace/didChangeWatchedFiles` →
    // WorkspaceState), — список проектов для Ctrl+T и дерева тестов следует за
    // окном без перезапуска сервера.
    context.subscriptions.push(
        vscode.workspace.onDidChangeWorkspaceFolders((e) => {
            const folders = (vscode.workspace.workspaceFolders ?? [])
                .map((f) => f.uri.fsPath);
            // FileChangeType: 1 — Created, 3 — Deleted.
            const changes: { uri: string; type: number }[] = [];
            for (const added of e.added) {
                for (const manifest of findProjectManifests([added.uri.fsPath])) {
                    changes.push({ uri: vscode.Uri.file(manifest).toString(), type: 1 });
                }
            }
            for (const removed of e.removed) {
                const removedPath = removed.uri.fsPath;
                // Папка внутри оставшейся в окне — её проекты не теряются.
                if (folders.some((f) => isInsideFolder(removedPath, f))) continue;
                for (const manifest of findProjectManifests([removedPath])) {
                    changes.push({ uri: vscode.Uri.file(manifest).toString(), type: 3 });
                }
            }
            if (changes.length === 0) return;
            client?.sendNotification('workspace/didChangeWatchedFiles', { changes })
                .catch(() => {
                    // Сервер ещё не запущен — список придёт при старте.
                });
        })
    );

    // Файлы метаданных изменились на диске (правка XML в редакторе, Конфигуратор,
    // EDT, git): сервер перечитывает метаданные проекта и пересканирует ссылки —
    // тем же `workspace/didChangeWatchedFiles`, что и манифест. Пачка событий
    // (сохранение файла даёт несколько `onDidChange` подряд) схлопывается в одно
    // уведомление через 600 мс — как перестроение дерева (`projectTree.ts`).
    const pendingMetadata = new Map<string, number>();
    let metadataTimer: NodeJS.Timeout | undefined;
    const onMetadataEvent = (uri: vscode.Uri, type: number): void => {
        pendingMetadata.set(uri.toString(), type);
        if (metadataTimer !== undefined) clearTimeout(metadataTimer);
        metadataTimer = setTimeout(() => {
            metadataTimer = undefined;
            const changes = Array.from(pendingMetadata, ([changed, kind]) => ({
                uri: changed,
                type: kind,
            }));
            pendingMetadata.clear();
            client?.sendNotification('workspace/didChangeWatchedFiles', { changes })
                .catch(() => {
                    // Сервер ещё не запущен — при загрузке проект прочитается заново.
                });
        }, 600);
    };
    // FileChangeType: 1 — Created, 2 — Changed, 3 — Deleted.
    context.subscriptions.push(
        metadataWatcher.onDidCreate((uri) => onMetadataEvent(uri, 1)),
        metadataWatcher.onDidChange((uri) => onMetadataEvent(uri, 2)),
        metadataWatcher.onDidDelete((uri) => onMetadataEvent(uri, 3)),
    );

    // Test Explorer (панель Testing): дерево «проект → набор → кейс» строится
    // по запросу typedbsl/tests/list, прогон идёт через typedbsl/tests/run —
    // тем же конвейером, что и `typedbsl test`.
    const testExplorer = registerTestExplorer(context, () => client, manifestWatcher);

    // CodeLens «▷ Запустить кейс/набор» (server → Command `typedbsl.runTest`):
    // аргументы приходят от сервера — uri документа, путь к typedbsl.json, имя
    // набора и имя кейса (null — весь набор); прогон и раскраска результата —
    // через Test Explorer.
    context.subscriptions.push(
        vscode.commands.registerCommand(
            'typedbsl.runTest',
            (manifest: string, suite: string, testCase?: string | null) =>
                testExplorer.runTests({ manifest, suite, case: testCase ?? undefined })
        )
    );

    // Бейджи проблем в Explorer и счётчик в статус-баре: считаются по
    // диагностикам LSP (`source = "typedbsl"`), уже известным VS Code.
    registerProblemBadges(context);

    // Команда «TypedBSL: инициализировать проект»: `typedbsl.json` в выбранном
    // каталоге — скан делает сервер (тот же ProjectInitializer, что у `--init`).
    registerProjectInit(context, () => client);

    // «TypedBSL: добавить объект метаданных»: мастер (проект → вид → имя →
    // реквизиты) поверх `typedbsl metadata add` — файл вклада, uuid и правку
    // манифеста делает сервер (MetadataScaffolder, PKG-7h).
    registerMetadataAdd(context, () => client);
registerMetadataEdit(context, () => client);

    // «TypedBSL: показать сгенерированный BSL»: виртуальный документ рядом с
    // исходником (запрос typedbsl/compile — тот же pipeline, что у CLI).
    registerBslPreview(context, () => client);

    // «TypedBSL: экспортировать `.d.tbsl`»: внешняя декларация модуля тем же
    // генератором, что у `typedbsl --gen-extern` (запрос typedbsl/project/export).
    registerDeclarationExport(context, () => client);

    // Панель «TypedBSL: Проект»: проекты окна → модули (с Records) и наборы
    // тестов; действия открывают файл, запускают тесты, показывают BSL.
    const projectTree = registerProjectTree(
        context, () => client, testExplorer, manifestWatcher, metadataWatcher);

    // Не await: activate() не может быть async. LanguageClient сам
    // делает handshake, hover/completion ждут готовности.
    void client.start().then(() => {
        void testExplorer.refresh();
        void projectTree.refresh();
    });
}

// ───────────── Команда «вставить шаблон bsldoc» (std453) ─────────────

/// Команда `typedbsl.insertBsldoc`: вставить над объявлением метода шаблон
/// bsldoc (std453) — описание, «Параметры:», «Возвращаемое значение:». Разбор
/// объявления и текст шаблона — в `bsldocTemplate.ts` (чистые функции, без
/// зависимости от API VS Code).
async function insertBsldoc(): Promise<void> {
    const editor = vscode.window.activeTextEditor;
    if (!editor) return;
    const doc = editor.document;

    const lines: string[] = [];
    for (let i = 0; i < doc.lineCount; i++) lines.push(doc.lineAt(i).text);

    const found = findMethodDeclaration(lines, editor.selection.active.line);
    if (!found) {
        vscode.window.showInformationMessage(
            'TypedBSL: под курсором нет объявления функции или процедуры.');
        return;
    }
    if (hasBsldocAbove(lines, found.line)) {
        vscode.window.showInformationMessage(
            'TypedBSL: у метода уже есть комментарий bsldoc.');
        return;
    }

    const sig = parseSignature(found.text);
    if (!sig) return;

    const insertAt = bsldocInsertionLine(lines, found.line);
    const indent = /^\s*/.exec(lines[found.line])?.[0] ?? '';
    await editor.insertSnippet(
        new vscode.SnippetString(buildBsldocSnippet(indent, sig)),
        new vscode.Position(insertAt, 0));
}

export function deactivate(): Thenable<void> | undefined {
    return client?.stop();
}