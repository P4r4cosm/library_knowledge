---
title: "Структурные паттерны в .NET: Decorator, Adapter, Facade, Proxy, Composite и Bridge"
short_title: "Структурные паттерны (GoF)"
section: "09-architecture"
order: 6
read_time: "14 мин"
logos: ["csharp", "dotnet"]
tags: ["design-patterns", "gof", "decorator", "adapter", "facade", "proxy", "composite", "bridge", "csharp"]
summary: "Детальный разбор шести структурных паттернов в .NET 10: порядок слоёв Decorator в DI, Anti-Corruption Adapter, Facade, типы Proxy, Composite-деревья и Bridge."
---

> [!problem] Проблема в продакшене
> В метод `ProductCatalog.GetByIdAsync()` за год наслоили чтение из [[caching-inmemory-vs-redis|Redis]], запись метрик в [[prometheus-grafana|Prometheus]], логирование ошибок, ретраи и маппинг моделей внешнего поставщика. Метод из 6 строк EF Core превратился в 110 строк, где бизнес-логика намертво спаяна с инфраструктурой, а смена SDK поставщика требует правки 12 файлов по всему проекту.

Структурные паттерны отвечают за **композицию объектов и границы подсистем** — позволяют добавлять поведение, прятать сложность и изолировать внешние библиотеки, не переписывая ядро.

---

## 1. Decorator (Декоратор) — сквозное поведение слоями

**Идея:** оборачиваем объект в новый класс, реализующий **тот же интерфейс**, и добавляем поведение *до* и/или *после* вызова `inner`.

Классические декораторы в .NET BCL:
- `Stream` → `BufferedStream(GZipStream(CryptoStream(FileStream)))`;
- `DelegatingHandler` вокруг `HttpClient` (авторизация, логирование, [[httpclient-resilience|Polly Resilience]]).

### Критическая деталь: порядок вложенности декораторов!

```text
Вариант A:  Metrics ──► Cache ──► EfDb
  → Метрика меряет ОБЩЕЕ время ответа (включая быстрые кэш-хиты 0.05 мс).

Вариант B:  Cache ──► Metrics ──► EfDb
  → Метрика меряет ТОЛЬКО реальные походы в БД при cache miss!
```

То же самое касается `Retry` и `Cache`: `Retry` нужно ставить **ближе к БД/сети** (`Cache → Retry → Http`), чтобы при сбое сети ретраился запрос, но не происходила лишняя проверка кэша и не кэшировались временные ошибки.

```csharp
public interface IProductCatalog
{
    Task<ProductDto?> GetByIdAsync(int id, CancellationToken ct);
}

// 1. Базовая реализация: знает только про БД (SRP!)
public sealed class EfProductCatalog(ShopDbContext db) : IProductCatalog
{
    public Task<ProductDto?> GetByIdAsync(int id, CancellationToken ct) =>
        db.Products.AsNoTracking()
            .Where(p => p.Id == id)
            .Select(p => new ProductDto(p.Id, p.Name, p.Price))
            .FirstOrDefaultAsync(ct);
}

// 2. Декоратор кэширования
public sealed class CachedProductCatalog(IProductCatalog inner, IMemoryCache cache) : IProductCatalog
{
    public Task<ProductDto?> GetByIdAsync(int id, CancellationToken ct) =>
        cache.GetOrCreateAsync($"product:{id}", entry =>
        {
            entry.AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(2);
            return inner.GetByIdAsync(id, ct);
        });
}

// 3. Декоратор замера метрик/логирования
public sealed class MetricsProductCatalog(IProductCatalog inner, ILogger<MetricsProductCatalog> log)
    : IProductCatalog
{
    public async Task<ProductDto?> GetByIdAsync(int id, CancellationToken ct)
    {
        long start = Stopwatch.GetTimestamp();
        var result = await inner.GetByIdAsync(id, ct);
        log.LogInformation("Catalog.GetById({Id}) took {Ms:0.0} ms",
            id, Stopwatch.GetElapsedTime(start).TotalMilliseconds);
        return result;
    }
}
```

