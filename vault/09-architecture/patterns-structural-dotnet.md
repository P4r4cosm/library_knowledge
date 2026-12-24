---
title: "Структурные паттерны в .NET: Decorator, Adapter, Facade и Proxy"
short_title: "Структурные паттерны (GoF)"
section: "09-architecture"
order: 6
read_time: "7 мин"
logos: ["csharp", "dotnet"]
tags: ["design-patterns", "gof", "decorator", "adapter", "facade", "proxy", "csharp"]
summary: "Четыре главных структурных паттерна в ASP.NET Core: навешивание кэша и метрик через Decorator, изоляция внешних SDK через Adapter, Facade и Proxy."
---

> [!problem] Проблема в продакшене
> В `ProductRepository.GetByIdAsync()` последовательно добавили чтение из [[caching-inmemory-vs-redis|Redis]], замер времени для [[prometheus-grafana|Prometheus]], логирование в [[opentelemetry-dotnet|Serilog]] и обработку ретраев. Метод из 8 строк SQL превратился в 90 строк мешанины, которую невозможно читать и тестировать отдельно от кэша и метрик.

Структурные паттерны отвечают за **композицию объектов и контроль границ** — как склеить существующие классы, не переписывая их изнутри.

## 1. Decorator (Декоратор) — главный структурный паттерн бэкенда

**Идея:** оборачиваем объект в другой класс с **тем же самым интерфейсом**, добавляя сквозную функциональность (кэширование, логирование, метрики, валидацию, ретраи) *до* и *после* вызова оригинала.

В самом .NET классические декораторы: `BufferedStream` → `GZipStream` → `CryptoStream` → `FileStream` (все реализуют `Stream`!) и цепочка `DelegatingHandler` вокруг `HttpClient`.

```csharp
public interface IProductCatalog
{
    Task<ProductDto?> GetByIdAsync(int id, CancellationToken ct);
}

// 1. Чистая реализация — знает только про БД (соблюдает SRP!)
public sealed class EfProductCatalog(ShopDbContext db) : IProductCatalog
{
    public Task<ProductDto?> GetByIdAsync(int id, CancellationToken ct) =>
        db.Products.AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new ProductDto(p.Id, p.Name, p.Price))
            .FirstOrDefaultAsync(ct);
}

// 2. Декоратор кэширования — реализует тот же IProductCatalog и оборачивает inner!
public sealed class CachedProductCatalog(
    IProductCatalog inner,
    IMemoryCache cache) : IProductCatalog
{
    public Task<ProductDto?> GetByIdAsync(int id, CancellationToken ct) =>
        cache.GetOrCreateAsync($"product:{id}", entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
            return inner.GetByIdAsync(id, ct);
        });
}
```

### Как зарегистрировать Decorator в стандартном .NET DI (без сторонних пакетов или со Scrutor)
```csharp
// Без библиотек: регистрируем конкретный класс + фабрику интерфейса
builder.Services.AddScoped<EfProductCatalog>();
builder.Services.AddScoped<IProductCatalog>(sp =>
    new CachedProductCatalog(
        sp.GetRequiredService<EfProductCatalog>(),
        sp.GetRequiredService<IMemoryCache>()));

// Либо с популярным пакетом Scrutor (1 строчка!):
// builder.Services.AddScoped<IProductCatalog, EfProductCatalog>();
// builder.Services.Decorate<IProductCatalog, CachedProductCatalog>();
```

## 2. Adapter (Адаптер / Anti-Corruption Layer)

**Идея:** переводит неудобный или внешний интерфейс (сторонний NuGet SDK, legacy SOAP-сервис, платёжный шлюз) в чистый интерфейс твоего приложения.

- **Отличие от Decorator:** Decorator сохраняет *тот же* интерфейс и добавляет поведение; **Adapter меняет интерфейс** (например, превращает `YooKassaClient.CreatePaymentV3(...)` с его специфичными статусами в твой `IPaymentGateway.ChargeAsync(...)`).
- **Практическая ценность:** при обновлении или смене стороннего провайдера меняется **только один класс-адаптер**, а не весь проект (прямая реализация DIP из [[solid-principles-dotnet|SOLID]]).

```csharp
// Внешний неудобный SDK (чужой контракт, который нельзя менять)
public sealed class LegacySmsSdk
{
    public int PushText(string phoneDigits, string msg, bool urgent) => 200;
}

// Адаптер приводит чужой API к нашему интерфейсу INotificationSender
public sealed class LegacySmsAdapter(LegacySmsSdk sdk) : ISmsSender
{
    public Task<bool> SendAsync(PhoneNumber phone, string message, CancellationToken ct)
    {
        int code = sdk.PushText(phone.NormalizedDigits, message, urgent: false);
        return Task.FromResult(code == 200);
    }
}
```

