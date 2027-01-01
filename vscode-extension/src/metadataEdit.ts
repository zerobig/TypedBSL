import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';
import { isIdentifier, pickManifest } from './metadataAdd';
import { samePath } from './workspaceProjects';

// Команда «TypedBSL: изменить объект метаданных (вклад)» (PKG-7h): дописать
// реквизит, табличную часть, реквизит ТЧ или удалить объект — то же, что
// `typedbsl metadata add attribute|tabular-section|ts-attribute` и
// `typedbsl metadata remove`, но мастером в редакторе.
//
// Расширение только спрашивает (проект → объект вклада → действие → имена и
// типы); правку файла делает сервер (`typedbsl/metadata/edit` →
// MetadataScaffolder), поэтому логика одна на CLI, LSP и редактор.

/// Ответ `typedbsl/metadata/edit` (сервер, `MetadataEditHandler`).
export interface MetadataEditResult {
    ok: boolean;
    /// Причина отказа для человека (`ok = false`).
    error?: string | null;
    kind: string;
    object: string;
    /// Что изменено: `Attribute.X`, `TabularSection.X`, `Object` (удаление).
    element: string;
    /// Путь XML относительно каталога манифеста (`metadata/…`).
    file: string;
    /// Абсолютный путь XML.
    fullPath: string;
    /// `false` — такой реквизит/ТЧ уже был, файл не изменён.
    changed: boolean;
}

/// Объект вклада в ответе `typedbsl/projects/list` (нужен вид, имя и файл).
interface ProjectMetadataDto {
    kind: string;
    title: string;
    name: string;
    file: string;
}

interface ProjectsListResult {
    projects: Array<{ manifest: string; metadata: ProjectMetadataDto[] }>;
    errors: string[];
}

interface AttributeParams {
    name: string;
    type: string;
}

/// Регистрирует команду `typedbsl.editMetadata`.
export function registerMetadataEdit(
    context: vscode.ExtensionContext,
    getClient: () => LanguageClient | undefined,
): void {
    context.subscriptions.push(
        vscode.commands.registerCommand(
            'typedbsl.editMetadata',
            (arg?: unknown) => editMetadata(getClient, arg))
    );
}

async function editMetadata(
    getClient: () => LanguageClient | undefined,
    arg?: unknown,
): Promise<void> {
    const client = getClient();
    if (!client) {
        vscode.window.showWarningMessage('TypedBSL: языковой сервер ещё не запущен.');
        return;
    }

    const manifest = await pickManifest(arg);
    if (!manifest) return;

    const objects = await listContributionObjects(client, manifest);
    if (!objects) return;
    if (objects.length === 0) {
        vscode.window.showWarningMessage(
            'TypedBSL: во вкладе нет объектов. Сначала «TypedBSL: добавить объект метаданных (вклад)».');
        return;
    }

    // Команда из контекстного меню узла «Метаданные вклада» приходит с файлом
    // объекта — его и берём, без лишнего вопроса.
    const fromNode = fileFromArg(arg);
    const entity = (fromNode ? objects.find((o) => samePath(o.file, fromNode)) : undefined)
        ?? await pickObject(objects);
    if (!entity) return;

    const action = await pickAction(entity);
    if (!action) return;

    const request: Record<string, unknown> = {
        manifest,
        action,
        kind: entity.kind,
        object: entity.name,
    };

    switch (action) {
        case 'add-attribute': {
            const name = await askIdentifier(`Реквизит ${entity.title}.${entity.name}`, 'Повторов');
            if (!name) return;
            const type = await askType(`Тип реквизита ${name}`);
            if (type === undefined) return;
            request.name = name;
            request.type = type;
            break;
        }
        case 'add-tabular-section': {
            const name = await askIdentifier(
                `Табличная часть ${entity.title}.${entity.name}`, 'Товары');
            if (!name) return;
            const columns = await askAttributes(`Колонки ${entity.title}.${entity.name}.${name}`);
            if (columns === undefined) return;
            request.name = name;
            request.attributes = columns;
            break;
        }
        case 'add-ts-attribute': {
            const section = await askIdentifier(
                `Табличная часть ${entity.title}.${entity.name}`, 'Товары');
            if (!section) return;
            const name = await askIdentifier(`Реквизит ${entity.name}.${section}`, 'Количество');
            if (!name) return;
            const type = await askType(`Тип реквизита ${name}`);
            if (type === undefined) return;
            request.tabularSection = section;
            request.name = name;
            request.type = type;
            break;
        }
        case 'remove': {
            const confirm = await vscode.window.showWarningMessage(
                `TypedBSL: удалить ${entity.kind}.${entity.name} из вклада?`,
                { modal: true, detail: `Файл ${entity.file} будет удалён. typedbsl.json не меняется.` },
                'Удалить');
            if (confirm !== 'Удалить') return;
            break;
        }
    }

    let result: MetadataEditResult;
    try {
        result = await client.sendRequest<MetadataEditResult>('typedbsl/metadata/edit', request);
    } catch (error) {
        vscode.window.showErrorMessage(
            `TypedBSL: не удалось изменить объект метаданных: ${error instanceof Error ? error.message : String(error)}`);
        return;
    }

    if (!result.ok) {
        vscode.window.showErrorMessage(`TypedBSL: ${result.error ?? 'объект не изменён'}`);
        return;
    }

    const relative = vscode.workspace.asRelativePath(result.fullPath);
    const summary = action === 'remove'
        ? `удалён ${result.kind}.${result.object} → ${relative}`
        : result.changed
            ? `добавлено ${result.element} у ${result.kind}.${result.object} → ${relative}`
            : `${result.element} уже есть у ${result.kind}.${result.object}; файл не изменён`;
    vscode.window.showInformationMessage(`TypedBSL: ${summary}.`);

    // Дерево «Проект» перечитывает состав вклада: манифест при правке не
    // меняется, и watcher его не заметит.
    void vscode.commands.executeCommand('typedbsl.refreshProject');

    if (action !== 'remove') {
        await vscode.window.showTextDocument(vscode.Uri.file(result.fullPath), { preview: true });
    }
}

