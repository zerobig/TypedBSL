import * as path from 'path';
import * as vscode from 'vscode';

// Бейджи проблем в Explorer и счётчик ошибок/предупреждений в статус-баре.
//
// Данные — диагностики LSP (`source = "typedbsl"`), которые VS Code уже
// хранит по файлам: пересчёт по событию `languages.onDidChangeDiagnostics`,
// никаких дополнительных запросов к серверу. Бейдж в FileDecoration — не
// больше двух символов, поэтому у двузначных чисел «9+»; папки получают
// сумму по вложенным `.tbsl`.

/// Счётчики проблем одного файла.
export interface ProblemCounts {
    errors: number;
    warnings: number;
}

/// Ключ карты: путь файла, на Windows — в нижнем регистре (как в `path.equals`).
function pathKey(fsPath: string): string {
    return process.platform === 'win32' ? fsPath.toLowerCase() : fsPath;
}

/// Свод по диагностикам: только `.tbsl` и только от сервера TypedBSL
/// (диагностики других расширений и языков не смешиваются).
export function countProblems(
    entries: readonly (readonly [vscode.Uri, readonly vscode.Diagnostic[]])[],
): Map<string, ProblemCounts> {
    const counts = new Map<string, ProblemCounts>();
    for (const [uri, diagnostics] of entries) {
        if (!uri.fsPath.toLowerCase().endsWith('.tbsl')) continue;
        let errors = 0;
        let warnings = 0;
        for (const d of diagnostics) {
            if (d.source !== 'typedbsl') continue;
            if (d.severity === vscode.DiagnosticSeverity.Error) errors++;
            else if (d.severity === vscode.DiagnosticSeverity.Warning) warnings++;
        }
        if (errors > 0 || warnings > 0) counts.set(pathKey(uri.fsPath), { errors, warnings });
    }
    return counts;
}

/// Сумма проблем во вложенных файлах каталога (бейдж папки в Explorer).
export function sumUnder(counts: Map<string, ProblemCounts>, dirKey: string): ProblemCounts {
    const prefix = dirKey.endsWith(path.sep) ? dirKey : dirKey + path.sep;
    let errors = 0;
    let warnings = 0;
    for (const [key, value] of counts) {
        if (!key.startsWith(prefix)) continue;
        errors += value.errors;
        warnings += value.warnings;
    }
    return { errors, warnings };
}

/// Текст бейджа: ошибки важнее предупреждений, двузначные числа — «9+».
export function badgeText(counts: ProblemCounts): string | undefined {
    const n = counts.errors > 0 ? counts.errors : counts.warnings;
    if (n === 0) return undefined;
    return n > 9 ? '9+' : String(n);
}

/// Русское склонение по числу: «1 ошибка», «3 ошибки», «5 ошибок».
function plural(n: number, one: string, few: string, many: string): string {
    const mod10 = n % 10;
    const mod100 = n % 100;
    if (mod10 === 1 && mod100 !== 11) return one;
    if (mod10 >= 2 && mod10 <= 4 && (mod100 < 12 || mod100 > 14)) return few;
    return many;
}

/// Подпись (tooltip) счётчиков: «TypedBSL: 3 ошибки, 12 предупреждений».
export function tooltipText(counts: ProblemCounts): string {
    const parts: string[] = [];
    if (counts.errors > 0) {
        parts.push(`${counts.errors} ${plural(counts.errors, 'ошибка', 'ошибки', 'ошибок')}`);
    }
    if (counts.warnings > 0) {
        parts.push(`${counts.warnings} ${plural(
            counts.warnings, 'предупреждение', 'предупреждения', 'предупреждений')}`);
    }
    return parts.length === 0 ? 'TypedBSL: проблем нет' : `TypedBSL: ${parts.join(', ')}`;
}

/// Текст статус-бара: `$(error) 3 $(warning) 12`; `undefined` — прячем пункт.
export function statusBarText(errors: number, warnings: number): string | undefined {
    const parts: string[] = [];
    if (errors > 0) parts.push(`$(error) ${errors}`);
    if (warnings > 0) parts.push(`$(warning) ${warnings}`);
    return parts.length === 0 ? undefined : parts.join(' ');
}

/// Регистрирует бейджи проблем (FileDecoration) и пункт статус-бара.
export function registerProblemBadges(context: vscode.ExtensionContext): void {
    let counts = new Map<string, ProblemCounts>();

    const emitter = new vscode.EventEmitter<vscode.Uri | undefined>();
    const provider: vscode.FileDecorationProvider = {
        onDidChangeFileDecorations: emitter.event,
        provideFileDecoration(uri) {
            const key = pathKey(uri.fsPath);
            // Файл — свои счётчики, папка — сумма вложенных (файл в карте
            // всегда есть, папки — нет).
            const value = counts.get(key) ?? sumUnder(counts, key);
            const badge = badgeText(value);
            if (!badge) return undefined;
            return new vscode.FileDecoration(
                badge,
                tooltipText(value),
                new vscode.ThemeColor(value.errors > 0
                    ? 'problemsErrorIcon.foreground'
                    : 'problemsWarningIcon.foreground'));
        },
    };

    const statusBar = vscode.window.createStatusBarItem(
        vscode.StatusBarAlignment.Right, 100);
    statusBar.command = 'workbench.actions.view.problems';

    function refresh(): void {
        counts = countProblems(vscode.languages.getDiagnostics());
        emitter.fire(undefined);

        let errors = 0;
        let warnings = 0;
        for (const value of counts.values()) {
            errors += value.errors;
            warnings += value.warnings;
        }
        const text = statusBarText(errors, warnings);
        if (!text) {
            statusBar.hide();
            return;
        }
        statusBar.text = text;
        statusBar.tooltip = `${tooltipText({ errors, warnings })} — открыть «Проблемы»`;
        statusBar.show();
    }

    context.subscriptions.push(
        emitter,
        statusBar,
        vscode.window.registerFileDecorationProvider(provider),
        vscode.languages.onDidChangeDiagnostics(() => refresh()),
    );
    refresh();
}
