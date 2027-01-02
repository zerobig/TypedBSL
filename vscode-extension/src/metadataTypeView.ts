import * as vscode from 'vscode';
import type { MetadataQualifierSetDto, MetadataTypeGroupDto } from './metadataType';

// Вебвью-форма «Тип реквизита» (PKG-7h): дерево типов слева, квалификаторы
// справа — как окно «Редактирование типа данных» Конфигуратора. Отметить можно
// несколько типов (составной тип через «|»), а квалификаторы (длина и
// допустимая длина строки, разрядность/дробная часть/знак числа, состав даты)
// задаются полями, а не текстом — опечатка в типе невозможна.
//
// Схему полей отдаёт сервер (`typedbsl/metadata/types` → MetadataTypeChoices):
// форма рисует поля по ней и не знает заранее, что спрашивать у какого
// примитива. Собранный текст проверяет тот же разбор, что у скаффолдера
// (`typedbsl/metadata/check-type` → MetadataTypeText.TryParse).
//
// Почему вебвью, а не QuickPick: модальных окон с формой в API VS Code нет, а
// квалификаторов у одного типа несколько и они связаны (фиксированная длина
// требует длины) — пошаговый опрос их не показывает все разом.

/// Что показать в форме выбора типа.
export interface TypePickerRequest {
    /// Заголовок вкладки: «Тип реквизита Цена».
    title: string;
    /// Тип обязателен (константа, параметр сеанса): пункта «Любое» нет.
    required: boolean;
    /// Текущий тип — подсказкой под заголовком (при смене типа).
    current?: string;
    groups: MetadataTypeGroupDto[];
    qualifiers: MetadataQualifierSetDto[];
    /// Проверка текста типа сервером: `undefined` — принят, иначе причина.
    checkType: (text: string) => Promise<string | undefined>;
}

/// Открывает форму выбора типа и ждёт «Применить». `undefined` — пользователь
/// закрыл вкладку или нажал «Отмена».
export function showTypePicker(request: TypePickerRequest): Promise<string | undefined> {
    const panel = vscode.window.createWebviewPanel(
        'typedbsl.metadataType',
        request.title,
        vscode.ViewColumn.Active,
        // retainContextWhenHidden: отметки и поля формы переживают переключение
        // вкладок — форма маленькая, а потерять набранное неприятно.
        { enableScripts: true, retainContextWhenHidden: true, localResourceRoots: [] },
    );

    return new Promise<string | undefined>((resolve) => {
        let settled = false;
        const finish = (value: string | undefined): void => {
            if (settled) return;
            settled = true;
            resolve(value);
            panel.dispose();
        };

        panel.onDidDispose(() => {
            if (!settled) {
                settled = true;
                resolve(undefined);
            }
        });

        panel.webview.onDidReceiveMessage((message: { type?: string; text?: string }) => {
            void (async () => {
                if (message?.type === 'cancel') {
                    finish(undefined);
                    return;
                }
                if (message?.type === 'accept') {
                    const text = String(message.text ?? '').trim();
                    // Пустой текст — «Любое»: его принимает скаффолдер, если тип
                    // не обязателен; обязательность решает форма.
                    const error = text.length === 0 ? undefined : await request.checkType(text);
                    if (error) {
                        void panel.webview.postMessage({ type: 'invalid', error });
                        return;
                    }
                    finish(text);
                    return;
                }
                if (message?.type === 'check') {
                    const text = String(message.text ?? '').trim();
                    const error = text.length === 0 ? undefined : await request.checkType(text);
                    void panel.webview.postMessage({ type: 'checkResult', error: error ?? null });
                }
            })();
        });

        panel.webview.html = typePickerHtml(request);
    });
}

