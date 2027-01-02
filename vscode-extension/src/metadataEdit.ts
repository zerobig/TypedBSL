import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';
import { isIdentifier, loadKinds, MetadataKindDto, pickManifest } from './metadataAdd';
import { ProjectMetadataDto, splitAttribute } from './metadataModel';
import { pickType } from './metadataType';
import { samePath } from './workspaceProjects';

// Команда «TypedBSL: изменить объект метаданных (вклад)» (PKG-7h): дописать
// измерение, ресурс, реквизит, табличную часть, реквизит ТЧ, сменить тип
// измерения/ресурса/реквизита или типа значения, удалить элемент состава или
// объект целиком — то же, что `typedbsl metadata add|set-type|remove …`, но
// мастером в редакторе.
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
    /// Что изменено: `Dimension.X`, `Resource.X`, `Attribute.X`,
    /// `TabularSection.X`, `ValueType`, `Object` (удаление).
    element: string;
    /// Путь XML относительно каталога манифеста (`metadata/…`).
    file: string;
    /// Абсолютный путь XML.
    fullPath: string;
    /// `false` — файл не изменён: элемент уже был либо тип уже такой.
    changed: boolean;
}

/// Объект вклада в ответе `typedbsl/projects/list` (состав нужен мастеру:
/// выбрать реквизит или ТЧ для правки можно только из готового списка) —
/// DTO и разбор состава общие с панелью «Проект» (`metadataModel.ts`).

interface ProjectsListResult {
    projects: Array<{ manifest: string; metadata: ProjectMetadataDto[] }>;
    errors: string[];
}

interface AttributeParams {
    name: string;
    type: string;
}

/// Член состава в мастере правки: как он называется по-русски и какими
/// действиями сервера он правится. Таблица одна на весь мастер: что у вида
/// бывает — знает сервер (`editable` в `typedbsl/metadata/kinds`), а слова и
/// ввод — здесь. Новый член состава у сервера (`enum-value`, `ts-attribute`)
/// требует одной строки таблицы, а не новой ветки switch.
interface MemberUi {
    /// Код члена состава — тот же, что в `editable` вида.
    code: string;
    /// Именительный падеж: «Измерение» — заголовок окна ввода.
    noun: string;
    /// Винительный падеж: «измерение» — «Добавить измерение», «удалить измерение».
    accusative: string;
    /// Родительный падеж: «измерения» — «Имя измерения».
    genitive: string;
    /// Действие сервера «добавить»; нет — команда не умеет.
    add?: string;
    /// Действие сервера «удалить».
    remove?: string;
    /// Действие сервера «сменить тип»; нет — типа у элемента не бывает.
    setType?: string;
    /// Заголовок действия «сменить тип», если он не общий.
    setTypeLabel?: string;
    /// Спрашивать тип при добавлении и смене (у значения перечисления его нет).
    hasType: boolean;
    /// Пример имени для поля ввода.
    placeholder: string;
}

