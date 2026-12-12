---
title: "Как работает браузер: Event Loop, Critical Rendering Path, Reflow/Repaint и CORS"
short_title: "Устройство браузера и CORS"
section: "06-frontend"
order: 1
level: "Middle+"
read_time: "7 мин"
logos: ["chrome", "html5"]
tags: ["browser", "event-loop", "dom", "cors", "cookies", "frontend"]
summary: "От байтов HTML до пикселей (DOM, CSSOM, Layout, Paint, Composite), однопоточный Event Loop, микротаски и почему CORS проверяет браузер, а не сервер."
---

> [!problem] Боль в продакшене
> В таблице на 2000 строк в [[blazor-render-modes|Blazor]] / [[angular-for-dotnet-devs|Angular]] при прокрутке и наведении мыши интерфейс начинает дико тормозить (10 FPS). А при подключении нового API с другого домена в DevTools летит `CORS error`, хотя через Postman и `curl` тот же запрос прекрасно отдаёт `200 OK`!

## 1. Critical Rendering Path: от HTML до пикселей

Чтобы рисовать плавные **60 FPS**, браузер должен уложить всю работу (JS + пересчёт стилей + отрисовку) в **16.6 мс на кадр**.

![Схема Browser Critical Rendering Path: DOM, CSSOM, Layout, Paint, Composite](../diagrams/browser-crp.svg)

Ключевые выводы для разработчика:
- **CSS блокирует рендеринг** (`CSSOM`), а обычный `<script>` без `defer`/`async` блокирует даже **парсинг HTML**!
- **Reflow (Layout)** — самый дорогой шаг: изменение `width`, `height`, `top`, `margin`, `font-size` заставляет браузер пересчитывать геометрию всего поддерева!
- **Layout Thrashing:** чтение `el.offsetHeight` сразу после записи `el.style.width = ...` в цикле заставляет браузер делать синхронный Reflow на **каждой итерации**!
- **Composite-only анимации:** анимируйте только **`transform`** и **`opacity`** — они выполняются на GPU без Layout и Paint.

## 2. Event Loop: один поток на всё (JS + WASM + UI)

Вкладка браузера выполняет JavaScript (и [[blazor-render-modes|Blazor WebAssembly]]!), обработку кликов и перерисовку DOM в **одном главном потоке (Main Thread)**.

Порядок тика Event Loop:
1. Выполняется одна **Macrotask** (скрипт, `setTimeout`, клик, ответ `fetch`).
2. **Опустошается ВСЯ очередь Microtasks** (`Promise.then`, `await`, `queueMicrotask`) — пока она не станет пустой!
3. Если пора рисовать кадр → запускаются `requestAnimationFrame` → **Layout → Paint → Composite**.

> [!warning] Почему `while(true)` или тяжёлый цикл в C# Blazor WASM «вешает» вкладку
> Пока синхронный код занимает стек Main Thread (например, сортировка 500 000 строк), Event Loop не доходит до шага отрисовки — кнопка «Отмена» не нажимается, спиннер замирает. Тяжёлые вычисления на клиенте нужно либо разбивать на чанки (`await Task.Yield()` / `setTimeout`), либо выносить в **Web Worker** (или на сервер!).

## 3. CORS — почему в Postman работает, а в браузере нет

**CORS (Cross-Origin Resource Sharing)** — это механизм защиты **внутри браузера**, а НЕ фаервол на сервере!
- **Origin** = `схема + домен + порт` (`https://app.site.ru:443` ≠ `https://api.site.ru:443`).
- Когда фронтенд с `app.site.ru` делает запрос с заголовком `Authorization` или `Content-Type: application/json` на `api.site.ru`, браузер сначала шлёт **Preflight-запрос `OPTIONS`** и проверяет заголовки ответа сервера: `Access-Control-Allow-Origin`, `Access-Control-Allow-Methods`, `Access-Control-Allow-Headers`.
- **Грабли с Cookies:** если фронтенд передаёт куки (`credentials: 'include'`), сервер **НЕ имеет права** возвращать `Access-Control-Allow-Origin: *` — нужно указывать конкретный Origin + `Access-Control-Allow-Credentials: true`! (А ещё лучше — использовать [[auth-oidc-bff|BFF]], чтобы фронтенд и API вообще жили на одном Origin!)

## 4. Где браузер хранит данные

| Хранилище | Доступ из JS | Шлётся с каждым HTTP-запросом | Объём | Для чего |
| :--- | :--- | :--- | :--- | :--- |
| **`HttpOnly` Cookie** | **Нет!** (защита от XSS) | Да (автоматически) | ~4 КБ | **Сессии и Auth (BFF!)** |
| **`localStorage`** | Да (синхронный!) | Нет | ~5 МБ | Настройки UI, прогресс чтения (как на этом сайте!), **НЕ секреты!** |
| **`sessionStorage`** | Да | Нет | ~5 МБ | Состояние черновика в рамках одной вкладки |
| **`IndexedDB`** | Да (асинхронный) | Нет | Сотни МБ | Оффлайн-кэш, локальные БД в PWA/Blazor WASM |

## Практическое задание

> [!practice] Задача
> В каком порядке выведутся числа в консоли браузера и почему?
> ```javascript
> console.log("1");
> setTimeout(() => console.log("2"), 0);
> Promise.resolve().then(() => console.log("3"));
> console.log("4");
> ```

<details>
<summary>Показать разбор и решение</summary>

Вывод: **`1` → `4` → `3` → `2`**.
1. `1` и `4` — синхронный код текущей Macrotask.
2. `Promise.then` попадает в **Microtask Queue**, которая полностью очищается **сразу после** текущей макрозадачи (до следующего рендера и до таймеров) → печатается `3`.
3. `setTimeout(..., 0)` попадает в **Macrotask Queue** и выполнится только на следующем витке Event Loop → печатается `2`.
</details>
