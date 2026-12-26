import * as path from 'path';
import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';

// Test Explorer: дерево тестов TypedBSL в панели Testing.
//
// Список берётся у сервера запросом `typedbsl/tests/list` (разбор AST модулей
// «Тесты<...>.tbsl», без компиляции), прогон — `typedbsl/tests/run` (компиляция
// проекта с тестовым фреймворком и запуск сценариев OneScript — тот же конвейер,
// что у команды `typedbsl test`). Расширение не запускает oscript само: вся
// логика живёт в TypedBsl.Testing и LSP-сервере.

/// Диапазон в формате LSP (0-based строки и колонки).
export interface LspRange {
    start: { line: number; character: number };
    end: { line: number; character: number };
}

export interface TestCaseDto {
    name: string;
    range: LspRange;
}

export interface TestSuiteDto {
    name: string;
    module: string;
    file: string;
    /// Имя проекта (поле `name` манифеста, иначе имя каталога) — группа дерева.
    project: string;
    manifest: string;
    range: LspRange;
    cases: TestCaseDto[];
}

export interface TestsListResult {
    suites: TestSuiteDto[];
    errors: string[];
}

export interface TestsRunParams {
    manifest: string;
    suite?: string;
    case?: string;
}

export interface TestRunCaseDto {
    suite: string;
    case: string;
    passed: boolean;
    /// Кейс пропущен (`Тесты.Пропустить`): помечается серым, а не красным.
    skipped: boolean;
    message: string;
}

export interface TestRunDiagnosticDto {
    line: number;
    column: number;
    severity: string;
    message: string;
}

export interface TestsRunResult {
    status: 'ok' | 'testFailure' | 'compileError' | 'runError';
    cases: TestRunCaseDto[];
    errors: string[];
    output: string[];
    diagnostics: TestRunDiagnosticDto[];
}

/// Контроллер Test Explorer, обновление дерева и прогон извне дерева.
export interface TestExplorer {
    controller: vscode.TestController;
    refresh(): Promise<void>;
    /// Прогон по запросу извне дерева (CodeLens «▷ Запустить кейс/набор»).
    runTests(params: TestsRunParams): Promise<void>;
}

