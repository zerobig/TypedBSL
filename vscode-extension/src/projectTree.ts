import * as path from 'path';
import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';
import {
    MetadataGroup, MetadataMember, metadataGroups, ProjectMetadataDto,
    ProjectTabularSectionDto, ProjectUrlTemplateDto, splitAttribute,
} from './metadataModel';
import { LspRange, TestCaseDto, TestSuiteDto, TestsListResult } from './testExplorer';
import { isInsideFolder, samePath } from './workspaceProjects';

// Панель «TypedBSL: Проект» в боковой панели: проекты окна → модули, метаданные
// вклада и наборы тестов. Данные — у сервера: `typedbsl/projects/list` (проекты,
// модули, Records по уже загруженному ProjectContext, объекты вклада метаданных)
// и `typedbsl/tests/list` (наборы и кейсы — тот же запрос, что у Test Explorer).
// Расширение дерево только показывает: клик открывает файл (у Record'а и кейса —
// на его строке), контекстное меню запускает тесты и показывает сгенерированный
// BSL (P5-52).
//
// Метаданные вклада — деревом, как в Конфигураторе 1С: вид (`Справочники`,
// `Регистры сведений`, …) → объект → состав (`Измерения`, `Ресурсы`,
// `Реквизиты`, `Табличные части` → их реквизиты, `Значения`) →
// элементы с типом. Состав приходит готовым (`metadataModel.ts`), здесь только
// его показ: что у вида бывает — знает сервер (`MetadataKind.Members`).
// Тип значения константы и параметра сеанса — в строке объекта, рядом с именем:
// так же, как тип реквизита, а не отдельной веткой дерева.

/// Record модуля: имя и позиция объявления.
interface ProjectRecordDto {
    name: string;
    range: LspRange;
}

/// Модуль проекта: имя в 1С, файл, вид, внешняя декларация, пакет-источник.
interface ProjectModuleDto {
    name: string;
    file: string;
    kind: string;
    external: boolean;
    /// Пакет-зависимость (`zod-1c`); null/undefined — модуль самого проекта.
    package?: string | null;
    /// Версия пакета (`0.5.0`); у `path`-зависимости её нет.
    packageVersion?: string | null;
    records: ProjectRecordDto[];
}

/// Проект окна (`typedbsl.json`).
interface ProjectDto {
    name: string;
    manifest: string;
    directory: string;
    modules: ProjectModuleDto[];
    /// Путь вклада из `provides.metadata`; null — вклад не объявлен.
    metadataContribution?: string | null;
    metadata: ProjectMetadataDto[];
    errors: string[];
}

/// Ответ `typedbsl/projects/list` (сервер, `ProjectsListHandler`).
interface ProjectsListResult {
    projects: ProjectDto[];
    errors: string[];
}

/// Узел дерева. `resourceUri` — файл узла: по нему работают «показать
/// сгенерированный BSL», правка состава метаданных и открытие файла из
/// контекстного меню. У ветвей и элементов состава метаданных это файл
/// объекта вклада: правка состава вызывается с любого уровня дерева.
///
/// Метаданные вклада — иерархией, как в Конфигураторе 1С:
/// `metadata` (вклад) → `metadataKind` (вид: «Справочники», «Регистры сведений»)
/// → `metadataObject` (объект; у константы и параметра сеанса в описании — тип
/// значения) → `metadataGroup` (состав: «Измерения»,
/// «Ресурсы», «Реквизиты», «Табличные части», «Значения») →
/// `metadataSection` (табличная часть) → `metadataMember` (реквизит, измерение,
/// ресурс, значение — имя и тип).
type ProjectNode =
    | { kind: 'project'; project: ProjectDto; resourceUri: vscode.Uri }
    | { kind: 'modules'; project: ProjectDto }
    | { kind: 'module'; project: ProjectDto; module: ProjectModuleDto; resourceUri: vscode.Uri }
    | { kind: 'record'; project: ProjectDto; module: ProjectModuleDto; record: ProjectRecordDto; resourceUri: vscode.Uri }
    | { kind: 'metadata'; project: ProjectDto }
    | { kind: 'metadataKind'; project: ProjectDto; groupTitle: string; entities: ProjectMetadataDto[] }
    | { kind: 'metadataObject'; project: ProjectDto; entity: ProjectMetadataDto; resourceUri: vscode.Uri }
    | { kind: 'metadataGroup'; project: ProjectDto; entity: ProjectMetadataDto; group: MetadataGroup; resourceUri: vscode.Uri }
    | { kind: 'metadataSection'; project: ProjectDto; entity: ProjectMetadataDto; group: MetadataGroup; section: ProjectTabularSectionDto; resourceUri: vscode.Uri }
    | { kind: 'metadataUrlTemplate'; project: ProjectDto; entity: ProjectMetadataDto; group: MetadataGroup; urlTemplate: ProjectUrlTemplateDto; resourceUri: vscode.Uri }
    | { kind: 'metadataMember'; project: ProjectDto; entity: ProjectMetadataDto; code: string; section?: string; member: MetadataMember; detail: string; resourceUri: vscode.Uri }
    | { kind: 'tests'; project: ProjectDto }
    | { kind: 'suite'; project: ProjectDto; suite: TestSuiteDto; resourceUri: vscode.Uri }
    | { kind: 'case'; project: ProjectDto; suite: TestSuiteDto; testCase: TestCaseDto; resourceUri: vscode.Uri }
    | { kind: 'error'; message: string };

