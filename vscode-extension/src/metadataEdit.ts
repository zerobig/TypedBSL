import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';
import { isIdentifier, loadKinds, MetadataKindDto, pickManifest } from './metadataAdd';
import { samePath } from './workspaceProjects';

// Команда «TypedBSL: изменить объект метаданных (вклад)» (PKG-7h): дописать
// реквизит, табличную часть, реквизит ТЧ, сменить тип реквизита или типа
// значения, удалить элемент состава или объект целиком — то же, что
// `typedbsl metadata add|set-type|remove …`, но мастером в редакторе.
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
    /// Что изменено: `Attribute.X`, `TabularSection.X`, `ValueType`, `Object` (удаление).
    element: string;
    /// Путь XML относительно каталога манифеста (`metadata/…`).
    file: string;
    /// Абсолютный путь XML.
    fullPath: string;
    /// `false` — файл не изменён: элемент уже был либо тип уже такой.
    changed: boolean;
}

/// Табличная часть объекта вклада (`typedbsl/projects/list`).
interface ProjectTabularSectionDto {
    name: string;
    /// Колонки строками «Имя: Тип».
    columns: string[];
}

/// Объект вклада в ответе `typedbsl/projects/list` (состав нужен мастеру:
/// выбрать реквизит или ТЧ для правки можно только из готового списка).
interface ProjectMetadataDto {
    kind: string;
    title: string;
    name: string;
    file: string;
    attributes: string[];
    /// Измерения и ресурсы регистра — в мастере не выбираются (правятся в XML),
    /// но в подсказке о них сказано: это и есть состав регистра.
    dimensions?: string[];
    resources?: string[];
    values: string[];
    /// Тип значения константы/параметра сеанса; пусто — вид не объект-значение.
    valueType?: string | null;
    tabularSections: ProjectTabularSectionDto[];
}

interface ProjectsListResult {
    projects: Array<{ manifest: string; metadata: ProjectMetadataDto[] }>;
    errors: string[];
}

interface AttributeParams {
    name: string;
    type: string;
}

/// Элемент состава объекта: реквизит, табличная часть или реквизит ТЧ.
interface Member {
    /// Что это: от этого зависит действие для сервера.
    kind: 'attribute' | 'tabular-section' | 'ts-attribute';
    /// Имя реквизита, табличной части или колонки.
    name: string;
    /// Табличная часть — только для колонки.
    section?: string;
    /// Текущий тип реквизита/колонки; пусто — «Любое» либо не применимо (ТЧ).
    type: string;
    label: string;
    description: string;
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

    // Вид объекта — состав и доступные действия берём у сервера
    // (`typedbsl/metadata/kinds`): предлагать «добавить табличную часть»
    // перечислению или регистру сведений незачем — у них её не бывает.
    const kinds = await loadKinds(client);
    const kindDto = (kinds ?? []).find(
        (k) => k.kind.toLowerCase() === entity.kind.toLowerCase());

