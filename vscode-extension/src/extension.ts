import * as path from 'path';
import * as vscode from 'vscode';
import {
    LanguageClient,
    LanguageClientOptions,
    ServerOptions,
    TransportKind,
} from 'vscode-languageclient/node';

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

export function activate(context: vscode.ExtensionContext): void {
    // Self-contained сервер: бинарник лежит в bin/<rid>/, .NET Runtime не требуется.
    const serverOptions: ServerOptions = {
        command: serverBinary(context),
        args: [],
        transport: TransportKind.stdio,
        options: { cwd: context.extensionPath },
    };

    const clientOptions: LanguageClientOptions = {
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

    // Живое изменение настроек: пересылаем серверу
    // workspace/didChangeConfiguration (формат DidChangeConfigurationParams).
    // Уже показанные подсказки обновятся при следующей правке/прокрутке.
    context.subscriptions.push(
        vscode.workspace.onDidChangeConfiguration((e) => {
            if (!e.affectsConfiguration('typedbsl.inlayHints.variableTypes')
                && !e.affectsConfiguration('typedbsl.strict')) return;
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
        })
    );

    // Не await: activate() не может быть async. LanguageClient сам
    // делает handshake, hover/completion ждут готовности.
    client.start();
}

export function deactivate(): Thenable<void> | undefined {
    return client?.stop();
}