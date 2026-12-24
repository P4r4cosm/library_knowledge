---
title: "Поведенческие паттерны в .NET: Strategy, Chain of Responsibility, Observer, State и Mediator"
short_title: "Поведенческие паттерны (GoF)"
section: "09-architecture"
order: 7
read_time: "8 мин"
logos: ["csharp", "dotnet"]
tags: ["design-patterns", "gof", "strategy", "chain-of-responsibility", "observer", "state", "mediator", "csharp"]
summary: "Пять поведенческих паттернов, которые реально встречаются в коммерческих .NET-системах: где они уже встроены в ASP.NET Core и как писать их без лишнего кода."
---

> [!problem] Проблема в продакшене
> В системе заказов статусы проверяются через десятки разбросанных `if (order.Status == Paid || order.Status == Pending && !order.IsArchived)` — при добавлении статуса `PartiallyRefunded` забыли поправить 3 из 7 мест, и клиентам позволили отменять уже доставленные заказы. А расчёт скидок превратился в метод на 300 строк с вложенными `switch`.

Поведенческие паттерны организуют **взаимодействие, алгоритмы и распределение обязанностей** между объектами.

## 1. Strategy (Стратегия)

**Идея:** выносим взаимозаменяемые алгоритмы в отдельные классы за общим интерфейсом (или даже делегатом `Func<...>`!) и выбираем нужный в рантайме.

```csharp
public interface IDiscountStrategy
{
    bool CanApply(Order order);
    decimal CalculateDiscount(Order order);
}

public sealed class VipDiscountStrategy : IDiscountStrategy
{
    public bool CanApply(Order order) => order.CustomerTier == "VIP";
    public decimal CalculateDiscount(Order order) => order.Total * 0.15m;
}

public sealed class BulkDiscountStrategy : IDiscountStrategy
{
    public bool CanApply(Order order) => order.ItemsCount >= 10;
    public decimal CalculateDiscount(Order order) => order.Total * 0.10m;
}

// DI сам соберёт IEnumerable<IDiscountStrategy> из всех зарегистрированных стратегий!
public sealed class DiscountEngine(IEnumerable<IDiscountStrategy> strategies)
{
    public decimal GetBestDiscount(Order order) =>
        strategies
            .Where(s => s.CanApply(order))
            .Select(s => s.CalculateDiscount(order))
            .DefaultIfEmpty(0m)
            .Max();
}
```

Для коротких stateless-алгоритмов в C# часто достаточно обычного `Func<Order, decimal>` или `switch`-выражения (см. [[kiss-yagni-dry|KISS]]).

## 2. Chain of Responsibility (Цепочка обязанностей)

**Идея:** запрос проходит последовательно через цепочку обработчиков; каждый может либо обработать его сам и прервать цепочку, либо дополнить контекст и передать дальше (`next()`).

В .NET этот паттерн является фундаментом всей платформы:
- **[[aspnet-middleware-problemdetails|ASP.NET Core Middleware Pipeline]]** (`UseExceptionHandler → UseCors → UseAuth → UseRateLimiter → Endpoint`).
- **`DelegatingHandler`** в [[httpclient-resilience|IHttpClientFactory]] (добавление токена, логирование, retry).
- **`IExceptionHandler`** (.NET 8–10): цепочка обработчиков исключений — первый, вернувший `true`, забирает ответ себе.
- **`IPipelineBehavior`** в MediatR / Wolverine (валидация → транзакция → логирование → хендлер).

## 3. State (Состояние)

**Идея:** объект меняет поведение в зависимости от текущего состояния, а допустимые переходы централизованы, а не размазаны по `if` во всём проекте.

Для простых доменных сущностей в .NET чаще всего хватает **явной таблицы переходов** прямо внутри агрегата (без создания 10 классов-состояний, пока поведение в состояниях простое!):

```csharp
public enum OrderStatus { Draft, Paid, Shipped, Cancelled }

public sealed class Order
{
    public OrderStatus Status { get; private set; } = OrderStatus.Draft;

    public void Cancel()
    {
        // Все инварианты переходов в одном месте!
        Status = Status switch
        {
            OrderStatus.Draft or OrderStatus.Paid => OrderStatus.Cancelled,
            OrderStatus.Shipped => throw new InvalidOperationException("Отправленный заказ нельзя отменить"),
            OrderStatus.Cancelled => OrderStatus.Cancelled, // идемпотентно
            _ => throw new ArgumentOutOfRangeException()
        };
    }
}
```

А для долгоживущих распределённых процессов с таймаутами и событиями используют полноценную **State Machine** (например, [[masstransit-saga-patterns|MassTransit Saga State Machine]] или библиотеку `Stateless`).

