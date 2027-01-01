import * as fs from 'fs';
import * as path from 'path';
import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';
import { findProjectManifests } from './workspaceProjects';

// Команда «TypedBSL: добавить объект метаданных» (PKG-7h): тот же результат,
// что у `typedbsl metadata add <вид> <Имя> [--attr "Имя: Тип"]`, но мастером в
// редакторе — без терминала и без выгрузки из Конфигуратора.
//
// Расширение только спрашивает (проект → вид → имя → реквизиты/значения) и
// показывает итог; файл вклада, детерминированный uuid и правку typedbsl.json
// делает сервер (`typedbsl/metadata/add` → MetadataScaffolder). Список видов
// тоже у сервера (`typedbsl/metadata/kinds` → MetadataKind.All) — дублировать
// таблицу видов в TypeScript значило бы расхождение при добавлении нового вида.

/// Вид объекта метаданных (ответ `typedbsl/metadata/kinds`).
///
/// Состав вида приходит списками кодов, а не флагами: у регистра сведений
/// измерения и ресурсы, а табличных частей нет — расширение не должно помнить
/// это по видам. Коды — те же, что у подкоманд `metadata add|remove`:
/// `attribute`, `tabular-section`, `dimension`, `resource`, `enum-value`,
/// `value-type`, `url-template`.
export interface MetadataKindDto {
    /// XML-тег вида (`Catalog`) — его принимает `metadata add`.
    kind: string;
    /// Русское имя (`Справочник`) — то, что видно в списке мастера.
    title: string;
    /// Папка выгрузки Designer (`Catalogs`).
    folder: string;
    /// Что бывает у вида (состав по выгрузке Designer).
    members: string[];
    /// Что из состава умеют менять команды — только это и предлагаем.
    editable: string[];
}

/// Подписи членов состава для UI (коды — от сервера, здесь только слова).
const MEMBER_TITLES: Record<string, string> = {
    'attribute': 'реквизиты',
    'tabular-section': 'табличные части',
    'dimension': 'измерения',
    'resource': 'ресурсы',
    'enum-value': 'значения перечисления',
    'value-type': 'тип значения',
    'url-template': 'шаблоны URL',
};

interface MetadataKindsResult {
    kinds: MetadataKindDto[];
}

/// Ответ `typedbsl/metadata/add` (сервер, `MetadataAddHandler`).
export interface MetadataAddResult {
    ok: boolean;
    /// Причина отказа для человека (`ok = false`).
    error?: string | null;
    kind: string;
    name: string;
    uuid: string;
    /// Путь XML относительно каталога манифеста (`metadata/Catalogs/…`).
    file: string;
    /// Абсолютный путь XML — его открывает редактор.
    fullPath: string;
    /// `false` — объект уже был во вкладе, файл не изменён.
    created: boolean;
    /// Манифест изменён (`provides.metadata` и/или `version`).
    manifestChanged: boolean;
    contribution: string;
    attributes: string[];
    values: string[];
    /// Тип значения объекта-значения (константа, параметр сеанса).
    valueType?: string | null;
}

/// Реквизит в запросе `typedbsl/metadata/add`.
interface MetadataAttributeParams {
    name: string;
    type: string;
}

/// Регистрирует команду `typedbsl.addMetadata`.
export function registerMetadataAdd(
    context: vscode.ExtensionContext,
    getClient: () => LanguageClient | undefined,
): void {
    context.subscriptions.push(
        vscode.commands.registerCommand(
            'typedbsl.addMetadata',
            (arg?: unknown) => addMetadata(getClient, arg))
    );
}