/// Члены состава в порядке дерева Конфигуратора: измерения, ресурсы, реквизиты,
/// табличные части и их реквизиты, значения перечисления, тип значения.
const MEMBER_UI: MemberUi[] = [
    {
        code: 'dimension', noun: 'Измерение', accusative: 'измерение', genitive: 'измерения',
        add: 'add-dimension', remove: 'remove-dimension', setType: 'set-dimension-type',
        hasType: true, placeholder: 'Валюта',
    },
    {
        code: 'resource', noun: 'Ресурс', accusative: 'ресурс', genitive: 'ресурса',
        add: 'add-resource', remove: 'remove-resource', setType: 'set-resource-type',
        hasType: true, placeholder: 'Курс',
    },
    {
        code: 'attribute', noun: 'Реквизит', accusative: 'реквизит', genitive: 'реквизита',
        add: 'add-attribute', remove: 'remove-attribute', setType: 'set-attribute-type',
        hasType: true, placeholder: 'Повторов',
    },
    {
        code: 'tabular-section', noun: 'Табличная часть', accusative: 'табличную часть',
        genitive: 'табличной части',
        add: 'add-tabular-section', remove: 'remove-tabular-section',
        hasType: false, placeholder: 'Товары',
    },
    {
        code: 'ts-attribute', noun: 'Реквизит табличной части',
        accusative: 'реквизит табличной части', genitive: 'реквизита табличной части',
        add: 'add-ts-attribute', remove: 'remove-ts-attribute', setType: 'set-ts-attribute-type',
        hasType: true, placeholder: 'Количество',
    },
    {
        code: 'enum-value', noun: 'Значение перечисления', accusative: 'значение перечисления',
        genitive: 'значения перечисления',
        add: 'add-enum-value', remove: 'remove-enum-value',
        hasType: false, placeholder: 'Чтение',
    },
    {
        code: 'value-type', noun: 'Тип значения', accusative: 'тип значения',
        genitive: 'типа значения', setType: 'set-value-type',
        setTypeLabel: 'Изменить тип значения',
        hasType: true, placeholder: 'Строка(200)',
    },
    // HTTP-сервис: шаблон URL (адрес) и метод шаблона (HTTP-метод + обработчик).
    // Типа у них нет — потому hasType: false, а `--template` / `--http-method` /
    // `--handler` спрашиваются отдельными вопросами мастера.
    {
        code: 'url-template', noun: 'Шаблон URL', accusative: 'шаблон URL',
        genitive: 'шаблона URL',
        add: 'add-url-template', remove: 'remove-url-template',
        hasType: false, placeholder: 'Пакет',
    },
    {
        code: 'url-method', noun: 'Метод шаблона URL', accusative: 'метод шаблона URL',
        genitive: 'метода шаблона URL',
        add: 'add-url-method', remove: 'remove-url-method',
        hasType: false, placeholder: 'Получить',
    },
];

/// Строка таблицы по коду члена состава.
function memberUi(code: string): MemberUi {
    const ui = MEMBER_UI.find((m) => m.code === code);
    if (!ui) throw new Error(`TypedBSL: член состава '${code}' не описан в мастере правки.`);
    return ui;
}