## 4. Observer (Наблюдатель / Pub-Sub)

**Идея:** издатель уведомляет произвольное число подписчиков о событии, не зная о них напрямую.

Три уровня реализации в .NET:
1. **Внутри процесса (синхронно):** `event EventHandler<T>` / делегаты C# (внимание: забытая отписка `-=` у долгоживущего издателя вызывает утечку памяти — см. [[dotnet-memory-gc|Память и GC]] и [[blazor-render-modes|Blazor Dispose]]!).
2. **Реактивные потоки во времени:** `IObservable<T>` / Rx.NET (и RxJS в [[angular-for-dotnet-devs|Angular]]).
3. **Межсервисный асинхронный Pub-Sub:** [[rabbitmq-architecture|RabbitMQ]], [[kafka-fundamentals|Kafka]], [[transactional-outbox|Transactional Outbox]].

## 5. Mediator (Посредник)

**Идея:** вместо прямой паутины связей «каждый сервис знает о 6 других» компоненты общаются через центрального посредника.

В экосистеме .NET популярен `MediatR` (`ISender.Send(new CreateOrderCommand(...))`):
- **Плюсы:** единая точка для сквозных `IPipelineBehavior` (FluentValidation, логирование, замер метрик, открытие транзакции), чистые контроллеры.
- **Минусы:** `Go to Definition` (`F12`) в IDE ведёт в интерфейс `ISender`, а не в обработчик; лишний слой индирекции, если сквозных пайплайнов нет (в Minimal APIs многое решается проще через `IEndpointFilter` + прямой DI-хендлер).

## Бонус для EF Core: Specification (Спецификация)

Если одно и то же сложное бизнес-условие `o.Status == Paid && !o.IsArchived && o.Total >= 1000` повторяется в 5 запросах, его инкапсулируют в `Expression<Func<Order, bool>>` (а НЕ в `Func<Order, bool>`, чтобы оно транслировалось в SQL — см. [[ienumerable-materialization|IEnumerable vs IQueryable]]!):

```csharp
public static class OrderSpecifications
{
    public static Expression<Func<Order, bool>> EligibleForBonus(DateTime sinceUtc) =>
        o => o.Status == OrderStatus.Paid && o.CreatedAt >= sinceUtc && o.Total >= 1000m;
}

// Транслируется EF Core в чистый SQL WHERE:
var orders = await db.Orders.AsNoTracking().Where(OrderSpecifications.EligibleForBonus(since)).ToListAsync(ct);
```

## Частые ошибки

> [!warning] Антипаттерны при применении поведенческих паттернов
> 1. **Паттерн ради паттерна:** делать 4 класса `Strategy` там, где простая формула из 2 веток никогда не расширяется.
> 2. **Скрытые циклы в Observer / Domain Events:** `OrderPaid` триггерит `BonusAdded`, который обновляет `Order`, который снова шлёт `OrderUpdated` → бесконечная рекурсия или непредсказуемый порядок выполнения.
> 3. **Толстый Mediator (God Mediator):** посредник должен маршрутизировать и применять сквозные политики, а не содержать внутри себя бизнес-логику всех модулей.

## Практическое задание

> [!practice] Задача
> В сервисе обработки входящих вебхуков нужно последовательно:
> 1. Проверить HMAC-подпись (если неверна — сразу вернуть `401`).
> 2. Проверить дедупликацию по `EventId` (если уже обработано — сразу вернуть `200`).
> 3. Направить payload в один из 5 обработчиков по полю `EventType` (`payment.succeeded`, `payment.failed`, `refund.created`...).
>
> Какая комбинация двух поведенческих паттернов идеально решает эту задачу в ASP.NET Core?

<details>
<summary>Показать разбор и решение</summary>

1. **Chain of Responsibility** для шагов 1 и 2 (в ASP.NET Core это `IEndpointFilter` или пара `Middleware` на группе маршрутов `/webhooks`): проверка подписи и проверка [[concurrency-locking-idempotency|идемпотентности]] могут прервать обработку сразу на входе, не доходя до бизнес-кода.
2. **Strategy** (через `Keyed Services` по ключу `EventType` или `IEnumerable<IWebhookHandler>`) для шага 3: каждый тип события живёт в изолированном классе-обработчике, добавление нового типа не меняет роутер и не раздувает `switch`.
</details>

**См. также:** [[solid-principles-dotnet|Принципы SOLID]], [[kiss-yagni-dry|KISS, YAGNI и DRY]], [[patterns-creational-dotnet|Порождающие паттерны]], [[patterns-structural-dotnet|Структурные паттерны]], [[aspnet-middleware-problemdetails|Middleware Pipeline]].
