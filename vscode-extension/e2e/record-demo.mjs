#!/usr/bin/env node
// Запись демо-GIF (docs/demo/README.md) в настоящем окне VS Code.
//
// VS Code запускается через Playwright `_electron.launch`:
//   * расширение — из папки разработки (`--extensionDevelopmentPath`);
//   * профиль — временный (`--user-data-dir`, `--extensions-dir` с пустой
//     папкой), поэтому уже открытый VS Code не мешает, а чужие расширения и
//     настройки не попадают в кадр;
//   * рабочая папка — временная копия docs/demo (файлы в записи правятся:
//     печатается ошибка, удаляется ветка, переименовываются Record'ы).
//
// В кадре — только редактор (вкладки, код, статус-бар): системный заголовок и
// строка меню отключены в SETTINGS, панель активности скрыта настройкой,
// боковая панель закрывается при запуске (hideSidebar). Запуск VS Code и
// закрытие окна в GIF не попадают: сценарий помечает начало и конец полезной
// части записи (ui.markStart/endMark), а ffmpeg обрезает видео по этим меткам
// (trimRange).
//
// Playwright записывает кадры страницы (CDP screencast), а не экран, поэтому
// системный указатель мыши в видео не виден: поверх окна рисуется DOM-оверлей
// (installDemoOverlay) — стрелка курсора, пульс клика и подсказка нажатых
// сочетаний клавиш. Мышь двигается плавно (glideTo), иначе в 12-fps GIF
// перемещение выглядело бы прыжком.
//
// Сценарий — это последовательность действий пользователя (клавиатура/мышь) и
// проверок того, что подсказка совпала с ожидаемой (как DemoScenarioTests, но
// через настоящее окно). Playwright пишет видео (recordVideo), ffmpeg собирает
// из него GIF.
//
// Запуск (из папки vscode-extension):
//   npm run demo:record                 # все сценарии + GIF в docs/demo
//   npm run demo:record -- 01 03        # только выбранные
//   npm run demo:record -- 01 --debug   # + скриншоты шагов в e2e/.recordings/debug
//   npm run demo:record -- 02 --no-gif  # только видео (webm)
//   npm run demo:record -- 01 --keep    # не удалять временный профиль
//   npm run demo:record -- 01 --gif-width=640 --gif-fps=6   # если GIF > 5 МБ
//
// Требования: установленный VS Code (путь — VSCODE_EXE или --vscode=), собранное
// расширение (`npm run compile` + сервер в bin/<rid>/ — см. vscode-extension/README.md),
// ffmpeg для GIF: `ffmpeg-static` (devDependency, ставится вместе с npm install)
// или системный ffmpeg в PATH.
import { _electron as electron } from 'playwright';
import { spawnSync } from 'node:child_process';
import fs from 'node:fs';
import { createRequire } from 'node:module';
import os from 'node:os';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const here = path.dirname(fileURLToPath(import.meta.url));
const extDir = path.resolve(here, '..');
const repoRoot = path.resolve(extDir, '..');
const demoDir = path.join(repoRoot, 'docs', 'demo');
const recordingsDir = path.join(here, '.recordings');
const debugDir = path.join(recordingsDir, 'debug');

// Кадр = контентная область окна (и одновременно размер видео: Playwright
// пишет кадры страницы). Окно уже 16:9 — в кадре только редактор, поэтому
// ширины 1000 px хватает самым длинным строкам демо-файлов (~80 символов при
// fontSize 16). В GIF берётся 720 px / 8 fps — текст остаётся читаемым, а
// файл укладывается в 5 МБ (см. convertToGif).
const WINDOW = { width: 1000, height: 720 };

// Настройки «чистого кадра»: без обвязки окна (заголовок, строка меню, панель
// активности), приветственной вкладки, заметок релиза, доверия к папке,
// мини-карты, хлебных крошек, ИИ-панели и git-индикации.
const SETTINGS = {
    'window.title': 'TypedBSL · ${activeEditorShort}',
    // Обвязка окна вне кадра: системный заголовок вместо заголовка workbench,
    // без строки меню и без панели активности (боковая панель закрывается
    // отдельно — hideSidebar).
    'window.titleBarStyle': 'native',
    'window.menuBarVisibility': 'hidden',
    'workbench.activityBar.location': 'hidden',
    'workbench.startupEditor': 'none',
    'workbench.tips.enabled': false,
    'workbench.enableExperiments': false,
    'workbench.secondarySideBar.defaultVisibility': 'hidden',
    'workbench.layoutControl.enabled': false,
    'chat.disableAIFeatures': true,
    'window.commandCenter': false,
    'breadcrumbs.enabled': false,
    'editor.stickyScroll.enabled': false,
    'editor.minimap.enabled': false,
    'editor.lightbulb.enabled': 'off',
    'editor.cursorBlinking': 'solid',
    'editor.smoothScrolling': false,
    'editor.fontSize': 16,
    'editor.occurrencesHighlight': 'off',
    'editor.selectionHighlight': false,
    'workbench.colorTheme': 'Default Dark Modern',
    'git.enabled': false,
    'telemetry.telemetryLevel': 'off',
    'update.mode': 'none',
    'security.workspace.trust.enabled': false,
    'files.autoSave': 'afterDelay',
    'files.autoSaveDelay': 300,
};

// ── CLI ────────────────────────────────────────────────────────────────────

function parseArgs(argv) {
    const opts = { only: [], gif: true, debug: false, keep: false };
    for (const arg of argv) {
        if (arg === '--no-gif') opts.gif = false;
        else if (arg === '--debug') opts.debug = true;
        else if (arg === '--keep') opts.keep = true;
        else if (arg.startsWith('--ffmpeg=')) opts.ffmpeg = arg.slice('--ffmpeg='.length);
        else if (arg.startsWith('--vscode=')) opts.vscode = arg.slice('--vscode='.length);
        else if (arg.startsWith('--gif-width=')) opts.gifWidth = Number(arg.slice('--gif-width='.length));
        else if (arg.startsWith('--gif-fps=')) opts.gifFps = Number(arg.slice('--gif-fps='.length));
        else if (arg.startsWith('-')) throw new Error(`неизвестный флаг: ${arg}`);
        else opts.only.push(arg);
    }
    return opts;
}

function resolveVscode(explicit) {
    if (explicit) return explicit;
    if (process.env.VSCODE_EXE) return process.env.VSCODE_EXE;
    const candidates = [];
    if (process.platform === 'win32') {
        const local = process.env.LOCALAPPDATA ?? '';
        candidates.push(path.join(local, 'Programs', 'Microsoft VS Code', 'Code.exe'));
        candidates.push('C:\\Program Files\\Microsoft VS Code\\Code.exe');
        candidates.push('C:\\Program Files (x86)\\Microsoft VS Code\\Code.exe');
    } else if (process.platform === 'darwin') {
        candidates.push('/Applications/Visual Studio Code.app/Contents/MacOS/Electron');
    } else {
        candidates.push('/usr/share/code/code', '/snap/code/current/usr/share/code/code');
    }
    const found = candidates.find((c) => c && fs.existsSync(c));
    if (!found) {
        throw new Error(`VS Code не найден (искал: ${candidates.join('; ')}). ` +
            'Укажите --vscode=<путь к исполняемому файлу> или переменную VSCODE_EXE.');
    }
    return found;
}

// ffmpeg: --ffmpeg=, FFMPEG, `ffmpeg-static` (devDependency — полная сборка
// с palettegen и GIF-муксером), системный из PATH. Урезанный ffmpeg из кэша
// Playwright не подходит: в нём нет palettegen и GIF-муксера.
function resolveFfmpeg(explicit) {
    if (explicit) return explicit;
    if (process.env.FFMPEG) return process.env.FFMPEG;
    try {
        const bundled = createRequire(import.meta.url)('ffmpeg-static');
        if (bundled && fs.existsSync(bundled)) return bundled;
    } catch {
        // ffmpeg-static не установлен — пробуем системный
    }
    const probe = spawnSync('ffmpeg', ['-version'], { stdio: 'ignore' });
    return probe.status === 0 ? 'ffmpeg' : null;
}

// Начало шкалы времени видео (мс epoch): Playwright пишет в webm creation_time,
// по нему видно, сколько секунд в начале файла занимает запуск VS Code.
function videoCreatedAt(ffmpeg, webm) {
    // ffmpeg без выходного файла печатает сведения о входе в stderr и выходит
    // с кодом 1 — это нормально, важен только разобранный вывод.
    const res = spawnSync(ffmpeg, ['-hide_banner', '-i', webm], { encoding: 'utf8' });
    const m = (res.stderr ?? '').match(/creation_time\s*:\s*(\S+)/);
    const ms = m ? Date.parse(m[1]) : NaN;
    return Number.isFinite(ms) ? ms : null;
}

// Диапазон полезной части записи (сек от начала файла): без запуска VS Code и
// без хвоста закрытия окна. `range` — метки сценария (ui.markStart/endMark,
// мс epoch); если их нет, видео берётся целиком.
function trimRange(ffmpeg, webm, range) {
    if (!range || !range.from || !range.to) return {};
    const createdAt = videoCreatedAt(ffmpeg, webm);
    if (createdAt === null) {
        log('  ⚠ в webm нет creation_time — GIF будет без обрезки');
        return {};
    }
    const from = Math.max(0, (range.from - createdAt) / 1000 - 0.15);
    const to = Math.max(from + 0.5, (range.to - createdAt) / 1000 + 0.4);
    return { from, duration: to - from };
}