/// Прогон тестов из панели — тот же путь, что у Test Explorer и CodeLens.
export interface TestRunner {
    runTests(params: { manifest: string; suite?: string; case?: string }): Promise<void>;
}

/// Регистрирует дерево `typedbsl.project`. `manifestWatcher` — общий watcher
/// `**/typedbsl.json` из `activate`: проект появился/исчез/изменился — дерево
/// перестраивается. `metadataWatcher` — watcher файлов метаданных
/// (`**/*.{xml,mdo}`): правка объекта в XML меняет то, что показывает дерево.
export function registerProjectTree(
    context: vscode.ExtensionContext,
    getClient: () => LanguageClient | undefined,
    runner: TestRunner,
    manifestWatcher: vscode.FileSystemWatcher,
    metadataWatcher: vscode.FileSystemWatcher,
): { refresh(): Promise<void> } {
    const provider = new ProjectTreeProvider(getClient);
    const view = vscode.window.createTreeView('typedbsl.project', {
        treeDataProvider: provider,
        showCollapseAll: true,
    });
    context.subscriptions.push(view, provider);

    context.subscriptions.push(
        vscode.commands.registerCommand('typedbsl.refreshProject', () => provider.refresh()),
        vscode.commands.registerCommand('typedbsl.openProjectNode',
            (arg?: unknown) => openNode(provider.resolve(arg))),
        vscode.commands.registerCommand('typedbsl.runNodeTests',
            (arg?: unknown) => runNodeTests(provider.resolve(arg), runner)),
    );

    // Дерево меняется вместе с исходниками и манифестами: то же, что у
    // Test Explorer, — сохранение модуля, событие watcher'а, смена папок окна.
    context.subscriptions.push(
        vscode.workspace.onDidSaveTextDocument((document) => {
            if (document.languageId === 'typedbsl'
                || path.basename(document.fileName) === 'typedbsl.json') {
                void provider.refresh();
            }
        }),
        manifestWatcher.onDidCreate(() => void provider.refresh()),
        manifestWatcher.onDidChange(() => void provider.refresh()),
        manifestWatcher.onDidDelete(() => void provider.refresh()),
        vscode.workspace.onDidChangeWorkspaceFolders(() => void provider.refresh()),
    );

    // Метаданные — не `.tbsl`: сохранение XML не приходит как сохранение
    // модуля, а правят их и вовсе не из VS Code (выгрузка Конфигуратора, git,
    // EDT). Состав вклада дерево спрашивает у сервера заново, поэтому для
    // свежести достаточно перестроить дерево — и перестроить один раз на
    // пачку событий (правка файла в редакторе даёт их несколько).
    const refreshMetadata = debounce(() => void provider.refresh(), 600);
    const onMetadataFile = (uri: vscode.Uri): void => {
        // Только внутри проектов окна: случайные xml в окне (настройки, шрифты)
        // дерево не дёргают.
        if (provider.belongsToProject(uri.fsPath)) refreshMetadata();
    };
    context.subscriptions.push(
        metadataWatcher.onDidCreate(onMetadataFile),
        metadataWatcher.onDidChange(onMetadataFile),
        metadataWatcher.onDidDelete(onMetadataFile),
    );

    return { refresh: () => provider.refresh() };
}