/// Объекты вклада проекта — из `typedbsl/projects/list` (тот же список, что
/// показывает панель «Проект»). `undefined` — запрос не удался (сообщение уже показано).
async function listContributionObjects(
    client: LanguageClient,
    manifest: string,
): Promise<ProjectMetadataDto[] | undefined> {
    let list: ProjectsListResult;
    try {
        list = await client.sendRequest<ProjectsListResult>(
            'typedbsl/projects/list', { manifests: [manifest] });
    } catch (error) {
        vscode.window.showErrorMessage(
            `TypedBSL: не удалось получить состав вклада: ${error instanceof Error ? error.message : String(error)}`);
        return undefined;
    }
    const project = (list.projects ?? []).find((p) => p.manifest === manifest);
    return project?.metadata ?? [];
}

/// Объект вклада списком: русское имя вида и файл в описании.
async function pickObject(objects: ProjectMetadataDto[]): Promise<ProjectMetadataDto | undefined> {
    const picked = await vscode.window.showQuickPick(
        objects.map((o) => ({
            label: `${o.title}.${o.name}`,
            description: `${o.kind} · ${vscode.workspace.asRelativePath(o.file)}`,
            o,
        })),
        { placeHolder: 'Объект вклада метаданных' });
    return picked?.o;
}

/// Файл из аргумента команды: URI или узел дерева с `resourceUri`.
function fileFromArg(arg?: unknown): string | undefined {
    let uri: vscode.Uri | undefined;
    if (arg instanceof vscode.Uri) {
        uri = arg;
    } else if (arg && typeof arg === 'object' && 'resourceUri' in arg) {
        const candidate = (arg as { resourceUri?: unknown }).resourceUri;
        if (candidate instanceof vscode.Uri) uri = candidate;
    }
    return uri && uri.scheme === 'file' ? uri.fsPath : undefined;
}

/// Действие над объектом вклада.
async function pickAction(entity: ProjectMetadataDto): Promise<string | undefined> {
    const actions = [
        { action: 'add-attribute', label: 'Добавить реквизит' },
        { action: 'add-tabular-section', label: 'Добавить табличную часть' },
        { action: 'add-ts-attribute', label: 'Добавить реквизит табличной части' },
        { action: 'remove', label: '$(trash) Удалить объект из вклада' },
    ];
    const picked = await vscode.window.showQuickPick(actions, {
        placeHolder: `${entity.title}.${entity.name}: что сделать`,
    });
    return picked?.action;
}

/// Имя реквизита/ТЧ: идентификатор 1С (та же проверка, что у сервера).
async function askIdentifier(title: string, placeHolder: string): Promise<string | undefined> {
    const value = await vscode.window.showInputBox({
        title,
        prompt: 'Имя — идентификатор 1С (буква или «_», затем буквы, цифры, «_»).',
        placeHolder,
        validateInput: (text) => {
            const trimmed = text.trim();
            if (trimmed.length === 0) return undefined;
            return isIdentifier(trimmed)
                ? undefined
                : 'Имя должно начинаться с буквы или «_» и состоять из букв, цифр и «_».';
        },
    });
    const trimmed = value?.trim();
    return trimmed ? trimmed : undefined;
}

/// Тип реквизита в синтаксисе TypedBSL. Пустая строка — «Любое».
async function askType(title: string): Promise<string | undefined> {
    return vscode.window.showInputBox({
        title,
        prompt: 'Тип — как у реквизита: «Строка(200)», «Число(10,2)», «Булево», «СправочникСсылка.Товары».',
        placeHolder: 'Строка(200)',
        value: 'Строка(200)',
    });
}

/// Колонки новой табличной части: «Имя: Тип» в цикле, пустая строка — готово.
/// `undefined` — пользователь отменил мастер (Esc) — ТЧ не создаём.
async function askAttributes(title: string): Promise<AttributeParams[] | undefined> {
    const attributes: AttributeParams[] = [];
    const seen = new Set<string>();
    while (true) {
        const raw = await vscode.window.showInputBox({
            title,
            prompt: attributes.length === 0
                ? 'Колонка: «Имя» или «Имя: Тип». Enter на пустом поле — табличная часть без колонок.'
                : 'Ещё колонка: «Имя: Тип». Enter на пустом поле — готово.',
            placeHolder: 'Номенклатура: Строка(100)',
            validateInput: (value) => {
                const text = value.trim();
                if (text.length === 0) return undefined;
                const colon = text.indexOf(':');
                const name = (colon < 0 ? text : text.slice(0, colon)).trim();
                if (!isIdentifier(name)) {
                    return 'Имя колонки — идентификатор 1С: буква или «_», затем буквы, цифры, «_».';
                }
                if (seen.has(name.toLowerCase())) return `Колонка «${name}» уже объявлена.`;
                return undefined;
            },
        });
        if (raw === undefined) return undefined;
        const text = raw.trim();
        if (text.length === 0) return attributes;

        const colon = text.indexOf(':');
        const name = (colon < 0 ? text : text.slice(0, colon)).trim();
        const type = colon < 0 ? '' : text.slice(colon + 1).trim();
        seen.add(name.toLowerCase());
        attributes.push({ name, type });
    }
}
