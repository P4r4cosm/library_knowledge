---
title: "Rate Limiting, Output Caching, Channel<T> и Graceful Shutdown в ASP.NET Core"
short_title: "RateLimit, Channel и Shutdown"
section: "05-backend-aspnet"
order: 8
read_time: "6 мин"
logos: ["dotnet", "redis", "openshift"]
tags: ["rate-limiting", "output-caching", "channels", "graceful-shutdown", "aspnet-core"]
summary: "Как защитить API от DDoS и всплесков трафика встроенным RateLimiter, строить асинхронные очереди в памяти через Channel<T> и не терять задачи при рестарте пода."
---

> [!problem] Боль в продакшене
> 1) Один интеграционный клиент зациклил свой скрипт и начал слать **2000 запросов в секунду** на тяжёлый эндпоинт генерации отчёта — и положил базу данных для **всех** остальных клиентов!
> 2) Разработчик запустил фоновую задачу через `_ = Task.Run(() => SendEmailAsync())` прямо из контроллера. При деплое новой версии [[openshift-kubernetes|OpenShift]] послал `SIGTERM` — под выключился за 2 секунды и **тихо оборвал 40 недоотправленных задач**!

## 1. Встроенный Rate Limiting (`Microsoft.AspNetCore.RateLimiting`)

Защищает твои сервисы и БД от перегрузки на входе, отвечая вежливым **`429 Too Many Requests`** (+ заголовок `Retry-After`). Поддерживает 4 алгоритма из коробки:
- **Fixed Window** — N запросов за окно (простой, но допускает всплеск на стыке окон).
- **Sliding Window** — плавное скользящее окно.
- **Token Bucket** — разрешает короткие всплески (*burst*), но ограничивает среднюю скорость (лучший выбор для API!).
- **Concurrency Limiter** — не более N **одновременно выполняющихся** тяжёлых запросов (идеально для экспорта PDF/Excel!).

```csharp
// Лимитируем каждого авторизованного пользователя отдельно (а не всех под одну гребёнку!)
builder.Services.AddRateLimiter(opt =>
{
    opt.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    opt.AddPolicy("per-user-api", httpContext =>
    {
        var key = httpContext.User.Identity?.Name
               ?? httpContext.Connection.RemoteIpAddress?.ToString()
               ?? "anon";
        return RateLimitPartition.GetTokenBucketLimiter(key, _ => new TokenBucketRateLimiterOptions
        {
            TokenLimit = 30,             // максимальный всплеск
            TokensPerPeriod = 10,        // пополнение каждые 10 сек
            ReplenishmentPeriod = TimeSpan.FromSeconds(10),
            QueueLimit = 0               // сразу отвечать 429, не копить очередь в памяти!
        });
    });
});
```

*(Важно: встроенный RateLimiter работает в памяти каждого пода; для точного глобального лимита на 10 подов используйте Redis Rate Limiter или API Gateway / YARP / Nginx.)*

## 2. Output Caching — кэширование готового HTTP-ответа (0 JSON-сериализации!)