async function addMetadata(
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

    const kind = await pickKind(client);
    if (!kind) return;

    const name = await vscode.window.showInputBox({
        title: `${kind.title}: имя объекта`,
        prompt: 'Имя объекта — идентификатор 1С (буква или «_», затем буквы, цифры, «_»).',
        placeHolder: kind.members.includes('enum-value') ? 'Зд_ВидыОбработки'
            : kind.editable.includes('value-type') ? 'ЗдАдресСервиса' : 'ЗдНастройки',
        validateInput: (value) => {
            const trimmed = value.trim();
            if (trimmed.length === 0) return undefined;
            return isIdentifier(trimmed)
                ? undefined
                : 'Имя должно начинаться с буквы или «_» и состоять из букв, цифр и «_».';
        },
    });
    if (!name) return;

    const attributes: MetadataAttributeParams[] = [];
    const values: string[] = [];
    let valueType = '';
    if (kind.editable.includes('value-type')) {
        // Константа и параметр сеанса: не реквизиты, а один тип значения —
        // без него платформа объект не загрузит, поэтому поле обязательное.
        const typeText = await vscode.window.showInputBox({
            title: `${kind.title}.${name.trim()}: тип значения`,
            prompt: 'Тип значения — как у реквизита: «Строка(200)», «Число(10,2)», «Булево», «СправочникСсылка.Товары».',
            placeHolder: 'Строка(200)',
            value: 'Строка(200)',
            validateInput: (value) => value.trim().length === 0
                ? 'Укажите тип значения — без него объект не загрузится платформой.'
                : undefined,
        });
        if (typeText === undefined) return;
        valueType = typeText.trim();
    } else if (kind.members.includes('enum-value')) {
        if (!await collectValues(kind, name.trim(), values)) return;
    } else {
        if (!await collectAttributes(kind, name.trim(), attributes)) return;
    }

    let result: MetadataAddResult;
    try {
        result = await client.sendRequest<MetadataAddResult>('typedbsl/metadata/add', {
            manifest,
            kind: kind.kind,
            name: name.trim(),
            attributes,
            values,
            type: valueType,
        });
    } catch (error) {
        vscode.window.showErrorMessage(
            `TypedBSL: не удалось добавить объект метаданных: ${error instanceof Error ? error.message : String(error)}`);
        return;
    }

    if (!result.ok) {
        vscode.window.showErrorMessage(`TypedBSL: ${result.error ?? 'объект не добавлен'}`);
        return;
    }

    const relative = vscode.workspace.asRelativePath(result.fullPath);
    const typeNote = result.valueType ? `, тип значения ${result.valueType}` : '';
    const summary = result.created
        ? `создан ${result.kind}.${result.name} → ${relative} (uuid ${result.uuid}${typeNote})`
        : `${result.kind}.${result.name} уже есть → ${relative}; файл не изменён`;
    const manifestNote = result.manifestChanged
        ? ` · typedbsl.json: provides.metadata = "${result.contribution}"`
        : '';
    vscode.window.showInformationMessage(`TypedBSL: ${summary}${manifestNote}.`);

    // Дерево «Проект» перечитывает состав вклада: при добавлении второго
    // объекта манифест не меняется, и watcher его не заметит.
    void vscode.commands.executeCommand('typedbsl.refreshProject');

    // XML объекта открываем — видно, что получилось и что дописать руками.
    await vscode.window.showTextDocument(vscode.Uri.file(result.fullPath), { preview: true });
}

/// Манифест проекта, куда пишем вклад: аргумент команды (папка/файл из
/// Explorer или узел панели «Проект») → поиск по папкам окна → выбор списком.
export async function pickManifest(arg?: unknown): Promise<string | undefined> {
    const fromArg = manifestFromArg(arg);
    if (fromArg) return fromArg;

    const manifests = findProjectManifests(
        (vscode.workspace.workspaceFolders ?? []).map((f) => f.uri.fsPath));

    if (manifests.length === 0) {
        vscode.window.showWarningMessage(
            'TypedBSL: в окне нет проектов (`typedbsl.json`). Сначала «TypedBSL: инициализировать проект».');
        return undefined;
    }
    if (manifests.length === 1) return manifests[0];

    const picked = await vscode.window.showQuickPick(
        manifests.map((manifest) => ({
            label: path.basename(path.dirname(manifest)) || manifest,
            description: vscode.workspace.asRelativePath(path.dirname(manifest)),
            manifest,
        })),
        { placeHolder: 'Проект, во вклад метаданных которого добавить объект' });
    return picked?.manifest;
}

/// Манифест по аргументу команды: папка (в ней `typedbsl.json`), сам
/// `typedbsl.json` или узел дерева с `resourceUri`. Аргумента нет — `undefined`.
function manifestFromArg(arg?: unknown): string | undefined {
    let uri: vscode.Uri | undefined;
    if (arg instanceof vscode.Uri) {
        uri = arg;
    } else if (arg && typeof arg === 'object' && 'resourceUri' in arg) {
        const candidate = (arg as { resourceUri?: unknown }).resourceUri;
        if (candidate instanceof vscode.Uri) uri = candidate;
    }
    if (!uri || uri.scheme !== 'file') return undefined;

    const fsPath = uri.fsPath;
    if (path.basename(fsPath) === 'typedbsl.json') return fsPath;
    // Папка (или файл в ней): манифест ищем в каталоге, а не выше — команда
    // вызвана для конкретного проекта. Не нашли в самом каталоге — поднимаемся
    // к родителям: узел «Метаданные вклада» это XML в `metadata/Catalogs/…`, а
    // `typedbsl.json` лежит на два уровня выше.
    let directory = path.extname(fsPath) === '' ? fsPath : path.dirname(fsPath);
    for (let depth = 0; depth < 6; depth++) {
        const manifest = path.join(directory, 'typedbsl.json');
        if (fs.existsSync(manifest)) return manifest;
        const parent = path.dirname(directory);
        if (parent === directory) break;
        directory = parent;
    }
    return undefined;
}

/// Виды объектов метаданных (`typedbsl/metadata/kinds`). `undefined` — запрос не
/// удался (сообщение уже показано). Экспорт нужен мастеру правки
/// (`metadataEdit.ts`): по виду объекта он решает, какие действия предлагать.
export async function loadKinds(client: LanguageClient): Promise<MetadataKindDto[] | undefined> {
    try {
        const result = await client.sendRequest<MetadataKindsResult>('typedbsl/metadata/kinds', {});
        return result.kinds ?? [];
    } catch (error) {
        vscode.window.showErrorMessage(
            `TypedBSL: не удалось получить виды метаданных: ${error instanceof Error ? error.message : String(error)}`);
        return undefined;
    }
}

