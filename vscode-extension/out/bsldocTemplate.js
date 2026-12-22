"use strict";
/// Логика команды `typedbsl.insertBsldoc`: разбор объявления метода и шаблон
/// bsldoc (std453). Чистые функции — без зависимости от API VS Code, поэтому
/// проверяются прогоном через node (и компилятором: сгенерированный шаблон
/// обязан проходить lint-правило 33, `invalid-bsldoc`).
Object.defineProperty(exports, "__esModule", { value: true });
exports.BSL_METHOD_END = exports.BSL_METHOD_DECL = void 0;
exports.findMethodDeclaration = findMethodDeclaration;
exports.findClosingParen = findClosingParen;
exports.indexOfTopLevel = indexOfTopLevel;
exports.splitTopLevel = splitTopLevel;
exports.parseReturnType = parseReturnType;
exports.parseSignature = parseSignature;
exports.escapeSnippet = escapeSnippet;
exports.buildBsldocSnippet = buildBsldocSnippet;
exports.hasBsldocAbove = hasBsldocAbove;
exports.bsldocInsertionLine = bsldocInsertionLine;
/// Объявление функции/процедуры (русские и английские ключевые слова — лексер
/// BSL регистронезависимый).
exports.BSL_METHOD_DECL = /^\s*(Функция|Function|Процедура|Procedure)\s+([A-Za-zА-Яа-яЁё_][A-Za-zА-Яа-яЁё0-9_]*)\s*\(/i;
exports.BSL_METHOD_END = /^\s*(КонецФункции|EndFunction|КонецПроцедуры|EndProcedure)(?![A-Za-zА-Яа-яЁё0-9_])/i;
/// Найти объявление метода для курсора: сама строка объявления либо ближайшая
/// выше (курсор внутри тела метода). `null` — курсор вне метода (встретился
/// `КонецФункции`/`КонецПроцедуры` или начало файла).
function findMethodDeclaration(lines, line) {
    for (let i = line; i >= 0 && i < lines.length; i--) {
        const text = lines[i];
        if (exports.BSL_METHOD_END.test(text))
            return null;
        if (!exports.BSL_METHOD_DECL.test(text))
            continue;
        // Объявление может переноситься на несколько строк — собираем до
        // парной закрывающей скобки (не больше 20 строк).
        let decl = text;
        let end = i;
        while (findClosingParen(decl, decl.indexOf('(')) < 0
            && end + 1 < lines.length && end - i < 20) {
            end++;
            decl += ' ' + lines[end].trim();
        }
        return { line: i, text: decl };
    }
    return null;
}
/// Индекс парной `)` для `(` в позиции `open` (с учётом вложенных скобок,
/// generic-уголков и строковых литералов). `-1` — не закрыта.
function findClosingParen(text, open) {
    let depth = 0;
    let angle = 0;
    let inString = false;
    for (let i = open; i < text.length; i++) {
        const c = text[i];
        if (inString) {
            if (c === '"')
                inString = false;
            continue;
        }
        if (c === '"') {
            inString = true;
            continue;
        }
        if (c === '<') {
            angle++;
            continue;
        }
        if (c === '>' && angle > 0) {
            angle--;
            continue;
        }
        if (angle > 0)
            continue;
        if (c === '(') {
            depth++;
            continue;
        }
        if (c === ')') {
            depth--;
            if (depth === 0)
                return i;
        }
    }
    return -1;
}
/// Индекс символа `target` на верхнем уровне (вне `<>`, `()`, `{}`, `[]` и
/// строк). `-1` — не найден.
function indexOfTopLevel(text, target) {
    let depth = 0;
    let angle = 0;
    let inString = false;
    for (let i = 0; i < text.length; i++) {
        const c = text[i];
        if (inString) {
            if (c === '"')
                inString = false;
            continue;
        }
        if (c === '"') {
            inString = true;
            continue;
        }
        if (c === '<') {
            angle++;
            continue;
        }
        if (c === '>' && angle > 0) {
            angle--;
            continue;
        }
        if (angle > 0)
            continue;
        if (c === '(' || c === '{' || c === '[') {
            depth++;
            continue;
        }
        if (c === ')' || c === '}' || c === ']') {
            depth--;
            continue;
        }
        if (c === target && depth === 0)
            return i;
    }
    return -1;
}
/// Разбить текст по разделителю `separator` на верхнем уровне (запятые внутри
/// `Соответствие<Строка, Число>`, структур `{X: Число}` и строк не режут).
function splitTopLevel(text, separator) {
    const parts = [];
    let depth = 0;
    let angle = 0;
    let inString = false;
    let start = 0;
    for (let i = 0; i < text.length; i++) {
        const c = text[i];
        if (inString) {
            if (c === '"')
                inString = false;
            continue;
        }
        if (c === '"') {
            inString = true;
            continue;
        }
        if (c === '<') {
            angle++;
            continue;
        }
        if (c === '>' && angle > 0) {
            angle--;
            continue;
        }
        if (angle > 0)
            continue;
        if (c === '(' || c === '{' || c === '[') {
            depth++;
            continue;
        }
        if (c === ')' || c === '}' || c === ']') {
            depth--;
            continue;
        }
        if (c === separator && depth === 0) {
            parts.push(text.slice(start, i));
            start = i + 1;
        }
    }
    parts.push(text.slice(start));
    return parts;
}
/// Тип возврата из хвоста объявления после `)`: `: Строка Экспорт` → `Строка`.
function parseReturnType(tail) {
    let t = tail.trim();
    const exp = /\s+(Экспорт|Export)\s*$/i.exec(t);
    if (exp)
        t = t.slice(0, exp.index).trim();
    if (!t.startsWith(':'))
        return '';
    return t.slice(1).trim();
}
/// Разобрать объявление: `Функция Имя(А: Число, Б: Строка = ""): Строка Экспорт`.
function parseSignature(decl) {
    const m = exports.BSL_METHOD_DECL.exec(decl);
    if (!m)
        return null;
    const open = m.index + m[0].length - 1;
    const close = findClosingParen(decl, open);
    if (close < 0)
        return null;
    const params = [];
    for (const raw of splitTopLevel(decl.slice(open + 1, close), ',')) {
        const part = raw.trim();
        if (part.length === 0)
            continue;
        let declPart = part;
        let optional = false;
        const eq = indexOfTopLevel(part, '=');
        if (eq >= 0) {
            declPart = part.slice(0, eq).trim();
            optional = true;
        }
        const colon = indexOfTopLevel(declPart, ':');
        const name = (colon >= 0 ? declPart.slice(0, colon) : declPart).trim();
        if (name.length === 0)
            continue;
        params.push({
            name,
            type: colon >= 0 ? declPart.slice(colon + 1).trim() : '',
            optional,
        });
    }
    return {
        name: m[2],
        isFunction: /^(Функция|Function)$/i.test(m[1]),
        params,
        returnType: parseReturnType(decl.slice(close + 1)),
    };
}
/// Экранирование текста для сниппета VS Code: `\`, `$` и `}` — служебные
/// (типы вида `{X: Число}` содержат фигурные скобки).
function escapeSnippet(text) {
    return text.replace(/[\\$}]/g, (c) => '\\' + c);
}
/// Текст сниппета bsldoc (std453): описание, «Параметры:», «Возвращаемое
/// значение:» и завершающая пустая строка-комментарий `//` перед объявлением.
/// Имена и типы — из сигнатуры, описания — плейсхолдеры (Tab — переход к
/// следующему). Необязательные параметры (со значением по умолчанию)
/// помечаются `*` — как принято в std453.
function buildBsldocSnippet(indent, sig) {
    let n = 1;
    const placeholder = (text) => `\${${n++}:${escapeSnippet(text)}}`;
    // Пустая строка-разделитель — `//` без хвостового пробела (как в std453).
    const comment = (text) => text.length > 0 ? `${indent}// ${text}` : `${indent}//`;
    const lines = [];
    lines.push(comment(placeholder('Описание') + '.'));
    if (sig.params.length > 0) {
        lines.push(comment(''));
        lines.push(comment('Параметры:'));
        for (const p of sig.params) {
            const marker = p.optional ? '* ' : '';
            const type = p.type.length > 0 ? escapeSnippet(p.type) : placeholder('Тип');
            lines.push(comment(`  ${marker}${escapeSnippet(p.name)} - ${type} - ${placeholder('описание')}.`));
        }
    }
    if (sig.isFunction) {
        lines.push(comment(''));
        lines.push(comment('Возвращаемое значение:'));
        const type = sig.returnType.length > 0
            ? escapeSnippet(sig.returnType)
            : placeholder('Тип');
        lines.push(comment(`  ${type} - ${placeholder('описание')}.`));
    }
    // Пустая строка-комментарий перед объявлением: блок bsldoc визуально
    // отделён от метода (и остаётся обычной строкой комментария при правках).
    lines.push(comment(''));
    return lines.join('\n') + '\n';
}
/// Есть ли уже bsldoc над объявлением: блок `//`-строк над ним. Аннотации
/// (`&НаСервере`) и директивы (`#Область`) блок не разрывают — как в
/// компиляторе (BsldocLint.DocBlockAbove).
function hasBsldocAbove(lines, declLine) {
    for (let i = declLine - 1; i >= 0; i--) {
        const text = lines[i].trimStart();
        if (text.startsWith('&') || text.startsWith('#'))
            continue;
        return text.startsWith('//');
    }
    return false;
}
/// Строка вставки шаблона: над аннотациями объявления (`&НаСервере`), но под
/// `#Область` (директива остаётся выше описания).
function bsldocInsertionLine(lines, declLine) {
    let line = declLine;
    while (line - 1 >= 0 && lines[line - 1].trimStart().startsWith('&'))
        line--;
    return line;
}
//# sourceMappingURL=bsldocTemplate.js.map