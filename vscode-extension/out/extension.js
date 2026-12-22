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
function activate(context) {
    // Self-contained сервер: бинарник лежит в bin/<rid>/, .NET Runtime не требуется.
    const serverOptions = {
        command: serverBinary(context),
        args: [],
        transport: node_1.TransportKind.stdio,
        options: { cwd: context.extensionPath },
    };
    const clientOptions = {
        documentSelector: [{ scheme: 'file', language: 'typedbsl' }],
        // Начальные настройки сервера (см. TypedBslSettings на сервере).
        initializationOptions: () => ({
            inlayHints: { variableTypes: inlayVariableTypes() },
            strict: strictTypeChecks(),
        }),
        synchronize: {
        // Диагностики/hover/completion — через LSP-запросы, не через
        // fileEvents (у нас textDocument/didChange — full sync).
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
    // Живое изменение настроек: пересылаем серверу
    // workspace/didChangeConfiguration (формат DidChangeConfigurationParams).
    // Уже показанные подсказки обновятся при следующей правке/прокрутке.
    context.subscriptions.push(vscode.workspace.onDidChangeConfiguration((e) => {
        if (!e.affectsConfiguration('typedbsl.inlayHints.variableTypes')
            && !e.affectsConfiguration('typedbsl.strict'))
            return;
        client?.sendNotification('workspace/didChangeConfiguration', {
            settings: {
                typedbsl: {
                    inlayHints: { variableTypes: inlayVariableTypes() },
                    strict: strictTypeChecks(),
                },
            },
        }).catch(() => {
            // Сервер ещё не запущен — значение применится при старте.
        });
    }));
    // Не await: activate() не может быть async. LanguageClient сам
    // делает handshake, hover/completion ждут готовности.
    client.start();
}
function deactivate() {
    return client?.stop();
}
//# sourceMappingURL=extension.js.map