В отличие от [[caching-hybridcache-redis|HybridCache]] (который кэширует C#-объекты), **Output Caching** кэширует **готовые байты HTTP-ответа** (в RAM или в Redis!) ещё на уровне [[aspnet-middleware-problemdetails|Middleware Pipeline]] — даже эндпоинт и сериализатор JSON не запускаются!
- Встроена защита от **Cache Stampede** (locking) и сброс по тегам (`IOutputCacheStore.EvictByTagAsync("catalog", ct)`).

```csharp
app.MapGet("/api/catalog/popular", GetPopularAsync)
   .CacheOutput(p => p.Expire(TimeSpan.FromMinutes(2)).SetVaryByQuery("category").Tag("catalog"));
```

## 3. `System.Threading.Channels` (`Channel<T>`) — правильная очередь внутри процесса

Никогда не делайте `_ = Task.Run(...)` («fire-and-forget») в контроллере: вы теряете исключения, теряете [[di-lifetimes-captive-dependency|Scoped-сервисы]] (они уже задиспозены!) и рискуете убить процесс при рестарте или по OOM при лавине задач!

Для **некритичных** фоновых задач внутри процесса (отправка метрик, прогрев кэша, аудит-логи; а для бизнес-критичных — только [[transactional-outbox|Transactional Outbox]]!) используйте **`Channel.CreateBounded<T>`** + `BackgroundService`:

```csharp
// Регистрируем как Singleton с жёстким лимитом (Backpressure — защита от OOM!)
var channel = Channel.CreateBounded<AuditEvent>(new BoundedChannelOptions(capacity: 1000)
{
    FullMode = BoundedChannelFullMode.Wait, // или DropOldest для телеметрии
    SingleReader = true                     // оптимизация без лишних блокировок!
});

// Producer (в контроллере — мгновенно и без блокировки потока!):
await channel.Writer.WriteAsync(evt, ct);

// Consumer (в BackgroundService):
protected override async Task ExecuteAsync(CancellationToken stoppingToken)
{
    // Читаем асинхронно, пока канал не закроют при остановке!
    await foreach (var item in channel.Reader.ReadAllAsync(stoppingToken))
    {
        await WriteAuditAsync(item, CancellationToken.None);
    }
}
```

## 4. Graceful Shutdown: как не терять задачи при выкатке в OpenShift

Когда Kubernetes/OpenShift обновляет деплоймент:
1. Поду приходит `SIGTERM` → ASP.NET Core отменяет `IHostApplicationLifetime.ApplicationStopping` и `stoppingToken` у всех `BackgroundService`.
2. Kestrel перестаёт принимать новые подключения, но даёт текущим HTTP-запросам спокойно завершиться (в пределах `HostOptions.ShutdownTimeout` — по умолчанию **30 секунд**, согласуйте с `terminationGracePeriodSeconds` в YAML!).
3. В `BackgroundService` с `Channel<T>`: в методе `StopAsync` вызовите `channel.Writer.TryComplete()`, чтобы воркер **успел дочитать и дообработать оставшиеся в канале элементы**, прежде чем процесс выйдет!

> [!warning] Ловушка `UseOutputCache` с авторизованными запросами
> По умолчанию Output Caching **НЕ кэширует** ответы на запросы с заголовком `Authorization` или куками (чтобы случайно не отдать приватный ответ Васи Пете!). Не пытайтесь ломать это поведение для приватных страниц — кэшируйте через OutputCache публичные справочники, а персональные данные кладите в [[caching-hybridcache-redis|HybridCache]] с ключом `user:{userId}:...`.

## Практическое задание

> [!practice] Задача (рабочая реализация Bounded `Channel<T>` с Graceful Drain и xUnit-тестом лежит в `examples/03-DotNetInternals` и `examples/04-TestingXunitAndBunit`)
> Разработчик создал `Channel.CreateUnbounded<EmailJob>()` для отправки писем из ASP.NET Core. Ночью SMTP-сервер завис на 3 часа, а пользователи продолжали регистрироваться (50 писем в секунду). Что случится с подом ASP.NET Core и как исправить архитектуру?

<details>
<summary>Показать разбор и решение</summary>

1. `CreateUnbounded` не имеет ограничения по размеру — за 3 часа в RAM скопится **540 000 объектов**, под упадёт с **`OOMKilled`**, и **все 540 000 писем будут безвозвратно потеряны!**
2. **Двойное исправление:**
   - Для **in-memory** очередей всегда используйте `Channel.CreateBounded<T>(capacity)` (защита памяти через backpressure).
   - А отправка писем при регистрации — это **бизнес-важная задача, которая должна пережить рестарт пода**, поэтому ей вообще не место в `Channel<T>` в RAM! Её нужно сохранять через **[[transactional-outbox|Transactional Outbox]] + [[rabbitmq-architecture|RabbitMQ]]**!
</details>

**См. также:** [[dotnet-livecoding-applied-tasks|Реализация Sliding Window Rate Limiter с нуля на C#]], [[async-await-internals|async/await и ThreadPool]].