/// Дерево «проект → модули → Records» и «проект → тесты → наборы → кейсы».
class ProjectTreeProvider implements vscode.TreeDataProvider<ProjectNode> {
    private readonly changed = new vscode.EventEmitter<ProjectNode | undefined | void>();
    readonly onDidChangeTreeData = this.changed.event;

    private projects: ProjectDto[] = [];
    private suites: TestSuiteDto[] = [];
    private errors: string[] = [];

    /// Элемент дерева → узел: из контекстного меню (`view/item/context`)
    /// VS Code передаёт `TreeItem`, а не исходный узел.
    private readonly nodes = new WeakMap<vscode.TreeItem, ProjectNode>();

    constructor(private readonly getClient: () => LanguageClient | undefined) { }

    /// Узел по аргументу команды: `TreeItem` из меню панели или сам узел
    /// (из `TreeItem.command.arguments`).
    resolve(arg: unknown): ProjectNode | undefined {
        if (!arg || typeof arg !== 'object') return undefined;
        if ('kind' in arg) return arg as ProjectNode;
        return this.nodes.get(arg as vscode.TreeItem);
    }

    dispose(): void {
        this.changed.dispose();
    }

    /// Перечитать проекты и тесты у сервера и перестроить дерево.
    async refresh(): Promise<void> {
        const client = this.getClient();
        if (!client) return;

        // Манифесты ищем в рабочей области, а не только среди открытых файлов:
        // дерево проекта нужно и до открытия модулей. `.typedbsl` — кэш
        // пакетов: у распакованного пакета свой typedbsl.json, но проектом окна
        // он не является (как и в сервере, WorkspaceState).
        const manifests = (await vscode.workspace.findFiles(
            '**/typedbsl.json', '**/{node_modules,bin,obj,out,dist,.typedbsl}/**'))
            .map((uri) => uri.fsPath);

        if (manifests.length === 0) {
            this.projects = [];
            this.suites = [];
            this.errors = [];
            this.changed.fire();
            return;
        }

        let list: ProjectsListResult;
        try {
            list = await client.sendRequest<ProjectsListResult>(
                'typedbsl/projects/list', { manifests });
        } catch {
            // Сервер ещё не готов или старый (без запроса) — дерево не строим.
            return;
        }
        this.projects = list.projects ?? [];
        this.errors = list.errors ?? [];

        // Наборы тестов — тот же запрос, что у Test Explorer; недоступен —
        // дерево остаётся без группы «Тесты», модули показываются.
        try {
            const tests = await client.sendRequest<TestsListResult>(
                'typedbsl/tests/list', { manifests });
            this.suites = tests.suites ?? [];
        } catch {
            this.suites = [];
        }

        this.changed.fire();
    }

