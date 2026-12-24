---
title: "DI в ASP.NET Core: Lifetimes, Captive Dependency, IServiceScopeFactory и Keyed Services"
short_title: "DI Lifetimes и Captive Dep"
section: "05-backend-aspnet"
order: 1
level: "Middle+"
read_time: "6 мин"
logos: ["dotnet", "csharp"]
tags: ["di", "aspnet-core", "captive-dependency", "keyed-services", "backend"]
summary: "Как устроены Singleton, Scoped и Transient в .NET DI, почему Captive Dependency кладёт прод и как правильно инжектить DbContext в BackgroundService."
---

> [!problem] Боль в продакшене
> В `BackgroundService` (который в DI является `Singleton`) нужно каждые 5 секунд читать таблицу [[transactional-outbox|Outbox]] через `AppDbContext` (`Scoped`). Или кто-то случайно внедрил `Scoped`-репозиторий в `Singleton`-кэш. Результат в проде: либо `InvalidOperationException` при старте, либо (если отключили валидацию / обошли её) — **два параллельных HTTP-запроса лезут в один и тот же `DbContext` одновременно** и роняют сервис с `A second operation was started on this context instance`!

## Три времени жизни в `Microsoft.Extensions.DependencyInjection`

| Lifetime | Когда создаётся | Когда вызывается `Dispose()` | Типичные сервисы |
| :--- | :--- | :--- | :--- |
| **Singleton** | 1 раз на всё приложение | При остановке хоста (`IHost`) | Кэши, конфигурации, `IMeterFactory`, `ConnectionMultiplexer` (Redis), `BackgroundService` |
| **Scoped** | 1 раз на HTTP-запрос (или ручной `IServiceScope`) | В конце HTTP-запроса / `scope.Dispose()` | **`DbContext`**, Unit of Work, `CurrentUserContext`, бизнес-хендлеры |
| **Transient** | При **каждом** запросе из контейнера | В конце **того скоупа**, из которого был разрешён! | Лёгкие stateless-валидаторы, мапперы |

## Главная ловушка: Captive Dependency (Пленённая зависимость)

Правило одно: **сервис с более длинным временем жизни НЕ имеет права напрямую зависеть от сервиса с более коротким временем жизни!**
- `Singleton → Scoped` = **НЕЛЬЗЯ!** (`Scoped` окажется «в плену» у `Singleton` и будет жить вечно, теряя потокобезопасность и копя [[ef-core-change-tracker|Change Tracker]] до OOM).
- `Singleton → Transient (с IDisposable)` = **утечка памяти!** Если Transient-сервис реализует `IDisposable`, корневой контейнер держит на него ссылку до завершения приложения.

В режиме `Development` ASP.NET Core сам включает `ValidateScopes = true` и падает при старте. **Рекомендация:** включите `ValidateScopes = true` и `ValidateOnBuild = true` **также в Production** (через `builder.Host.UseDefaultServiceProvider(...)`), чтобы обнаруживать ошибки регистрации зависимостей при старте контейнера, а не во время обработки запросов.

## Как правильно брать `Scoped` (`DbContext`) внутри `Singleton` / `BackgroundService`

Инжектите **`IServiceScopeFactory`** и создавайте чистый скоуп на каждую итерацию цикла:

```csharp
public sealed class OutboxProcessor(IServiceScopeFactory scopeFactory, ILogger<OutboxProcessor> logger)
    : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(2));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            // Новый Scoped-контейнер на каждый тик → чистый DbContext и честный DisposeAsync()!
            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            await ProcessBatchAsync(db, stoppingToken);
        }
    }
}
```

## Keyed Services (.NET 8 / 9 / 10) — прощай, костыльные фабрики!

Раньше, если у тебя было две реализации `INotificationSender` (`Email` и `Sms`), приходилось инжектить `IEnumerable<INotificationSender>` и искать нужную через `.First(x => x.Channel == ...)` или писать фабрику. В современном .NET есть **Keyed Services**:

```csharp
// Регистрация в Program.cs
builder.Services.AddKeyedScoped<INotificationSender, EmailSender>("email");
builder.Services.AddKeyedScoped<INotificationSender, SmsSender>("sms");

// Внедрение прямо в конструктор или Minimal API эндпоинт:
public sealed class OrderHandler(
    [FromKeyedServices("email")] INotificationSender emailSender,
    [FromKeyedServices("sms")] INotificationSender smsSender)
{
    public Task NotifyAsync(Order o, CancellationToken ct) => emailSender.SendAsync(o, ct);
}
```

> [!warning] Ещё одна тонкость в Blazor Server!
> В [[blazor-render-modes|Blazor InteractiveServer]] `Scoped`-сервис живёт не «один клик», а **всё время жизни WebSocket-сессии (Circuit)** пользователя — иногда часами! Поэтому инжектить `AppDbContext` напрямую в Blazor-компонент опасно: используйте **`IDbContextFactory<AppDbContext>`** и создавайте короткий контекст на каждую операцию!

## Практическое задание

> [!practice] Задача
> В приложении зарегистрированы:
> ```csharp
> builder.Services.AddSingleton<OrderCache>();
> builder.Services.AddTransient<AuditWriter>(); // реализует IDisposable
> ```
> Сервис `OrderCache` (Singleton) внедряет `IServiceProvider` и в методе `Refresh()` вызывает `var writer = _sp.GetRequiredService<AuditWriter>();` без создания скоупа и без `using`. Что произойдёт через 100 000 вызовов `Refresh()`?

<details>
<summary>Показать разбор и решение</summary>

Произойдёт **утечка памяти (OOM)**!
Когда `Transient`-сервис, реализующий `IDisposable`, запрашивается напрямую из корневого `IServiceProvider` (root container), DI-контейнер складывает ссылку на **каждый** созданный экземпляр `AuditWriter` во внутренний список `_disposables` корневого контейнера, чтобы вызвать `Dispose()` при остановке сервера. GC не может их собрать (см. [[dotnet-memory-gc|GC Roots]]).

**Исправление:** создавать `using var scope = _scopeFactory.CreateScope();` — тогда при выходе из блока `scope.Dispose()` вызовет `Dispose()` у `AuditWriter` и немедленно освободит ссылку для GC.
</details>

**См. также:** [[solid-principles-dotnet|SOLID (DIP и DI)]], [[patterns-creational-dotnet|Порождающие паттерны (Factory / Singleton через DI)]], [[patterns-structural-dotnet|Decorator в DI]].
