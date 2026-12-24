---
title: "Поведенческие паттерны в .NET: Strategy, Chain of Responsibility, State, Observer, Command, Template Method, Mediator и Specification"
short_title: "Поведенческие паттерны (GoF)"
section: "09-architecture"
order: 7
read_time: "15 мин"
logos: ["csharp", "dotnet"]
tags: ["design-patterns", "gof", "strategy", "chain-of-responsibility", "state", "observer", "command", "mediator", "specification", "csharp"]
summary: "Глубокий разбор поведенческих паттернов в .NET 10: Strategy, конвейеры Chain of Responsibility, State, Observer, Command, Template Method, Mediator и EF Core Specification."
---

> [!problem] Проблема в продакшене
> Бизнес-логика заказов размазана по проекту: допустимые переходы статусов проверяются в 7 разных `if`-ах (и при добавлении статуса `PartiallyRefunded` 3 места забыли обновить), расчёт скидок вырос в `switch` на 250 строк, обработчик вебхуков склеил в одном методе проверку HMAC, дедупликацию и 6 веток бизнес-логики, а одно и то же условие фильтрации EF Core скопировано в 5 репозиториях.

Поведенческие паттерны описывают **распределение ответственности, алгоритмы и обмен сообщениями** между объектами. Большинство из них глубоко встроено в саму платформу `.NET` и ASP.NET Core.

---

## 1. Strategy (Стратегия)

**Идея:** инкапсулируем семейство взаимозаменяемых алгоритмов за общим контрактом, чтобы выбирать и подменять их в рантайме без `if/switch` в клиентском коде.

### Три идиоматичных способа реализовать Strategy в .NET 10

| Способ | Когда выбирать | Пример |
| :--- | :--- | :--- |
| **`Keyed Services`** (`GetRequiredKeyedService<T>(key)`) | Прямой выбор **ровно одной** стратегии по явному ключу (`"stripe"`, `"courier"`) | Провайдеры оплаты, экспортёры (`pdf`/`csv`) |
| **`IEnumerable<IStrategy>`** | Нужно прогнать **все** подходящие стратегии (например, выбрать максимальную скидку или подобрать по условию `CanApply`) | Движок скидок, правила маршрутизации |
| **Делегат `Func<...>`** | Алгоритм без состояния (stateless) на 1–5 строк — отдельные классы лишние ([[kiss-yagni-dry|KISS]]) | Сортировка, формула округления, маппинг |

```csharp
public interface IDiscountStrategy
{
    bool CanApply(Order order);
    decimal Calculate(Order order);
}

public sealed class VipDiscount : IDiscountStrategy
{
    public bool CanApply(Order o) => o.CustomerTier == "VIP";
    public decimal Calculate(Order o) => o.Total * 0.15m;
}

public sealed class BulkDiscount : IDiscountStrategy
{
    public bool CanApply(Order o) => o.ItemsCount >= 10;
    public decimal Calculate(Order o) => o.Total * 0.10m;
}

// DI автоматически соберёт все зарегистрированные IDiscountStrategy в IEnumerable!
public sealed class DiscountEngine(IEnumerable<IDiscountStrategy> strategies)
{
    public decimal GetBestDiscount(Order order) =>
        strategies
            .Where(s => s.CanApply(order))
            .Select(s => s.Calculate(order))
            .DefaultIfEmpty(0m)
            .Max();
}
```

---

## 2. Chain of Responsibility (Цепочка обязанностей)

**Идея:** запрос передаётся по цепочке обработчиков. Каждый узел может:
1. Обработать запрос и **прервать цепочку** (short-circuit: например, вернуть `401 Unauthorized` или ответ из кэша).
2. Выполнить работу до/после и передать управление дальше (`await next()`).

```text
Request ─► [HmacAuth] ─► [Idempotency] ─► [RateLimit] ─► [Handler]
               │               │
          (401 stop!)     (200 cached!)
```

### Где этот паттерн уже встроен в ASP.NET Core (.NET 8–10)
- **[[aspnet-middleware-problemdetails|Middleware Pipeline]]** (`RequestDelegate next`).
- **`IEndpointFilter`** для Minimal APIs (валидация, аудит, идемпотентность на конкретной группе маршрутов).
- **`IExceptionHandler`**: можно зарегистрировать 3 хендлера (`ValidationExceptionHandler → DomainExceptionHandler → FallbackExceptionHandler`) — первый, вернувший `true`, формирует ответ `ProblemDetails`.
- **`DelegatingHandler`** в [[httpclient-resilience|HttpClient]].