    getChildren(node?: ProjectNode): ProjectNode[] {
        if (!node) {
            const roots: ProjectNode[] = this.projects.map((project) => ({
                kind: 'project',
                project,
                resourceUri: vscode.Uri.file(project.manifest),
            }));
            for (const message of this.errors)
                roots.push({ kind: 'error', message });
            return roots;
        }

        switch (node.kind) {
            case 'project': {
                const children: ProjectNode[] = [];
                if (node.project.modules.length > 0)
                    children.push({ kind: 'modules', project: node.project });
                if (node.project.metadata.length > 0)
                    children.push({ kind: 'metadata', project: node.project });
                if (this.suitesOf(node.project).length > 0)
                    children.push({ kind: 'tests', project: node.project });
                for (const message of node.project.errors)
                    children.push({ kind: 'error', message });
                return children;
            }
            case 'modules':
                return node.project.modules.map((module) => ({
                    kind: 'module' as const,
                    project: node.project,
                    module,
                    resourceUri: vscode.Uri.file(module.file),
                }));
            case 'module':
                return node.module.records.map((record) => ({
                    kind: 'record' as const,
                    project: node.project,
                    module: node.module,
                    record,
                    resourceUri: vscode.Uri.file(node.module.file),
                }));
            case 'metadata':
                return kindGroups(node.project).map((group) => ({
                    kind: 'metadataKind' as const,
                    project: node.project,
                    groupTitle: group.title,
                    entities: group.entities,
                }));
            case 'metadataKind':
                return node.entities.map((entity) => ({
                    kind: 'metadataObject' as const,
                    project: node.project,
                    entity,
                    resourceUri: vscode.Uri.file(entity.file),
                }));
            case 'metadataObject':
                return metadataGroups(node.entity).map((group) => ({
                    kind: 'metadataGroup' as const,
                    project: node.project,
                    entity: node.entity,
                    group,
                    resourceUri: vscode.Uri.file(node.entity.file),
                }));
            case 'metadataGroup': {
                const { entity, group } = node;
                // Табличная часть — сама ветка со своими реквизитами, а не строка
                // состава: у неё дети (колонки), как «Табличные части → Состав →
                // Реквизиты» в Конфигураторе.
                if (group.code === 'tabular-section') {
                    return group.sections.map((section) => ({
                        kind: 'metadataSection' as const,
                        project: node.project,
                        entity,
                        group,
                        section,
                        resourceUri: vscode.Uri.file(entity.file),
                    }));
                }
                // Шаблон URL HTTP-сервиса — тоже ветка: у него адрес и свои методы.
                if (group.code === 'url-template') {
                    return group.urlTemplates.map((urlTemplate) => ({
                        kind: 'metadataUrlTemplate' as const,
                        project: node.project,
                        entity,
                        group,
                        urlTemplate,
                        resourceUri: vscode.Uri.file(entity.file),
                    }));
                }
                return group.members.map((member) => ({
                    kind: 'metadataMember' as const,
                    project: node.project,
                    entity,
                    code: group.code,
                    member,
                    // Тип есть только у реквизитов/измерений/ресурсов: значения
                    // перечисления их не имеют.
                    detail: group.code === 'enum-value'
                        ? ''
                        : member.type || 'Любое',
                    resourceUri: vscode.Uri.file(entity.file),
                }));
            }
            case 'metadataSection':
                return node.section.columns.map((raw) => {
                    const member = splitAttribute(raw);
                    return {
                        kind: 'metadataMember' as const,
                        project: node.project,
                        entity: node.entity,
                        code: 'attribute',
                        section: node.section.name,
                        member,
                        detail: member.type || 'Любое',
                        resourceUri: vscode.Uri.file(node.entity.file),
                    };
                });
            // Методы шаблона URL: в описании — HTTP-метод и обработчик, как у
            // реквизита тип («GET → получитьПакет»).
            case 'metadataUrlTemplate':
                return node.urlTemplate.methods.map((method) => ({
                    kind: 'metadataMember' as const,
                    project: node.project,
                    entity: node.entity,
                    code: 'url-method',
                    section: node.urlTemplate.name,
                    member: { name: method.name, type: '' },
                    detail: method.httpMethod && method.handler
                        ? `${method.httpMethod} → ${method.handler}`
                        : method.httpMethod || method.handler,
                    resourceUri: vscode.Uri.file(node.entity.file),
                }));
            case 'tests':
                return this.suitesOf(node.project).map((suite) => ({
                    kind: 'suite' as const,
                    project: node.project,
                    suite,
                    resourceUri: vscode.Uri.file(suite.file),
                }));
            case 'suite':
                return node.suite.cases.map((testCase) => ({
                    kind: 'case' as const,
                    project: node.project,
                    suite: node.suite,
                    testCase,
                    resourceUri: vscode.Uri.file(node.suite.file),
                }));
            default:
                return [];
        }
    }

    getTreeItem(node: ProjectNode): vscode.TreeItem {
        const item = toTreeItem(node, node.kind === 'error' ? 0 : this.suitesOf(node.project).length);
        this.nodes.set(item, node);
        return item;
    }

    /// Наборы проекта (по манифесту — как их группирует Test Explorer).
    private suitesOf(project: ProjectDto): TestSuiteDto[] {
        return this.suites.filter((suite) => samePath(suite.manifest, project.manifest));
    }

    /// Файл внутри проекта окна: выгрузка конфигурации и вклад метаданных лежат
    /// в папке проекта (`directory` из манифеста) — их правка меняет дерево.
    belongsToProject(file: string): boolean {
        return this.projects.some((project) =>
            project.directory !== '' && isInsideFolder(file, project.directory));
    }
}

/// Отложенный вызов: пачка событий watcher'а (одна правка файла в редакторе —
/// это несколько onDidChange подряд) схлопывается в один вызов через `delay` мс.
function debounce(action: () => void, delay: number): () => void {
    let timer: NodeJS.Timeout | undefined;
    return () => {
        if (timer !== undefined) clearTimeout(timer);
        timer = setTimeout(() => {
            timer = undefined;
            action();
        }, delay);
    };
}