### Регистрация цепочки декораторов в DI
```csharp
// Нативный .NET DI (без сторонних пакетов):
builder.Services.AddScoped<EfProductCatalog>();
builder.Services.AddScoped<IProductCatalog>(sp =>
{
    IProductCatalog core = sp.GetRequiredService<EfProductCatalog>();
    IProductCatalog cached = new CachedProductCatalog(core, sp.GetRequiredService<IMemoryCache>());
    return new MetricsProductCatalog(cached, sp.GetRequiredService<ILogger<MetricsProductCatalog>>());
});

// Или через Scrutor (порядок вызовов = изнутри наружу!):
// builder.Services.AddScoped<IProductCatalog, EfProductCatalog>();
// builder.Services.Decorate<IProductCatalog, CachedProductCatalog>();
// builder.Services.Decorate<IProductCatalog, MetricsProductCatalog>();
```

---

## 2. Adapter (Адаптер / Anti-Corruption Layer)

**Идея:** преобразует несовместимый внешний интерфейс (сторонний NuGet SDK, legacy SOAP-сервис, API банка) в чистый доменный интерфейс нашего приложения.

**Что обязан делать боевой Adapter (а не только проксировать вызов):**
1. Мапить чужие DTO в наши доменные типы (чтобы `Stripe.*` или `SoapClient.*` никогда не просочились в `Domain`/`Application`).
2. **Транслировать исключения и коды ошибок SDK** в наши понятные доменные статусы (`PaymentStatus.InsufficientFunds`, `PaymentStatus.TransientFailure`).
3. Инкапсулировать специфичные детали протокола (подписи, конвертацию копеек/рублей, `Idempotency-Key`).

```csharp
// Чужой SDK (нельзя менять, странные типы и исключения)
public sealed class BankSoapClient
{
    public BankOpReply ExecuteDebit(long kopeks, string extRef) => ...;
}

// Наш чистый доменный контракт (DIP из SOLID!)
public interface IPaymentGateway
{
    Task<ChargeResult> ChargeAsync(Guid orderId, decimal amountRub, CancellationToken ct);
}

// Adapter (Anti-Corruption Layer):
public sealed class BankSoapPaymentAdapter(BankSoapClient soap) : IPaymentGateway
{
    public Task<ChargeResult> ChargeAsync(Guid orderId, decimal amountRub, CancellationToken ct)
    {
        try
        {
            long kopeks = (long)Math.Round(amountRub * 100m, MidpointRounding.AwayFromZero);
            var reply = soap.ExecuteDebit(kopeks, orderId.ToString("N"));
            return Task.FromResult(reply.Code switch
            {
                0  => ChargeResult.Ok(reply.BankTxId),
                51 => ChargeResult.Declined("Недостаточно средств"),
                _  => ChargeResult.TransientError($"Bank error {reply.Code}")
            });
        }
        catch (TimeoutException ex)
        {
            return Task.FromResult(ChargeResult.TransientError(ex.Message));
        }
    }
}
```

---

## 3. Facade (Фасад)

**Идея:** даёт единый простой интерфейс к сложной подсистеме из нескольких сервисов, клиентов и репозиториев, скрывая порядок их вызовов от внешнего потребителя.

```csharp
// Вместо того чтобы контроллер, фоновый воркер и Blazor-страница по 3 раза дублировали
// оркестрацию из 4 шагов, прячем её за одним фасадом:
public sealed class CheckoutFacade(
    IInventoryClient inventory,
    DiscountEngine discounts,
    ShopDbContext db)
{
    public async Task<CheckoutResult> PlaceOrderAsync(PlaceOrderCommand cmd, CancellationToken ct)
    {
        if (!await inventory.ReserveAsync(cmd.Items, ct))
            return CheckoutResult.OutOfStock();

        var order = Order.Create(cmd.CustomerId, cmd.Items);
        order.ApplyDiscount(discounts.GetBestDiscount(order));

        db.Orders.Add(order);
        db.OutboxMessages.Add(OutboxMessage.From(new OrderPlacedEvent(order.Id, order.Total)));
        await db.SaveChangesAsync(ct);

        return CheckoutResult.Created(order.Id);
    }
}
```

**Важная граница:** фасад не должен превращаться в «божественный» `MegaAppFacade` на 40 методов — на каждый сложный бизнес-сценарий лучше делать отдельный компактный фасад/хендлер ([[architecture-vsa-clean-modmonolith|VSA]]).

