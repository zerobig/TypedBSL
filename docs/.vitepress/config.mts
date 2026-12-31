import { defineConfig } from 'vitepress'

const repo = 'https://github.com/zerobig/TypedBSL'

export default defineConfig({
  // Документация — корень сайта GitHub Pages; playground (Blazor WASM)
  // публикуется рядом в /playground/ (см. .github/workflows/pages.yml):
  // https://zerobig.github.io/TypedBSL/
  base: '/TypedBSL/',
  lang: 'ru-RU',
  title: 'TypedBSL',
  description:
    'TypedBSL — типизированный BSL для 1С:Предприятие: статическая типизация, ' +
    'лямбды, generics, union-типы, pattern matching и records. Руководство, ' +
    'ограничения, планы.',

  cleanUrls: true,
  ignoreDeadLinks: false,
  // design/drafts/** — рабочие заметки (черновики дизайна), на сайт не выносятся
  srcExclude: ['node_modules/**', 'design/drafts/**'],

  // README.md остаётся README.md (так удобнее смотреть на GitHub), а на сайте
  // превращается в index страницы раздела: /guide/, /guide/architecture/.
  rewrites: {
    'guide/README.md': 'guide/index.md',
    'guide/architecture/README.md': 'guide/architecture/index.md',
  },

  themeConfig: {
    nav: [
      { text: 'Руководство', link: '/guide/', activeMatch: '^/guide/(?!playground)' },
      { text: 'Playground', link: '/guide/playground', activeMatch: '^/guide/playground' },
      { text: 'Пакеты', link: '/packages', activeMatch: '^/packages' },
      { text: 'Ограничения', link: '/limitations', activeMatch: '^/limitations' },
      { text: 'Диагностики', link: '/diagnostics', activeMatch: '^/diagnostics' },
      { text: 'Backlog', link: '/backlog', activeMatch: '^/backlog' },
      { text: 'Демо', link: '/demo/README', activeMatch: '^/demo/' },
      { text: 'GitHub', link: repo },
    ],

    sidebar: {
      '/guide/': [
        {
          text: 'Руководство',
          items: [
            { text: 'Обзор', link: '/guide/' },
            { text: 'Архитектурные приёмы', link: '/guide/architecture/' },
          ],
        },
        {
          text: 'Главы',
          items: [
            { text: '1. Конвейеры коллекций', link: '/guide/architecture/01-collections' },
            { text: '2. Union-типы и Выбор', link: '/guide/architecture/02-unions' },
            { text: '3. Records и типизированные таблицы', link: '/guide/architecture/03-records' },
            { text: '4. Generics', link: '/guide/architecture/04-generics' },
            { text: '5. Внешние декларации .d.tbsl', link: '/guide/architecture/05-external-declarations' },
            { text: '6. Ограничения на практике', link: '/guide/architecture/06-limitations' },
            { text: '7. Планы и идеи', link: '/guide/architecture/07-roadmap-ideas' },
          ],
        },
        {
          text: 'Новшества v0.7.0-beta (R1–R7)',
          items: [
            { text: '8. Функциональные значения', link: '/guide/architecture/08-first-class-functions' },
            { text: '9. Проекции типов', link: '/guide/architecture/09-type-projections' },
            { text: '10. Кортежи', link: '/guide/architecture/10-tuples' },
            { text: '11. Именованные типы', link: '/guide/architecture/11-named-types' },
            { text: '12. Литеральные типы', link: '/guide/architecture/12-literal-types' },
          ],
        },
        {
          text: 'Проверка результата',
          items: [
            { text: '13. Тестирование', link: '/guide/architecture/13-testing' },
          ],
        },
        {
          text: 'Новшества v0.10.0-beta',
          items: [
            { text: '14. Опциональная цепочка и значение по умолчанию', link: '/guide/architecture/14-null-safety' },
            { text: '15. Интерполяция строк', link: '/guide/architecture/15-string-interpolation' },
          ],
        },
        {
          text: 'Справочно',
          items: [
            { text: 'Playground', link: '/guide/playground' },
            { text: 'Пакеты', link: '/packages' },
            { text: 'Ограничения', link: '/limitations' },
            { text: 'Снятые ограничения', link: '/limitations-resolved' },
            { text: 'Коды диагностик', link: '/diagnostics' },
            { text: 'Правила линтера', link: '/lint-rules' },
            { text: 'Backlog', link: '/backlog' },
            { text: 'Backlog: архив', link: '/backlog-archive' },
            { text: 'Демо', link: '/demo/README' },
            { text: 'Release notes', link: '/release-notes/README' },
          ],
        },
      ],
      '/': [
        {
          text: 'Документация',
          items: [
            { text: 'Руководство', link: '/guide/' },
            { text: 'Playground', link: '/guide/playground' },
            { text: 'Пакеты', link: '/packages' },
            { text: 'Ограничения', link: '/limitations' },
            { text: 'Снятые ограничения', link: '/limitations-resolved' },
            { text: 'Коды диагностик', link: '/diagnostics' },
            { text: 'Правила линтера', link: '/lint-rules' },
            { text: 'Backlog', link: '/backlog' },
            { text: 'Backlog: архив', link: '/backlog-archive' },
            { text: 'Демо', link: '/demo/README' },
          ],
        },
        {
          text: 'Release notes',
          items: [
            { text: 'Обзор', link: '/release-notes/README' },
            { text: 'v0.12.0-beta (черновик)', link: '/release-notes/v0.12.0-beta' },
            { text: 'v0.11.0-beta', link: '/release-notes/v0.11.0-beta' },
            { text: 'v0.10.0-beta', link: '/release-notes/v0.10.0-beta' },
            { text: 'v0.9.0-beta', link: '/release-notes/v0.9.0-beta' },
            { text: 'v0.8.0-beta', link: '/release-notes/v0.8.0-beta' },
            { text: 'v0.7.0-beta', link: '/release-notes/v0.7.0-beta' },
            { text: 'v0.6.0-beta', link: '/release-notes/v0.6.0-beta' },
            { text: 'v0.5.0-beta', link: '/release-notes/v0.5.0-beta' },
            { text: 'v0.4.0-beta', link: '/release-notes/v0.4.0-beta' },
            { text: 'v0.3.0-beta', link: '/release-notes/v0.3.0-beta' },
            { text: 'v0.2.0-beta', link: '/release-notes/v0.2.0-beta' },
            { text: 'v0.1.0-beta', link: '/release-notes/v0.1.0-beta' },
          ],
        },
      ],
    },

    search: { provider: 'local' },
    outline: { level: [2, 3] },

    editLink: {
      pattern: `${repo}/edit/main/docs/:path`,
      text: 'Редактировать на GitHub',
    },

    socialLinks: [{ icon: 'github', link: repo }],

    footer: {
      message: 'TypedBSL — транспилятор TypedBSL в обычный BSL',
      copyright: 'MIT',
    },
  },
})
