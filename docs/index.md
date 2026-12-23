---
layout: home

hero:
  name: TypedBSL
  text: Типизированный BSL для 1С:Предприятие
  tagline: >
    Статическая типизация, лямбды, generics, union-типы, pattern matching и records —
    и всё это компилируется в обычный BSL, который работает на штатной платформе.
  actions:
    - theme: brand
      text: Playground
      link: /guide/playground
    - theme: alt
      text: Руководство
      link: /guide/
    - theme: alt
      text: Исходники на GitHub
      link: https://github.com/zerobig/TypedBSL

features:
  - title: Попробовать без установки
    details: >
      Playground в браузере: пишете TypedBSL слева, видите сгенерированный BSL
      справа, ошибки компиляции — в реальном времени. Собран в WASM из того же
      компилятора.
  - title: Задачи из практики 1С
    details: >
      Двенадцать глав «до / после»: конвейеры коллекций вместо вложенных циклов,
      union-типы и исчерпывающий Выбор, Records и типизированные таблицы,
      generics, внешние декларации .d.tbsl для БСП; главы 8–12 — возможности
      ветки experiment/language-projections.
  - title: Проверено компилятором
    details: >
      Каждый пример прогнан через typedbsl --strict. Сообщения об ошибках в тексте —
      настоящий вывод компилятора, а не пересказ.
  - title: Честно об ограничениях
    details: >
      Что не поддерживается, почему и как обойти: глава 6 «Ограничения на практике»
      и полный список в docs/limitations.md.
---