    const action = await pickAction(entity, kindDto);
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
            const section = await pickSection(entity);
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
        case 'set-type': {
            // У константы и параметра сеанса реквизитов нет — тип один, значение.
            if (kindDto?.editable.includes('value-type')) {
                const type = await askType(
                    `Тип значения ${entity.title}.${entity.name}`, entity.valueType ?? '');
                if (type === undefined) return;
                request.action = 'set-value-type';
                request.type = type;
                break;
            }
            const member = await pickMember(entity, 'Чей тип менять');
            if (!member) return;
            const type = await askType(`Тип ${member.label} у ${entity.name}`, member.type);
            if (type === undefined) return;
            request.action = member.kind === 'attribute' ? 'set-attribute-type' : 'set-ts-attribute-type';
            request.name = member.name;
            if (member.section) request.tabularSection = member.section;
            request.type = type;
            break;
        }
        case 'remove-member': {
            const member = await pickMember(entity, 'Что удалить');
            if (!member) return;
            const title = member.kind === 'tabular-section'
                ? `удалить табличную часть ${member.name} (со всеми реквизитами)`
                : `удалить реквизит ${member.label}`;
            const confirm = await vscode.window.showWarningMessage(
                `TypedBSL: ${title} у ${entity.title}.${entity.name}?`,
                {
                    modal: true,
                    detail: 'Правка точечная: остальной состав и рукописные свойства файла сохраняются.',
                },
                'Удалить');
            if (confirm !== 'Удалить') return;
            request.action = member.kind === 'attribute'
                ? 'remove-attribute'
                : member.kind === 'tabular-section' ? 'remove-tabular-section' : 'remove-ts-attribute';
            request.name = member.name;
            if (member.section) request.tabularSection = member.section;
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
    vscode.window.showInformationMessage(
        `TypedBSL: ${summaryOf(action, result, relative)}.`);

    // Дерево «Проект» перечитывает состав вклада: манифест при правке не
    // меняется, и watcher его не заметит.
    void vscode.commands.executeCommand('typedbsl.refreshProject');

    // Удалённый объект открывать нечем — файла больше нет.
    if (action !== 'remove') {
        await vscode.window.showTextDocument(vscode.Uri.file(result.fullPath), { preview: true });
    }
}

/// Итог правки одной строкой: что именно сделано (добавлено/удалено/сменён тип).
function summaryOf(action: string, result: MetadataEditResult, relativePath: string): string {
    const what = `${result.kind}.${result.object}`;
    if (action === 'remove') return `удалён ${what} → ${relativePath}`;
    if (action.startsWith('remove-')) return `удалено ${result.element} у ${what} → ${relativePath}`;
    if (action.startsWith('set-')) {
        return result.changed
            ? `тип изменён: ${result.element} у ${what} → ${relativePath}`
            : `тип уже такой: ${result.element} у ${what}; файл не изменён`;
    }
    return result.changed
        ? `добавлено ${result.element} у ${what} → ${relativePath}`
        : `${result.element} уже есть у ${what}; файл не изменён`;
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

/// Действие над объектом вклада. Список — из состава вида (`editable` от
/// сервера), а не из флагов «есть ТЧ / есть тип значения» в TypeScript: у
/// перечисления нет реквизитов, у константы один тип значения, у регистра
/// сведений табличных частей не бывает (зато есть измерения и ресурсы, которые
/// пока правятся в XML). Вид не пришёл (запрос kinds не удался, сообщение уже
/// показано) — не гадаем о составе, остаётся только удаление объекта.
async function pickAction(
    entity: ProjectMetadataDto,
    kind: MetadataKindDto | undefined,
): Promise<string | undefined> {
    const members = membersOf(entity);
    const can = (member: string) => kind?.editable.includes(member) ?? false;
    const withSections = can('tabular-section');
    const actions: Array<{ action: string; label: string; description?: string }> = [];

    if (can('value-type')) {
        actions.push({
            action: 'set-type',
            label: 'Изменить тип значения',
            description: entity.valueType ?? 'Любое',
        });
    } else {
        if (can('attribute')) actions.push({ action: 'add-attribute', label: 'Добавить реквизит' });
        if (withSections) {
            actions.push({ action: 'add-tabular-section', label: 'Добавить табличную часть' });
            if (entity.tabularSections.length > 0) {
                actions.push({ action: 'add-ts-attribute', label: 'Добавить реквизит табличной части' });
            }
        }
        if (members.length > 0) {
            actions.push({
                action: 'set-type',
                label: withSections
                    ? 'Изменить тип реквизита или реквизита ТЧ…'
                    : 'Изменить тип реквизита…',
            });
            actions.push({
                action: 'remove-member',
                label: withSections
                    ? '$(trash) Удалить реквизит или табличную часть…'
                    : '$(trash) Удалить реквизит…',
            });
        }
    }

    actions.push({ action: 'remove', label: '$(trash) Удалить объект из вклада' });

    const picked = await vscode.window.showQuickPick(actions, {
        placeHolder: `${entity.title}.${entity.name}: что сделать`,
    });
    return picked?.action;
}

/// Состав объекта списком: реквизиты, табличные части и их колонки.
function membersOf(entity: ProjectMetadataDto): Member[] {
    const members: Member[] = [];
    for (const raw of entity.attributes ?? []) {
        const { name, type } = splitAttribute(raw);
        members.push({
            kind: 'attribute', name, type, label: name,
            description: `реквизит · ${type || 'Любое'}`,
        });
    }
    for (const ts of entity.tabularSections ?? []) {
        members.push({
            kind: 'tabular-section', name: ts.name, type: '', label: ts.name,
            description: `табличная часть · колонок: ${ts.columns.length}`,
        });
        for (const raw of ts.columns) {
            const { name, type } = splitAttribute(raw);
            members.push({
                kind: 'ts-attribute', name, section: ts.name, type,
                label: `${ts.name}.${name}`,
                description: `реквизит ТЧ · ${type || 'Любое'}`,
            });
        }
    }
    return members;
}

/// «Имя: Тип» → имя и тип (пустой тип — «Любое»).
function splitAttribute(raw: string): { name: string; type: string } {
    const colon = raw.indexOf(':');
    if (colon < 0) return { name: raw.trim(), type: '' };
    return { name: raw.slice(0, colon).trim(), type: raw.slice(colon + 1).trim() };
}

/// Элемент состава для правки: реквизит, табличная часть или колонка ТЧ.
async function pickMember(
    entity: ProjectMetadataDto,
    placeHolder: string,
): Promise<Member | undefined> {
    const members = membersOf(entity);
    if (members.length === 0) {
        const registry = (entity.dimensions ?? []).length + (entity.resources ?? []).length > 0
            ? ' Измерения и ресурсы правятся в XML.'
            : '';
        vscode.window.showWarningMessage(
            `TypedBSL: у ${entity.title}.${entity.name} нет реквизитов — выбирать не из чего.${registry}`);
        return undefined;
    }
    const picked = await vscode.window.showQuickPick(
        members.map((m) => ({ label: m.label, description: m.description, m })),
        { placeHolder: `${entity.name}: ${placeHolder}` });
    return picked?.m;
}

/// Табличная часть объекта для нового реквизита ТЧ.
async function pickSection(entity: ProjectMetadataDto): Promise<string | undefined> {
    const sections = entity.tabularSections ?? [];
    if (sections.length === 0) {
        vscode.window.showWarningMessage(
            `TypedBSL: у ${entity.title}.${entity.name} нет табличных частей. Сначала «Добавить табличную часть».`);
        return undefined;
    }
    if (sections.length === 1) return sections[0].name;

    const picked = await vscode.window.showQuickPick(
        sections.map((ts) => ({
            label: ts.name,
            description: `колонок: ${ts.columns.length}`,
            name: ts.name,
        })),
        { placeHolder: `Табличная часть ${entity.name}` });
    return picked?.name;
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
/// `current` — то, что стоит в поле по умолчанию (при смене типа — текущий тип).
async function askType(title: string, current = 'Строка(200)'): Promise<string | undefined> {
    return vscode.window.showInputBox({
        title,
        prompt: 'Тип — как у реквизита: «Строка(200)», «Число(10,2)», «Булево», «СправочникСсылка.Товары». Пустое поле — «Любое».',
        placeHolder: 'Строка(200)',
        value: current,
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