/// Элемент дерева узла. `suiteCount` — наборов у проекта (для группы «Тесты»).
function toTreeItem(node: ProjectNode, suiteCount: number): vscode.TreeItem {
    const item = buildItem(node, suiteCount);
    // `resourceUri` — стандартное поле TreeItem: файл узла нужен командам
    // панели, которым VS Code передаёт TreeItem, а не исходный узел
    // («показать сгенерированный BSL», «копировать путь» и т.п.).
    if ('resourceUri' in node) item.resourceUri = node.resourceUri;
    return item;
}

/// Элемент дерева по виду узла.
function buildItem(node: ProjectNode, suiteCount: number): vscode.TreeItem {
    switch (node.kind) {
        case 'project':
            return projectItem(node.project);
        case 'modules':
            return groupItem(`Модули (${node.project.modules.length})`,
                `modules|${node.project.manifest}`, 'symbol-namespace');
        case 'module':
            return moduleItem(node);
        case 'record':
            return recordItem(node);
        case 'metadata':
            return groupItem(`Метаданные вклада (${node.project.metadata.length})`,
                `metadata|${node.project.manifest}`, 'database');
        case 'metadataKind':
            return groupItem(`${node.groupTitle} (${node.entities.length})`,
                `metadataKind|${node.project.manifest}|${node.groupTitle}`, 'folder',
                vscode.TreeItemCollapsibleState.Collapsed);
        case 'metadataObject':
            return metadataItem(node);
        case 'metadataGroup':
            return metadataGroupItem(node);
        case 'metadataSection':
            return metadataSectionItem(node);
        case 'metadataUrlTemplate':
            return metadataUrlTemplateItem(node);
        case 'metadataMember':
            return metadataMemberItem(node);
        case 'tests':
            return groupItem(`Тесты (${suiteCount})`,
                `tests|${node.project.manifest}`, 'beaker',
                suiteCount > 0
                    ? vscode.TreeItemCollapsibleState.Collapsed
                    : vscode.TreeItemCollapsibleState.None);
        case 'suite':
            return suiteItem(node);
        case 'case':
            return caseItem(node);
        case 'error':
            return errorItem(node.message);
    }
}

/// Узел проекта: имя, каталог (относительно папки окна), манифест в подсказке.
function projectItem(project: ProjectDto): vscode.TreeItem {
    const item = new vscode.TreeItem(
        project.name, vscode.TreeItemCollapsibleState.Collapsed);
    item.id = `project|${project.manifest}`;
    item.description = describeDirectory(project.directory);
    item.tooltip = project.manifest;
    item.iconPath = new vscode.ThemeIcon('package');
    item.contextValue = 'typedbslProject';
    return item;
}

/// Группа-заголовок (модули, тесты).
function groupItem(
    label: string,
    id: string,
    icon: string,
    state: vscode.TreeItemCollapsibleState = vscode.TreeItemCollapsibleState.Expanded,
): vscode.TreeItem {
    const item = new vscode.TreeItem(label, state);
    item.id = id;
    item.iconPath = new vscode.ThemeIcon(icon);
    item.contextValue = 'typedbslGroup';
    return item;
}

/// Узел модуля: имя в 1С, вид модуля в описании, Records — дети.
function moduleItem(
    node: Extract<ProjectNode, { kind: 'module' }>,
): vscode.TreeItem {
    const { project, module } = node;
    const item = new vscode.TreeItem(
        module.name,
        module.records.length > 0
            ? vscode.TreeItemCollapsibleState.Collapsed
            : vscode.TreeItemCollapsibleState.None);
    item.id = `module|${project.manifest}|${module.file}`;
    item.description = moduleDescription(module);
    item.tooltip = module.file;
    item.iconPath = new vscode.ThemeIcon(
        module.external ? 'symbol-interface' : 'symbol-class');
    item.contextValue = module.external ? 'typedbslExternalModule' : 'typedbslModule';
    item.command = {
        command: 'typedbsl.openProjectNode',
        title: 'Открыть модуль',
        arguments: [node],
    };
    return item;
}

/// Описание модуля в дереве: вид, «внешняя декларация» и пакет-источник
/// (`пакет zod-1c 0.5.0`) — видно, что модуль пришёл из зависимости, а не из
/// своих исходников.
function moduleDescription(module: ProjectModuleDto): string {
    const parts = [module.kind];
    if (module.external) parts.push('внешняя декларация');
    if (module.package) {
        parts.push(module.packageVersion
            ? `пакет ${module.package} ${module.packageVersion}`
            : `пакет ${module.package}`);
    }
    return parts.join(' · ');
}

