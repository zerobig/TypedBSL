import * as vscode from 'vscode';
import { LanguageClient } from 'vscode-languageclient/node';
import { showTypePicker } from './metadataTypeView';

// Диалог выбора типа реквизита (PKG-7h): тип не набирается строкой, а
// выбирается в форме — дерево типов (примитивы и ссылки на объекты вклада и
// конфигурации) и поля квалификаторов (длина и допустимая длина строки,
// разрядность, дробная часть и знак числа, состав даты).
//
// Список типов и схему полей отдаёт сервер (`typedbsl/metadata/types` →
// MetadataTypeChoices): таблица примитивов и виды метаданных в TypeScript не
// дублируются. Сама форма — `metadataTypeView.ts` (вебвью-вкладка).
//
// Ручной ввод остался («Ввести вручную…») — для редких типов
// (СправочникОбъект.X, определяемый тип), но поле проверяется тем же разбором,
// что у скаффолдера (`typedbsl/metadata/check-type` →
// MetadataTypeText.TryParse): опечатка видна сразу, а не сообщением после
// попытки записи.

/// Тип-кандидат из `typedbsl/metadata/types`.
export interface MetadataTypeDto {
    /// Текст типа в синтаксисе TypedBSL: «Строка», «СправочникСсылка.Товары».
    text: string;
    /// Набор квалификаторов: `length` (строка), `precision` (число), `date`
    /// (дата); `null` — квалификаторов у типа нет.
    qualifier?: 'length' | 'precision' | 'date' | null;
}

/// Группа типов: «Примитивы», «Справочники», «Документы», … — ветка дерева
/// Конфигуратора.
export interface MetadataTypeGroupDto {
    title: string;
    types: MetadataTypeDto[];
}

/// Вариант выбора поля-списка: `value` подставляется в текст типа.
export interface MetadataQualifierOptionDto {
    value: string;
    title: string;
}

/// Поле квалификатора: целое число либо выбор из `options` (схема сервера).
export interface MetadataQualifierFieldDto {
    id: string;
    title: string;
    kind: 'integer' | 'choice';
    min?: number | null;
    max?: number | null;
    placeholder?: string | null;
    hint?: string | null;
    default?: string | null;
    options?: MetadataQualifierOptionDto[] | null;
}

/// Набор полей квалификатора: код (`length` | `precision` | `date`) и поля.
export interface MetadataQualifierSetDto {
    code: string;
    fields: MetadataQualifierFieldDto[];
}

/// Ответ `typedbsl/metadata/types`.
export interface MetadataTypesResult {
    groups: MetadataTypeGroupDto[];
    qualifiers: MetadataQualifierSetDto[];
}

interface MetadataTypeCheckResult {
    ok: boolean;
    error?: string | null;
}

/// Что показать в диалоге выбора типа.
export interface TypePickOptions {
    /// Текущий тип — подсказкой в форме (при смене типа).
    current?: string;
    /// Тип обязателен (константа, параметр сеанса): пункта «Любое» нет.
    required?: boolean;
}

/// Типы и поля квалификаторов (`typedbsl/metadata/types`). `undefined` —
/// запрос не удался (сообщение уже показано).
async function loadTypes(
    client: LanguageClient,
    manifest: string,
): Promise<MetadataTypesResult | undefined> {
    try {
        const result = await client.sendRequest<MetadataTypesResult>(
            'typedbsl/metadata/types', { manifest });
        return {
            groups: result.groups ?? [],
            qualifiers: result.qualifiers ?? [],
        };
    } catch (error) {
        vscode.window.showErrorMessage(
            `TypedBSL: не удалось получить список типов: ${error instanceof Error ? error.message : String(error)}`);
        return undefined;
    }
}

/// Проверка типа сервером (`typedbsl/metadata/check-type`): `undefined` — тип
/// принят, иначе текст причины для поля ввода.
async function checkType(client: LanguageClient, text: string): Promise<string | undefined> {
    try {
        const result = await client.sendRequest<MetadataTypeCheckResult>(
            'typedbsl/metadata/check-type', { text });
        return result.ok ? undefined : result.error ?? 'Тип не распознан.';
    } catch {
        // Сервер не ответил — не мешаем вводу: ошибку всё равно вернёт правка файла.
        return undefined;
    }
}

/// Диалог выбора типа реквизита: вебвью-форма с деревом типов и
/// квалификаторами (`metadataTypeView.ts`). `undefined` — пользователь закрыл
/// вкладку или отменил.
export async function pickType(
    client: LanguageClient,
    manifest: string,
    title: string,
    options: TypePickOptions = {},
): Promise<string | undefined> {
    const types = await loadTypes(client, manifest);

    // Список не пришёл (сервер не ответил — сообщение уже показано): остаётся
    // ручной ввод, мастер не должен вставать на ровном месте.
    if (!types) return askTypeText(client, title, options);

    return showTypePicker({
        title,
        required: options.required === true,
        current: options.current,
        groups: types.groups,
        qualifiers: types.qualifiers,
        checkType: (text) => checkType(client, text),
    });
}

/// Ручной ввод типа без формы (сервер не ответил): поле с проверкой тем же
/// разбором. Пустое поле — «Любое», если тип не обязателен (у константы и
/// параметра сеанса он обязателен).
async function askTypeText(
    client: LanguageClient,
    title: string,
    options: TypePickOptions,
): Promise<string | undefined> {
    const value = await vscode.window.showInputBox({
        title,
        prompt: 'Тип в синтаксисе TypedBSL: «Строка(200)», «Число(10,2)», «Булево», ' +
            '«Дата(Дата)», «СправочникСсылка.Товары»; составной — через «|».',
        placeHolder: 'Строка(200)',
        value: options.current ?? (options.required ? 'Строка(200)' : ''),
        validateInput: async (text) => {
            const trimmed = text.trim();
            if (trimmed.length === 0) {
                return options.required
                    ? 'Укажите тип — без него объект не загрузится платформой.'
                    : undefined;
            }
            return checkType(client, trimmed);
        },
    });
    return value === undefined ? undefined : value.trim();
}
