"use strict";
var __createBinding = (this && this.__createBinding) || (Object.create ? (function(o, m, k, k2) {
    if (k2 === undefined) k2 = k;
    var desc = Object.getOwnPropertyDescriptor(m, k);
    if (!desc || ("get" in desc ? !m.__esModule : desc.writable || desc.configurable)) {
      desc = { enumerable: true, get: function() { return m[k]; } };
    }
    Object.defineProperty(o, k2, desc);
}) : (function(o, m, k, k2) {
    if (k2 === undefined) k2 = k;
    o[k2] = m[k];
}));
var __setModuleDefault = (this && this.__setModuleDefault) || (Object.create ? (function(o, v) {
    Object.defineProperty(o, "default", { enumerable: true, value: v });
}) : function(o, v) {
    o["default"] = v;
});
var __importStar = (this && this.__importStar) || (function () {
    var ownKeys = function(o) {
        ownKeys = Object.getOwnPropertyNames || function (o) {
            var ar = [];
            for (var k in o) if (Object.prototype.hasOwnProperty.call(o, k)) ar[ar.length] = k;
            return ar;
        };
        return ownKeys(o);
    };
    return function (mod) {
        if (mod && mod.__esModule) return mod;
        var result = {};
        if (mod != null) for (var k = ownKeys(mod), i = 0; i < k.length; i++) if (k[i] !== "default") __createBinding(result, mod, k[i]);
        __setModuleDefault(result, mod);
        return result;
    };
})();
Object.defineProperty(exports, "__esModule", { value: true });
exports.activate = activate;
exports.deactivate = deactivate;
const path = __importStar(require("path"));
const vscode = __importStar(require("vscode"));
const node_1 = require("vscode-languageclient/node");
const bsldocTemplate_1 = require("./bsldocTemplate");
const testExplorer_1 = require("./testExplorer");
let client;
/// Целевая платформа vsce (совпадает с папками в bin/ и --target в vsce package).
function platformTarget() {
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
function serverBinary(context) {
    const name = process.platform === 'win32'
        ? 'TypedBsl.LanguageServer.exe'
        : 'TypedBsl.LanguageServer';
    return context.asAbsolutePath(path.join('bin', platformTarget(), name));
}
/// Настройка `typedbsl.inlayHints.variableTypes`: inlay hint с выведенным типом
/// неявной переменной (`X = 5` → `X: Число`). По умолчанию выключено —
/// длинные generic-типы (`ТаблицаЗначений<…>`) перекрывают код.
function inlayVariableTypes() {
    return vscode.workspace
        .getConfiguration('typedbsl')
        .get('inlayHints.variableTypes', false);
}
/// Настройка `typedbsl.strict`: строгий режим проверок типов (как `--strict`
/// в CLI). По умолчанию включён — несовместимость типов в редакторе это
/// ошибка, а не предупреждение.
function strictTypeChecks() {
    return vscode.workspace
        .getConfiguration('typedbsl')
        .get('strict', true);
}
/// Настройка `typedbsl.lint`: lint-правила (как `--lint` в CLI). По умолчанию
/// включены — сервер считает линтер вторым заходом в отдельном потоке, поверх
/// диагностик синтаксиса и типов, поэтому их появление не задерживается.
function lintEnabled() {
    return vscode.workspace
        .getConfiguration('typedbsl')
        .get('lint', true);
}
/// Настройка `typedbsl.oscriptPath`: путь к `oscript` для прогона тестов из
/// Test Explorer. Пусто — поиск в PATH (как у `typedbsl test`).
function oscriptPath() {
    return vscode.workspace
        .getConfiguration('typedbsl')
        .get('oscriptPath', '');
}
function activate(context) {
    // Self-contained сервер: бинарник лежит в bin/<rid>/, .NET Runtime не требуется.
    const serverOptions = {
        command: serverBinary(context),
        args: [],
        transport: node_1.TransportKind.stdio,
        options: { cwd: context.extensionPath },
    };
    // Слежение за манифестом для synchronize.fileEvents (см. ниже): сам
    // vscode-languageclient поставит слушателей create/change/delete на этот
    // watcher и пришлёт серверу workspace/didChangeWatchedFiles.
    const manifestWatcher = vscode.workspace.createFileSystemWatcher('**/typedbsl.json');
    context.subscriptions.push(manifestWatcher);
    const clientOptions = {
        documentSelector: [{ scheme: 'file', language: 'typedbsl' }],
        // Начальные настройки сервера (см. TypedBslSettings на сервере).
        initializationOptions: () => ({
            inlayHints: { variableTypes: inlayVariableTypes() },
            strict: strictTypeChecks(),
            lint: lintEnabled(),
            oscriptPath: oscriptPath(),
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
    client = new node_1.LanguageClient('typedbsl', 'TypedBSL Language Server', serverOptions, clientOptions);
    // CodeLens «N использований» (server → Command `typedbsl.showReferences`)
    // открывает врезку References: сервер присылает только позицию символа,
    // локации запрашиваются у сервера встроенной командой VS Code.
    context.subscriptions.push(vscode.commands.registerCommand('typedbsl.showReferences', async (uri, line, character) => {
        const documentUri = vscode.Uri.parse(uri);
        const position = new vscode.Position(line, character);
        const locations = (await vscode.commands.executeCommand('vscode.executeReferenceProvider', documentUri, position)) ?? [];
        await vscode.commands.executeCommand('editor.action.showReferences', documentUri, position, locations);
    }));
    // Команда «TypedBSL: вставить шаблон bsldoc» (std453) над объявлением метода.
    context.subscriptions.push(vscode.commands.registerCommand('typedbsl.insertBsldoc', () => insertBsldoc()));
    // Живое изменение настроек: пересылаем серверу
    // workspace/didChangeConfiguration (формат DidChangeConfigurationParams).
    // Уже показанные подсказки обновятся при следующей правке/прокрутке.
    context.subscriptions.push(vscode.workspace.onDidChangeConfiguration((e) => {
        if (!e.affectsConfiguration('typedbsl.inlayHints.variableTypes')
            && !e.affectsConfiguration('typedbsl.strict')
            && !e.affectsConfiguration('typedbsl.lint')
            && !e.affectsConfiguration('typedbsl.oscriptPath'))
            return;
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
    }));
    // Test Explorer (панель Testing): дерево наборов и кейсов строится по
    // запросу typedbsl/tests/list, прогон идёт через typedbsl/tests/run —
    // тем же конвейером, что и `typedbsl test`.
    const testExplorer = (0, testExplorer_1.registerTestExplorer)(context, () => client);
    // Не await: activate() не может быть async. LanguageClient сам
    // делает handshake, hover/completion ждут готовности.
    void client.start().then(() => testExplorer.refresh());
}
// ───────────── Команда «вставить шаблон bsldoc» (std453) ─────────────
/// Команда `typedbsl.insertBsldoc`: вставить над объявлением метода шаблон
/// bsldoc (std453) — описание, «Параметры:», «Возвращаемое значение:». Разбор
/// объявления и текст шаблона — в `bsldocTemplate.ts` (чистые функции, без
/// зависимости от API VS Code).
async function insertBsldoc() {
    const editor = vscode.window.activeTextEditor;
    if (!editor)
        return;
    const doc = editor.document;
    const lines = [];
    for (let i = 0; i < doc.lineCount; i++)
        lines.push(doc.lineAt(i).text);
    const found = (0, bsldocTemplate_1.findMethodDeclaration)(lines, editor.selection.active.line);
    if (!found) {
        vscode.window.showInformationMessage('TypedBSL: под курсором нет объявления функции или процедуры.');
        return;
    }
    if ((0, bsldocTemplate_1.hasBsldocAbove)(lines, found.line)) {
        vscode.window.showInformationMessage('TypedBSL: у метода уже есть комментарий bsldoc.');
        return;
    }
    const sig = (0, bsldocTemplate_1.parseSignature)(found.text);
    if (!sig)
        return;
    const insertAt = (0, bsldocTemplate_1.bsldocInsertionLine)(lines, found.line);
    const indent = /^\s*/.exec(lines[found.line])?.[0] ?? '';
    await editor.insertSnippet(new vscode.SnippetString((0, bsldocTemplate_1.buildBsldocSnippet)(indent, sig)), new vscode.Position(insertAt, 0));
}
function deactivate() {
    return client?.stop();
}
//# sourceMappingURL=extension.js.map