---

## 4. Proxy (Заместитель)

Выглядит структурно похоже на Decorator (тот же интерфейс), но имеет другое **намерение**: не наращивать произвольные слои логики, а **управлять доступом или жизненным циклом** целевого объекта.

| Вид Proxy | Реальный пример в .NET |
| :--- | :--- |
| **Virtual Proxy** (ленивое создание) | `Lazy<ExpensiveIndex>` — тяжёлый объект создаётся только при первом реальном обращении |
| **Protection Proxy** (контроль прав) | Обёртка `AuthorizedDocumentStore`, проверяющая `IAuthorizationService` перед делегированием `IDocumentStore` |
| **Remote Proxy** (сетевой вызов как локальный) | Сгенерированный клиент [[grpc-and-signalr-backplane|gRPC]] или `Refit` — код вызывает C#-метод интерфейса, а под капотом идёт HTTP/2 |
| **Dynamic Proxy** (генерация в рантайме) | `DispatchProxy` в .NET, `Castle.DynamicProxy` (используется в `Moq` и EF Core Lazy Loading Proxies) |

> [!warning] Цена Dynamic Proxy в продакшене
> Динамические прокси (`Castle.Core` / EF Core Lazy Loading) опираются на `Reflection.Emit`: замедляют старт приложения, **несовместимы с [[source-generators-native-aot|Native AOT]]** и в EF Core скрыто порождают проблему **N+1** (см. [[ef-core-query-optimization|EF Core]]). В современном .NET им предпочитают явные Decorator-ы и Source Generators.

---

## 5. Composite (Компоновщик)

**Идея:** позволяет работать одинаково как с отдельным «листом» (правилом, категорией, элементом меню), так и с деревом вложенных узлов через единый интерфейс.

Отличный практический пример в бэкенде — **составные правила проверки / доступа / скидок**:

```csharp
public interface IOrderRule
{
    bool IsSatisfiedBy(Order order);
}

// Листья (простые правила):
public sealed class MinTotalRule(decimal min) : IOrderRule
{
    public bool IsSatisfiedBy(Order order) => order.Total >= min;
}

public sealed class VipCustomerRule : IOrderRule
{
    public bool IsSatisfiedBy(Order order) => order.CustomerTier == "VIP";
}

// Композитные узлы (содержат IReadOnlyList<IOrderRule> и сами являются IOrderRule!):
public sealed class AndOrderRule(params IOrderRule[] rules) : IOrderRule
{
    public bool IsSatisfiedBy(Order order) => rules.All(r => r.IsSatisfiedBy(order));
}

public sealed class OrOrderRule(params IOrderRule[] rules) : IOrderRule
{
    public bool IsSatisfiedBy(Order order) => rules.Any(r => r.IsSatisfiedBy(order));
}

// Можно комбинировать сколь угодно глубокие деревья правил единообразно:
IOrderRule freeShipping = new OrOrderRule(
    new VipCustomerRule(),
    new AndOrderRule(new MinTotalRule(5000m), new LocalRegionRule()));
```

---

## 6. Bridge (Мост)

**Идея:** разделяет две независимые оси изменений через композицию, чтобы избежать **декартова взрыва подклассов**.

**Проблема без Bridge:** у нас есть 3 типа уведомлений (`OrderReceipt`, `SecurityAlert`, `PromoDigest`) и 4 канала доставки (`Email`, `Sms`, `Telegram`, `Push`). Через наследование придётся создать **`3 × 4 = 12` классов** (`EmailSecurityAlert`, `SmsSecurityAlert`, `PushOrderReceipt`...).

**Решение с Bridge:** разделяем абстракцию (`Notification` — *что* и как форматировать) и реализацию (`IMessageSender` — *как* доставить). Классов становится **`3 + 4 = 7`** вместо `3 × 4 = 12`, и обе стороны развиваются независимо!

