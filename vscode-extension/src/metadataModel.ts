// Состав объекта метаданных вклада (PKG-7h): DTO ответа
// `typedbsl/projects/list` и разбор состава на группы. Один модуль на всех, кто
// показывает состав, — панель «Проект» (дерево, как в Конфигураторе: вид →
// объект → измерения/ресурсы/реквизиты/табличные части/значения) и мастер правки
// (`typedbsl.editMetadata`). Что у вида бывает — знает сервер
// (`MetadataKind.Members`); здесь только то, что он прислал.

/// Табличная часть объекта вклада: имя и колонки строками «Имя: Тип».
export interface ProjectTabularSectionDto {
    name: string;
    /// Колонки строками «Имя: Тип».
    columns: string[];
}

/// Объект вклада метаданных (`typedbsl/projects/list`).
export interface ProjectMetadataDto {
    /// XML-тег вида (`Catalog`, `InformationRegister`).
    kind: string;
    /// Русское имя вида (`Справочник`) — описание объекта в дереве.
    title: string;
    /// Ветка дерева — вид во множественном числе (`Справочники`,
    /// `Регистры сведений`), как в Конфигураторе. У вида не из таблицы — `kind`.
    group?: string;
    name: string;
    uuid?: string | null;
    /// Абсолютный путь XML — узел дерева открывает его в редакторе.
    file: string;
    /// Реквизиты строками «Имя: Тип».
    attributes: string[];
    /// Измерения регистра строками «Имя: Тип».
    dimensions?: string[];
    /// Ресурсы регистра строками «Имя: Тип».
    resources?: string[];
    /// Значения перечисления.
    values: string[];
    /// Тип значения константы/параметра сеанса; пусто — вид не объект-значение.
    valueType?: string | null;
    tabularSections: ProjectTabularSectionDto[];
    /// Шаблоны URL HTTP-сервиса с методами.
    urlTemplates?: ProjectUrlTemplateDto[];
}

/// Шаблон URL HTTP-сервиса: имя, шаблон адреса и его методы.
export interface ProjectUrlTemplateDto {
    name: string;
    /// Шаблон адреса: `/package/{name}`.
    template: string;
    methods: ProjectUrlMethodDto[];
}

/// Метод шаблона URL: имя, HTTP-метод и обработчик — имя метода модуля сервиса.
export interface ProjectUrlMethodDto {
    name: string;
    /// `GET`, `POST`, …
    httpMethod: string;
    handler: string;
}

/// Элемент состава объекта: имя и тип (`Любое` — тип не задан).
export interface MetadataMember {
    name: string;
    type: string;
}

/// Группа состава объекта — ветка дерева, как в Конфигураторе.
export interface MetadataGroup {
    /// Код группы — тот же, что у членов состава сервера: `attribute`,
    /// `tabular-section`, `dimension`, `resource`, `enum-value`, `url-template`.
    /// Типа значения (`value-type`) среди групп нет: он показывается в строке
    /// самого объекта — как тип реквизита.
    code: string;
    /// Заголовок ветки: «Измерения», «Ресурсы», «Реквизиты», «Табличные части»,
    /// «Значения», «Тип значения».
    title: string;
    /// Элементы группы; у табличных частей — колонки их ТЧ (см. `sections`).
    members: MetadataMember[];
    /// Табличные части объекта (имя и колонки) — только у группы `tabular-section`.
    sections: ProjectTabularSectionDto[];
    /// Шаблоны URL HTTP-сервиса — только у группы `url-template`.
    urlTemplates: ProjectUrlTemplateDto[];
}

/// «Имя: Тип» → имя и тип. Пустой тип — «Любое» (у сервера так пишется тип,
/// который не задан); двоеточие в типе (`Структура` его не содержит) не режем —
/// тип это всё, что после первого.
export function splitAttribute(raw: string): MetadataMember {
    const colon = raw.indexOf(':');
    if (colon < 0) return { name: raw.trim(), type: '' };
    return { name: raw.slice(0, colon).trim(), type: raw.slice(colon + 1).trim() };
}

/// Состав объекта группами — в порядке дерева Конфигуратора: измерения,
/// ресурсы, реквизиты, табличные части, значения. Пустых групп нет:
/// у справочника не будет ветки «Измерения», у регистра — «Табличные части».
/// Порядок совпадает с `MetadataKind.Members` таблицы видов на сервере.
///
/// Тип значения (`entity.valueType`) группой не показывается: у константы и
/// параметра сеанса он один и виден в строке объекта рядом с именем — тем же
/// стилем, что тип реквизита («Цена   Число(15,2)»). Ветка «Тип значения» с
/// единственным вложенным элементом читалась бы как лишний уровень дерева.
export function metadataGroups(entity: ProjectMetadataDto): MetadataGroup[] {
    const groups: MetadataGroup[] = [];
    const addMembers = (code: string, title: string, raw: string[] | undefined) => {
        const members = (raw ?? []).map(splitAttribute);
        if (members.length > 0) groups.push({ code, title, members, sections: [], urlTemplates: [] });
    };

    addMembers('dimension', 'Измерения', entity.dimensions);
    addMembers('resource', 'Ресурсы', entity.resources);
    addMembers('attribute', 'Реквизиты', entity.attributes);

    const sections = entity.tabularSections ?? [];
    if (sections.length > 0) {
        groups.push({
            code: 'tabular-section', title: 'Табличные части',
            members: sections.map((ts) => ({ name: ts.name, type: '' })),
            sections,
            urlTemplates: [],
        });
    }

    const values = entity.values ?? [];
    if (values.length > 0) {
        groups.push({
            code: 'enum-value', title: 'Значения',
            members: values.map((value) => ({ name: value, type: '' })),
            sections: [],
            urlTemplates: [],
        });
    }

    // HTTP-сервис: шаблоны URL — ветка со своими методами (как табличные части
    // со своими колонками), а не строками состава: у шаблона есть адрес и методы.
    const urlTemplates = entity.urlTemplates ?? [];
    if (urlTemplates.length > 0) {
        groups.push({
            code: 'url-template', title: 'Шаблоны URL',
            members: urlTemplates.map((ut) => ({ name: ut.name, type: '' })),
            sections: [],
            urlTemplates,
        });
    }

    return groups;
}