/// Элемент состава объекта: измерение, ресурс, реквизит, табличная часть,
/// реквизит ТЧ или значение перечисления.
interface Member {
    /// Член состава (код) и его описание из таблицы мастера.
    code: string;
    ui: MemberUi;
    /// Имя измерения, ресурса, реквизита, табличной части, колонки или значения.
    name: string;
    /// Табличная часть — для колонки, шаблон URL — для метода шаблона.
    section?: string;
    /// Текущий тип реквизита/колонки; пусто — «Любое» либо не применимо (ТЧ, значение).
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
        case 'add-tabular-section': {
            const name = await askIdentifier(
                `Табличная часть ${entity.title}.${entity.name}`, 'Товары');
            if (!name) return;
            const columns = await askAttributes(
                client, manifest, `Колонки ${entity.title}.${entity.name}.${name}`);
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
            const type = await pickType(client, manifest, `Тип реквизита ${name}`);
            if (type === undefined) return;
            request.tabularSection = section;
            request.name = name;
            request.type = type;
            break;
        }
        case 'set-type': {
            // У константы и параметра сеанса реквизитов нет — тип один, значение.
            if (kindDto?.editable.includes('value-type')) {
                const type = await pickType(
                    client, manifest,
                    `Тип значения ${entity.title}.${entity.name}`,
                    { current: entity.valueType ?? '' });
                if (type === undefined) return;
                request.action = 'set-value-type';
                request.type = type;
                break;
            }
            const member = await pickMember(entity, 'Чей тип менять', (m) => m.ui.setType !== undefined);
            if (!member) return;
            const type = await pickType(
                client, manifest,
                `Тип ${member.label} у ${entity.name}`,
                { current: member.type });
            if (type === undefined) return;
            request.action = member.ui.setType!;
            request.name = member.name;
            if (member.section) request.tabularSection = member.section;
            request.type = type;
            break;
        }
        case 'remove-member': {
            const member = await pickMember(entity, 'Что удалить', (m) => m.ui.remove !== undefined);
            if (!member) return;
            const title = member.code === 'tabular-section'
                ? `удалить табличную часть ${member.name} (со всеми реквизитами)`
                : member.code === 'url-template'
                    ? `удалить шаблон URL ${member.name} (со всеми методами)`
                    : `удалить ${member.ui.accusative} ${member.label}`;
            const confirm = await vscode.window.showWarningMessage(
                `TypedBSL: ${title} у ${entity.title}.${entity.name}?`,
                {
                    modal: true,
                    detail: 'Правка точечная: остальной состав и рукописные свойства файла сохраняются.',
                },
                'Удалить');
            if (confirm !== 'Удалить') return;
            request.action = member.ui.remove!;
            request.name = member.name;
            if (member.code === 'url-method') request.urlTemplate = member.section;
            else if (member.section) request.tabularSection = member.section;
            break;
        }
        case 'add-url-template': {
            const name = await askIdentifier(
                `Шаблон URL ${entity.title}.${entity.name}`, 'Пакет');
            if (!name) return;
            const template = await askUrlTemplate(name);
            if (!template) return;
            request.name = name;
            request.template = template;
            break;
        }
        case 'add-url-method': {
            const urlTemplate = await pickUrlTemplate(entity);
            if (!urlTemplate) return;
            const name = await askIdentifier(
                `Метод шаблона URL ${entity.name}.${urlTemplate}`, 'Получить');
            if (!name) return;
            const httpMethod = await pickHttpMethod();
            if (!httpMethod) return;
            const handler = await askIdentifier(
                `Обработчик метода ${name}`, 'получитьПакет');
            if (!handler) return;
            request.urlTemplate = urlTemplate;
            request.name = name;
            request.httpMethod = httpMethod;
            request.handler = handler;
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
        default: {
            // add-<член состава> из таблицы мастера: имя и (у кого есть) тип.
            // Свои вопросы — только у табличной части (колонки) и её реквизита
            // (какая ТЧ) — они выше.
            const ui = MEMBER_UI.find((m) => m.add === action);
            if (!ui) {
                vscode.window.showWarningMessage(`TypedBSL: неизвестное действие «${action}».`);
                return;
            }
            const name = await askIdentifier(`${ui.noun} ${entity.title}.${entity.name}`, ui.placeholder);
            if (!name) return;
            request.name = name;
            if (ui.hasType) {
                const type = await pickType(client, manifest, `Тип ${ui.genitive} ${name}`);
                if (type === undefined) return;
                request.type = type;
            }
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

/// Действие над объектом вклада. Состав вида — `editable` от сервера (у
/// перечисления нет реквизитов, у константы один тип значения, у регистра
/// сведений табличных частей не бывает, зато есть измерения и ресурсы), а
/// подписи и действия — из таблицы `MEMBER_UI`: новое действие у сервера
/// (`add-enum-value`) появляется в мастере без новой ветки. Вид не пришёл
/// (запрос kinds не удался, сообщение уже показано) — не гадаем о составе,
/// остаётся только удаление объекта.
async function pickAction(
    entity: ProjectMetadataDto,
    kind: MetadataKindDto | undefined,
): Promise<string | undefined> {
    const members = membersOf(entity);
    const can = (member: string) => kind?.editable.includes(member) ?? false;
    const hasSections = (entity.tabularSections ?? []).length > 0;
    const hasUrlTemplates = (entity.urlTemplates ?? []).length > 0;
    const actions: Array<{ action: string; label: string; description?: string }> = [];

    // «Добавить <член состава>» — по таблице мастера: что вид умеет, сказал
    // сервер (`editable`), а подпись и действие — из строки таблицы.
    for (const ui of MEMBER_UI) {
        if (!ui.add) continue;
        // Реквизит табличной части бывает только у существующей ТЧ, метод — у
        // существующего шаблона URL.
        const available = ui.code === 'ts-attribute'
            ? can('tabular-section') && hasSections
            : ui.code === 'url-method'
                ? can('url-template') && hasUrlTemplates
                : can(ui.code);
        if (available) actions.push({ action: ui.add, label: `Добавить ${ui.accusative}` });
    }

    // У константы и параметра сеанса реквизитов нет — тип один, значение.
    if (can('value-type')) {
        const ui = memberUi('value-type');
        actions.push({
            action: 'set-type',
            label: ui.setTypeLabel ?? 'Изменить тип значения',
            description: entity.valueType ?? 'Любое',
        });
    }

    // Тип меняется не у всех (у значения перечисления его нет), удаляется не
    // всё (тип значения — не элемент ChildObjects).
    if (members.some((m) => m.ui.setType !== undefined))
        actions.push({ action: 'set-type', label: 'Изменить тип элемента состава…' });
    if (members.some((m) => m.ui.remove !== undefined))
        actions.push({ action: 'remove-member', label: '$(trash) Удалить элемент состава…' });

    actions.push({ action: 'remove', label: '$(trash) Удалить объект из вклада' });

    const picked = await vscode.window.showQuickPick(actions, {
        placeHolder: `${entity.title}.${entity.name}: что сделать`,
    });
    return picked?.action;
}

/// Состав объекта списком: измерения, ресурсы, реквизиты, табличные части и их
/// колонки, значения перечисления — в порядке дерева Конфигуратора
/// (`metadataModel.metadataGroups`). Что за элемент, как он называется и какие
/// действия у него есть — из таблицы `MEMBER_UI`.
function membersOf(entity: ProjectMetadataDto): Member[] {
    const members: Member[] = [];
    const push = (code: string, rows: string[] | undefined, section?: string): void => {
        const ui = memberUi(code);
        for (const raw of rows ?? []) {
            const { name, type } = splitAttribute(raw);
            members.push({
                code, ui, name, section, type,
                label: section ? `${section}.${name}` : name,
                description: ui.hasType
                    ? `${ui.noun.toLowerCase()} · ${type || 'Любое'}`
                    : ui.noun.toLowerCase(),
            });
        }
    };

    push('dimension', entity.dimensions);
    push('resource', entity.resources);
    push('attribute', entity.attributes);

    for (const ts of entity.tabularSections ?? []) {
        const ui = memberUi('tabular-section');
        members.push({
            code: 'tabular-section', ui, name: ts.name, type: '', label: ts.name,
            description: `${ui.noun.toLowerCase()} · колонок: ${ts.columns.length}`,
        });
        push('ts-attribute', ts.columns, ts.name);
    }

    push('enum-value', entity.values);

    // HTTP-сервис: шаблоны URL и их методы — как табличные части с колонками:
    // у шаблона своя строка (адрес в описании), у метода — HTTP-метод и обработчик.
    const templateUi = memberUi('url-template');
    const methodUi = memberUi('url-method');
    for (const ut of entity.urlTemplates ?? []) {
        members.push({
            code: 'url-template', ui: templateUi, name: ut.name, type: '', label: ut.name,
            description: ut.template
                ? `${templateUi.noun.toLowerCase()} · ${ut.template}`
                : templateUi.noun.toLowerCase(),
        });
        for (const method of ut.methods) {
            members.push({
                code: 'url-method', ui: methodUi, name: method.name, section: ut.name, type: '',
                label: `${ut.name}.${method.name}`,
                description: `${methodUi.noun.toLowerCase()} · ` +
                    `${method.httpMethod || '—'} → ${method.handler || '—'}`,
            });
        }
    }

    return members;
}

/// Элемент состава для правки: измерение, ресурс, реквизит, табличная часть,
/// колонка ТЧ или значение перечисления. `filter` — какие роды годятся для
/// действия: у значения перечисления нет типа, у типа значения нет удаления.
async function pickMember(
    entity: ProjectMetadataDto,
    placeHolder: string,
    filter?: (member: Member) => boolean,
): Promise<Member | undefined> {
    const members = membersOf(entity).filter((m) => filter ? filter(m) : true);
    if (members.length === 0) {
        vscode.window.showWarningMessage(
            `TypedBSL: у ${entity.title}.${entity.name} нет подходящих элементов состава — выбирать не из чего.`);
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

/// Шаблон URL HTTP-сервиса для нового метода: из уже объявленных (`urlTemplates`
/// объекта). Их нет — подсказка, что сначала нужен шаблон.
async function pickUrlTemplate(entity: ProjectMetadataDto): Promise<string | undefined> {
    const templates = entity.urlTemplates ?? [];
    if (templates.length === 0) {
        vscode.window.showWarningMessage(
            `TypedBSL: у ${entity.title}.${entity.name} нет шаблонов URL. Сначала «Добавить шаблон URL».`);
        return undefined;
    }
    if (templates.length === 1) return templates[0].name;

    const picked = await vscode.window.showQuickPick(
        templates.map((ut) => ({
            label: ut.name,
            description: ut.template,
            name: ut.name,
        })),
        { placeHolder: `Шаблон URL ${entity.name}` });
    return picked?.name;
}

/// Шаблон адреса для нового шаблона URL: `/package/{name}`. Ведущий «/» —
/// как в Конфигураторе; сервер допишет его, если забыли.
async function askUrlTemplate(name: string): Promise<string | undefined> {
    const value = await vscode.window.showInputBox({
        title: `Шаблон URL ${name}`,
        prompt: 'Шаблон адреса: «/package/{name}». Параметры в фигурных скобках — как в Конфигураторе.',
        placeHolder: '/package/{name}',
        validateInput: (text) => {
            const trimmed = text.trim();
            if (trimmed.length === 0) return undefined;
            return /\s/.test(trimmed) ? 'В шаблоне URL не бывает пробелов.' : undefined;
        },
    });
    const trimmed = value?.trim();
    return trimmed ? trimmed : undefined;
}

/// HTTP-метод шаблона URL — списком, как в Конфигураторе: опечатка в «GTE»
/// платформой не принимается, а видно это только при загрузке конфигурации.
async function pickHttpMethod(): Promise<string | undefined> {
    const methods = ['GET', 'POST', 'PUT', 'DELETE', 'PATCH', 'MERGE', 'HEAD', 'OPTIONS', 'ANY'];
    const picked = await vscode.window.showQuickPick(
        methods.map((m) => ({
            label: m,
            description: m === 'ANY' ? 'любой метод' : undefined,
            m,
        })),
        { placeHolder: 'HTTP-метод шаблона URL' });
    return picked?.m;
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

/// Колонки новой табличной части: имя (идентификатор 1С), затем тип —
/// диалогом (`pickType`): список типов вместо строки, где опечатка не видна.
/// Пустое имя — готово; Esc — отмена мастера.
/// `undefined` — пользователь отменил мастер (Esc) — ТЧ не создаём.
async function askAttributes(
    client: LanguageClient,
    manifest: string,
    title: string,
): Promise<AttributeParams[] | undefined> {
    const attributes: AttributeParams[] = [];
    const seen = new Set<string>();
    while (true) {
        const raw = await vscode.window.showInputBox({
            title,
            prompt: attributes.length === 0
                ? 'Колонка: имя — идентификатор 1С. Enter на пустом поле — табличная часть без колонок.'
                : 'Ещё колонка: имя. Enter на пустом поле — готово.',
            placeHolder: 'Номенклатура',
            validateInput: (value) => {
                const name = value.trim();
                if (name.length === 0) return undefined;
                if (!isIdentifier(name)) {
                    return 'Имя колонки — идентификатор 1С: буква или «_», затем буквы, цифры, «_».';
                }
                if (seen.has(name.toLowerCase())) return `Колонка «${name}» уже объявлена.`;
                return undefined;
            },
        });
        if (raw === undefined) return undefined;
        const name = raw.trim();
        if (name.length === 0) return attributes;

        const type = await pickType(client, manifest, `Тип колонки ${name}`);
        if (type === undefined) return undefined;
        seen.add(name.toLowerCase());
        attributes.push({ name, type });
    }
}