// dither=none: в кадре плоские цвета редактора (текст, фон, подсветка), и
// дизеринг (по умолчанию sierra2_4a) только добавляет шум, который GIF
// сжимает заметно хуже — файл вырастает примерно вдвое.
function convertToGif(ffmpeg, webm, gif, { width, fps, colors = 96, from = 0, duration = null }) {
    const args = ['-hide_banner', '-loglevel', 'error', '-y'];
    if (from > 0.01) args.push('-ss', from.toFixed(3));
    args.push('-i', webm);
    if (duration) args.push('-t', duration.toFixed(3));
    args.push(
        '-vf', `fps=${fps},scale=${width}:-1:flags=lanczos,split[a][b];[a]palettegen=max_colors=${colors}[p];[b][p]paletteuse=dither=none`,
        gif,
    );
    const res = spawnSync(ffmpeg, args, { stdio: 'inherit' });
    if (res.status !== 0) throw new Error(`ffmpeg завершился с кодом ${res.status}`);
}

// ── рабочая папка и запуск VS Code ─────────────────────────────────────────

// Копия каталога демо без служебных скрытых файлов (`.recordings` и т.п.) и
// готовых GIF: в Explorer записываемого окна не должно быть ничего лишнего, а
// `openFile` (Ctrl+P по подстроке имени) иначе открыл бы gif вместо .tbsl —
// имена у них совпадают.
const DEMO_ARTIFACT = /\.(gif|webm|mp4)$/i;

function copyDemo(src, dst) {
    fs.mkdirSync(dst, { recursive: true });
    for (const entry of fs.readdirSync(src, { withFileTypes: true })) {
        if (entry.name.startsWith('.')) continue;
        if (DEMO_ARTIFACT.test(entry.name)) continue;
        const from = path.join(src, entry.name);
        const to = path.join(dst, entry.name);
        if (entry.isDirectory()) copyDemo(from, to);
        else fs.copyFileSync(from, to);
    }
}

// Копия docs/demo (или её подпапки) во временный каталог + правки исходного
// состояния: намеренные ошибки из файлов убираются, чтобы сценарий показывал,
// как ошибка появляется при наборе. `from` — строка или регулярка.
function prepareWorkspace(tmp, scenario) {
    const ws = path.join(tmp, 'workspace');
    copyDemo(path.join(demoDir, scenario.folder), ws);
    // Файлы, которые демо-проект берёт из репозитория (общий лаунчер
    // tools/onescript/smoke.os): в рабочей копии они лежат рядом с манифестом.
    for (const copy of scenario.copies ?? []) {
        fs.copyFileSync(path.join(repoRoot, copy.from), path.join(ws, copy.to));
    }
    for (const patch of scenario.patches) {
        const file = path.join(ws, patch.file);
        const text = fs.readFileSync(file, 'utf8');
        const found = patch.from instanceof RegExp ? patch.from.test(text) : text.includes(patch.from);
        if (!found) {
            throw new Error(`патч не применился: в ${patch.file} нет «${patch.from}»`);
        }
        fs.writeFileSync(file, text.replace(patch.from, patch.to));
    }
    return ws;
}

// Временный профиль VS Code отпускает не сразу (служебные процессы окна ещё
// завершаются), поэтому удаляем с повторами и не роняем из-за этого запись.
async function removeDir(dir) {
    for (let attempt = 0; attempt < 15; attempt++) {
        try {
            fs.rmSync(dir, { recursive: true, force: true });
            return true;
        } catch {
            await new Promise((resolve) => setTimeout(resolve, 600));
        }
    }
    return false;
}

// Боковая панель (Explorer) закрывается как пользователем — Ctrl+B: её
// состояние хранится в памяти воркспейса, настройкой оно не задаётся. Без
// боковой панели редактор занимает всю ширину кадра.
async function hideSidebar(page) {
    const hidden = () => page.evaluate(() => {
        const bar = document.querySelector('.monaco-workbench .part.sidebar');
        if (!bar) return true;
        const r = bar.getBoundingClientRect();
        return r.width === 0 || r.height === 0 || getComputedStyle(bar).display === 'none';
    });
    if (await hidden()) return;
    await page.keyboard.press('Control+B');
    const deadline = Date.now() + 5000;
    while (Date.now() < deadline) {
        if (await hidden()) return;
        await page.waitForTimeout(100);
    }
    log('  ⚠ боковая панель не закрылась (Ctrl+B) — она попадёт в кадр');
}

// Что из обвязки окна ещё видно: в кадре должны остаться только редактор и его
// вкладки. Список лишних частей — для предупреждения, если настройки
// оформления не применились в установленной версии VS Code.
async function frameParts(page) {
    return page.evaluate(() => {
        const parts = {
            titlebar: '.monaco-workbench .part.titlebar',
            activitybar: '.monaco-workbench .part.activitybar',
            sidebar: '.monaco-workbench .part.sidebar',
            panel: '.monaco-workbench .part.panel',
            auxbar: '.monaco-workbench .part.auxiliarybar',
        };
        const visible = [];
        for (const [name, selector] of Object.entries(parts)) {
            const r = document.querySelector(selector)?.getBoundingClientRect();
            if (r && r.width > 8 && r.height > 8) {
                visible.push(`${name} ${Math.round(r.width)}×${Math.round(r.height)}`);
            }
        }
        return visible;
    });
}

// Точка «парковки» указателя — пустой угол редактора (справа вверху): курсор
// не висит на коде и не вызывает подсказок, пока сценарий работает с
// клавиатурой.
async function parkPoint(page) {
    return page.evaluate(() => {
        const r = document.querySelector('.monaco-workbench .part.editor')?.getBoundingClientRect();
        if (!r) return { x: window.innerWidth - 28, y: 78 };
        return { x: Math.round(r.right - 26), y: Math.round(r.top + 64) };
    });
}

// Курсор, клик и нажатые сочетания клавиш поверх окна: Playwright пишет кадры
// страницы, системный указатель мыши в них не попадает. Оверлей живёт в
// shadow DOM (`pointer-events: none`) и слушает события, которые Playwright
// шлёт в страницу (mousemove/mousedown/keydown).
async function installDemoOverlay(page) {
    await page.evaluate(() => {
        if (document.getElementById('typedbsl-demo-overlay')) return;
        const host = document.createElement('div');
        host.id = 'typedbsl-demo-overlay';
        host.style.cssText = 'position:fixed;left:0;top:0;width:0;height:0;pointer-events:none;z-index:2147483647;';
        // Документ VS Code требует Trusted Types: innerHTML запрещён, поэтому
        // узлы собираются через createElement/createElementNS.
        const root = host.attachShadow({ mode: 'closed' });

        const style = document.createElement('style');
        style.textContent = `
            .cursor, .ripple, .hud { position: fixed; left: 0; top: 0; pointer-events: none; }
            .cursor { width: 20px; height: 32px; transform-origin: 0 0; filter: drop-shadow(0 2px 2px rgba(0, 0, 0, .65)); }
            .ripple {
                width: 46px; height: 46px; margin: -23px 0 0 -23px; border-radius: 50%;
                border: 2px solid rgba(255, 213, 79, .95); background: rgba(255, 213, 79, .22);
                opacity: 0; scale: .3;
            }
            .ripple.pulse { animation: demo-ripple .5s ease-out; }
            @keyframes demo-ripple { from { opacity: .95; scale: .3; } to { opacity: 0; scale: 1.25; } }
            .hud {
                left: auto; top: auto; right: 14px; bottom: 34px;
                padding: 5px 12px; border-radius: 8px;
                background: rgba(24, 24, 24, .9); border: 1px solid rgba(255, 213, 79, .6);
                color: #ffd54f; font: 600 14px/1.2 Consolas, "Courier New", monospace;
                opacity: 0; transition: opacity .18s ease;
            }
            .hud.visible { opacity: 1; }
        `;

        const ripple = document.createElement('div');
        ripple.className = 'ripple';
        const hud = document.createElement('div');
        hud.className = 'hud';

        const svgNs = 'http://www.w3.org/2000/svg';
        const cursor = document.createElementNS(svgNs, 'svg');
        cursor.setAttribute('class', 'cursor');
        cursor.setAttribute('viewBox', '0 0 12 19');
        const arrow = document.createElementNS(svgNs, 'path');
        arrow.setAttribute('d', 'M1 1v15l3.9-3.5 2.1 5.4 2.1-.8-2.1-5.4 4.6-.2z');
        arrow.setAttribute('fill', '#ffffff');
        arrow.setAttribute('stroke', '#151515');
        arrow.setAttribute('stroke-width', '1.1');
        arrow.setAttribute('stroke-linejoin', 'round');
        cursor.appendChild(arrow);

        root.append(style, ripple, cursor, hud);
        document.documentElement.appendChild(host);

        let hudTimer = 0;

        const place = (px, py) => { cursor.style.transform = `translate(${px}px, ${py}px)`; };
        window.addEventListener('mousemove', (e) => place(e.clientX, e.clientY), true);
        window.addEventListener('mousedown', (e) => {
            place(e.clientX, e.clientY);
            ripple.style.transform = `translate(${e.clientX}px, ${e.clientY}px)`;
            ripple.classList.remove('pulse');
            void ripple.offsetWidth; // перезапуск анимации
            ripple.classList.add('pulse');
        }, true);

        const MODIFIERS = new Set(['Control', 'Shift', 'Alt', 'Meta', 'OS', 'AltGraph', 'CapsLock', 'Dead']);
        const NAMES = {
            Escape: 'Esc', ArrowLeft: '←', ArrowRight: '→', ArrowUp: '↑', ArrowDown: '↓',
            Delete: 'Del', Backspace: 'Backspace', ' ': 'Space',
        };
        window.addEventListener('keydown', (e) => {
            if (MODIFIERS.has(e.key)) return;
            const mods = [];
            if (e.ctrlKey || e.metaKey) mods.push(e.metaKey ? 'Cmd' : 'Ctrl');
            if (e.altKey) mods.push('Alt');
            if (e.shiftKey) mods.push('Shift');
            // обычный набор текста (символ без модификаторов) не подсказываем
            if (!mods.length && e.key.length === 1) return;
            const key = NAMES[e.key] ?? (e.key.length === 1 ? e.key.toUpperCase() : e.key);
            hud.textContent = [...mods, key].join('+');
            hud.classList.add('visible');
            clearTimeout(hudTimer);
            hudTimer = setTimeout(() => hud.classList.remove('visible'), 1100);
        }, true);
    });
}

