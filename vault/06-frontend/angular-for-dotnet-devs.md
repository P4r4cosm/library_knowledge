---
title: "Angular глазами .NET-разработчика: Standalone, Signals, RxJS и DI"
short_title: "Angular для .NET-дева"
section: "06-frontend"
order: 3
level: "Middle+"
read_time: "6 мин"
logos: ["angular", "typescript"]
tags: ["angular", "typescript", "signals", "rxjs", "frontend"]
summary: "Почему Angular — самый «энтерпрайзный» и понятный фреймворк для бэкендера на C#, как работают Signals, RxJS и встроенный DI."
---

> [!problem] Боль в продакшене
> В корпоративных .NET-командах фронтенд чаще всего пишут либо на [[blazor-render-modes|Blazor]], либо на **Angular** (реже React). Бэкендер на C# открывает Angular-проект и сначала тонет в старых гайдах с `NgModule`, `Zone.js` и вложенных `subscribe()`, хотя современный Angular (v17–v20+) стал на удивление простым и очень похожим на ASP.NET Core!

## Почему .NET-разработчику в Angular максимально комфортно

| Концепция в ASP.NET Core / C# | Прямой аналог в Angular |
| :--- | :--- |
| Строгая типизация C# + интерфейсы | **TypeScript** (из коробки, без выбора конфигов) |
| Встроенный DI-контейнер (`AddSingleton`/`AddScoped`) | **Иерархический DI** (`@Injectable({ providedIn: 'root' })` или `providers` на компоненте) |
| `HttpClient` + `DelegatingHandler` | `HttpClient` + функциональные **`HttpInterceptorFn`** |
| Middleware / Filters (`AuthorizeAttribute`) | Route **Guards** (`CanActivateFn`) и **Resolvers** |
| Blazor `@if`, `@foreach` | Новый встроенный Control Flow **`@if`, `@for (...; track item.id)`** |

## 1. Прощай, `NgModule` — здравствуйте, Standalone Components и Signals!

Современный Angular больше не требует громоздких `NgModule`. Компонент сам указывает свои зависимости, а реактивное состояние строится на **Signals** (простые синхронные реактивные примитивы вместо тяжёлых `BehaviorSubject` и магии `Zone.js`!):

```typescript
import { Component, computed, inject, signal } from '@angular/core';
import { OrderApiService } from './order-api.service';

@Component({
  selector: 'app-cart-summary',
  standalone: true, // по умолчанию true в Angular 19+
  template: `
    <h3>Корзина ({{ count() }} шт.) — {{ total() }} ₽</h3>
    @for (item of items(); track item.id) {
      <div>{{ item.name }} — {{ item.price }} ₽</div>
    } @empty {
      <p>Корзина пуста</p>
    }
    <button (click)="addDemo()">+ Добавить</button>
  `
})
export class CartSummaryComponent {
  // inject() работает ровно как DI-конструктор в C#!
  private readonly api = inject(OrderApiService);

  // Реактивное состояние (Signal)
  readonly items = signal<Array<{ id: number; name: string; price: number }>>([]);

  // Автоматически пересчитывается ТОЛЬКО когда меняется items()!
  readonly count = computed(() => this.items().length);
  readonly total = computed(() => this.items().reduce((acc, x) => acc + x.price, 0));

  addDemo() {
    this.items.update(list => [...list, { id: Date.now(), name: 'Книга .NET', price: 1500 }]);
  }
}
```

## 2. Signals vs RxJS — когда что брать

- **Signals:** синхронное состояние UI (фильтры, счётчики, производные значения `computed()`, входные параметры `input()`). Идут к **Zoneless** Change Detection — обновляют точечно только изменившийся узел DOM (см. [[browser-rendering-pipeline|Reflow/Repaint]]).
- **RxJS (`Observable`):** асинхронные потоки событий во времени! Незаменим для:
  - Живого поиска (`debounceTime(300)` + `distinctUntilChanged()` + **`switchMap()`** — автоматически отменяет предыдущий HTTP-запрос, если пользователь продолжил печатать!).
  - Потоков WebSockets / SignalR и сложных HTTP retry-цепочек.

```typescript
// Классика RxJS, которую трудно написать красиво на одних Promise:
searchControl.valueChanges.pipe(
  debounceTime(300),
  distinctUntilChanged(),
  switchMap(q => this.http.get<Product[]>(`/api/products?q=${q}`)),
  takeUntilDestroyed() // автоматическая отписка при уничтожении компонента!
).subscribe(results => this.products.set(results));
```

## 3. Грабли Angular, которые ловят бэкендеры

> [!warning] Топ-3 ошибки при переходе с C# на Angular
> 1. **Утечка подписок `Observable.subscribe()`:** если подписаться на долгоживущий поток (например, WebSocket или сервис событий) без `takeUntilDestroyed()` или `async`-пайпа в шаблоне, подписка останется жить вечно (ровно та же проблема, что и `event` без `Dispose` в [[blazor-render-modes|Blazor]]!).
> 2. **Вложенные `subscribe()` вместо `switchMap` / `concatMap`:** порождает гонки (Race Conditions), когда ответ на 1-й запрос пришёл позже 2-го и перезаписал свежие данные на экране!
> 3. **Мутация объекта при `ChangeDetectionStrategy.OnPush`:** при `OnPush` Angular проверяет изменение ссылок (`===`). Вместо `this.items.push(x)` всегда создавайте новый массив/сигнал: `[...list, x]`.

## Практическое задание

> [!practice] Задача
> Пользователь быстро вводит в поле поиска слово `docker` (6 символов за 400 мс). Почему для отправки HTTP-запросов поиска в RxJS нужно использовать **`switchMap`**, а для кнопки «Отправить платёж» — **`exhaustMap`**? Что произойдёт, если перепутать их местами?

<details>
<summary>Показать разбор и решение</summary>

- **`switchMap` (для поиска / чтения):** при новом событии **отменяет** предыдущий незавершённый HTTP-запрос (шлёт `AbortController` в браузере!) и подписывается только на самый свежий. Если поставить `switchMap` на кнопку «Оплатить» и юзер кликнет дважды — 1-й запрос отменится на клиенте (но сервер уже мог списать деньги!) и улетит 2-й!
- **`exhaustMap` (для кнопок сабмита / оплаты):** **игнорирует** все повторные клики, пока текущий HTTP-запрос не завершится (идеальная клиентская защита от дабл-клика в паре с серверным [[concurrency-locking-idempotency|Idempotency-Key]]!).
</details>