/// Регистрирует контроллер `typedbsl` в панели Testing. `getClient` — доступ к
/// LSP-клиенту: он создаётся в `activate` и до старта равен `undefined`.
/// `manifestWatcher` — общий watcher `**/typedbsl.json` из `activate`: по его
/// событиям список тестов перестраивается (проект появился/исчез/изменился).
export function registerTestExplorer(
    context: vscode.ExtensionContext,
    getClient: () => LanguageClient | undefined,
    manifestWatcher: vscode.FileSystemWatcher,
): TestExplorer {
    const controller = vscode.tests.createTestController('typedbsl', 'TypedBSL');
    context.subscriptions.push(controller);

    // id набора → метаданные (манифест нужен для запроса прогона).
    const suiteMeta = new Map<string, { manifest: string; suite: TestSuiteDto }>();
    // id кейса → элемент дерева (для сопоставления с результатом прогона).
    const caseItems = new Map<string, vscode.TestItem>();
    // id проекта (корневого элемента дерева) → манифест.
    const projectManifests = new Map<string, string>();

    const suiteId = (suite: TestSuiteDto): string =>
        `${suite.manifest}|${suite.module}|${suite.name}`;

    function toRange(range: LspRange): vscode.Range {
        return new vscode.Range(
            range.start.line, range.start.character,
            range.end.line, range.end.character);
    }

    /// Перечитать наборы и кейсы у сервера и перестроить дерево.
    async function refresh(): Promise<void> {
        const client = getClient();
        if (!client) return;

        // Манифесты ищем в рабочей области: сервер знает только открытые
        // документы, а тесты должны быть видны и до открытия файлов.
        const manifests = (await vscode.workspace.findFiles(
            '**/typedbsl.json', '**/{node_modules,bin,obj,out,dist}/**'))
            .map((uri) => uri.fsPath);

        // Проектов нет (последний манифест удалён) — дерево очищаем ниже.
        let result: TestsListResult = { suites: [], errors: [] };
        if (manifests.length > 0) {
            try {
                result = await client.sendRequest<TestsListResult>(
                    'typedbsl/tests/list', { manifests });
            } catch {
                // Сервер ещё не готов или старый (без запроса) — дерево не строим.
                return;
            }
        }

        suiteMeta.clear();
        caseItems.clear();
        projectManifests.clear();
        const roots: vscode.TestItem[] = [];
        const projectItems = new Map<string, vscode.TestItem>();

        for (const suite of result.suites ?? []) {
            // Дерево: проект (папка с typedbsl.json) → набор → кейс.
            const projectId = `project:${suite.manifest}`;
            let projectItem = projectItems.get(projectId);
            if (!projectItem) {
                const projectDir = path.dirname(suite.manifest);
                projectItem = controller.createTestItem(
                    projectId, suite.project || path.basename(projectDir));
                projectItem.description = projectDir;
                projectItems.set(projectId, projectItem);
                projectManifests.set(projectId, suite.manifest);
                roots.push(projectItem);
            }

            const id = suiteId(suite);
            const uri = vscode.Uri.file(suite.file);
            const item = controller.createTestItem(id, suite.name, uri);
            item.range = toRange(suite.range);
            item.description = suite.module;

            const children: vscode.TestItem[] = [];
            for (const testCase of suite.cases) {
                const child = controller.createTestItem(
                    `${id}|${testCase.name}`, testCase.name, uri);
                child.range = toRange(testCase.range);
                caseItems.set(child.id, child);
                children.push(child);
            }
            item.children.replace(children);
            suiteMeta.set(id, { manifest: suite.manifest, suite });
            projectItem.children.add(item);
        }

        controller.items.replace(roots);
    }

    controller.refreshHandler = async () => {
        await refresh();
    };

    /// Сводное сообщение о том, почему кейсы не получили вердикт.
    function failureText(result: TestsRunResult): string {
        const lines: string[] = [...(result.errors ?? [])];
        for (const d of result.diagnostics ?? [])
            lines.push(`${d.line}:${d.column} ${d.message}`);
        if (lines.length === 0)
            return 'Кейс не выполнялся: в выводе раннера нет его результата.';
        return lines.join('\n');
    }

    /// Один запрос `typedbsl/tests/run` и раскраска перечисленных кейсов.
    async function runOnce(
        client: LanguageClient,
        run: vscode.TestRun,
        params: TestsRunParams,
        items: vscode.TestItem[],
        token: vscode.CancellationToken,
    ): Promise<void> {
        for (const item of items) run.started(item);

        const started = Date.now();
        let result: TestsRunResult;
        try {
            result = await client.sendRequest<TestsRunResult>(
                'typedbsl/tests/run', params, token);
        } catch (error) {
            const message = new vscode.TestMessage(
                error instanceof Error ? error.message : String(error));
            for (const item of items) run.errored(item, message);
            return;
        }
        const duration = Date.now() - started;

        if (result.output?.length) {
            const header = `[${params.suite ?? 'все наборы'}${params.case ? ` / ${params.case}` : ''}]\r\n`;
            run.appendOutput(header + result.output.join('\r\n') + '\r\n');
        }

        const outcomes = new Map<string, TestRunCaseDto>();
        for (const outcome of result.cases ?? [])
            outcomes.set(`${outcome.suite}\u0000${outcome.case}`, outcome);

        for (const item of items) {
            const suite = suiteMeta.get(item.parent?.id ?? '')?.suite.name ?? '';
            const outcome = outcomes.get(`${suite}\u0000${item.label}`);
            if (!outcome) {
                run.errored(item, new vscode.TestMessage(failureText(result)));
                continue;
            }
            if (outcome.passed) {
                run.passed(item, duration);
                continue;
            }
            if (outcome.skipped) {
                run.skipped(item);
                continue;
            }
            const message = new vscode.TestMessage(outcome.message || 'Кейс провален');
            if (item.uri && item.range) message.location = { uri: item.uri, range: item.range };
            run.failed(item, message, duration);
        }
    }

    controller.createRunProfile(
        'run',
        vscode.TestRunProfileKind.Run,
        async (request, token) => {
            const client = getClient();
            const run = controller.createTestRun(request);
            try {
                if (!client) return;

                if (!request.include) {
                    // «Run All»: один прогон на манифест — компиляция проекта
                    // не повторяется для каждого набора.
                    for (const [projectId, manifest] of projectManifests) {
                        const projectItem = controller.items.get(projectId);
                        if (!projectItem) continue;
                        await runOnce(client, run, { manifest },
                            collectProjectCases(projectItem), token);
                    }
                    return;
                }

                for (const target of request.include) {
                    const projectManifest = projectManifests.get(target.id);
                    if (projectManifest !== undefined) {
                        // Запуск по элементу проекта — все его наборы разом.
                        await runOnce(client, run, { manifest: projectManifest },
                            collectProjectCases(target), token);
                        continue;
                    }
                    const meta = suiteMeta.get(target.id);
                    if (caseItems.has(target.id)) {
                        // Кейс: отбор по набору и имени кейса.
                        const parent = suiteMeta.get(target.parent?.id ?? '');
                        if (!parent) continue;
                        await runOnce(client, run, {
                            manifest: parent.manifest,
                            suite: parent.suite.name,
                            case: target.label,
                        }, [target], token);
                    } else if (meta) {
                        await runOnce(client, run, {
                            manifest: meta.manifest,
                            suite: meta.suite.name,
                        }, collectCases(target), token);
                    }
                }
            } finally {
                run.end();
            }
        },
        true,
    );

    /// Кейсы набора (дети элемента дерева).
    function collectCases(suiteItem: vscode.TestItem): vscode.TestItem[] {
        const cases: vscode.TestItem[] = [];
        suiteItem.children.forEach((child) => cases.push(child));
        return cases;
    }

    /// Кейсы всех наборов проекта (дети элементов-наборов).
    function collectProjectCases(projectItem: vscode.TestItem): vscode.TestItem[] {
        const cases: vscode.TestItem[] = [];
        projectItem.children.forEach((suiteItem) => {
            suiteItem.children.forEach((child) => cases.push(child));
        });
        return cases;
    }

    /// Совпадение путей манифеста: нормализация + регистр (Windows).
    function samePath(a: string, b: string): boolean {
        const left = path.resolve(a);
        const right = path.resolve(b);
        return process.platform === 'win32'
            ? left.toLowerCase() === right.toLowerCase()
            : left === right;
    }

    /// Элементы дерева для запроса прогона: кейс, кейсы набора или все
    /// наборы проекта (по манифесту и, если задано, имени набора).
    function findRunItems(params: TestsRunParams): vscode.TestItem[] {
        const items: vscode.TestItem[] = [];
        for (const [id, meta] of suiteMeta) {
            if (!samePath(meta.manifest, params.manifest)) continue;
            if (params.suite && meta.suite.name !== params.suite) continue;
            if (params.case) {
                const item = caseItems.get(`${id}|${params.case}`);
                if (item) items.push(item);
                continue;
            }
            const suiteItem = controller.items.get(id);
            if (suiteItem) items.push(...collectCases(suiteItem));
        }
        return items;
    }

    /// Прогон по запросу извне дерева (CodeLens «▷ Запустить кейс/набор»):
    /// тот же `typedbsl/tests/run`, результат раскрашивается в Test Explorer,
    /// поэтому кейсы видны и в дереве Testing, и в редакторе.
    async function runTests(params: TestsRunParams): Promise<void> {
        const client = getClient();
        if (!client) return;

        let items = findRunItems(params);
        if (items.length === 0) {
            // Дерево могло отстать (файл только что сохранён) — перечитываем.
            await refresh();
            items = findRunItems(params);
        }
        if (items.length === 0) {
            vscode.window.showWarningMessage(
                `TypedBSL: набор «${params.suite ?? params.manifest}» не найден — обновите список проектов окна.`);
            return;
        }

        const cts = new vscode.CancellationTokenSource();
        const run = controller.createTestRun(new vscode.TestRunRequest(items));
        try {
            await runOnce(client, run, params, items, cts.token);
        } finally {
            run.end();
            cts.dispose();
        }
    }

    // Список тестов меняется вместе с исходниками наборов и манифестами.
    context.subscriptions.push(
        vscode.workspace.onDidSaveTextDocument((document) => {
            if (document.languageId === 'typedbsl'
                || path.basename(document.fileName) === 'typedbsl.json') {
                void refresh();
            }
        }),
        // Манифест создан/изменён/удалён (в т.ч. вне редактора: `typedbsl
        // --init` в терминале, git) — проекты и наборы в дереве меняются.
        manifestWatcher.onDidCreate(() => void refresh()),
        manifestWatcher.onDidChange(() => void refresh()),
        manifestWatcher.onDidDelete(() => void refresh()),
        // Папки окна добавились/убрались — проектов в дереве стало больше/меньше.
        vscode.workspace.onDidChangeWorkspaceFolders(() => void refresh()),
    );

    return { controller, refresh, runTests };
}