async function launchVscode(exe, workspace, tmp) {
    const userData = path.join(tmp, 'user-data');
    fs.mkdirSync(path.join(userData, 'User'), { recursive: true });
    fs.writeFileSync(path.join(userData, 'User', 'settings.json'), JSON.stringify(SETTINGS, null, 2));
    const extensionsDir = path.join(tmp, 'extensions');
    fs.mkdirSync(extensionsDir, { recursive: true });

    const app = await electron.launch({
        executablePath: exe,
        args: [
            `--extensionDevelopmentPath=${extDir}`,
            `--user-data-dir=${userData}`,
            `--extensions-dir=${extensionsDir}`,
            '--skip-welcome',
            '--skip-release-notes',
            '--disable-workspace-trust',
            '--disable-telemetry',
            '--new-window',
            workspace,
        ],
        // Размер кадра = размер окна. Без `size` Playwright берёт 800×600 и
        // вписывает в них окно целиком — текст в записи нечитаем.
        recordVideo: { dir: recordingsDir, size: WINDOW },
        timeout: 120_000,
    });
    const page = await app.firstWindow({ timeout: 120_000 });
    // Видео пишется с содержимого окна, поэтому размер — по контентной области.
    await app.evaluate(({ BrowserWindow }, size) => {
        BrowserWindow.getAllWindows()[0].setContentSize(size.width, size.height);
    }, WINDOW);
    await page.waitForSelector('.monaco-workbench', { timeout: 60_000 });
    await page.waitForTimeout(700);
    await hideSidebar(page);
    await page.waitForTimeout(400);
    await installDemoOverlay(page);
    // Указатель паркуется в пустом углу редактора до начала сценария: кадры
    // запуска VS Code всё равно обрезаются при сборке GIF.
    const park = await parkPoint(page);
    await page.mouse.move(park.x, park.y);
    await page.waitForTimeout(600);
    const surplus = await frameParts(page);
    if (surplus.length) log(`  ⚠ в кадре осталась обвязка окна: ${surplus.join(', ')}`);
    return { app, page, park };
}

// ── действия в окне ────────────────────────────────────────────────────────

function log(msg) {
    console.log(msg);
}

// Сценарий 1 (docs/demo/README.md): колонки и типы `ТаблицаЗначений<Record>`
// видны без аннотаций; ошибка типа появляется при наборе и уходит после правки.
async function scenario01(ui) {
    await ui.openFile('01-typed-value-table');
    await ui.waitForProblems(0);
    await ui.shot('opened');
    await ui.markStart();

    // 1. Заголовок Record'а — hover на имени в объявлении (как quick info на
    //    `interface` в TS/C#: только объявление, без разворота полей).
    ui.step('hover «Рекорд ДанныеОСтранахМира» → заголовок Record’а');
    const header = await ui.hover('ДанныеОСтранахМира', { within: 'Рекорд', hold: 2200 });
    ui.assert(header, 'Рекорд ДанныеОСтранахМира');
    ui.assertNot(header, 'Население: Число');
    await ui.shot('hover-record');

    // 2. Сигнатура функции — hover на имени в объявлении.
    ui.step('hover «Функция СобратьСтраны» → сигнатура');
    await ui.goToLine(16);
    const signature = await ui.hover('СобратьСтраны', { within: 'Функция', hold: 2200 });
    ui.assert(signature, 'СобратьСтраны(): ТаблицаЗначений<ДанныеОСтранахМира>');
    await ui.shot('hover-function');

    // 3. Тип ТЗ — hover на переменной.
    ui.step('hover «ТЗ = Новый ТаблицаЗначений<…>» → ТаблицаЗначений<ДанныеОСтранахМира>');
    await ui.goToLine(17);
    const table = await ui.hover('ТЗ', { within: 'Новый ТаблицаЗначений', hold: 2200 });
    ui.assert(table, 'ТаблицаЗначений<ДанныеОСтранахМира>');
    await ui.shot('hover-table');

    // 4. В `ПоказатьОшибку` (строка 34 в копии подготовлена пустой) набрать
    //    `Стр.` → completion колонок с типами.
    await ui.goToLine(34);
    await ui.press('End');
    ui.step('набор «Стр.» → completion колонок (Строка/Число)');
    await ui.type('Стр.');
    const columns = await ui.suggest();
    ui.assert(columns.join(' | '), 'Наименование', 'Столица', 'Население', 'Площадь', 'Число', 'Строка');
    await ui.shot('completion');
    await ui.wait(2200);
    await ui.press('Escape');

    // 5. Дописать `Население = "много";` → ошибка типа колонки.
    ui.step('набор «Население = "много";» → ошибка типа колонки');
    await ui.type('Население = "много";');
    ui.assert(await ui.text(), 'Стр.Население = "много";');
    await ui.waitForProblems(1);
    await ui.wait(800);
    await ui.shot('error');

    // 6. Hover на колонке в строке с ошибкой → тип поля.
    //    Диагностика висит на значении (`value.Span`), поэтому её текст
    //    показываем отдельным hover'ом на `"много"`.
    const badColumn = await ui.hover('Население', { within: 'много', hold: 2200 });
    ui.assert(badColumn, 'Число');
    await ui.shot('hover-error');

    ui.step('hover «"много"» → текст ошибки типа колонки');
    const badValue = await ui.hover('много', { within: 'Население', hold: 2800 });
    ui.assert(badValue, "Нельзя присвоить 'String' в поле 'Население' типа 'Number'");
    await ui.shot('hover-error-text');

    // 7. Заменить значение на число → ошибка исчезает.
    ui.step('замена «"много"» на «123000000» → ошибка исчезает');
    await ui.press('End');
    await ui.pressTimes('Shift+ArrowLeft', 8);
    await ui.type('123000000;');
    ui.assert(await ui.text(), 'Стр.Население = 123000000;');
    await ui.waitForProblems(0);
    await ui.wait(900);
    await ui.shot('fixed');

    // 8. Hover на той же колонке — тип поля без ошибки.
    const columnType = await ui.hover('Население', { within: '123000000', hold: 1800 });
    ui.assert(columnType, 'Число');
    ui.assertNot(columnType, 'Нельзя присвоить');
    await ui.shot('hover-fixed');
    await ui.wait(600);
}

// Сценарий 2 (docs/demo/README.md): `Выбор` сужает `Результат` до Record'а ветки
// и требует покрыть все альтернативы union.
async function scenario02(ui, ctx) {
    const file = '02-pattern-matching.tbsl';
    await ui.openFile('02-pattern-matching');
    await ui.waitForProblems(0);
    await ui.shot('opened');
    await ui.markStart();

    // 1. Hover на параметре-union: альтернативы по именам Record'ов, без
    //    разворота полей (схема поля — в completion после точки).
    ui.step('hover «Результат: Успех | Ошибка | Ожидание» → все альтернативы');
    const union = await ui.hover('Результат', { within: 'Функция Описание', hold: 2400 });
    ui.assert(union, 'Успех | Ошибка | Ожидание');
    ui.assertNot(union, 'Секунд');
    await ui.shot('hover-union');
    await ui.hideHover();

    // 1a. Hover на имени альтернативы в аннотации — заголовок объявления
    //     (как `interface Ошибка` в TS, а не само имя типа).
    ui.step('hover «Ошибка» в аннотации → «Рекорд Ошибка»');
    const altHeader = await ui.hover('Ошибка', { within: 'Функция Описание', hold: 1800 });
    ui.assert(altHeader, 'Рекорд Ошибка');
    ui.assertNot(altHeader, 'Код: Число');
    await ui.shot('hover-union-alternative');
    await ui.hideHover();

    // 2. В ветке `Когда Ошибка =>` курсор сразу после `Результат.` → completion
    //    только с полями `Ошибка`.
    ui.step('completion в ветке «Когда Ошибка => Результат.» → только Код/Текст');
    await ui.goToLine(14, ctx.columnAfter(file, 14, 'Результат.'));
    await ui.press('Control+Space');
    const fields = await ui.suggest();
    ui.assert(fields.join(' | '), 'Код', 'Число', 'Текст', 'Строка');
    ui.assertNot(fields.join(' | '), 'Данные', 'Секунд');
    await ui.shot('completion-narrowed');
    await ui.wait(2400);
    await ui.press('Escape');

    // 3. Удалить ветку `Когда Ожидание => …` → ошибка исчерпывающей проверки.
    ui.step('удаление ветки «Когда Ожидание => …» → ошибка исчерпывающей проверки');
    await ui.goToLine(15, 1);
    await ui.press('Control+Shift+K');
    await ui.waitForProblems(1);
    await ui.wait(800);
    await ui.shot('error');

    const exhaustive = await ui.hover('Выбор', { within: 'Возврат Выбор', hold: 3000 });
    ui.assert(exhaustive, 'Выбор без Иначе: не покрыты Ожидание{Секунд: Число}. Добавьте ветки или Иначе.');
    await ui.shot('hover-exhaustive');

    // 4. Ctrl+Z — ветка возвращается, ошибка уходит.
    ui.step('Ctrl+Z → ветка на месте, ошибок нет');
    await ui.hideHover();
    // Внимание: строка `Когда Ожидание => ...` есть и в комментарии шапки файла,
    // поэтому проверяем именно строку кода, а не подстроку во всём тексте.
    await ui.undoUntil((text) => text.split('\n')
        .some((l) => l.trimStart().startsWith('Когда Ожидание') && l.includes('Ждём')));
    await ui.waitForProblems(0);
    await ui.wait(1500);
    await ui.shot('restored');
}