Пример собственной цепочки в бизнес-коде (валидация перед проведением платежа):
```csharp
public delegate Task<PaymentOutcome> PaymentStepDelegate(PaymentContext ctx, CancellationToken ct);

public interface IPaymentPipelineStep
{
    Task<PaymentOutcome> InvokeAsync(PaymentContext ctx, PaymentStepDelegate next, CancellationToken ct);
}

public sealed class FraudCheckStep(IFraudDetector detector) : IPaymentPipelineStep
{
    public async Task<PaymentOutcome> InvokeAsync(
        PaymentContext ctx, PaymentStepDelegate next, CancellationToken ct)
    {
        if (await detector.IsSuspiciousAsync(ctx, ct))
            return PaymentOutcome.Blocked("Отклонено антифродом"); // прерываем цепочку!

        return await next(ctx, ct); // передаём следующему шагу
    }
}
```

---

## 3. State (Состояние)

**Идея:** поведение объекта и допустимые переходы зависят от его текущего состояния и инкапсулированы, а не размазаны по десяткам `if` по всему приложению.

### Уровень 1: Явная таблица переходов внутри сущности (90% доменных моделей)
Когда логика переходов компактная, не плодите 6 классов состояний — используйте C# `switch`-выражение с кортежем `(CurrentState, Trigger)`:

```csharp
public enum OrderStatus { Draft, Paid, Shipped, Cancelled }
public enum OrderTrigger { Pay, Ship, Cancel }

public sealed class Order
{
    public OrderStatus Status { get; private set; } = OrderStatus.Draft;

    public void Apply(OrderTrigger trigger)
    {
        Status = (Status, trigger) switch
        {
            (OrderStatus.Draft, OrderTrigger.Pay)    => OrderStatus.Paid,
            (OrderStatus.Paid,  OrderTrigger.Ship)   => OrderStatus.Shipped,
            (OrderStatus.Draft or OrderStatus.Paid, OrderTrigger.Cancel) => OrderStatus.Cancelled,
            _ => throw new InvalidOperationException($"Недопустимый переход: {Status} -> {trigger}")
        };
    }
}
```

### Уровень 2: Полиморфные классы состояний (GoF State)
Если в каждом состоянии сильно меняется **поведение 4–5 разных методов** (`AddItem`, `Cancel`, `CalculateRefund`, `CanEditAddress`), выносят интерфейс `IOrderState` (`DraftOrderState`, `PaidOrderState`, `ShippedOrderState`), и `Order` делегирует вызовы текущему объекту `_state`.

### Уровень 3: Распределённый процесс
Для процессов между микросервисами с персистентностью и таймаутами используют **State Machine** поверх брокера — см. [[masstransit-saga-patterns|MassTransit Saga State Machine]].

---

## 4. Observer (Наблюдатель / Pub-Sub)

**Идея:** издатель уведомляет всех подписчиков о наступлении события, не зная их конкретных типов (слабая связанность).