```csharp
// Ось 1: транспорт доставки (реализация)
public interface IMessageSender
{
    Task SendAsync(string recipient, string subject, string body, CancellationToken ct);
}

// Ось 2: вид уведомления (абстракция держит "мост" — ссылку на IMessageSender!)
public abstract class Notification(IMessageSender sender)
{
    protected readonly IMessageSender Sender = sender;
    public abstract Task NotifyAsync(string recipient, CancellationToken ct);
}

public sealed class SecurityAlertNotification(IMessageSender sender, string ip) : Notification(sender)
{
    public override Task NotifyAsync(string recipient, CancellationToken ct) =>
        Sender.SendAsync(recipient, "[URGENT] Новый вход", $"Обнаружен вход с IP {ip}", ct);
}
```

---

## Сравнительная таблица всех 6 структурных паттернов

| Паттерн | Меняет интерфейс? | Зачем применяется |
| :--- | :--- | :--- |
| **Decorator** | Нет | Наращивать сквозную функциональность (кэш, логи, метрики, retry) слоями |
| **Proxy** | Нет | Контролировать доступ, ленивую загрузку или скрыть удалённый вызов |
| **Adapter** | Да (подгоняет) | Изолировать чужой SDK / legacy API за своим доменным контрактом |
| **Facade** | Да (упрощает) | Скрыть сложную оркестрацию нескольких сервисов за одной точкой входа |
| **Composite** | Нет (единый для узла и листа) | Единообразно обрабатывать иерархии и деревья правил/объектов |
| **Bridge** | Разделяет на 2 иерархии | Убрать комбинаторный взрыв `N × M` наследников через композицию |

---

## Частые ошибки

> [!warning] На чём ошибаются на практике
> 1. **Цепочка из 6+ декораторов:** усложняет отладку и делает баги порядка регистрации неочевидными. Всё, что относится к HTTP-конвейеру (авторизация, лимиты, глобальный перехват ошибок), лучше держать в [[aspnet-middleware-problemdetails|ASP.NET Core Middleware / Endpoint Filters]], а телеметрию — в [[opentelemetry-dotnet|OpenTelemetry]].
> 2. **Дырявый Adapter:** адаптер возвращает модель или исключение внешнего SDK наружу — при смене поставщика всё равно придётся переписывать весь проект.
> 3. **Наследование вместо Bridge:** попытка скрестить две независимые оси (`PdfMonthlyReport`, `ExcelDailyReport`, `CsvWeeklyReport`...) вместо разделения `IReportData` + `IReportFormatter`.

---

## Практическое задание

> [!practice] Задача
> В сервисе документооборота нужно:
> 1. Интегрировать криптопровайдер КриптоПро с неудобным синхронным C++/COM API, не пуская его типы в бизнес-логику.
> 2. Поверх вызова подписания добавить аудит-логирование (кто и какой документ подписал) и ограничение прав (подписывать может только владелец или роль `Signer`).
> 3. Реализовать систему генерации документов 3 типов (`Договор`, `Акт`, `Счёт`) в 3 форматах (`PDF`, `DOCX`, `HTML`) без создания 9 классов.
>
> Какие структурные паттерны подходят под каждый из 3 пунктов и в каком порядке выстроить обёртки в пункте 2?

<details>
<summary>Показать разбор и решение</summary>

1. **Adapter** (`CryptoProSignerAdapter : IDocumentSigner`) — изолирует COM/нативный API и транслирует коды ошибок в доменный результат.
2. **Protection Proxy** (`AuthorizedDocumentSigner`) + **Decorator** (`AuditingDocumentSigner`).
   - **Порядок слоёв (снаружи внутрь):** `Auditing → Authorized → CryptoProAdapter` (если аудит обязан фиксировать в том числе **неудачные попытки** несанкционированного подписания!) либо `Authorized → Auditing → CryptoProAdapter` (если логируем только разрешённые операции).
3. **Bridge:** разделяем `DocumentTemplate` (`Contract`, `Act`, `Invoice` — сбор данных и структуры) и `IDocumentRenderer` (`PdfRenderer`, `DocxRenderer`, `HtmlRenderer` — рендеринг). Итого `3 + 3 = 6` независимых классов вместо `3 × 3 = 9`.
</details>

**См. также:** [[patterns-creational-dotnet|Порождающие паттерны]], [[patterns-behavioral-dotnet|Поведенческие паттерны]], [[solid-principles-dotnet|SOLID]], [[caching-inmemory-vs-redis|Кэширование In-Memory vs Redis]].