// Сценарий 3 (docs/demo/README.md): навигация и рефакторинг через границу
// модуля (`Types.tbsl` ↔ `Report.tbsl`, проект из typedbsl.json).
async function scenario03(ui, ctx) {
    const report = 'Report.tbsl';
    const types = 'Types.tbsl';

    await ui.openFile('Report');
    await ui.waitForProblems(0);
    await ui.shot('report');
    await ui.markStart();

    // 1. F12 на типе параметра → объявление Record'а в Types.tbsl.
    ui.step('F12 на «Типы.ДанныеОСтранахМира» → объявление Record’а в Types.tbsl');
    await ui.goToLine(2, ctx.columnOf(report, 2, 'ДанныеОСтранахМира'));
    await ui.press('F12');
    await ui.waitForActiveTab('Types.tbsl');
    await ui.wait(1600);
    ui.assert(await ui.cursorText(), 'Ln 7');
    await ui.shot('definition-record');

    // 2. F12 на поле → поле объявления Record'а, а не функция `Типы.Столица`.
    ui.step('F12 на «Страна.Столица» → поле объявления (а не функция Типы.Столица)');
    await ui.goToLine(14, ctx.columnOf(types, 14, 'Столица'));
    await ui.press('F12');
    await ui.wait(1300);
    ui.assert(await ui.cursorText(), 'Ln 9');
    await ui.shot('definition-field');

    // 3. F2 на поле → переименование объявления и использования.
    ui.step('F2 на поле «Столица» → «СтолицаГосударства»');
    await ui.goToLine(9, ctx.columnOf(types, 9, 'Столица'));
    await ui.press('F2');
    await ui.renameBox();
    await ui.press('Control+A');
    await ui.insertText('СтолицаГосударства');
    await ui.wait(1300);
    await ui.shot('rename-field-preview');
    await ui.press('Enter');
    await ui.wait(900);
    ui.assert(await ui.text(), 'СтолицаГосударства: Строка,', 'Возврат Страна.СтолицаГосударства;');
    await ui.wait(1400);
    await ui.shot('rename-field-applied');
    await ui.undoUntil((t) => t.includes('Столица: Строка,') && !t.includes('СтолицаГосударства'));
    await ui.wait(700);

    // 4. F2 на имени Record'а → переименование в обоих модулях.
    ui.step('F2 на «ДанныеОСтранахМира» → «СтраныМира» (объявление, Типы и Report)');
    await ui.goToLine(7, ctx.columnOf(types, 7, 'ДанныеОСтранахМира'));
    await ui.press('F2');
    await ui.renameBox();
    await ui.press('Control+A');
    await ui.insertText('СтраныМира');
    await ui.wait(1300);
    await ui.shot('rename-record-preview');
    await ui.press('Enter');
    await ui.wait(900);
    ui.assert(await ui.text(), 'Рекорд СтраныМира(', 'Функция Столица(Страна: СтраныМира)');
    await ui.shot('rename-record-types');
    await ui.openFile('Report');
    ui.assert(await ui.text(), 'ОписаниеСтраны(Страна: Типы.СтраныМира)', 'Новый Типы.СтраныМира(');
    await ui.wait(1600);
    await ui.shot('rename-record-report');

    // 5. Shift+F12 на `Типы.Столица` → вызовы в Report.tbsl + объявление в Types.tbsl.
    ui.step('Shift+F12 на «Типы.Столица» → вызовы в Report.tbsl + объявление в Types.tbsl');
    await ui.goToLine(3, ctx.columnOf(report, 3, 'Столица'));
    await ui.press('Shift+F12');
    const peek = await ui.peekText();
    ui.assert(peek, 'Report.tbsl', 'Types.tbsl', 'Столица');
    await ui.shot('references');
    await ui.wait(2200);
    await ui.press('Escape');
    await ui.wait(500);

    // 6. CodeLens «1 использование» — над объявлениями в обоих модулях.
    ui.step('CodeLens «1 использование» над «Функция ОписаниеСтраны» (Report) и «Рекорд СтраныМира» (Types)');
    await ui.goToLine(3);
    ui.assert((await ui.codelens()).join(' | '), '1 использование');
    await ui.wait(1700);
    await ui.shot('codelens-report');
    await ui.openFile('Types');
    ui.assert((await ui.codelens()).join(' | '), '1 использование');
    await ui.wait(1700);
    await ui.shot('codelens-types');

    // 7. Ctrl+T → символы рабочей области (после переименования — «СтраныМира»).
    ui.step('Ctrl+T → «Ст» → символы рабочей области из обоих модулей');
    await ui.press('Control+T');
    await ui.wait(300);
    await ui.insertText('Ст');
    const symbols = await ui.quickInputRows();
    ui.assert(symbols.join(' | '), 'СтраныМира', 'Столица', 'ОписаниеСтраны');
    await ui.shot('workspace-symbols');
    await ui.wait(2200);
    await ui.press('Escape');
    await ui.wait(400);
}

// Сценарий 4 (docs/demo/README.md): Test Explorer — дерево «набор → кейсы» из
// LSP (`typedbsl/tests/list`), прогон через LSP (`typedbsl/tests/run`: та же
// компиляция проекта с фреймворком и тот же oscript, что у `typedbsl test`),
// вердикты в дереве и вывод раннера в панели Test Results.
async function scenario04(ui) {
    await ui.openFile('ТестыСкидки');
    await ui.waitForProblems(0);
    await ui.shot('tests-source');
    await ui.markStart();

    // 1. Панель Testing: набор и кейсы (LSP разбирает AST наборов, без компиляции).
    ui.step('Ctrl+Shift+P → «Testing: Focus on Test Explorer View» → набор «Скидки» из LSP');
    await ui.openTestingView();
    await ui.waitTestingRows(
        (rows) => rows.some((r) => r.text.includes('Скидки: расчёт скидки')),
        { describe: 'набор «Скидки» в дереве Testing' });
    await ui.wait(900);
    await ui.shot('testing-tree');

    // 2. Раскрыть набор: три кейса, вердиктов ещё нет.
    ui.step('Раскрыть набор → 3 кейса «Not yet run»');
    await ui.clickTestingRow('Скидки: расчёт скидки');
    await ui.press('ArrowRight');
    const cases = await ui.waitTestingRows(
        (rows) => rows.length >= 4 && rows.every((r) => r.aria.includes('Not yet run')),
        { describe: 'три кейса набора в дереве' });
    ui.assert(cases.map((r) => r.name).join(' | '),
        'Крупная сумма — 10%', 'Мелкая сумма — без скидки', 'Порог: 999 — ещё без скидки');
    await ui.wait(700);
    await ui.shot('testing-cases');

    // 3. Run Tests: компиляция проекта с фреймворком и прогон в OneScript.
    ui.step('Run Tests → прогон набора через LSP: 2 passed, 1 failed, вывод раннера в Test Results');
    await ui.clickTestingRunAll();
    const results = await ui.waitTestingRows(
        (rows) => rows.some((r) => r.passed) && rows.some((r) => r.failed),
        { timeout: 120_000, describe: 'вердикты кейсов (passed/failed)' });
    const verdicts = results.map((r) => `${r.name}:${r.passed ? 'passed' : r.failed ? 'failed' : '?'}`);
    ui.assert(verdicts.join(' | '),
        'Крупная сумма — 10%:passed',
        'Мелкая сумма — без скидки:passed',
        'Порог: 999 — ещё без скидки:failed');
    ui.assert(await ui.panelText(),
        'FAIL Порог: 999 — ещё без скидки', 'ожидается 100, получено 0', 'Кейсов: 3, провалов: 1');
    await ui.wait(2200);
    await ui.shot('testing-results');

    // 4. Двойной клик по кейсу → исходник на строке кейса.
    ui.step('Двойной клик по кейсу → ТестыСкидки.tbsl на строке кейса');
    await ui.openTestingCase('Крупная сумма — 10%');
    ui.assert(await ui.cursorText(), 'Ln 9,');
    await ui.wait(1600);
    await ui.shot('testing-go-to-case');

    // 5. Run одного кейса: иконка «Run Test» появляется при наведении на строку.
    ui.step('Навести на «Мелкая сумма — без скидки» → Run Test → прогон только этого кейса');
    await ui.clickTestingRun('Мелкая сумма — без скидки');
    await ui.waitFor(async () => (await ui.panelText()).includes('Кейсов: 1, провалов: 0'),
        { timeout: 120_000, describe: 'прогон одного кейса («Кейсов: 1, провалов: 0»)' });
    ui.assert(await ui.panelText(), 'Мелкая сумма — без скидки');
    await ui.wait(2000);
    await ui.shot('testing-single-case');
}

