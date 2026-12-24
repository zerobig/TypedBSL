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

/// Контроллер Test Explorer и функция обновления дерева.
export interface TestExplorer {
    controller: vscode.TestController;
    refresh(): Promise<void>;
}

/// Регистрирует контроллер `typedbsl` в панели Testing. `getClient` — доступ к
/// LSP-клиенту: он создаётся в `activate` и до старта равен `undefined`.
export function registerTestExplorer(
    context: vscode.ExtensionContext,
    getClient: () => LanguageClient | undefined,
): TestExplorer {
    const controller = vscode.tests.createTestController('typedbsl', 'TypedBSL');
    context.subscriptions.push(controller);

    // id набора → метаданные (манифест нужен для запроса прогона).
    const suiteMeta = new Map<string, { manifest: string; suite: TestSuiteDto }>();
    // id кейса → элемент дерева (для сопоставления с результатом прогона).
    const caseItems = new Map<string, vscode.TestItem>();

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
        if (manifests.length === 0) return;

        let result: TestsListResult;
        try {
            result = await client.sendRequest<TestsListResult>(
                'typedbsl/tests/list', { manifests });
        } catch {
            // Сервер ещё не готов или старый (без запроса) — дерево не строим.
            return;
        }

        suiteMeta.clear();
        caseItems.clear();
        const roots: vscode.TestItem[] = [];

        for (const suite of result.suites ?? []) {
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
            roots.push(item);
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
                    const byManifest = new Map<string, vscode.TestItem[]>();
                    controller.items.forEach((suiteItem) => {
                        const meta = suiteMeta.get(suiteItem.id);
                        if (!meta) return;
                        const cases = byManifest.get(meta.manifest) ?? [];
                        suiteItem.children.forEach((child) => cases.push(child));
                        byManifest.set(meta.manifest, cases);
                    });
                    for (const [manifest, cases] of byManifest) {
                        await runOnce(client, run, { manifest }, cases, token);
                    }
                    return;
                }

                for (const target of request.include) {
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

    // Список тестов меняется вместе с исходниками наборов и манифестами.
    context.subscriptions.push(
        vscode.workspace.onDidSaveTextDocument((document) => {
            if (document.languageId === 'typedbsl'
                || path.basename(document.fileName) === 'typedbsl.json') {
                void refresh();
            }
        })
    );

    return { controller, refresh };
}