/// Узел Record'а: имя, переход на строку объявления.
function recordItem(
    node: Extract<ProjectNode, { kind: 'record' }>,
): vscode.TreeItem {
    const item = new vscode.TreeItem(
        node.record.name, vscode.TreeItemCollapsibleState.None);
    item.id = `record|${node.project.manifest}|${node.module.file}|${node.record.name}`;
    item.description = 'Рекорд';
    item.iconPath = new vscode.ThemeIcon('symbol-struct');
    item.contextValue = 'typedbslRecord';
    item.command = {
        command: 'typedbsl.openProjectNode',
        title: 'Открыть рекорд',
        arguments: [node],
    };
    return item;
}

/// Узел объекта вклада метаданных: имя, вид в описании, в подсказке — файл
/// вклада и uuid; дети — состав объекта (измерения, ресурсы, реквизиты,
/// табличные части, значения). У константы и параметра сеанса состава-ветки нет:
/// тип значения стоит в описании рядом с именем — как тип реквизита.
function metadataItem(
    node: Extract<ProjectNode, { kind: 'metadataObject' }>,
): vscode.TreeItem {
    const { project, entity } = node;
    const hasGroups = metadataGroups(entity).length > 0;
    const item = new vscode.TreeItem(entity.name,
        hasGroups
            ? vscode.TreeItemCollapsibleState.Collapsed
            : vscode.TreeItemCollapsibleState.None);
    item.id = `metadata|${project.manifest}|${entity.kind}|${entity.name}`;
    item.description = entity.valueType
        ? `${entity.title} · ${entity.valueType}`
        : entity.title;
    item.tooltip = metadataTooltip(entity);
    item.iconPath = new vscode.ThemeIcon('symbol-field');
    item.contextValue = 'typedbslMetadataObject';
    item.command = {
        command: 'typedbsl.openProjectNode',
        title: 'Открыть объект метаданных',
        arguments: [node],
    };
    return item;
}

/// Ветка состава объекта — как в Конфигураторе: «Измерения», «Ресурсы»,
/// «Реквизиты», «Табличные части», «Значения». Число элементов
/// в заголовке: у табличных частей — сколько их, у остальных — сколько строк.
function metadataGroupItem(
    node: Extract<ProjectNode, { kind: 'metadataGroup' }>,
): vscode.TreeItem {
    const { project, entity, group } = node;
    const count = group.code === 'tabular-section' ? group.sections.length : group.members.length;
    const item = new vscode.TreeItem(`${group.title} (${count})`,
        vscode.TreeItemCollapsibleState.Collapsed);
    item.id = `metadataGroup|${project.manifest}|${entity.kind}|${entity.name}|${group.code}`;
    item.iconPath = new vscode.ThemeIcon(memberIcon(group.code));
    item.contextValue = 'typedbslMetadataGroup';
    return item;
}

/// Табличная часть объекта: имя, число реквизитов в описании; дети — её
/// реквизиты (`metadataMember`).
function metadataSectionItem(
    node: Extract<ProjectNode, { kind: 'metadataSection' }>,
): vscode.TreeItem {
    const { project, entity, section } = node;
    const item = new vscode.TreeItem(section.name,
        section.columns.length > 0
            ? vscode.TreeItemCollapsibleState.Collapsed
            : vscode.TreeItemCollapsibleState.None);
    item.id = `metadataSection|${project.manifest}|${entity.kind}|${entity.name}|${section.name}`;
    item.description = `реквизитов: ${section.columns.length}`;
    item.iconPath = new vscode.ThemeIcon('table');
    item.contextValue = 'typedbslMetadataSection';
    item.command = {
        command: 'typedbsl.openProjectNode',
        title: 'Открыть объект метаданных',
        arguments: [node],
    };
    return item;
}