// Сценарий 5 (docs/demo/README.md): быстрые исправления линтера (лампочка
// Ctrl+.) и документация из bsldoc в подсказке. Каждое исправление — это
// `textDocument/codeAction` от сервера: правка посчитана по AST и привязана к
// конкретной диагностике, поэтому после неё замечание линтера исчезает.
async function scenario05(ui, ctx) {
    const file = '05-quick-fix.tbsl';
    await ui.openFile('05-quick-fix');
    await ui.waitForProblems(0, { warnings: 3 });
    await ui.shot('opened');
    await ui.markStart();

    // 1. Hover на экспортной функции: сигнатура и описание из bsldoc.
    ui.step('hover «СкидкаПоСумме» → сигнатура и описание из bsldoc');
    const docs = await ui.hover('СкидкаПоСумме', { within: 'Функция', hold: 3200 });
    ui.assert(docs, 'Считает скидку по сумме заказа', 'Параметры:', 'Сумма (Число) — сумма заказа', 'Возвращает:');
    await ui.shot('hover-docs');
    await ui.hideHover();

    // 2. Yoda-условие: Ctrl+. на `5 < Сумма` → поменять операнды местами.
    ui.step('Ctrl+. на «5 < Сумма» → «Поменять операнды местами»');
    await ui.goToLine(20, ctx.columnOf(file, 20, '5 < Сумма'));
    await ui.press('Control+.');
    const yoda = await ui.codeActions();
    ui.assert(yoda.join(' | '), 'Поменять операнды местами');
    await ui.wait(900);
    await ui.shot('quickfix-yoda');
    await ui.press('Enter');
    ui.assert(await ui.text(), 'Если Сумма > 5 И СкидкаЕсть = Истина Тогда');
    await ui.waitForProblems(0, { warnings: 2 });
    await ui.wait(600);

    // 3. Сравнение с булевым литералом.
    ui.step('Ctrl+. на «СкидкаЕсть = Истина» → «Упростить сравнение с \'Истина\'»');
    await ui.goToLine(20, ctx.columnOf(file, 20, 'СкидкаЕсть = Истина'));
    await ui.press('Control+.');
    const bool = await ui.codeActions();
    ui.assert(bool.join(' | '), "Упростить сравнение с 'Истина'");
    await ui.wait(900);
    await ui.shot('quickfix-boolean');
    await ui.press('Enter');
    ui.assert(await ui.text(), 'Если Сумма > 5 И СкидкаЕсть Тогда');
    await ui.waitForProblems(0, { warnings: 1 });
    await ui.wait(600);

    // 4. Присваивание самому себе: удалить строку целиком.
    ui.step('Ctrl+. на «Итог = Итог» → «Удалить присваивание \'Итог = Итог\'»');
    await ui.goToLine(19, ctx.columnOf(file, 19, 'Итог = Итог'));
    await ui.press('Control+.');
    const selfAssign = await ui.codeActions();
    ui.assert(selfAssign.join(' | '), "Удалить присваивание 'Итог = Итог'");
    await ui.wait(900);
    await ui.shot('quickfix-self-assign');
    await ui.press('Enter');
    ui.assert(await ui.text(), 'Итог: Число = 0;', 'Возврат Итог;');
    ui.assertNot(await ui.text(), 'Итог = Итог;');
    await ui.waitForProblems(0, { warnings: 0 });
    await ui.wait(2200);
    await ui.shot('fixed');
}

// Сценарий 6 (docs/demo/README.md): панель «TypedBSL: Проект» (проект →
// модули → Records, данные — запрос `typedbsl/projects/list` по уже
// загруженному проекту) и «показать сгенерированный BSL» рядом с исходником
// (запрос `typedbsl/compile` — тот же ProjectPipeline, что у CLI).
async function scenario06(ui) {
    await ui.openFile('Страны');
    await ui.waitForProblems(0);
    await ui.shot('opened');
    await ui.markStart();

    // 1. Панель «TypedBSL: Проект»: проект, группа «Модули», модули с видом.
    ui.step('Ctrl+Shift+P → «View: Show TypedBSL» → дерево: модули и Рекорды');
    await ui.paletteRun('Show TypedBSL', 'TypedBSL');
    await ui.waitFor(
        async () => (await ui.sidebarRows()).length > 0,
        { timeout: 25_000, describe: 'дерево проекта в боковой панели' });
    // Корневой узел (проект) приходит свёрнутым — раскрываем стрелкой.
    await ui.expandFirstSidebarRow();
    await ui.waitFor(
        async () => (await ui.sidebarRows()).some((r) => r.includes('Модули (2)')),
        { timeout: 20_000, describe: 'группа «Модули (2)» в дереве' });
    ui.assert((await ui.sidebarRows()).join(' | '), 'Страны', 'Модули (2)', 'server-common', 'Отчет');
    await ui.wait(900);
    await ui.shot('project-tree');

    // 2. Раскрыть модуль «Страны» → Record «Страна» → клик открывает объявление.
    ui.step('раскрыть модуль «Страны» → Record «Страна» → клик открывает объявление');
    await ui.expandSidebarRow('Страны', 'server-common');
    await ui.waitFor(
        async () => (await ui.sidebarRows()).some((r) => r.includes('Рекорд')),
        { timeout: 10_000, describe: 'узел Record’а в дереве' });
    await ui.wait(700);
    await ui.shot('record-node');
    await ui.clickSidebarRow('Страна', 'Рекорд');
    ui.assert(await ui.cursorText(), 'Ln 6,');
    await ui.wait(1600);
    await ui.shot('go-to-record');

    // 3. «TypedBSL: показать сгенерированный BSL» → `Страны.bsl` рядом.
    // Панель уже показали — закрываем её (Ctrl+B), чтобы исходнику и превью
    // досталось по половине окна.
    ui.step('Ctrl+Shift+P → «TypedBSL: показать сгенерированный BSL» → `Страны.bsl` рядом');
    await ui.press('Control+B');
    await ui.wait(700);
    await ui.paletteRun('TypedBSL: показать', 'сгенерированный BSL');
    await ui.wait(1500);
    const toasts = await ui.notifications();
    if (toasts.length) throw new Error(`уведомления после команды: ${toasts.join(' | ')}`);
    await ui.waitForActiveTab('Страны.bsl');
    await ui.waitFor(
        async () => (await ui.text()).includes('__typedbsl_map_0'),
        { timeout: 20_000, describe: 'сгенерированный BSL в превью' });
    ui.assert(await ui.text(), '__typedbsl_filter_1', 'Сгенерированные помощники');
    await ui.wait(1800);
    await ui.shot('generated-bsl');
    await ui.wait(2600);
}

// ── сценарии: файлы, исходные правки, GIF ─────────────────────────────────

const SCENARIOS = [
    {
        id: '01',
        title: 'ТаблицаЗначений<Record>: схема, completion, ошибка типа',
        gif: '01-typed-value-table.gif',
        folder: '',
        // Намеренная ошибка из файла убирается (строка остаётся пустой с
        // отступом): сценарий показывает, как ошибка появляется при наборе.
        patches: [{ file: '01-typed-value-table.tbsl', from: /^    Стр\.Население = "много".*$/m, to: '    ' }],
        run: scenario01,
    },
    {
        id: '02',
        title: 'Выбор: сужение union и исчерпывающая проверка',
        gif: '02-pattern-matching.gif',
        folder: '',
        patches: [],
        run: scenario02,
    },
    {
        id: '03',
        title: 'Навигация и рефакторинг через границу модуля',
        gif: '03-navigation.gif',
        folder: '03-navigation',
        patches: [{ file: 'Report.tbsl', from: /^.*Страна\.Плошадь.*$/m, to: '    Сообщить(Страна.Площадь);' }],
        run: scenario03,
    },
    {
        id: '04',
        title: 'Test Explorer: дерево кейсов, прогон и вердикты',
        gif: '04-test-explorer.gif',
        folder: '04-test-explorer',
        // Лаунчер из репозитория кладётся рядом с манифестом: демо-проект
        // ссылается на него из своего каталога.
        copies: [{ from: 'tools/onescript/smoke.os', to: 'smoke.os' }],
        patches: [{
            file: 'typedbsl.json',
            from: '"../../../tools/onescript/smoke.os"',
            to: '"smoke.os"',
        }],
        run: scenario04,
    },
    {
        id: '05',
        title: 'Quick Fix: быстрые исправления линтера и bsldoc в подсказке',
        gif: '05-quick-fix.gif',
        folder: '',
        patches: [],
        run: scenario05,
    },
    {
        id: '06',
        title: 'Панель «Проект» и сгенерированный BSL рядом с исходником',
        gif: '06-generated-bsl.gif',
        folder: '06-generated-bsl',
        patches: [],
        run: scenario06,
    },
];

// Помощники для вычисления позиций курсора по исходникам рабочей копии.
function createCtx(ws) {
    const cache = new Map();
    const linesOf = (file) => {
        if (!cache.has(file)) {
            cache.set(file, fs.readFileSync(path.join(ws, file), 'utf8').split(/\r?\n/));
        }
        return cache.get(file);
    };
    return {
        // 1-based колонка первого символа `text` в строке `line` (1-based).
        columnOf(file, line, text, occurrence = 1) {
            const src = linesOf(file)[line - 1] ?? '';
            let idx = -1;
            for (let i = 0; i < occurrence; i++) {
                idx = src.indexOf(text, idx + 1);
                if (idx < 0) throw new Error(`в ${file}:${line} нет вхождения №${occurrence} «${text}»`);
            }
            return idx + 1;
        },
        // 1-based колонка сразу после `text` (позиция курсора).
        columnAfter(file, line, text) {
            return this.columnOf(file, line, text) + text.length;
        },
    };
}

// ── main ───────────────────────────────────────────────────────────────────