/// Вид объекта: список — у сервера (`typedbsl/metadata/kinds`), чтобы таблица
/// видов не дублировалась в TypeScript.
async function pickKind(client: LanguageClient): Promise<MetadataKindDto | undefined> {
    const kinds = await loadKinds(client);
    if (!kinds) return undefined;
    if (kinds.length === 0) {
        vscode.window.showWarningMessage('TypedBSL: сервер не вернул ни одного вида метаданных.');
        return undefined;
    }

    const picked = await vscode.window.showQuickPick(
        kinds.map((dto) => ({
            label: dto.title,
            description: `${dto.kind} · ${dto.folder}/`,
            detail: describeKind(dto),
            dto,
        })),
        { placeHolder: 'Вид объекта метаданных' });
    return picked?.dto;
}

/// Подсказка вида: что у него в составе (данные сервера) и что мастер спросит
/// сам. У регистра сведений так видно, что он состоит из измерений, ресурсов и
/// реквизитов, а табличных частей у него не бывает.
function describeKind(dto: MetadataKindDto): string {
    const members = dto.members.map((m) => MEMBER_TITLES[m] ?? m).join(', ');
    if (dto.editable.includes('value-type')) return `тип значения задаётся в мастере · состав: ${members}`;
    if (dto.members.includes('enum-value')) return `значения перечисления задаются в мастере · состав: ${members}`;
    return dto.editable.includes('attribute')
        ? `реквизиты задаются в мастере · состав: ${members}`
        : `состав: ${members}`;
}

/// Реквизиты объекта: `Имя` или `Имя: Тип` в цикле, пустая строка — готово.
/// `false` — пользователь отменил мастер (Esc) — объект не создаём.
async function collectAttributes(
    kind: MetadataKindDto,
    entityName: string,
    attributes: MetadataAttributeParams[],
): Promise<boolean> {
    const seen = new Set<string>();
    while (true) {
        const raw = await vscode.window.showInputBox({
            title: `Реквизиты ${kind.title}.${entityName}`,
            prompt: attributes.length === 0
                ? 'Реквизит: «Имя» или «Имя: Тип». Enter на пустом поле — объект без реквизитов.'
                : 'Ещё реквизит: «Имя: Тип». Enter на пустом поле — готово.',
            placeHolder: 'АдресСервиса: Строка(200)',
            validateInput: (value) => {
                const text = value.trim();
                if (text.length === 0) return undefined;
                const colon = text.indexOf(':');
                const attrName = (colon < 0 ? text : text.slice(0, colon)).trim();
                if (!isIdentifier(attrName)) {
                    return 'Имя реквизита — идентификатор 1С: буква или «_», затем буквы, цифры, «_».';
                }
                if (seen.has(attrName.toLowerCase())) {
                    return `Реквизит «${attrName}» уже объявлен.`;
                }
                return undefined;
            },
        });
        if (raw === undefined) return false;
        const text = raw.trim();
        if (text.length === 0) return true;

        const colon = text.indexOf(':');
        const attrName = (colon < 0 ? text : text.slice(0, colon)).trim();
        const type = colon < 0 ? '' : text.slice(colon + 1).trim();
        seen.add(attrName.toLowerCase());
        attributes.push({ name: attrName, type });
    }
}

/// Значения перечисления: имя в цикле, пустая строка — готово.
async function collectValues(
    kind: MetadataKindDto,
    entityName: string,
    values: string[],
): Promise<boolean> {
    const seen = new Set<string>();
    while (true) {
        const raw = await vscode.window.showInputBox({
            title: `Значения ${kind.title}.${entityName}`,
            prompt: values.length === 0
                ? 'Значение перечисления. Enter на пустом поле — перечисление без значений.'
                : 'Ещё значение. Enter на пустом поле — готово.',
            placeHolder: 'Чтение',
            validateInput: (value) => {
                const text = value.trim();
                if (text.length === 0) return undefined;
                if (!isIdentifier(text)) {
                    return 'Значение — идентификатор 1С: буква или «_», затем буквы, цифры, «_».';
                }
                if (seen.has(text.toLowerCase())) return `Значение «${text}» уже объявлено.`;
                return undefined;
            },
        });
        if (raw === undefined) return false;
        const text = raw.trim();
        if (text.length === 0) return true;
        seen.add(text.toLowerCase());
        values.push(text);
    }
}

/// Идентификатор 1С: буква (кириллица или латиница) либо «_», затем буквы,
/// цифры и «_» — та же проверка, что у MetadataScaffolder.ValidateName.
export function isIdentifier(name: string): boolean {
    return /^[\p{L}_][\p{L}\p{Nd}_]*$/u.test(name);
}
