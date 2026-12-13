---
title: "Blazor в .NET 8–10: Render Modes (SSR, Server, WASM, Auto), жизненный цикл и оптимизация"
short_title: "Blazor: режимы и оптимизация"
section: "06-frontend"
order: 2
level: "Middle+"
read_time: "7 мин"
logos: ["blazor", "dotnet", "csharp"]
tags: ["blazor", "ssr", "signalr", "wasm", "frontend", "dotnet"]
summary: "Как работают 4 режима рендеринга Blazor Web App, почему Prerendering запускает OnInitialized дважды и как убрать лишние ререндеры через @key и ShouldRender."
---

> [!problem] Боль в продакшене
> В новом Blazor Web App на .NET 8/9/10 открываешь страницу заказа — и в логах БД видишь **два одинаковых `SELECT`-запроса подряд** на один клик! А в большой таблице на 500 строк ввод одной буквы в поле поиска вызывает лаг на 400 мс, потому что перерисовываются вообще все дочерние компоненты.

## Четыре режима рендеринга в современном Blazor Web App

С .NET 8 Blazor объединил Server и WebAssembly в единую модель: режим задаётся **на уровне отдельной страницы или даже одного компонента** через `@rendermode`:

![Схема 4 режимов рендеринга Blazor: Static SSR, InteractiveServer, InteractiveWASM, InteractiveAuto](../diagrams/blazor-modes.svg)

| Режим | Где крутится C# | Сеть / Память | Главный подвох |
| :--- | :--- | :--- | :--- |
| **Static SSR** (по умолчанию!) | Сервер (только HTML) | 0 RAM на сессию, мгновенный TTFB | `@onclick` не работает! Для динамики используйте `<form>` (Enhanced Navigation) и `[StreamRendering]` |
| **`InteractiveServer`** | Сервер (через SignalR WebSocket) | ~200–500 КБ RAM на пользователя (**Circuit**) | В [[openshift-kubernetes|OpenShift]] при >1 реплике нужны **Sticky Sessions** (или Azure SignalR / Redis) + при нестабильном мобильном интернете появляется экран реконнекта |
| **`InteractiveWebAssembly`** | Браузер (WASM) | 0 RAM на сервере, скачивает рантайм 2–5 МБ | Нет прямого доступа к БД — нужен HTTP API + аккуратная [[auth-oidc-bff|авторизация через BFF]] |
| **`InteractiveAuto`** | 1-й раз Server → потом WASM | Быстрый старт + разгрузка сервера | Код компонента выполняется **в двух разных средах** — сервисы данных обязаны прятаться за интерфейсом (`ServerImpl → DbContext`, `ClientImpl → HttpClient`)! |

## Жизненный цикл и классический шок с двойным `OnInitializedAsync`

Порядок вызовов при создании компонента:
1. `SetParametersAsync` (приходят `[Parameter]` от родителя)
2. `OnInitialized` / `OnInitializedAsync` (1 раз при создании)
3. `OnParametersSet` / `OnParametersSetAsync` (каждый раз при изменении параметров!)
4. `OnAfterRender(bool firstRender)` / `OnAfterRenderAsync` — **ЕДИНСТВЕННОЕ место, где безопасно вызывать `IJSRuntime`!**
5. `Dispose()` / `DisposeAsync()` — обязательно отписывайтесь от событий и `CancellationTokenSource` (см. [[dotnet-memory-gc|утечки памяти]]!).

### Почему `OnInitializedAsync` вызывается ДВАЖДЫ?
Из-за включённого по умолчанию **Prerendering**!
1. Сначала сервер быстро рендерит статический HTML (1-й вызов `OnInitializedAsync`), чтобы браузер мгновенно показал страницу.
2. Затем поднимается SignalR/WASM и компонент «оживает» интерактивно (2-й вызов `OnInitializedAsync`).

**Как не ходить в БД дважды:** используй `PersistentComponentState` (а в .NET 10 появился атрибут **`[PersistentState]`** прямо на свойстве компонента — в 1 строчку!):

```razor
@rendermode InteractiveServer
@inject IOrderService Orders

@code {
    // В .NET 10 [PersistentState] автоматически сериализует данные после Prerender
    // и восстанавливает их при подключении интерактива без повторного запроса в БД!
    [PersistentState]
    public List<OrderDto>? Items { get; set; }

    protected override async Task OnInitializedAsync()
    {
        Items ??= await Orders.GetRecentAsync();
    }
}
```

## Оптимизация рендеринга (RenderTree Diff)

Blazor строит виртуальное дерево `RenderTree`, сравнивает старое и новое, и шлёт минимальный бинарный diff в DOM. Но если родитель вызвал `StateHasChanged()`, Blazor перепроверяет **всех детей**, у которых есть не-примитивные `[Parameter]` (например, `Order` или `List<T>`), потому что не знает, мутировал ли объект внутри!

**Четыре главных ускорителя:**
1. **`@key="item.Id"` в каждом `@foreach`!** Без `@key` при вставке элемента в начало списка Blazor переписывает все DOM-узлы списка (и может перепутать состояние `<input>`!).
2. **`<Virtualize Items="allRows" Context="row">`** — для длинных списков (1000+ строк): рендерит в DOM только те ~20 строк, которые сейчас видны на экране!
3. **`ShouldRender()`** — верни `false`, если значимые поля компонента не менялись.
4. **Не делай `DbContext` Scoped в Blazor Server!** В Blazor Server `Scoped` = время жизни всей вкладки (часы!), а два компонента на странице могут обратиться к нему параллельно → краш! Всегда инжекти **`IDbContextFactory<AppDbContext>`** (см. [[di-lifetimes-captive-dependency|DI Lifetimes]]).

## Практическое задание

> [!practice] Задача (посмотри реальный компонент и его bUnit-тесты в `examples/05-BlazorMiniApp` и `examples/04-TestingXunitAndBunit`)
> В компоненте Blazor Server подписались на singleton-сервис уведомлений:
> ```csharp
> protected override void OnInitialized() => Notifier.OnMessage += HandleMessage;
> private void HandleMessage(string msg) { _messages.Add(msg); StateHasChanged(); }
> ```
> Назови **две критические ошибки** в этом коде, которые сломают приложение под нагрузкой!

<details>
<summary>Показать разбор и решение</summary>

1. **Утечка памяти (Memory Leak):** компонент не реализует `IDisposable` и не отписывается (`Notifier.OnMessage -= HandleMessage`). Singleton `Notifier` будет вечно держать ссылки на все закрытые экземпляры компонента и их графы объектов!
2. **Краш потока рендеринга (`InvalidOperationException: The current thread is not associated with the Dispatcher`):** событие от `Notifier` может прийти из фонового потока (например, из [[rabbitmq-architecture|RabbitMQ]] консьюмера), а `StateHasChanged()` нельзя вызывать напрямую из чужого потока — обязательно оборачивать в **`await InvokeAsync(StateHasChanged)`**!
</details>

**См. также:** [[blazor-bunit-testing|Тестирование Blazor в bUnit]], [[maui-blazor-hybrid|MAUI и Blazor Hybrid]], [[browser-rendering-pipeline|Устройство браузера]].
