import * as path from 'path';
import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';
import { samePath } from './workspaceProjects';

// Команда «TypedBSL: инициализировать проект»: создать/дополнить typedbsl.json
// по *.tbsl выбранного каталога. Сам скан и запись — на сервере
// (`typedbsl/project/init` → ProjectInitializer, тот же код, что у
// `typedbsl --init`), расширение только выбирает каталог и показывает итог.

export interface ProjectInitResult {
    manifest: string;
    created: boolean;
    added: string[];
    warnings: string[];
    modules: number;
}

/// Регистрирует команду `typedbsl.initProject`.
export function registerProjectInit(
    context: vscode.ExtensionContext,
    getClient: () => LanguageClient | undefined,
): void {
    context.subscriptions.push(
        vscode.commands.registerCommand(
            'typedbsl.initProject', () => initProject(getClient))
    );
}

async function initProject(getClient: () => LanguageClient | undefined): Promise<void> {
    const client = getClient();
    if (!client) {
        vscode.window.showWarningMessage('TypedBSL: языковой сервер ещё не запущен.');
        return;
    }

    const directory = await pickDirectory();
    if (!directory) return;

    let result: ProjectInitResult;
    try {
        result = await client.sendRequest<ProjectInitResult>(
            'typedbsl/project/init', { directory });
    } catch (error) {
        vscode.window.showErrorMessage(
            `TypedBSL: не удалось инициализировать проект: ${error instanceof Error ? error.message : String(error)}`);
        return;
    }

    const summary = result.created
        ? `создан typedbsl.json (модулей: ${result.modules})`
        : result.added.length > 0
            ? `добавлено модулей: ${result.added.length} (всего ${result.modules})`
            : `typedbsl.json уже актуален (модулей: ${result.modules})`;
    if (result.warnings.length > 0) {
        vscode.window.showWarningMessage(`TypedBSL: ${summary}. ${result.warnings.join(' ')}`);
    } else {
        vscode.window.showInformationMessage(`TypedBSL: ${summary}.`);
    }

    // Манифест открываем в редакторе: видно, какие модули добавились.
    await vscode.window.showTextDocument(vscode.Uri.file(result.manifest));
}

/// Каталог проекта: каталог активного `.tbsl` (или папка окна, если файл не
/// открыт). Кандидатов несколько — выбор списком, как в мастере.
async function pickDirectory(): Promise<string | undefined> {
    const candidates: string[] = [];
    const active = vscode.window.activeTextEditor?.document.uri;
    if (active && active.scheme === 'file'
        && active.fsPath.toLowerCase().endsWith('.tbsl')) {
        candidates.push(path.dirname(active.fsPath));
    }
    for (const folder of vscode.workspace.workspaceFolders ?? []) {
        const dir = folder.uri.fsPath;
        if (!candidates.some((c) => samePath(c, dir))) candidates.push(dir);
    }

    if (candidates.length === 0) {
        vscode.window.showWarningMessage(
            'TypedBSL: откройте папку или `.tbsl`-файл, чтобы инициализировать проект.');
        return undefined;
    }
    if (candidates.length === 1) return candidates[0];

    const picked = await vscode.window.showQuickPick(
        candidates.map((dir) => ({ label: path.basename(dir) || dir, description: dir, dir })),
        { placeHolder: 'Каталог, в котором создать или дополнить typedbsl.json' });
    return picked?.dir;
}
