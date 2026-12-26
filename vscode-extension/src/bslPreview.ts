import * as path from 'path';
import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';

// Команда «TypedBSL: показать сгенерированный BSL»: результат компиляции
// открывается рядом с исходником в виртуальном документе схемы `typedbsl-bsl:`.
// Компилирует сервер (`typedbsl/compile` — тот же ProjectPipeline и
// CompilationPipeline, что у CLI), расширение хранит тексты виртуальных
// документов и обновляет превью при сохранении исходника.
//
// «Живого» обновления на каждое нажатие клавиши нет намеренно: модуль проекта
// компилируется целиком (символы проекта, диспетчер лямбд), а ProjectPipeline
// читает файлы с диска — до сохранения он правок просто не видит.

const SCHEME = 'typedbsl-bsl';

/// Ответ `typedbsl/compile` (сервер, `CompileHandler`).
export interface CompileResult {
    code: string;
    module: string;
    fromProject: boolean;
    stale: boolean;
    errors: string[];
    warnings: string[];
}

interface PreviewItem {
    /// URI исходника (`file:///…/Модуль.tbsl`).
    source: string;
    code: string;
}

/// Путь виртуального документа превью: тот же файл, но с расширением `.bsl`
/// (по нему VS Code и называет вкладку — `Модуль.bsl`).
export function previewPath(sourceFsPath: string): string {
    return sourceFsPath.replace(/\.tbsl$/i, '.bsl');
}

/// Файл-источник для превью: аргумент команды (URI или узел дерева со своим
/// `resourceUri`) либо активный редактор. Не `.tbsl` — `undefined`
/// (у внешней декларации `<Имя>.d.tbsl` расширение `.tbsl` тоже есть).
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
    return uri.fsPath.toLowerCase().endsWith('.tbsl') ? uri : undefined;
}

/// Регистрирует команду `typedbsl.showGeneratedBsl` и провайдер содержимого
/// виртуального документа с BSL.
export function registerBslPreview(
    context: vscode.ExtensionContext,
    getClient: () => LanguageClient | undefined,
): void {
    // Ключ — URI превью (он же используется провайдером содержимого).
    const previews = new Map<string, PreviewItem>();
    const changed = new vscode.EventEmitter<vscode.Uri>();

    const previewUriFor = (source: vscode.Uri): vscode.Uri =>
        vscode.Uri.from({ scheme: SCHEME, path: previewPath(source.fsPath) });

    /// Запрос `typedbsl/compile`; `null` — сервер не запущен или запрос упал
    /// (сообщение уже показано).
    const compile = async (source: vscode.Uri): Promise<CompileResult | null> => {
        const client = getClient();
        if (!client) {
            vscode.window.showWarningMessage('TypedBSL: языковой сервер ещё не запущен.');
            return null;
        }
        try {
            return await client.sendRequest<CompileResult>(
                'typedbsl/compile', { uri: source.toString() });
        } catch (error) {
            vscode.window.showErrorMessage(
                `TypedBSL: не удалось скомпилировать модуль: ${error instanceof Error ? error.message : String(error)}`);
            return null;
        }
    };

    /// Перезапрос и обновление уже открытого превью (после сохранения).
    /// Ошибки компиляции здесь молчат: они уже показаны в редакторе и в
    /// панели «Проблемы» — превью остаётся последним удачным.
    const refresh = async (source: vscode.Uri): Promise<void> => {
        const previewUri = previewUriFor(source);
        const existing = previews.get(previewUri.toString());
        if (!existing) return;

        const result = await compile(source);
        if (!result || result.errors.length > 0 || result.code === existing.code) return;
        existing.code = result.code;
        changed.fire(previewUri);
    };

    context.subscriptions.push(
        changed,
        vscode.workspace.registerTextDocumentContentProvider(SCHEME, {
            onDidChange: changed.event,
            provideTextDocumentContent: (uri) => previews.get(uri.toString())?.code ?? '',
        }),
        vscode.commands.registerCommand(
            'typedbsl.showGeneratedBsl', (arg?: unknown) => show(arg)),
        // Сохранение исходника — повод перечитать BSL: ProjectPipeline видит
        // именно сохранённые файлы.
        vscode.workspace.onDidSaveTextDocument((doc) => {
            if (doc.uri.scheme !== 'file') return;
            void refresh(doc.uri);
        }),
        // Превью закрыли — текст больше не нужен.
        vscode.workspace.onDidCloseTextDocument((doc) => {
            if (doc.uri.scheme === SCHEME) previews.delete(doc.uri.toString());
        }),
    );

    /// Команда: скомпилировать `.tbsl` и открыть BSL рядом с ним. Источник —
    /// аргумент команды (URI или узел панели «Проект» со своим `resourceUri`)
    /// либо активный редактор (палитра и контекстное меню редактора).
    async function show(arg?: unknown): Promise<void> {
        const source = sourceUri(arg);
        if (!source) {
            vscode.window.showWarningMessage(
                'TypedBSL: откройте `.tbsl`-файл, чтобы увидеть сгенерированный BSL.');
            return;
        }

        const result = await compile(source);
        if (!result) return;

        if (result.errors.length > 0) {
            const more = result.errors.length > 1
                ? ` (и ещё ${result.errors.length - 1}, см. панель «Проблемы»)` : '';
            vscode.window.showErrorMessage(`TypedBSL: ${result.errors[0]}${more}`);
            return;
        }

        if (result.code.length === 0) {
            // Внешняя декларация (.d.tbsl) или пустой модуль: BSL не генерируется.
            vscode.window.showInformationMessage(
                `TypedBSL: для «${path.basename(source.fsPath)}» BSL не генерируется ` +
                '(внешняя декларация или пустой модуль).');
            return;
        }

        const previewUri = previewUriFor(source);
        previews.set(previewUri.toString(), { source: source.toString(), code: result.code });
        changed.fire(previewUri);
        const preview = await vscode.window.showTextDocument(previewUri, {
            viewColumn: vscode.ViewColumn.Beside,
            preview: true,
            preserveFocus: false,
        });
        // Подсветка BSL: язык `bsl` даёт расширение для 1С; если его нет —
        // документ остаётся обычным текстом.
        try {
            await vscode.languages.setTextDocumentLanguage(preview.document, 'bsl');
        } catch {
            // Языка `bsl` в окне нет — не страшно.
        }

        if (result.stale) {
            vscode.window.showInformationMessage(
                'TypedBSL: в файле есть несохранённые изменения — показан BSL сохранённой версии. ' +
                'Сохраните файл, чтобы превью обновилось.');
        } else if (result.warnings.length > 0) {
            vscode.window.showWarningMessage(`TypedBSL: ${result.warnings[0]}`);
        }
    }
}