### Три уровня в .NET и их подводные камни
1. **Внутри процесса (`event` в C#):**
   ```csharp
   public event EventHandler<OrderPaidEventArgs>? OrderPaid;

   private void OnOrderPaid(OrderPaidEventArgs args)
   {
       // Потокобезопасное копирование делегата и изоляция ошибок подписчиков:
       var handlers = OrderPaid;
       if (handlers is null) return;
       foreach (var d in handlers.GetInvocationList().Cast<EventHandler<OrderPaidEventArgs>>())
       {
           try { d(this, args); }
           catch (Exception ex) { _logger.LogError(ex, "Subscriber failed"); }
       }
   }
   ```
   **Главная ловушка C# `event`:** если короткоживущий объект (например, [[blazor-render-modes|Blazor-компонент]]) подписался на `Singleton`-издателя и не отписался в `Dispose()` (`-=`), издатель держит на него сильную ссылку вечно → **утечка памяти** (см. [[dotnet-memory-gc|Память и GC]])!
2. **Реактивные потоки (`IObservable<T>` / Rx.NET / RxJS):** когда события нужно фильтровать, буферизировать по времени (`Throttle`, `Debounce`, `Buffer` — см. [[angular-for-dotnet-devs|Angular и RxJS]]).
3. **Межсервисные события:** [[transactional-outbox|Transactional Outbox]] + [[rabbitmq-architecture|RabbitMQ]] / [[kafka-fundamentals|Kafka]].

---

## 5. Command (Команда)

**Идея:** упаковываем намерение выполнить действие со всеми параметрами в **обычный объект данных** (`record`).

Как только действие стало объектом данных (а не прямым вызовом метода), мы получаем 4 суперсилы:
1. **Постановка в очередь:** команду можно положить в [[ratelimiting-channels-shutdown|`Channel<T>`]], [[rabbitmq-architecture|RabbitMQ]] или таблицу Outbox и выполнить позже в фоновом воркере.
2. **Аудит и ретраи:** команду легко сериализовать в JSON, залогировать, повторить при сбое.
3. **Undo / Redo:** в редакторах и UI хранят стек выполненных команд с методом `Undo()`.
4. **CQRS:** чёткое разделение `Command` (меняет состояние) и `Query` (только читает).

```csharp
public sealed record RefundOrderCommand(Guid OrderId, decimal Amount, string Reason, string IdempotencyKey);

public interface ICommandHandler<in TCommand, TResult>
{
    Task<TResult> HandleAsync(TCommand command, CancellationToken ct);
}
```

---

## 6. Template Method (Шаблонный метод)

**Идея:** базовый класс фиксирует **неизменяемый скелет алгоритма**, а отдельные шаги выносит в `abstract` / `virtual` методы для переопределения в наследниках.

В самом .NET этот паттерн встроен повсюду:
- **`BackgroundService`** — сам управляет `StartAsync` / `StopAsync` / `CancellationTokenSource`, а наследник реализует только `ExecuteAsync(CancellationToken)`.
- **`DbCommandInterceptor`** (EF Core) — готовый скелет перехвата с виртуальными хуками `ReaderExecutingAsync`, `NonQueryExecutingAsync`.
- **`ComponentBase`** в [[blazor-render-modes|Blazor]] — жизненный цикл рендеринга с хуками `OnInitializedAsync`, `OnParametersSetAsync`, `ShouldRender`.

```csharp
public abstract class ReportGeneratorBase
{
    // Скелет алгоритма фиксирован (не virtual!)
    public async Task<byte[]> GenerateAsync(ReportRequest req, CancellationToken ct)
    {
        Validate(req);
        var rows = await LoadDataAsync(req, ct); // обязательный шаг наследника
        var transformed = Transform(rows);       // опциональный хук
        return Format(transformed);              // обязательный шаг наследника
    }

    protected virtual void Validate(ReportRequest req) { }
    protected virtual IReadOnlyList<Row> Transform(IReadOnlyList<Row> rows) => rows;
    protected abstract Task<IReadOnlyList<Row>> LoadDataAsync(ReportRequest req, CancellationToken ct);
    protected abstract byte[] Format(IReadOnlyList<Row> rows);
}
```

> [!tip] Композиция vs Template Method
> Если шаги алгоритма нужно комбинировать независимо (например, 3 источника данных × 3 формата), вместо наследования (Template Method) берите **Strategy** или **[[patterns-structural-dotnet|Bridge]]**.

---

## 7. Mediator (Посредник)

**Идея:** заменяет хаотичную сеть прямых связей «многие ко многим» общением через центральный диспетчер.

В `.NET` чаще всего ассоциируется с `MediatR` / `Wolverine`:
- **Когда окупается:** много команд/запросов со сквозным конвейером (`IPipelineBehavior`: валидация FluentValidation, открытие транзакции, логирование, кэширование) и желание развязать контроллеры/эндпоинты от конкретных хендлеров.
- **Когда лишний ([[kiss-yagni-dry|YAGNI]]):** небольшой сервис на Minimal APIs без сложного pipeline — прямой вызов внедрённого `CreateOrderHandler` быстрее, прозрачнее в IDE (`F12` сразу открывает код) и проще в дебаге.

---

## 8. Specification (Спецификация) и Iterator в .NET

### Specification для EF Core (DDD + DRY без потери SQL-трансляции!)
Если сложное условие отбора повторяется в нескольких запросах, его выносят в `Expression<Func<T, bool>>` (а **НЕ** `Func<T, bool>`, иначе EF Core выгрузит всю таблицу в RAM — см. [[ienumerable-materialization|IEnumerable vs IQueryable]]!):

```csharp
public abstract class Specification<T>
{
    public abstract Expression<Func<T, bool>> ToExpression();

    // Можно использовать и в EF Core (.Where(spec.ToExpression())), и в памяти:
    public bool IsSatisfiedBy(T entity) => ToExpression().Compile()(entity);
}

public sealed class PaidRecentOrderSpec(DateTime sinceUtc, decimal minTotal) : Specification<Order>
{
    public override Expression<Func<Order, bool>> ToExpression() =>
        o => o.Status == OrderStatus.Paid && o.CreatedAt >= sinceUtc && o.Total >= minTotal;
}

// EF Core транслирует спецификацию в чистый SQL WHERE:
var spec = new PaidRecentOrderSpec(DateTime.UtcNow.AddDays(-7), 1000m);
var orders = await db.Orders.AsNoTracking().Where(spec.ToExpression()).ToListAsync(ct);
```

### Iterator (Итератор)
Классический GoF-паттерн обхода коллекции без раскрытия её внутреннего устройства в C# встроен на уровне языка: `IEnumerable<T>` / `IEnumerator<T>`, `yield return` и `IAsyncEnumerable<T>` (подробный разбор и ловушки — в [[ienumerable-materialization|Материализация и IEnumerable]]).

---

## Шпаргалка выбора: симптом в коде → паттерн

| Симптом в коде | Подходящий паттерн |
| :--- | :--- |
| Разрастающийся `switch`/`if-else` по алгоритмам/провайдерам | **Strategy** (`Keyed Services` / `IEnumerable<T>`) |
| Нужно прогнать запрос через серию проверок с ранним выходом | **Chain of Responsibility** (`Middleware` / `IEndpointFilter`) |
| Проверки `if (status == ...)` разбросаны по всему проекту | **State** (таблица переходов / State Machine) |
| Одно событие должно триггерить N независимых реакций | **Observer / Pub-Sub** (`event` / Outbox + Broker) |
| Действие нужно поставить в очередь, залогировать или отменить | **Command** |
| Несколько классов дублируют каркас алгоритма, меняя 1–2 шага | **Template Method** (или композиция со Strategy) |
| Одно сложное `Where(...)` условие дублируется в EF Core и домене | **Specification** (`Expression<Func<T, bool>>`) |

---

## Частые ошибки

> [!warning] Антипаттерны поведенческих паттернов
> 1. **Скрытые циклы в Observer / Domain Events:** `OrderPaid` обновляет бонусы → `BonusUpdated` пересчитывает `Order` → снова бросает `OrderUpdated` → бесконечная рекурсия или хаос в порядке транзакций.
> 2. **Вызов `spec.ToExpression().Compile()` в горячем цикле:** `Expression.Compile()` генерирует IL в рантайме и очень дорог по CPU и памяти — кэшируйте скомпилированный делегат!
> 3. **Божественный Mediator:** посредник не должен содержать бизнес-логику — только маршрутизацию и сквозные политики.
> 4. **Паттерн ради галочки:** 4 класса `Strategy` для двух константных веток только ухудшают читаемость ([[kiss-yagni-dry|KISS]]).

---

## Практическое задание

> [!practice] Задача
> В биллинге обрабатываются входящие платёжные вебхуки от 4 банков. Нужно:
> 1. Последовательно проверить IP-whitelist → проверить HMAC-подпись → проверить дедупликацию по `EventId` (если дубль — сразу вернуть `200 OK`).
> 2. Передать распарсенное событие в обработчик нужного типа (`payment.succeeded`, `payment.failed`, `chargeback.opened`, `refund.done`).
> 3. Перевести `Invoice` в новый статус, гарантируя, что оплаченный счёт нельзя оплатить повторно, а отменённый нельзя перевести в `Refunded`.
> 4. Уведомить 3 независимые подсистемы (склад, аналитику, email) так, чтобы падение email не откатывало оплату счёта.
>
> Собери архитектуру решения, указав конкретный паттерн и механизм `.NET 10` для каждого из 4 шагов.

<details>
<summary>Показать разбор и решение</summary>

1. **Chain of Responsibility:** цепочка `IEndpointFilter` (или `Middleware` на группе `/webhooks`) для IP-проверки, HMAC и [[concurrency-locking-idempotency|идемпотентности]] — каждый фильтр может сразу прервать запрос (`Results.Unauthorized()` / `Results.Ok()`).
2. **Strategy + Factory (Keyed Services):** интерфейс `IWebhookEventHandler`, зарегистрированный через `AddKeyedScoped<IWebhookEventHandler, ...>("payment.succeeded")` — роутер выбирает стратегию по `eventType` без `switch`.
3. **State:** инкапсулированная таблица допустимых переходов внутри агрегата `Invoice.Transition(InvoiceTrigger)` (с защитой от параллельных вебхуков через [[concurrency-locking-idempotency|Optimistic Concurrency]]).
4. **Observer / Pub-Sub через [[transactional-outbox|Transactional Outbox]]:** в той же ACID-транзакции, что и смена статуса `Invoice`, записываем событие `InvoicePaidEvent` в `outbox_messages`. Фоновый воркер публикует его в [[rabbitmq-architecture|RabbitMQ]] (Topic Exchange), откуда склад, аналитика и email читают независимо — сбой SMTP вообще не влияет на оплату!
</details>

**См. также:** [[solid-principles-dotnet|Принципы SOLID]], [[kiss-yagni-dry|KISS, YAGNI и DRY]], [[patterns-creational-dotnet|Порождающие паттерны]], [[patterns-structural-dotnet|Структурные паттерны]], [[aspnet-middleware-problemdetails|Middleware Pipeline]].