## 3. Facade (Фасад)

**Идея:** прячет сложную последовательность вызовов к 3–5 подсистемам за одним простым методом для клиента.

- **Пример:** `OrderPlacementFacade.PlaceOrderAsync(...)` внутри проверяет остатки в `InventoryClient`, рассчитывает скидки в `PricingEngine`, сохраняет заказ и [[transactional-outbox|Outbox-событие]] в `ShopDbContext`.
- **Отличие от Adapter:** Adapter подгоняет **один** чужой интерфейс под ожидаемый контракт; Facade **упрощает** работу с целой группой сложных компонентов, создавая новый высокоуровневый интерфейс.

## 4. Proxy (Заместитель)

**Идея:** объект с тем же интерфейсом, что и оригинал, но его цель — **контроль доступа, ленивое создание или удалённый вызов**, а не добавление произвольных слоёв поведения:
- **Virtual Proxy:** отложенная загрузка тяжёлого объекта при первом обращении (`Lazy<T>`).
- **Protection Proxy:** проверка прав доступа перед делегированием вызова реальному сервису.
- **Remote Proxy:** сгенерированный gRPC-клиент ([[grpc-and-signalr-backplane|gRPC]]) или `Refit`-клиент — выглядит как локальный C#-интерфейс, но под капотом делает сетевой вызов.

## Сводное сравнение 4 паттернов

| Паттерн | Меняет интерфейс? | Главная цель |
| :--- | :--- | :--- |
| **Decorator** | Нет | Динамически добавлять поведение (кэш, логи, метрики, retry) слоями |
| **Proxy** | Нет | Контролировать доступ, ленивую загрузку или скрыть сетевой вызов |
| **Adapter** | **Да** | Совместить чужой/устаревший интерфейс со своим контрактом |
| **Facade** | **Да (упрощает)** | Спрятать сложность нескольких подсистем за одной точкой входа |

## Частые ошибки

> [!warning] Типичные проблемы при использовании структурных паттернов
> 1. **Слишком глубокая матрёшка из 6 декораторов:** когда запрос проходит `Auth → Validation → Logging → Metrics → Retry → Cache → Db`, стектрейсы становятся нечитаемыми, а порядок регистрации критичен (перепутали `Retry` и `Cache` — ретраится промах кэша или кэшируется ошибка!). Для сквозных HTTP-задач используйте [[aspnet-middleware-problemdetails|Middleware / Endpoint Filters]] и [[opentelemetry-dotnet|OpenTelemetry]].
> 2. **Фасад, превратившийся в God Object:** если фасад обрастает десятками несвязанных методов, он нарушает SRP — разделяйте его на отдельные сценарии/хендлеры ([[architecture-vsa-clean-modmonolith|VSA]]).
> 3. **Утечка исключений стороннего SDK сквозь Adapter:** если адаптер не переводит `StripeException` / `RpcException` в понятный доменный результат или исключение, бизнес-код всё равно оказывается привязан к конкретному SDK.

## Практическое задание

> [!practice] Задача
> У сервиса `IExchangeRateProvider` есть рабочая реализация `CbrHttpRateProvider`, которая ходит по HTTP в ЦБ РФ. Поступило две задачи:
> 1. Кэшировать ответ в памяти на 10 минут и логировать длительность вызова, не меняя код `CbrHttpRateProvider`.
> 2. Подключить резервного поставщика, чей NuGet-клиент имеет синхронный метод `decimal FetchUsdRub(DateTime date)`.
>
> Какие два структурных паттерна здесь нужны и в каком порядке их скомпоновать в DI?

<details>
<summary>Показать разбор и решение</summary>

1. Для резервного поставщика нужен **Adapter** (`BackupRateAdapter : IExchangeRateProvider`), который переведёт `FetchUsdRub(DateTime)` в асинхронный контракт `IExchangeRateProvider`.
2. Для кэширования и логирования нужны два **Decorator** (`CachedExchangeRateProvider` и `LoggingExchangeRateProvider`), оборачивающие базовый провайдер.
3. **Порядок слоёв (снаружи внутрь):** `Logging → Cache → Fallback/Provider` (если нужно мерить общее время с учётом кэша) ИЛИ `Cache → Logging → Provider` (если логировать нужно только реальные HTTP-походы при cache miss!). Выбор порядка всегда определяется тем, что именно нужно наблюдать.
</details>

**См. также:** [[patterns-creational-dotnet|Порождающие паттерны]], [[patterns-behavioral-dotnet|Поведенческие паттерны]], [[solid-principles-dotnet|SOLID]], [[caching-inmemory-vs-redis|Кэширование In-Memory vs Redis]].
