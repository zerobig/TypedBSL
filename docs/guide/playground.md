---
layout: page
sidebar: false
footer: false
outline: false
title: Playground
description: TypedBSL Playground — редактор .tbsl с компиляцией в BSL прямо в браузере
---

<script setup>
import { withBase } from 'vitepress'

// Playground — отдельное приложение (Blazor WASM) из src/TypedBsl.Playground;
// workflow .github/workflows/pages.yml кладёт его рядом с сайтом: /TypedBSL/playground/.
// Здесь — встроенный просмотр; для полноценной работы есть отдельная вкладка.
const playgroundUrl = withBase('/playground/')
</script>

<div class="pg-embed">
  <div class="pg-embed-bar">
    <span class="pg-embed-note">
      <strong>Playground</strong> — редактор <code>.tbsl</code> → BSL в браузере:
      примеры, диагностики, копирование результата. Без установки.
    </span>
    <a class="pg-embed-open" :href="playgroundUrl" target="_blank" rel="noopener noreferrer">
      Открыть в новой вкладке ↗
    </a>
  </div>
  <iframe
    class="pg-embed-frame"
    :src="playgroundUrl"
    title="TypedBSL Playground"
    allow="clipboard-write"
  ></iframe>
</div>

<style>
/* Страница-встраивание playground: iframe занимает всю высоту под навбаром. */
.pg-embed {
  display: flex;
  flex-direction: column;
  height: calc(100vh - var(--vp-nav-height));
}

.pg-embed-bar {
  display: flex;
  align-items: center;
  justify-content: space-between;
  gap: 16px;
  flex: none;
  padding: 8px 24px;
  border-bottom: 1px solid var(--vp-c-divider);
  background-color: var(--vp-c-bg-soft);
  font-size: 13px;
  line-height: 18px;
}

.pg-embed-note {
  color: var(--vp-c-text-2);
}

.pg-embed-open {
  flex: none;
  font-weight: 500;
  color: var(--vp-c-brand-1);
  white-space: nowrap;
}

.pg-embed-open:hover {
  color: var(--vp-c-brand-2);
}

.pg-embed-frame {
  flex: 1 1 auto;
  width: 100%;
  min-height: 0;
  border: 0;
  background-color: var(--vp-c-bg);
}
</style>
