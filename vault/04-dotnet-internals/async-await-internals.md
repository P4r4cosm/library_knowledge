---
title: "async/await под капотом: State Machine, ThreadPool, ValueTask и CancellationToken"
short_title: "async/await под капотом"
section: "04-dotnet-internals"
order: 4
level: "Senior"
read_time: "7 мин"
logos: ["csharp", "dotnet"]
tags: ["async", "await", "threadpool", "valuetask", "cancellationtoken", "dotnet-internals"]
summary: "Что реально генерирует компилятор для async-метода, почему .Result/.Wait() вешают сервер (ThreadPool Starvation) и когда нужен ValueTask."
---

> [!problem] Боль в продакшене
> При скачке трафика до 300 RPS ASP.NET Core внезапно перестаёт отвечать даже на `/health/live`, хотя CPU загружен всего на 12% и база отвечает за 5 мс. Профилировка показывает **ThreadPool Starvation** (голодание пула потоков): в одном вспомогательном сервисе разработчик написал `httpClient.GetStringAsync(url).Result` внутри синхронного метода.

## Главный миф: «`async/await` создаёт новый поток»

**НЕТ!** Для I/O-операций (запрос в PostgreSQL, HTTP-вызов, чтение сокета, RabbitMQ) **никакого фонового потока не существует**!
1. Поток `ThreadPool` отправляет пакет в сетевую карту (IOCP в Windows / `epoll` в Linux) и **сразу возвращается в `ThreadPool` обслуживать другие HTTP-запросы**.
2. Компилятор C# превращает твой `async`-метод в **конечный автомат (State Machine — `struct : IAsyncStateMachine`)** с номером шага `state` и полями для локальных переменных.
3. Когда сетевая карта получает ответ от БД, ОС сигнализирует IOCP/epoll, и **любой свободный поток `ThreadPool`** продолжает выполнение автомата с сохранённого шага `state`!

Именно поэтому 16 потоков `ThreadPool` в ASP.NET Core спокойно держат **10 000 одновременных HTTP-запросов** — пока никто не блокирует потоки!

## Sync-over-Async: как `.Result` и `.Wait()` убивают прод

Когда ты пишешь `task.Result` или `task.Wait()`:
- Текущий поток `ThreadPool` **засыпает и ждёт**, но НЕ возвращается в пул.
- Если в старом UI (WPF / WinForms / старый ASP.NET) был `SynchronizationContext`, происходит мгновенный **Deadlock** (поток заблокирован и ждёт продолжение, которое само ждёт освобождения этого же потока).
- В современном ASP.NET Core `SynchronizationContext` **отсутствует** (`null`), поэтому классического дедлока нет — вместо него приходит **ThreadPool Starvation**: все потоки пула заблокированы на `.Result`, а новые потоки `ThreadPool` добавляет медленно (алгоритм hill-climbing ~1–2 потока в секунду!). Сервис «замерзает» на десятки секунд при пустом CPU.

**Правило железобетонное:** async all the way down. Никогда не используйте `.Result`, `.Wait()`, `.GetAwaiter().GetResult()` в веб-приложениях!

## `ConfigureAwait(false)` — нужен ли в 2026 году?

- **В коде приложения ASP.NET Core:** `SynchronizationContext.Current == null`, поэтому `ConfigureAwait(false)` технически ничего не меняет.
- **В NuGet-библиотеках общего назначения** (которые могут подключить в [[maui-blazor-hybrid|.NET MAUI]], Blazor, WPF): **обязательно ставьте `ConfigureAwait(false)`**, чтобы не гонять продолжения через UI-поток и не ловить дедлоки у потребителей библиотеки.

## `Task<T>` vs `ValueTask<T>`

`Task<T>` — это **класс** (аллокация в куче). Если метод **в 95% случаев завершается синхронно** (например, чтение из локального кэша [[caching-hybridcache-redis|HybridCache]] или чтение из буфера сокета), выделять `Task<T>` на каждый хит — лишняя нагрузка на [[dotnet-memory-gc|GC]].

`ValueTask<T>` — это **`struct`** (дискриминированное объединение: либо сразу готовое значение `T`, либо обёртка над `Task<T>` / `IValueTaskSource<T>`):

```csharp
public ValueTask<Product?> GetProductAsync(int id, CancellationToken ct)
{
    // Быстрый путь (кэш-хит): 0 аллокаций!
    if (_memoryCache.TryGetValue(id, out Product? cached))
        return ValueTask.FromResult(cached);

    // Медленный путь (идём в БД): возвращаем Task внутри ValueTask
    return new ValueTask<Product?>(LoadFromDbAsync(id, ct));
}
```

> [!warning] Жёсткие правила `ValueTask<T>` (нарушишь = баг в рантайме!)
> `ValueTask<T>` можно `await`-ить **строго ОДИН раз**! Нельзя делать:
> - двойной `await vt; await vt;`;
> - сохранять `ValueTask` в словарь/кэш;
> - вызывать `vt.GetAwaiter().GetResult()` до завершения (`!vt.IsCompleted`).
> Если нужно передать в `Task.WhenAll(...)` — сначала вызови `.AsTask()`.

## `CancellationToken` — гигиена продакшена

Если клиент закрыл вкладку, потерял связь или истёк таймаут прокси (см. [[openshift-kubernetes|OpenShift Route]]), ASP.NET Core отменяет `HttpContext.RequestAborted`. Прокидывайте `CancellationToken ct` **во все слои**: контроллер → сервис → EF Core / Dapper → `HttpClient` → `Task.Delay`.
Иначе тяжёлый SQL-запрос продолжит грузить PostgreSQL ещё 30 секунд после того, как клиент уже ушёл!

```csharp
// ПЛОХО: забыли прокинуть ct + async void (убьёт весь процесс при исключении!)
async void FireAndForget() { await DoWorkAsync(); }

// ХОРОШО: прокидываем ct и обрабатываем OperationCanceledException без паники в логах Error
app.MapGet("/api/report", async (ReportService svc, CancellationToken ct) =>
{
    return Results.Ok(await svc.BuildAsync(ct));
});
```

## Практическое задание

> [!practice] Задача
> Посмотри на два метода. Чем они отличаются с точки зрения аллокаций, стека исключений и поведения `using`?
> ```csharp
> // Вариант A (eliding async/await)
> public Task<Order?> GetA(Guid id, CancellationToken ct)
> {
>     using var scope = _logger.BeginScope("Order {Id}", id);
>     return _db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
> }
>
> // Вариант B
> public async Task<Order?> GetB(Guid id, CancellationToken ct)
> {
>     using var scope = _logger.BeginScope("Order {Id}", id);
>     return await _db.Orders.FirstOrDefaultAsync(o => o.Id == id, ct);
> }
> ```

<details>
<summary>Показать разбор и решение</summary>

**Вариант A — сломан!** Из-за отсутствия `await` метод синхронно запускает `FirstOrDefaultAsync`, получает ещё **незавершённый** `Task`, и при `return` немедленно вызывает `scope.Dispose()`! В итоге лог-скоуп (или `using var db = ...`, или `try/catch`!) закроется **ДО** того, как выполнится запрос к БД!

**Практическое правило:** опускать `async/await` (`return Task` напрямую) допустимо **только** в тривиальных однострочных прокси-методах без `using`, без `try/catch` и без `AsyncLocal`. Во всех остальных случаях лучше писать `async/await` — цена state machine ничтожна по сравнению с таким багом.
</details>
