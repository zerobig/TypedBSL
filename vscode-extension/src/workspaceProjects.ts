import * as fs from 'fs';
import * as path from 'path';

// Поиск проектов окна (`typedbsl.json`) на стороне расширения.
//
// Один LSP-сервер обслуживает окно целиком, а проектов в нём может быть
// несколько. Список нужен серверу в `initializationOptions.projects` (дерево
// Test Explorer и Ctrl+T — до открытия файлов), а при смене папок окна клиент
// досылает изменения через `workspace/didChangeWatchedFiles`.
//
// Поиск синхронный: vscode-languageclient вызывает функцию
// `initializationOptions` без await (`Is.func(initOption) ? initOption() : …`),
// поэтому `vscode.workspace.findFiles` тут не подходит.

/// Каталоги, в которые поиск не заходит (как в сервере: KnownPlatformNames).
/// Точечные каталоги (`.git`, `.vscode`, `.history`…) пропускаются все — по
/// ведущей точке, а не по списку.
const SKIP_DIRS = new Set([
    'node_modules', 'bin', 'obj', 'out', 'dist', 'build', 'target',
]);

/// Глубина поиска от папки окна (как `MaxManifestDepth` в LSP-сервере).
const MAX_DEPTH = 4;

/// Манифесты проектов (`typedbsl.json`) в папках окна. Вложенные проекты
/// находятся тоже — обход продолжается внутрь проекта.
export function findProjectManifests(roots: readonly string[]): string[] {
    const result: string[] = [];
    const visited = new Set<string>();
    for (const root of roots) collect(root, 0, result, visited);
    return result;
}

function collect(
    dir: string, depth: number, result: string[], visited: Set<string>,
): void {
    if (depth > MAX_DEPTH) return;
    let key: string;
    try {
        key = path.resolve(dir).toLowerCase();
    } catch {
        return;
    }
    if (visited.has(key)) return;
    visited.add(key);

    let entries: fs.Dirent[];
    try {
        entries = fs.readdirSync(dir, { withFileTypes: true });
    } catch {
        return;
    }

    for (const entry of entries) {
        if (!entry.isFile() || entry.name !== 'typedbsl.json') continue;
        result.push(path.join(dir, entry.name));
    }
    for (const entry of entries) {
        if (!entry.isDirectory()) continue;
        if (entry.name.startsWith('.') || SKIP_DIRS.has(entry.name)) continue;
        collect(path.join(dir, entry.name), depth + 1, result, visited);
    }
}

/// Вложена ли папка `child` в `parent` (или совпадает с ней). Нужна при
/// удалении папки из окна: проекты папки, оставшейся в окне, терять нельзя.
export function isInsideFolder(child: string, parent: string): boolean {
    const relative = path.relative(path.resolve(parent), path.resolve(child));
    return relative === '' || (!relative.startsWith('..') && !path.isAbsolute(relative));
}

/// Совпадение путей файлов/каталогов: нормализация + регистр (Windows).
/// Сервер присылает абсолютные пути манифестов (`typedbsl/tests/*`), а
/// расширение ищет их же среди найденных в окне.
export function samePath(a: string, b: string): boolean {
    const left = path.resolve(a);
    const right = path.resolve(b);
    return process.platform === 'win32'
        ? left.toLowerCase() === right.toLowerCase()
        : left === right;
}