async function main() {
    const opts = parseArgs(process.argv.slice(2));
    const exe = resolveVscode(opts.vscode);
    const ffmpeg = opts.gif ? resolveFfmpeg(opts.ffmpeg) : null;
    if (opts.gif && !ffmpeg) {
        log('⚠ ffmpeg не найден — GIF не соберутся, останутся только .webm ' +
            '(поставьте: npx playwright install ffmpeg, либо --ffmpeg=<путь>)');
    }
    fs.mkdirSync(recordingsDir, { recursive: true });

    const selected = SCENARIOS.filter((s) =>
        !opts.only.length || opts.only.some((o) => o === s.id || o === s.gif || o === s.id + '.gif'));
    if (!selected.length) {
        throw new Error(`под фильтр «${opts.only.join(' ')}» ничего нет; ` +
            `сценарии: ${SCENARIOS.map((s) => s.id).join(', ')}`);
    }
    log(`VS Code:    ${exe}`);
    log(`Расширение: ${extDir}`);
    log(`Демо:       ${demoDir}`);

    let failed = 0;
    for (const scenario of selected) {
        const t0 = Date.now();
        log(`\n=== Сценарий ${scenario.id} — ${scenario.title} ===`);
        const tmp = fs.mkdtempSync(path.join(os.tmpdir(), `typedbsl-demo-${scenario.id}-`));
        const webm = path.join(recordingsDir, `${scenario.id}.webm`);
        let app = null;
        let video = null;
        let error = null;
        let ws = null;
        let ui = null;

        try {
            ws = prepareWorkspace(tmp, scenario);
            const launched = await launchVscode(exe, ws, tmp);
            app = launched.app;
            video = launched.page.video();
            ui = createUi(launched.page, { app, debug: opts.debug, tag: scenario.id, park: launched.park });
            try {
                await scenario.run(ui, createCtx(ws));
                ui.endMark();
            } catch (e) {
                error = e;
                await ui.shot('FAILED').catch(() => {});
            }
        } catch (e) {
            error = error ?? e;
        } finally {
            if (app) await app.close().catch(() => {});
            if (video) {
                const src = await video.path().catch(() => null);
                await video.saveAs(webm).catch((e) => log(`видео не сохранилось: ${e.message}`));
                // Playwright пишет видео под сгенерированным именем — убираем копию.
                if (src && path.resolve(src) !== path.resolve(webm)) fs.rmSync(src, { force: true });
            }
            if (!opts.keep) {
                if (!(await removeDir(tmp))) log(`  ⚠ временный профиль не удалился: ${tmp}`);
            } else {
                log(`  временный профиль оставлен: ${tmp}`);
            }
        }

        const secs = ((Date.now() - t0) / 1000).toFixed(1);
        if (error) {
            failed += 1;
            log(`✗ сценарий ${scenario.id} упал (${secs} с): ${error.message}`);
            if (fs.existsSync(webm)) log(`  видео для разбора: ${webm}`);
            continue;
        }
        log(`✓ сценарий ${scenario.id} прошёл (${secs} с), видео: ${webm}`);

        if (opts.gif && ffmpeg) {
            const gif = path.join(demoDir, scenario.gif);
            // Запуск VS Code и закрытие окна в GIF не попадают: берём только
            // отрезок между метками сценария (ui.markStart/endMark).
            const trim = trimRange(ffmpeg, webm, ui?.videoRange);
            convertToGif(ffmpeg, webm, gif, { width: opts.gifWidth ?? 720, fps: opts.gifFps ?? 8, ...trim });
            const mb = fs.statSync(gif).size / 1024 / 1024;
            log(`  GIF: ${gif} (${mb.toFixed(2)} МБ)`);
            if (mb > 5) log('  ⚠ больше 5 МБ — уменьшите --gif-width или --gif-fps');
        }
    }

    if (failed) {
        log(`\n✗ не прошло сценариев: ${failed}`);
        process.exitCode = 1;
    } else {
        log('\n✓ все сценарии записаны');
    }
}

main().catch((e) => {
    console.error(e?.stack ?? e);
    process.exitCode = 1;
});