/// Шаблон URL HTTP-сервиса: имя, шаблон адреса в описании; дети — его методы
/// (`metadataMember` с кодом `url-method`).
function metadataUrlTemplateItem(
    node: Extract<ProjectNode, { kind: 'metadataUrlTemplate' }>,
): vscode.TreeItem {
    const { project, entity, urlTemplate } = node;
    const item = new vscode.TreeItem(urlTemplate.name,
        urlTemplate.methods.length > 0
            ? vscode.TreeItemCollapsibleState.Collapsed
            : vscode.TreeItemCollapsibleState.None);
    item.id = `metadataUrlTemplate|${project.manifest}|${entity.kind}|${entity.name}|${urlTemplate.name}`;
    if (urlTemplate.template) item.description = urlTemplate.template;
    item.tooltip = `${entity.title}.${entity.name}: шаблон URL ${urlTemplate.name}` +
        (urlTemplate.template ? ` — ${urlTemplate.template}` : '');
    item.iconPath = new vscode.ThemeIcon('link');
    item.contextValue = 'typedbslMetadataUrlTemplate';
    item.command = {
        command: 'typedbsl.openProjectNode',
        title: 'Открыть объект метаданных',
        arguments: [node],
    };
    return item;
}

/// Элемент состава объекта (реквизит, измерение, ресурс, значение, тип):
/// имя и тип в описании, клик открывает файл объекта — XML вклада.
function metadataMemberItem(
    node: Extract<ProjectNode, { kind: 'metadataMember' }>,
): vscode.TreeItem {
    const { project, entity, member, code, section } = node;
    const item = new vscode.TreeItem(member.name, vscode.TreeItemCollapsibleState.None);
    item.id = `metadataMember|${project.manifest}|${entity.kind}|${entity.name}|${code}|${section ?? ''}|${member.name}`;
    if (node.detail) item.description = node.detail;
    item.tooltip = `${entity.title}.${entity.name}: ${member.name}${node.detail ? ` — ${node.detail}` : ''}`;
    item.iconPath = new vscode.ThemeIcon(memberIcon(code));
    item.contextValue = 'typedbslMetadataMember';
    item.command = {
        command: 'typedbsl.openProjectNode',
        title: 'Открыть объект метаданных',
        arguments: [node],
    };
    return item;
}

/// Иконка члена состава: измерения — ключ, ресурсы — число, реквизиты — поле,
/// табличные части — таблица, значения перечисления — перечисление, тип значения — константа.
function memberIcon(code: string): string {
    switch (code) {
        case 'dimension': return 'key';
        case 'resource': return 'symbol-number';
        case 'tabular-section': return 'table';
        case 'enum-value': return 'symbol-enum';
        case 'value-type': return 'symbol-constant';
        case 'url-template': return 'link';
        case 'url-method': return 'symbol-method';
        default: return 'symbol-field';
    }
}

/// Ветки видов метаданных вклада в порядке сервера (таблица видов, как в
/// Конфигураторе: константы, справочники, документы, … регистры, HTTP-сервисы).
function kindGroups(project: ProjectDto): Array<{ title: string; entities: ProjectMetadataDto[] }> {
    const groups: Array<{ title: string; entities: ProjectMetadataDto[] }> = [];
    for (const entity of project.metadata) {
        const title = entity.group ?? entity.kind;
        const existing = groups.find((g) => g.title === title);
        if (existing) existing.entities.push(entity);
        else groups.push({ title, entities: [entity] });
    }
    return groups;
}

/// Подсказка объекта метаданных: файл, uuid, тип значения, реквизиты/измерения/ресурсы/значения.
function metadataTooltip(entity: ProjectMetadataDto): vscode.MarkdownString {
    const lines = [entity.file, `uuid: ${entity.uuid ?? 'не указан'}`];
    if (entity.valueType) lines.push(`Тип значения: ${entity.valueType}`);
    if (entity.attributes.length > 0) lines.push(`Реквизиты: ${entity.attributes.join(', ')}`);
    if ((entity.dimensions ?? []).length > 0) lines.push(`Измерения: ${entity.dimensions!.join(', ')}`);
    if ((entity.resources ?? []).length > 0) lines.push(`Ресурсы: ${entity.resources!.join(', ')}`);
    if (entity.values.length > 0) lines.push(`Значения: ${entity.values.join(', ')}`);
    for (const ut of entity.urlTemplates ?? []) {
        const methods = ut.methods.map((m) => `${m.name} (${m.httpMethod} → ${m.handler})`);
        lines.push(`Шаблон URL ${ut.name}: ${ut.template}` +
            (methods.length > 0 ? ` — ${methods.join(', ')}` : ''));
    }
    return new vscode.MarkdownString(lines.join('  \n'));
}