/// HTML формы: каркас — здесь, содержимое (дерево типов, поля, предпросмотр)
/// строит скрипт по данным `DATA`.
function typePickerHtml(request: TypePickerRequest): string {
    const nonce = Math.random().toString(36).slice(2) + Date.now().toString(36);
    const data = {
        required: request.required,
        current: request.current ?? null,
        groups: request.groups,
        qualifiers: request.qualifiers,
    };
    // '<' экранируем: внутри <script> последовательность "</script>" закрыла бы тег.
    const json = JSON.stringify(data).replace(/</g, '\\u003c');
    return `<!DOCTYPE html>
<html lang="ru">
<head>
<meta charset="UTF-8">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; style-src 'nonce-${nonce}'; script-src 'nonce-${nonce}';">
<meta name="viewport" content="width=device-width, initial-scale=1.0">
<style nonce="${nonce}">
* { box-sizing: border-box; }
[hidden] { display: none !important; }
body { margin: 0; height: 100vh; display: flex; flex-direction: column; font-family: var(--vscode-font-family); font-size: 13px; color: var(--vscode-foreground); background: var(--vscode-editor-background); }
header { padding: 12px 16px 8px; border-bottom: 1px solid var(--vscode-panel-border, rgba(128,128,128,.35)); }
h1 { margin: 0 0 4px; font-size: 15px; font-weight: 600; }
.current { font-size: 12px; color: var(--vscode-descriptionForeground); }
main { flex: 1; display: flex; min-height: 0; }
#list-pane { width: 45%; min-width: 240px; display: flex; flex-direction: column; border-right: 1px solid var(--vscode-panel-border, rgba(128,128,128,.35)); }
#search { margin: 8px; padding: 4px 8px; font-family: inherit; font-size: 13px; color: var(--vscode-input-foreground); background: var(--vscode-input-background); border: 1px solid var(--vscode-input-border, transparent); border-radius: 2px; }
#types { flex: 1; overflow: auto; padding: 0 8px 12px; }
.group-title { margin: 12px 0 4px; font-size: 11px; letter-spacing: .04em; text-transform: uppercase; color: var(--vscode-descriptionForeground); }
label.item { display: flex; align-items: center; gap: 6px; padding: 2px 4px; border-radius: 2px; cursor: pointer; }
label.item:hover { background: var(--vscode-list-hoverBackground); }
.note { margin-left: auto; font-size: 11px; color: var(--vscode-descriptionForeground); }
#qualifiers { flex: 1; overflow: auto; padding: 12px 16px; }
.qualifier-group { margin-bottom: 18px; }
.qualifier-title { margin-bottom: 8px; font-weight: 600; }
.field { display: flex; flex-direction: column; gap: 2px; max-width: 320px; margin-bottom: 10px; }
.field label { font-size: 12px; }
.field input, .field select, #manual { padding: 3px 6px; font-family: inherit; font-size: 13px; color: var(--vscode-input-foreground); background: var(--vscode-input-background); border: 1px solid var(--vscode-input-border, transparent); border-radius: 2px; }
.field input:focus, .field select:focus, #manual:focus { outline: 1px solid var(--vscode-focusBorder); outline-offset: -1px; }
.hint { font-size: 11px; color: var(--vscode-descriptionForeground); }
.placeholder { color: var(--vscode-descriptionForeground); }
#manual-pane { flex: 1; padding: 16px; }
#manual-pane label { display: block; margin-bottom: 4px; }
#manual { width: 100%; max-width: 460px; }
#manual-pane .hint { margin-top: 6px; }
footer { padding: 8px 16px 12px; border-top: 1px solid var(--vscode-panel-border, rgba(128,128,128,.35)); display: flex; flex-direction: column; gap: 6px; }
.preview code { font-family: var(--vscode-editor-font-family, monospace); font-size: 13px; }
.message { min-height: 16px; font-size: 12px; color: var(--vscode-errorForeground); }
.actions { display: flex; align-items: center; gap: 8px; }
button { padding: 4px 12px; font-family: inherit; font-size: 13px; cursor: pointer; border-radius: 2px; border: 1px solid var(--vscode-button-border, transparent); color: var(--vscode-button-secondaryForeground); background: var(--vscode-button-secondaryBackground); }
button.primary { margin-left: auto; color: var(--vscode-button-foreground); background: var(--vscode-button-background); }
button:disabled { opacity: .5; cursor: default; }
#toggle-manual { font-size: 12px; color: var(--vscode-textLink-foreground); text-decoration: none; }
</style>
</head>
<body>
<header>
  <h1>${escapeHtml(request.title)}</h1>
  <div id="current" class="current"></div>
</header>
<main>
  <section id="list-pane">
    <input id="search" type="search" placeholder="Поиск типа…">
    <div id="types"></div>
  </section>
  <aside id="qualifiers"></aside>
  <section id="manual-pane" hidden>
    <label for="manual">Тип в синтаксисе TypedBSL</label>
    <input id="manual" type="text" spellcheck="false"
           placeholder="Строка(200) | Число(10,2, Неотрицательное)">
    <div class="hint">Составной тип — через «|»: «Строка(50) | Число(10,2)».</div>
  </section>
</main>
<footer>
  <div class="preview"><span>Тип:</span> <code id="preview"></code></div>
  <div class="message" id="message"></div>
  <div class="actions">
    <a href="#" id="toggle-manual">Ввести вручную…</a>
    <button id="cancel">Отмена</button>
    <button id="accept" class="primary">Применить</button>
  </div>
</footer>
<script nonce="${nonce}">
(function () {
  'use strict';
  const DATA = ${json};
  const api = acquireVsCodeApi();

  // Состояние формы: режим (дерево типов или ручной ввод), отметка «Любое»,
  // отмеченные типы, значения полей квалификаторов и текст ручного ввода.
  const state = {
    mode: 'list',
    any: false,
    selected: new Set(),
    values: {},
    manual: '',
    manualError: null,
    serverError: null,
    filter: '',
    message: '',
  };

  function fieldsOf(code) {
    for (let i = 0; i < DATA.qualifiers.length; i++) {
      if (DATA.qualifiers[i].code === code) return DATA.qualifiers[i].fields || [];
    }
    return [];
  }

  // Значения по умолчанию: у списков — default (или первый вариант), у чисел — пусто.
  function defaults() {
    DATA.qualifiers.forEach(function (set) {
      const bag = {};
      (set.fields || []).forEach(function (field) {
        if (field.kind === 'choice') {
          const options = field.options || [];
          bag[field.id] = field['default'] || (options.length > 0 ? options[0].value : '');
        } else {
          bag[field.id] = '';
        }
      });
      state.values[set.code] = bag;
    });
  }

  function value(code, id) {
    const bag = state.values[code];
    return bag && bag[id] !== undefined ? String(bag[id]) : '';
  }

  function selectedTypes() {
    const result = [];
    DATA.groups.forEach(function (group) {
      group.types.forEach(function (type) {
        if (state.selected.has(type.text)) result.push(type);
      });
    });
    return result;
  }

  // Одна часть типа: примитив с квалификатором дополняется аргументами, как их
  // принимает разбор скаффолдера (MetadataTypeText.TryParse). Значения по
  // умолчанию не пишутся: «Строка» — переменной длины, «Число» — с любым
  // знаком, «Дата» — дата и время.
  function buildPart(type) {
    const code = type.qualifier;
    if (!code) return type.text;

    if (code === 'length') {
      const length = value('length', 'length').trim();
      if (length.length === 0) return type.text;
      const allowed = value('length', 'allowedLength') || 'Переменная';
      return allowed === 'Переменная'
        ? type.text + '(' + length + ')'
        : type.text + '(' + length + ', ' + allowed + ')';
    }

    if (code === 'precision') {
      const digits = value('precision', 'digits').trim();
      if (digits.length === 0) return type.text;
      const scale = value('precision', 'scale').trim();
      const sign = value('precision', 'allowedSign') || 'Любой';
      const whole = scale.length === 0 || scale === '0';
      if (whole) {
        return sign === 'Любой'
          ? type.text + '(' + digits + ')'
          : type.text + '(' + digits + ', 0, ' + sign + ')';
      }
      return sign === 'Любой'
        ? type.text + '(' + digits + ', ' + scale + ')'
        : type.text + '(' + digits + ', ' + scale + ', ' + sign + ')';
    }

    if (code === 'date') {
      const fractions = value('date', 'dateFractions') || 'ДатаВремя';
      return fractions === 'ДатаВремя' ? type.text : type.text + '(' + fractions + ')';
    }

    return type.text;
  }

  function compose() {
    if (state.mode === 'manual') return state.manual.trim();
    if (state.any) return '';
    return selectedTypes().map(buildPart).join(' | ');
  }

  // Проверка формы до отправки: числа квалификаторов и обязательность типа.
  // Сервер всё равно проверит текст (typedbsl/metadata/check-type), но
  // объяснить «дробная часть больше разрядности» форма может сама и сразу.
  function validate() {
    if (state.mode === 'manual') {
      if (state.manual.trim().length === 0 && DATA.required) {
        return 'Укажите тип — без него объект не загрузится платформой.';
      }
      return state.manualError;
    }
    if (state.any) return null;

    const types = selectedTypes();
    if (types.length === 0) return 'Отметьте тип или «Любое (без типа)».';

    for (let i = 0; i < types.length; i++) {
      const code = types[i].qualifier;
      if (code === 'length') {
        const length = value('length', 'length').trim();
        if (length.length > 0) {
          if (!/^\\d+$/.test(length) || Number(length) < 1) return 'Длина — целое число больше нуля.';
        } else if (value('length', 'allowedLength') === 'Фиксированная') {
          return 'Фиксированная длина требует, чтобы длина была задана.';
        }
      }
      if (code === 'precision') {
        const digits = value('precision', 'digits').trim();
        const scale = value('precision', 'scale').trim();
        if (digits.length > 0 && (!/^\\d+$/.test(digits) || Number(digits) < 1 || Number(digits) > 38)) {
          return 'Разрядность — целое число от 1 до 38.';
        }
        if (scale.length > 0 && !/^\\d+$/.test(scale)) return 'Дробная часть — целое число от 0 до 38.';
        if (scale.length > 0 && digits.length === 0) return 'Укажите разрядность: без неё дробная часть не задаётся.';
        if (scale.length > 0 && Number(scale) > Number(digits)) return 'Дробная часть не может быть больше разрядности.';
      }
    }
    return null;
  }

  function element(tag, className, text) {
    const node = document.createElement(tag);
    if (className) node.className = className;
    if (text !== undefined) node.textContent = text;
    return node;
  }

  function renderTypes() {
    const box = document.getElementById('types');
    box.textContent = '';
    const filter = state.filter.trim().toLowerCase();

    if (!DATA.required) {
      const label = element('label', 'item');
      const anyBox = document.createElement('input');
      anyBox.type = 'checkbox';
      anyBox.checked = state.any;
      anyBox.addEventListener('change', function () {
        state.any = anyBox.checked;
        state.serverError = null;
        if (state.any) state.selected.clear();
        renderAll();
      });
      label.appendChild(anyBox);
      label.appendChild(element('span', '', 'Любое (без типа)'));
      label.appendChild(element('span', 'note', 'без ограничения типа'));
      box.appendChild(label);
    }

    DATA.groups.forEach(function (group) {
      const visible = group.types.filter(function (type) {
        return filter.length === 0 || type.text.toLowerCase().indexOf(filter) >= 0;
      });
      if (visible.length === 0) return;

      box.appendChild(element('div', 'group-title', group.title));
      visible.forEach(function (type) {
        const label = element('label', 'item');
        const check = document.createElement('input');
        check.type = 'checkbox';
        check.checked = state.selected.has(type.text);
        check.addEventListener('change', function () {
          state.serverError = null;
          if (check.checked) {
            state.selected.add(type.text);
            state.any = false;
          } else {
            state.selected.delete(type.text);
          }
          renderAll();
        });
        label.appendChild(check);
        label.appendChild(element('span', '', type.text));
        if (type.qualifier === 'length') label.appendChild(element('span', 'note', 'длина'));
        else if (type.qualifier === 'precision') label.appendChild(element('span', 'note', 'разрядность'));
        else if (type.qualifier === 'date') label.appendChild(element('span', 'note', 'состав даты'));
        box.appendChild(label);
      });
    });
  }

  function renderField(code, field) {
    const wrap = element('div', 'field');
    const id = 'f-' + code + '-' + field.id;
    const label = element('label', '', field.title);
    label.setAttribute('for', id);
    wrap.appendChild(label);

    if (field.kind === 'choice') {
      const select = document.createElement('select');
      select.id = id;
      (field.options || []).forEach(function (option) {
        const node = document.createElement('option');
        node.value = option.value;
        node.textContent = option.title;
        if (value(code, field.id) === option.value) node.selected = true;
        select.appendChild(node);
      });
      select.addEventListener('change', function () {
        state.values[code][field.id] = select.value;
        state.serverError = null;
        update();
      });
      wrap.appendChild(select);
    } else {
      const input = document.createElement('input');
      input.type = 'text';
      input.id = id;
      input.value = value(code, field.id);
      if (field.placeholder) input.placeholder = field.placeholder;
      input.addEventListener('input', function () {
        state.values[code][field.id] = input.value;
        state.serverError = null;
        update();
      });
      wrap.appendChild(input);
    }

    if (field.hint) wrap.appendChild(element('div', 'hint', field.hint));
    return wrap;
  }

  function renderQualifiers() {
    const box = document.getElementById('qualifiers');
    box.textContent = '';

    const types = selectedTypes();
    const codes = [];
    types.forEach(function (type) {
      if (type.qualifier && codes.indexOf(type.qualifier) < 0) codes.push(type.qualifier);
    });

    if (codes.length === 0) {
      box.appendChild(element('div', 'placeholder', 'У отмеченных типов квалификаторов нет.'));
      return;
    }

    codes.forEach(function (code) {
      const titles = types
        .filter(function (type) { return type.qualifier === code; })
        .map(function (type) { return type.text; });
      const group = element('div', 'qualifier-group');
      group.appendChild(element('div', 'qualifier-title', titles.join(', ')));
      fieldsOf(code).forEach(function (field) { group.appendChild(renderField(code, field)); });
      box.appendChild(group);
    });
  }

  function update() {
    const preview = compose();
    document.getElementById('preview').textContent =
      preview.length === 0 ? 'Любое (без типа)' : preview;

    // Отказ сервера (если форма всё же собрала спорный текст) держится до
    // первой правки ввода: иначе пересчёт формы стёр бы его сразу.
    const error = state.serverError || validate();
    state.message = error || '';
    document.getElementById('message').textContent = state.message;
    document.getElementById('accept').disabled = error !== null;
  }

  function renderAll() {
    renderTypes();
    renderQualifiers();
    update();
  }

  // Режимы формы: дерево типов (основной) и ручной ввод (редкие типы —
  // СправочникОбъект, определяемый тип). Ручной ввод проверяется тем же
  // разбором, что у скаффолдера: сервер отвечает на сообщение check.
  function setMode(mode) {
    state.mode = mode;
    document.getElementById('list-pane').hidden = mode !== 'list';
    document.getElementById('qualifiers').hidden = mode !== 'list';
    document.getElementById('manual-pane').hidden = mode !== 'manual';
    document.getElementById('toggle-manual').textContent =
      mode === 'manual' ? '← Вернуться к списку' : 'Ввести вручную…';
    if (mode === 'manual') document.getElementById('manual').focus();
    renderAll();
  }

  let checkTimer = 0;

  function onManualInput(event) {
    state.manual = event.target.value;
    state.manualError = null; // до ответа сервера ошибки нет
    state.serverError = null;
    update();
    clearTimeout(checkTimer);
    const text = state.manual.trim();
    if (text.length === 0) return;
    checkTimer = setTimeout(function () { api.postMessage({ type: 'check', text: text }); }, 250);
  }

  function onAccept() {
    if (state.serverError || validate() !== null) return;
    api.postMessage({ type: 'accept', text: compose() });
  }

  window.addEventListener('message', function (event) {
    const message = event.data || {};
    if (message.type === 'checkResult') {
      state.manualError = message.error || null;
      update();
    } else if (message.type === 'invalid') {
      state.serverError = message.error || 'Тип не принят.';
      update();
    }
  });

  defaults();

  document.getElementById('current').textContent =
    DATA.current === null || DATA.current === undefined
      ? ''
      : 'сейчас: ' + (DATA.current.length === 0 ? 'Любое' : DATA.current);

  document.getElementById('search').addEventListener('input', function (event) {
    state.filter = event.target.value;
    renderTypes();
  });

  const manualInput = document.getElementById('manual');
  manualInput.value = state.manual;
  manualInput.addEventListener('input', onManualInput);

  document.getElementById('accept').addEventListener('click', onAccept);
  document.getElementById('cancel').addEventListener('click', function () {
    api.postMessage({ type: 'cancel' });
  });
  document.getElementById('toggle-manual').addEventListener('click', function (event) {
    event.preventDefault();
    setMode(state.mode === 'manual' ? 'list' : 'manual');
  });

  setMode('list');
})();
</script>
</body>
</html>`;
}

/// Экранирование текста в HTML (заголовок — единственная подстановка).
function escapeHtml(text: string): string {
    return text
        .replace(/&/g, '&amp;')
        .replace(/</g, '&lt;')
        .replace(/>/g, '&gt;')
        .replace(/"/g, '&quot;');
}
