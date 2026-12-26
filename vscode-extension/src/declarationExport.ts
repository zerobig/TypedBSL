import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';

// Команда «TypedBSL: экспортировать `.d.tbsl`»: внешняя декларация модуля —
// тот же генератор, что у `typedbsl --gen-extern` (`.tbsl` — типы из AST,
// `.bsl` — из bsldoc). Пишет сервер (`typedbsl/project/export`): в проекте —
// `extern/<Имя>.d.tbsl` рядом с манифестом (и прописывает в typedbsl.json,
// если имени там ещё нет), вне проекта — рядом с модулем. Расширение только
// передаёт файл и показывает итог.

/// Ответ `typedbsl/project/export` (сервер, `ProjectExportHandler`).
export interface ProjectExportResult {
    /// Путь к записанной декларации (`.d.tbsl`), абсолютный.
    file: string;
    /// Манифест, в который прописана декларация; пусто — модуль вне проекта.
    manifest: string;
    /// Имя модуля (общий модуль 1С).
    module: string;
    /// Декларация добавлена в манифест этим вызовом.
    registered: boolean;
    /// Файл декларации существовал и перезаписан.
    overwritten: boolean;
    errors: string[];
    warnings: string[];
}

/// Регистрирует команду `typedbsl.exportDeclaration`.
export function registerDeclarationExport(
    context: vscode.ExtensionContext,
    getClient: () => LanguageClient | undefined,
): void {
    context.subscriptions.push(
        vscode.commands.registerCommand(
            'typedbsl.exportDeclaration',
            (arg?: unknown) => exportDeclaration(getClient, arg)),
    );
}

/// Файл-источник: аргумент команды (URI или узел дерева «Проект» со своим
/// `resourceUri`) либо активный редактор. Годится `.tbsl` и `.bsl`; сама
/// декларация `.d.tbsl` отклоняется на сервере.
function sourceUri(arg?: unknown): vscode.Uri | undefined {
    let uri: vscode.Uri | undefined;
    if (arg instanceof vscode.Uri) {
        uri = arg;
    } else if (arg && typeof arg === 'object' && 'resourceUri' in arg) {
        const candidate = (arg as { resourceUri?: unknown }).resourceUri;
        if (candidate instanceof vscode.Uri) uri = candidate;
    }
    if (!uri) {
        const active = vscode.window.activeTextEditor?.document.uri;
        uri = active?.scheme === 'file' ? active : undefined;
    }
    if (!uri || uri.scheme !== 'file') return undefined;
    const lower = uri.fsPath.toLowerCase();
    return lower.endsWith('.tbsl') || lower.endsWith('.bsl') ? uri : undefined;
}

async function exportDeclaration(
    getClient: () => LanguageClient | undefined,
    arg?: unknown,
): Promise<void> {
    const client = getClient();
    if (!client) {
        vscode.window.showWarningMessage('TypedBSL: языковой сервер ещё не запущен.');
        return;
    }
    const source = sourceUri(arg);
    if (!source) {
        vscode.window.showWarningMessage(
            'TypedBSL: откройте `.tbsl` или `.bsl` модуль, чтобы экспортировать `.d.tbsl`.');
        return;
    }

    let result: ProjectExportResult;
    try {
        result = await client.sendRequest<ProjectExportResult>(
            'typedbsl/project/export', { uri: source.toString() });
    } catch (error) {
        vscode.window.showErrorMessage(
            `TypedBSL: не удалось экспортировать декларацию: ${error instanceof Error ? error.message : String(error)}`);
        return;
    }

    if (result.errors.length > 0) {
        vscode.window.showErrorMessage(`TypedBSL: ${result.errors[0]}`);
        return;
    }

    const file = vscode.workspace.asRelativePath(result.file);
    const summary = `${result.overwritten ? 'обновлена' : 'создана'} декларация ${file}` +
        (result.registered ? ' (прописана в typedbsl.json)' : '');
    if (result.warnings.length > 0) {
        vscode.window.showWarningMessage(`TypedBSL: ${summary}. ${result.warnings[0]}`);
    } else {
        vscode.window.showInformationMessage(`TypedBSL: ${summary}.`);
    }

    // Декларацию открываем — видно, что попало в контракт модуля.
    await vscode.window.showTextDocument(vscode.Uri.file(result.file), { preview: true });
}