/// Узел набора: имя, модуль в описании, кейсы — дети.
function suiteItem(node: Extract<ProjectNode, { kind: 'suite' }>): vscode.TreeItem {
    const item = new vscode.TreeItem(
        node.suite.name,
        node.suite.cases.length > 0
            ? vscode.TreeItemCollapsibleState.Collapsed
            : vscode.TreeItemCollapsibleState.None);
    item.id = `suite|${node.project.manifest}|${node.suite.file}|${node.suite.name}`;
    item.description = node.suite.module;
    item.tooltip = node.suite.file;
    item.iconPath = new vscode.ThemeIcon('beaker');
    item.contextValue = 'typedbslSuite';
    item.command = {
        command: 'typedbsl.openProjectNode',
        title: 'Открыть набор',
        arguments: [node],
    };
    return item;
}

/// Узел кейса: переход на строку `Тесты.Кейс(...)`.
function caseItem(node: Extract<ProjectNode, { kind: 'case' }>): vscode.TreeItem {
    const item = new vscode.TreeItem(
        node.testCase.name, vscode.TreeItemCollapsibleState.None);
    item.id = `case|${node.project.manifest}|${node.suite.file}|${node.suite.name}|${node.testCase.name}`;
    item.iconPath = new vscode.ThemeIcon('symbol-event');
    item.contextValue = 'typedbslCase';
    item.command = {
        command: 'typedbsl.openProjectNode',
        title: 'Открыть кейс',
        arguments: [node],
    };
    return item;
}

/// Диагностика загрузки проекта (битый манифест, нет файла модуля).
function errorItem(message: string): vscode.TreeItem {
    const item = new vscode.TreeItem(message, vscode.TreeItemCollapsibleState.None);
    item.id = `error|${message}`;
    item.tooltip = message;
    item.iconPath = new vscode.ThemeIcon('warning');
    item.contextValue = 'typedbslError';
    return item;
}

/// Описание проекта — каталог относительно папки окна (абсолютный, если проект
/// вне окна): в узком дереве полный путь не помещается.
function describeDirectory(directory: string): string {
    const folder = vscode.workspace.getWorkspaceFolder(vscode.Uri.file(directory));
    if (!folder) return directory;
    const relative = path.relative(folder.uri.fsPath, directory);
    return relative === '' ? path.basename(directory) : relative;
}

/// Куда ведёт узел: файл и (для Record'а/набора/кейса) позиция объявления.
function openTarget(node: ProjectNode): { file: string; position?: vscode.Position } | undefined {
    switch (node.kind) {
        case 'project':
            return { file: node.project.manifest };
        case 'module':
            return { file: node.module.file };
        case 'record':
            return { file: node.module.file, position: toPosition(node.record.range) };
        case 'metadataObject':
        case 'metadataSection':
        case 'metadataUrlTemplate':
        case 'metadataMember':
            return { file: node.entity.file };
        case 'suite':
            return { file: node.suite.file, position: toPosition(node.suite.range) };
        case 'case':
            return { file: node.suite.file, position: toPosition(node.testCase.range) };
        default:
            return undefined;
    }
}

function toPosition(range: LspRange): vscode.Position {
    return new vscode.Position(range.start.line, range.start.character);
}

/// Команда `typedbsl.openProjectNode`: открыть файл узла (у объявления —
/// поставить курсор на его строку).
async function openNode(node?: ProjectNode): Promise<void> {
    if (!node) return;
    const target = openTarget(node);
    if (!target) return;

    const uri = vscode.Uri.file(target.file);
    if (!target.position) {
        await vscode.window.showTextDocument(uri, { preview: true });
        return;
    }
    await vscode.window.showTextDocument(uri, {
        preview: true,
        selection: new vscode.Range(target.position, target.position),
    });
}

/// Команда `typedbsl.runNodeTests`: прогон из панели — проекта целиком, набора
/// или одного кейса. Результат и раскраска — в Test Explorer (тот же путь, что
/// у CodeLens и дерева Testing).
async function runNodeTests(node: ProjectNode | undefined, runner: TestRunner): Promise<void> {
    if (!node) return;
    switch (node.kind) {
        case 'project':
            await runner.runTests({ manifest: node.project.manifest });
            return;
        case 'suite':
            await runner.runTests({ manifest: node.project.manifest, suite: node.suite.name });
            return;
        case 'case':
            await runner.runTests({
                manifest: node.project.manifest,
                suite: node.suite.name,
                case: node.testCase.name,
            });
            return;
        default:
            return;
    }
}