function createUi(page, { app, debug, tag, park }) {
    let shotN = 0;

    const wait = (ms) => page.waitForTimeout(ms);

    // Куда убирается указатель, пока сценарий работает с клавиатурой.
    const parkPos = park ?? { x: 900, y: 80 };
    let pointer = { ...parkPos };

    // Границы полезной части записи (мс epoch): от них считается обрезка video
    // при сборке GIF (trimRange). markStart вызывается, когда на экране уже
    // нужное состояние (файл открыт), и добавляет паузу, чтобы зритель успел
    // прочитать первый кадр.
    let videoFrom = null;
    let videoTo = null;

    async function markStart(leadIn = 800) {
        const t0 = Date.now();
        await wait(leadIn);
        videoFrom = t0;
    }

    function endMark() {
        videoTo = Date.now();
    }

    // Плавное перемещение указателя: Playwright двигает мышь мгновенно, а в
    // 12-fps GIF это выглядело бы прыжком из точки в точку. Идём по кривой
    // ~0.3 с — в записи видно, откуда и куда едет курсор.
    async function glideTo(x, y, duration = 320) {
        const from = { ...pointer };
        const steps = Math.max(8, Math.round(duration / 24));
        const pause = Math.max(8, Math.round(duration / steps));
        for (let i = 1; i <= steps; i++) {
            const t = i / steps;
            const k = t < 0.5 ? 4 * t * t * t : 1 - Math.pow(-2 * t + 2, 3) / 2;
            await page.mouse.move(from.x + (x - from.x) * k, from.y + (y - from.y) * k);
            await wait(pause);
        }
        pointer = { x, y };
    }

    // Hover в VS Code показывается только у активного окна (`document.hasFocus()`),
    // а запущенный из скрипта экземпляр может оказаться не на переднем плане.
    async function ensureWindowFocus() {
        if (await page.evaluate(() => document.hasFocus())) return;
        await page.bringToFront().catch(() => {});
        await app.evaluate(({ BrowserWindow }) => {
            const win = BrowserWindow.getAllWindows()[0];
            win.show();
            win.focus();
            win.moveTop();
        }).catch(() => {});
        await wait(250);
        if (!(await page.evaluate(() => document.hasFocus()))) {
            // последний резерв: клик по активной вкладке возвращает фокус редактору
            const tab = page.locator('.tab.active').first();
            const box = await tab.boundingBox().catch(() => null);
            await tab.click({ timeout: 3000 }).catch(() => {});
            if (box) pointer = { x: box.x + box.width / 2, y: box.y + box.height / 2 };
            await wait(250);
        }
    }

    const norm = (s) => (s ?? '').replace(/\u00a0/g, ' ').trim();

    async function shot(name) {
        if (!debug) return;
        fs.mkdirSync(debugDir, { recursive: true });
        shotN += 1;
        await page.screenshot({ path: path.join(debugDir, `${tag}-${String(shotN).padStart(2, '0')}-${name}.png`) });
    }

    function step(msg) {
        log(`   ▸ ${msg}`);
    }

    function assert(actual, ...needles) {
        for (const needle of needles) {
            if (!actual.includes(needle)) {
                throw new Error(`ожидалось «${needle}»\n   в: ${JSON.stringify(actual)}`);
            }
        }
    }

    function assertNot(actual, ...needles) {
        for (const needle of needles) {
            if (actual.includes(needle)) {
                throw new Error(`не ожидалось «${needle}»\n   в: ${JSON.stringify(actual)}`);
            }
        }
    }

    const press = async (key) => {
        await page.keyboard.press(key);
        await wait(60);
    };

    async function pressTimes(key, times) {
        for (let i = 0; i < times; i++) await page.keyboard.press(key);
        await wait(60);
    }

    const type = async (text, delay = 55) => {
        await page.keyboard.type(text, { delay });
    };

    const insertText = async (text) => {
        await page.keyboard.insertText(text);
    };

    // Текст видимых строк редактора (без DOM-обвязки Monaco).
    async function text() {
        return page.evaluate(() => [...document.querySelectorAll('.monaco-editor .view-line')]
            .map((l) => (l.textContent ?? '').replace(/\u00a0/g, ' '))
            .join('\n'));
    }

    // Позиция курсора из статус-бара (`Ln 9, Col 5`).
    async function cursorText() {
        return page.evaluate(() => {
            for (const item of document.querySelectorAll('.statusbar-item')) {
                const label = (item.getAttribute('aria-label') ?? '') + ' ' + (item.textContent ?? '');
                const m = label.match(/Ln\s+\d+,\s*Col\s+\d+/);
                if (m) return m[0].replace(/\s+/g, ' ');
            }
            return '';
        });
    }

    async function waitForActiveTab(name) {
        await page.locator('.tab.active').filter({ hasText: name }).first()
            .waitFor({ state: 'visible', timeout: 20_000 });
        await wait(500);
    }

    // Открыть файл через Ctrl+P (как пользователь), дождаться его вкладки.
    // Enter в quick open иногда «проглатывается», пока список результатов
    // обновляется, поэтому: ждём строку файла, повторяем Enter, а в крайнем
    // случае кликаем по строке.
    async function openFile(name) {
        await page.keyboard.press('Control+P');
        await page.locator('.quick-input-widget:visible').first().waitFor({ state: 'visible', timeout: 10_000 });
        await wait(250);
        await page.keyboard.insertText(name);

        const rowSelector = '.quick-input-widget .monaco-list-row';
        const hasRow = () => page.evaluate(({ rowSelector, name }) =>
            [...document.querySelectorAll(rowSelector)].some((r) => (r.textContent ?? '').includes(name)),
            { rowSelector, name });
        const deadline = Date.now() + 12_000;
        while (Date.now() < deadline && !(await hasRow())) await wait(150);
        await wait(500);

        const tab = page.locator('.tab.active').filter({ hasText: name }).first();
        for (let attempt = 0; attempt < 4; attempt++) {
            if (await tab.isVisible().catch(() => false)) break;
            if (attempt < 3) {
                await page.keyboard.press('Enter');
            } else {
                const row = page.locator(rowSelector).filter({ hasText: name }).first();
                await row.click({ timeout: 5000 }).catch(() => {});
            }
            await wait(900);
        }
        await tab.waitFor({ state: 'visible', timeout: 20_000 });
        await wait(500);
        await page.locator('.monaco-editor .view-line').first().waitFor({ state: 'visible', timeout: 15_000 });
        // CodeLens приходит от сервера чуть позже текста и сдвигает строки вниз:
        // ждём его, иначе в записи текст «прыгает» (а координаты токенов устаревают).
        await page.locator('.codelens-decoration').first()
            .waitFor({ state: 'visible', timeout: 1500 }).catch(() => {});
        await wait(400);
    }

    // Переход к строке/колонке (Ctrl+G, формат `строка:колонка`). В поле быстрого
    // ввода уже стоит префикс `:` (его нельзя затирать Ctrl+A — ввод станет
    // невалидным), поэтому просто дописываем `строка:колонка`. Результат сверяем
    // со статус-баром: нажатие иногда «проглатывается» — тогда повторяем.
    async function goToLine(line, column = 1) {
        for (let attempt = 0; attempt < 3; attempt++) {
            await page.keyboard.press('Control+G');
            await page.locator('.quick-input-widget:visible').first().waitFor({ state: 'visible', timeout: 5_000 });
            await wait(150);
            await page.keyboard.insertText(`${line}:${column}`);
            await wait(200);
            await page.keyboard.press('Enter');
            await wait(350);
            if ((await cursorText()).startsWith(`Ln ${line},`)) {
                await wait(200);
                return;
            }
            await page.keyboard.press('Escape');
            await wait(200);
        }
        await shot(`goto-${line}-failed`);
        throw new Error(`переход к строке ${line} не сработал (статус-бар: «${await cursorText()}»)`);
    }

    // Экранные координаты токена `text` (первое вхождение; `within` сужает
    // поиск до строки, содержащей подстроку). Строки Monaco подсвечены
    // вложенными `span`, поэтому координаты считаем по текстовым узлам: rect
    // внешнего span — это вся строка, и hover попадал бы мимо токена.
    async function locateToken(text, { within } = {}) {
        const box = await page.evaluate(({ text, within }) => {
            const norm = (s) => (s ?? '').replace(/\u00a0/g, ' ');
            // Сквозной текст строки и смещения её текстовых узлов в нём.
            const flatten = (line) => {
                const nodes = [];
                let acc = '';
                const walker = document.createTreeWalker(line, NodeFilter.SHOW_TEXT);
                for (let n = walker.nextNode(); n; n = walker.nextNode()) {
                    const t = norm(n.textContent);
                    nodes.push({ n, start: acc.length, len: t.length });
                    acc += t;
                }
                return { nodes, text: acc };
            };
            const rectOf = ({ nodes }, from, len) => {
                const to = from + len;
                const a = nodes.find((x) => from >= x.start && from < x.start + x.len);
                const b = nodes.find((x) => to > x.start && to <= x.start + x.len);
                if (!a || !b) return null;
                const range = document.createRange();
                range.setStart(a.n, from - a.start);
                range.setEnd(b.n, to - b.start);
                const r = range.getBoundingClientRect();
                return r.width > 0 && r.height > 0 ? r : null;
            };
            for (const line of document.querySelectorAll('.monaco-editor .view-line')) {
                const lineText = norm(line.textContent);
                if (lineText.trimStart().startsWith('//')) continue; // в комментариях демо-файлы цитируют тот же код
                if (!lineText.includes(text)) continue;
                if (within && !lineText.includes(within)) continue;
                const flat = flatten(line);
                const idx = flat.text.indexOf(text);
                const rect = idx >= 0 ? rectOf(flat, idx, text.length) : null;
                if (!rect) continue;
                return { x: rect.x + rect.width / 2, y: rect.y + rect.height / 2, lineText };
            }
            return null;
        }, { text, within });
        if (!box) {
            throw new Error(`не нашёл на экране «${text}»${within ? ` в строке с «${within}»` : ''} — ` +
                'нужно сначала прокрутить к строке (goToLine)');
        }
        return box;
    }

    // Увести мышь с кода (в пустой угол редактора) и закрыть подсказку, если
    // она осталась.
    async function hideHover() {
        await glideTo(parkPos.x, parkPos.y, 260);
        await wait(220);
        if (await page.locator('.monaco-hover:visible').count()) {
            await page.keyboard.press('Escape');
            await wait(180);
        }
    }

    // Навести мышь на токен и вернуть текст подсказки (hover через LSP).
    // CodeLens и диагностики приходят от сервера чуть позже текста и сдвигают
    // строки вниз, поэтому после подведения мыши сверяем, что токен всё ещё под
    // курсором, и при сдвиге доводим мышь заново.
    async function hover(text, { within, hold = 0, timeout = 25_000 } = {}) {
        await ensureWindowFocus();
        await hideHover();
        const badge = page.locator('.monaco-hover:visible').first();
        for (let attempt = 0; attempt < 5; attempt++) {
            const box = await locateToken(text, { within });
            if (debug) log(`   · hover[${attempt}] «${text}» → (${Math.round(box.x)},${Math.round(box.y)}) ` +
                `в строке «${box.lineText.trim().slice(0, 40)}»`);
            await glideTo(box.x, box.y, 260);
            try {
                await badge.waitFor({ state: 'visible', timeout: attempt < 4 ? 2500 : timeout });
            } catch {
                continue; // строки могли сдвинуться — пересчитаем позицию токена
            }
            await wait(450);
            const content = norm(await badge.innerText());
            if (debug) log(`     подсказка: «${content.slice(0, 70)}»`);
            if (hold) await wait(hold);
            return content;
        }
        const state = await page.evaluate(() => ({
            focused: document.hasFocus(),
            hovers: document.querySelectorAll('.monaco-hover').length,
        }));
        throw new Error(`подсказка не появилась на «${text}» ` +
            `(фокус окна: ${state.focused}, узлов .monaco-hover: ${state.hovers})`);
    }

    // Элементы списка completion (показ виджета — по триггеру `.` или Ctrl+Space).
    async function suggest({ timeout = 10_000 } = {}) {
        await ensureWindowFocus();
        await page.locator('.suggest-widget:visible').first().waitFor({ state: 'visible', timeout });
        await wait(600);
        return page.evaluate(() => [...document.querySelectorAll('.suggest-widget')]
            .flatMap((w) => [...w.querySelectorAll('.monaco-list-row')])
            .map((row) => (row.textContent ?? '').replace(/\u00a0/g, ' ').replace(/\s+/g, ' ').trim()));
    }

    // Счётчики ошибок/предупреждений из статус-бара (иконки ⊗/⚠).
    async function problems() {
        return page.evaluate(() => {
            const item = [...document.querySelectorAll('.statusbar-item')]
                .find((i) => i.querySelector('.codicon-error'));
            if (!item) return { errors: -1, warnings: -1, label: null };
            const label = (item.getAttribute('aria-label') ?? '').trim();
            const nums = (item.textContent ?? '').match(/\d+/g) ?? [];
            const err = label.match(/(\d+)\s+Error/);
            const warn = label.match(/(\d+)\s+Warning/);
            const clean = /No [Pp]roblems/.test(label);
            return {
                errors: clean ? 0 : err ? Number(err[1]) : Number(nums[0] ?? 0),
                warnings: clean ? 0 : warn ? Number(warn[1]) : Number(nums[1] ?? 0),
                label,
            };
        });
    }

    // `warnings` — ждать ещё и точное число предупреждений (lint-диагностики
    // линтера приходят как Warning: сценарий 05 считает по ним исчезновение
    // замечаний после Quick Fix).
    async function waitForProblems(expected, { timeout = 25_000, warnings = null } = {}) {
        const deadline = Date.now() + timeout;
        let last = null;
        while (Date.now() < deadline) {
            last = await problems();
            if (last.errors === expected && (warnings === null || last.warnings === warnings)) return last;
            await wait(200);
        }
        throw new Error(`диагностика не сошлась: ждали ошибок ${expected}` +
            `${warnings === null ? '' : ` и предупреждений ${warnings}`}, ` +
            `в статус-баре ${JSON.stringify(last)}`);
    }

    // Текст врезки References (Shift+F12).
    async function peekText({ timeout = 20_000 } = {}) {
        const widget = page.locator('.peekview-widget, .reference-zone-widget').first();
        await widget.waitFor({ state: 'visible', timeout });
        await wait(900);
        return norm(await widget.innerText());
    }

    // ── Test Explorer (панель Testing) ────────────────────────────────────

    // Открыть Testing view из палитры команд (Ctrl+Shift+P → «Testing: Focus on
    // Test Explorer View»): как пользователь, не через служебные команды.
    async function openTestingView() {
        await page.keyboard.press('Control+Shift+P');
        await page.locator('.quick-input-widget:visible').first()
            .waitFor({ state: 'visible', timeout: 10_000 });
        await wait(250);
        await insertText('testing');
        await wait(700);
        const first = page.locator('.quick-input-widget .monaco-list-row').first();
        const firstText = norm(await first.innerText());
        assert(firstText, 'Focus on Test Explorer');
        await press('Enter');
        await page.locator('.part.sidebar .monaco-list').first()
            .waitFor({ state: 'visible', timeout: 20_000 });
        await wait(700);
    }

    // Строки дерева Testing view: имя (из подписи для скринридера, где же и
    // вердикт — «Имя (Passed), in 1.2s»), подпись целиком, текст строки и
    // какая иконка вердикта нарисована.
    async function testingRows() {
        return page.evaluate(() => [...document.querySelectorAll('.part.sidebar .monaco-list-row')]
            .map((row) => {
                const aria = row.getAttribute('aria-label') ?? '';
                return {
                    name: aria.replace(/\s*\([^()]*\)(, in .*)?$/, '').trim(),
                    aria,
                    text: (row.textContent ?? '').replace(/\u00a0/g, ' ').trim(),
                    passed: !!row.querySelector('.codicon-testing-passed-icon'),
                    failed: !!row.querySelector('.codicon-testing-failed-icon'),
                };
            }));
    }

    // Ждать, пока строки дерева не удовлетворят условию (прогон асинхронный).
    async function waitTestingRows(predicate, { timeout = 60_000, describe = 'строки дерева' } = {}) {
        const deadline = Date.now() + timeout;
        let last = [];
        while (Date.now() < deadline) {
            last = await testingRows();
            if (last.length && predicate(last)) return last;
            await wait(250);
        }
        throw new Error(`не дождались: ${describe}\n   строки: ${JSON.stringify(last.map((r) => r.aria))}`);
    }

    // Центр строки дерева по подстроке её текста.
    async function testingRowBox(text) {
        const box = await page.evaluate((text) => {
            const row = [...document.querySelectorAll('.part.sidebar .monaco-list-row')]
                .find((r) => (r.textContent ?? '').includes(text));
            if (!row) return null;
            const b = row.getBoundingClientRect();
            return { x: b.x + b.width / 2, y: b.y + b.height / 2 };
        }, text);
        if (!box) throw new Error(`в дереве Testing нет строки «${text}»`);
        return box;
    }

    async function clickTestingRow(text, { settle = 500 } = {}) {
        const box = await testingRowBox(text);
        await glideTo(box.x, box.y, 240);
        await page.mouse.click(box.x, box.y);
        await wait(settle);
    }

    async function openTestingCase(text) {
        const box = await testingRowBox(text);
        await glideTo(box.x, box.y, 240);
        await page.mouse.dblclick(box.x, box.y);
        await wait(1500);
    }

    // Кнопка «Run Tests» в заголовке Testing view — прогон всего дерева.
    async function clickTestingRunAll({ settle = 500 } = {}) {
        const box = await page.evaluate(() => {
            const el = document.querySelector('.part.sidebar .action-label.codicon-testing-run-all-icon');
            const b = el?.getBoundingClientRect();
            return b && b.width > 0 ? { x: b.x + b.width / 2, y: b.y + b.height / 2 } : null;
        });
        if (!box) throw new Error('в заголовке Testing view нет кнопки «Run Tests»');
        await glideTo(box.x, box.y, 300);
        await wait(450);
        await page.mouse.click(box.x, box.y);
        await wait(settle);
    }

    // Иконка «Run Test» в строке кейса: VS Code показывает её только при
    // наведении на строку, поэтому сначала наводим, потом ждём кнопку.
    async function clickTestingRun(text, { settle = 500 } = {}) {
        const row = await testingRowBox(text);
        await glideTo(row.x, row.y, 240);
        await wait(600);
        const icon = await page.evaluate((text) => {
            const row = [...document.querySelectorAll('.part.sidebar .monaco-list-row')]
                .find((r) => (r.textContent ?? '').includes(text));
            const el = row?.querySelector('.codicon-testing-run-icon');
            const b = el?.getBoundingClientRect();
            return b && b.width > 0 ? { x: b.x + b.width / 2, y: b.y + b.height / 2 } : null;
        }, text);
        if (!icon) throw new Error(`у строки «${text}» не появилась иконка Run Test`);
        await glideTo(icon.x, icon.y, 200);
        await wait(300);
        await page.mouse.click(icon.x, icon.y);
        await wait(settle);
    }

    // Пункты меню «Quick Fix» (Ctrl+.): список правок от сервера
    // (`textDocument/codeAction`), виджет — `.action-widget` в контекстном слое.
    async function codeActions({ timeout = 10_000 } = {}) {
        await page.locator('.context-view .action-widget').first()
            .waitFor({ state: 'visible', timeout });
        await wait(500);
        return page.evaluate(() => [...document.querySelectorAll('.context-view .action-widget .monaco-list-row')]
            .map((r) => (r.textContent ?? '').replace(/\u00a0/g, ' ').replace(/\s+/g, ' ').trim()));
    }

    // Команда через палитру (Ctrl+Shift+P): ввести текст, дождаться строки,
    // содержащей `expect`, и выполнить её (первую в списке).
    async function paletteRun(filter, expect, { settle = 900 } = {}) {
        await page.keyboard.press('Control+Shift+P');
        await page.locator('.quick-input-widget:visible').first()
            .waitFor({ state: 'visible', timeout: 10_000 });
        await wait(250);
        await page.keyboard.insertText(filter);
        const rows = await quickInputRows();
        assert(rows.join(' | '), expect);
        await page.keyboard.press('Enter');
        await wait(settle);
        return rows;
    }

    // Тексты всплывающих уведомлений (тосты в правом нижнем углу).
    async function notifications() {
        return page.evaluate(() => [...document.querySelectorAll('.notifications-toasts .notification-list-item')]
            .map((n) => (n.textContent ?? '').replace(/\u00a0/g, ' ').replace(/\s+/g, ' ').trim()));
    }

    // Тексты строк боковой панели (дерево проекта, Testing).
    async function sidebarRows() {
        return page.evaluate(() => [...document.querySelectorAll('.part.sidebar .monaco-list-row')]
            .map((r) => (r.textContent ?? '').replace(/\u00a0/g, ' ').replace(/\s+/g, ' ').trim()));
    }

    // Строка дерева боковой панели: должна содержать все подстроки `needles`
    // (одной мало: у проекта, модуля и Record'а бывают одинаковые имена).
    async function sidebarRowSelector(needles) {
        return page.evaluateHandle((needles) => [...document.querySelectorAll('.part.sidebar .monaco-list-row')]
            .find((r) => needles.every((n) => (r.textContent ?? '').includes(n))) ?? null, needles);
    }

    // Раскрыть первую строку дерева (корневой узел — проект приходит
    // свёрнутым, а его подпись зависит от каталога: `Страны workspace`).
    async function expandFirstSidebarRow() {
        const box = await page.evaluate(() => {
            const row = document.querySelector('.part.sidebar .monaco-list-row');
            if (!row) return null;
            const twistie = row.querySelector('.monaco-tl-twistie');
            const r = (twistie ?? row).getBoundingClientRect();
            return { x: r.x + r.width / 2, y: r.y + r.height / 2 };
        });
        if (!box) throw new Error('в боковой панели нет ни одной строки дерева');
        await glideTo(box.x, box.y, 240);
        await page.mouse.click(box.x, box.y);
        await wait(700);
    }

    // Раскрыть узел дерева кликом по стрелке (клик по самой строке выполняет
    // команду узла — открывает файл, а фокус уходит в редактор).
    async function expandSidebarRow(...needles) {
        const handle = await sidebarRowSelector(needles);
        const el = handle.asElement();
        if (!el) throw new Error(`в боковой панели нет строки: ${needles.join(' + ')}`);
        const box = await el.evaluate((row) => {
            const twistie = row.querySelector('.monaco-tl-twistie');
            const r = (twistie ?? row).getBoundingClientRect();
            return { x: r.x + r.width / 2, y: r.y + r.height / 2 };
        });
        await glideTo(box.x, box.y, 240);
        await page.mouse.click(box.x, box.y);
        await wait(600);
    }

    // Клик по строке дерева боковой панели (выполняет команду узла).
    async function clickSidebarRow(...needles) {
        const handle = await sidebarRowSelector(needles);
        const el = handle.asElement();
        if (!el) throw new Error(`в боковой панели нет строки: ${needles.join(' + ')}`);
        const box = await el.evaluate((row) => {
            const r = row.getBoundingClientRect();
            return { x: r.x + r.width / 2, y: r.y + r.height / 2 };
        });
        await glideTo(box.x, box.y, 240);
        await page.mouse.click(box.x, box.y);
        await wait(800);
    }

    // Текст нижней панели (в сценарии 04 — вкладка Test Results).
    async function panelText() {
        return norm(await page.locator('.part.panel').first().innerText());
    }

    // Ждать, пока асинхронное условие не станет истинным.
    async function waitFor(predicate, { timeout = 60_000, describe = 'условие' } = {}) {
        const deadline = Date.now() + timeout;
        while (Date.now() < deadline) {
            if (await predicate()) return;
            await wait(250);
        }
        throw new Error(`не дождались: ${describe}`);
    }

    // Строки списка быстрого ввода (Ctrl+T / Ctrl+P): ждём, пока сервер отдаст
    // первые результаты, затем даём списку устояться.
    async function quickInputRows({ timeout = 12_000, settle = 800 } = {}) {
        await page.locator('.quick-input-widget:visible').first().waitFor({ state: 'visible', timeout });
        const read = () => page.evaluate(() => [...document.querySelectorAll('.quick-input-widget .monaco-list-row')]
            .map((row) => (row.textContent ?? '').replace(/\u00a0/g, ' ').replace(/\s+/g, ' ').trim()));
        const deadline = Date.now() + timeout;
        let rows = [];
        while (Date.now() < deadline) {
            rows = await read();
            if (rows.length) break;
            await wait(200);
        }
        await wait(settle);
        return read();
    }

    // Тексты CodeLens в видимой части редактора.
    async function codelens() {
        return page.evaluate(() => [...document.querySelectorAll('.codelens-decoration')]
            .map((el) => (el.textContent ?? '').replace(/\u00a0/g, ' ').replace(/\s+/g, ' ').trim()));
    }

    // Поле переименования (F2).
    async function renameBox() {
        const box = page.locator('.rename-box').first();
        await box.waitFor({ state: 'visible', timeout: 10_000 });
        await wait(300);
        return box;
    }

    // Ctrl+Z до нужного состояния видимого текста.
    async function undoUntil(predicate, { attempts = 4 } = {}) {
        let snapshot = await text();
        for (let i = 0; i < attempts && !predicate(snapshot); i++) {
            await page.keyboard.press('Control+Z');
            await wait(700);
            snapshot = await text();
        }
        if (!predicate(snapshot)) {
            throw new Error(`Ctrl+Z не привёл к ожидаемому тексту:\n${snapshot}`);
        }
        return snapshot;
    }

    return {
        shot, step, assert, assertNot, wait, waitFor, press, pressTimes, type, insertText, text, cursorText, norm,
        openFile, waitForActiveTab, goToLine, locateToken, hover, hideHover, suggest,
        problems, waitForProblems, peekText, quickInputRows, codelens, renameBox, undoUntil,
        openTestingView, testingRows, waitTestingRows, clickTestingRow, openTestingCase,
        clickTestingRunAll, clickTestingRun, panelText,
        codeActions, paletteRun, sidebarRows, expandFirstSidebarRow, expandSidebarRow, clickSidebarRow,
        notifications,
        markStart, endMark,
        // Отрезок записи между метками сценария (null — сценарий не разметил).
        get videoRange() {
            return videoFrom && videoTo ? { from: videoFrom, to: videoTo } : null;
        },
    };
}
