---
title: "MassTransit / Wolverine в .NET: топологии, Retry и паттерн Saga"
short_title: "MassTransit и паттерн Saga"
section: "02-messaging"
order: 4
level: "Senior"
read_time: "7 мин"
logos: ["rabbitmq", "dotnet", "kafka"]
tags: ["masstransit", "wolverine", "saga", "rabbitmq", "microservices", "distributed-systems"]
summary: "Зачем в боевых .NET-сервисах берут MassTransit поверх RabbitMQ, как настроить Retry + Scheduled Redelivery и как разруливать распределённые транзакции через Saga."
---

> [!problem] Боль в продакшене
> Процесс оформления заказа затрагивает 3 микросервиса: **Orders** (создать заказ) → **Inventory** (зарезервировать товар на складе) → **Payments** (списать деньги с карты). Склад товар успешно зарезервировал, а платёжный шлюз ответил «Недостаточно средств». Обычной SQL-транзакции между тремя БД нет — кто и как гарантированно **отменит резерв на складе**, даже если сервис `Orders` в этот момент перезагружался в OpenShift?

## Зачем поверх `RabbitMQ.Client` берут MassTransit (или Wolverine)

Голый `RabbitMQ.Client` (см. [[rabbitmq-architecture|RabbitMQ под капотом]]) отлично подходит для обучения, но в реальном проекте вам придётся руками написать:
- автоматическое переподключение и восстановление каналов;
- сериализацию контрактов и заголовки [[opentelemetry-dotnet|OpenTelemetry `traceparent`]];
- политики повторов (**Immediate Retry** → **Delayed Redelivery** → автоматическая очередь `_error` / DLQ);
- встроенный **EF Core [[transactional-outbox|Transactional Outbox & Inbox]]**;
- оркестрацию распределённых процессов (**Saga State Machine**).

**MassTransit** (и набирающий популярность сверхбыстрый **Wolverine**) дают всё это из коробки с единым API под RabbitMQ, Azure Service Bus и Kafka!

```csharp
// Program.cs — настройка MassTransit + RabbitMQ + EF Core Outbox + Retry
builder.Services.AddMassTransit(x =>
{
    x.AddConsumer<ChargePaymentConsumer>();

    // Встроенный Transactional Outbox прямо в твой AppDbContext!
    x.AddEntityFrameworkOutbox<AppDbContext>(o =>
    {
        o.UsePostgres();
        o.UseBusOutbox(); // IPublishEndpoint.Publish() пишет в таблицу Outbox, а не сразу в сеть!
    });

    x.UsingRabbitMq((ctx, cfg) =>
    {
        cfg.Host("rabbitmq", "/", h => { h.Username("guest"); h.Password("guest"); });

        // 1-й эшелон: быстрые повторы в памяти (если моргнула сеть на 1 сек)
        cfg.UseMessageRetry(r => r.Exponential(3, TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(10), TimeSpan.FromSeconds(2)));

        // Ограничиваем Prefetch (защита от OOM!) и автоматически создаём очереди под консьюмеров
        cfg.PrefetchCount = 16;
        cfg.ConfigureEndpoints(ctx);
    });
});
```

## Паттерн Saga: распределённые транзакции без 2PC

**Saga** — это последовательность локальных ACID-транзакций. Если шаг N падает, Saga запускает **компенсирующие действия** (Compensating Transactions) для всех уже выполненных шагов `N-1 ... 1` (например, `ReleaseInventoryCommand`).

### Два стиля Saga

| Подход | Как работает | Плюсы и минусы |
| :--- | :--- | :--- |
| **Хореография (Choreography)** | Каждый сервис слушает чужие события (`OrderCreated` → Inventory шлёт `StockReserved` → Payments шлёт `PaymentFailed` → Inventory ловит и отменяет резерв) | Просто для **2–3 шагов**. При 6+ шагах превращается в «распределённый спагетти» — никто не видит весь процесс целиком! |
| **Оркестрация (Orchestration / State Machine)** | Один центральный **Оркестратор (Saga)** хранит текущее состояние процесса в БД (по `CorrelationId = OrderId`) и раздаёт явные команды сервисам | Вся логика и таймауты в **одном классе**! Легко мониторить «на каком шаге застрял заказ #42» и тестировать! |

### Пример Saga State Machine в MassTransit

```csharp
public sealed class OrderState : SagaStateMachineInstance
{
    public Guid CorrelationId { get; set; } // = OrderId
    public string CurrentState { get; set; } = "";
    public decimal Total { get; set; }
    public uint RowVersion { get; set; }    // Optimistic Concurrency (xmin в Postgres)!
}

public sealed class OrderSagaMachine : MassTransitStateMachine<OrderState>
{
    public State ReservingStock { get; private set; } = null!;
    public State ChargingPayment { get; private set; } = null!;
    public State Completed { get; private set; } = null!;
    public State Faulted { get; private set; } = null!;

    public Event<OrderSubmitted> OrderSubmitted { get; private set; } = null!;
    public Event<StockReserved> StockReserved { get; private set; } = null!;
    public Event<PaymentFailed> PaymentFailed { get; private set; } = null!;

    public OrderSagaMachine()
    {
        InstanceState(x => x.CurrentState);
        Event(() => OrderSubmitted, e => e.CorrelateById(m => m.Message.OrderId));
        Event(() => StockReserved, e => e.CorrelateById(m => m.Message.OrderId));
        Event(() => PaymentFailed, e => e.CorrelateById(m => m.Message.OrderId));

        Initially(
            When(OrderSubmitted)
                .Then(ctx => ctx.Saga.Total = ctx.Message.Total)
                .Publish(ctx => new ReserveStockCommand(ctx.Saga.CorrelationId))
                .TransitionTo(ReservingStock));

        During(ReservingStock,
            When(StockReserved)
                .Publish(ctx => new ChargePaymentCommand(ctx.Saga.CorrelationId, ctx.Saga.Total))
                .TransitionTo(ChargingPayment));

        // Компенсирующая транзакция при отказе оплаты!
        During(ChargingPayment,
            When(PaymentFailed)
                .Publish(ctx => new ReleaseStockCommand(ctx.Saga.CorrelationId))
                .TransitionTo(Faulted));
    }
}
```

> [!warning] Три главные грабли Saga в продакшене
> 1. **Сообщения приходят НЕ по порядку (Out-of-Order):** событие `StockReserved` может прилететь на 5 мс раньше, чем Сага успела переключиться в состояние `ReservingStock`, или два события прилетят одновременно! Обязательно включайте **Optimistic Concurrency** (`xmin`/`rowversion`, см. [[concurrency-locking-idempotency|Блокировки]]) + `UseInMemoryOutbox` / `UseEntityFrameworkOutbox` на Саге!
> 2. **Нет таймаутов (`Schedule`):** если сервис `Payments` вообще не ответил (упал), Сага зависнет в `ChargingPayment` навечно! Всегда вешайте таймаут-событие (например, через 15 минут → автоматическая отмена и компенсация).
> 3. **Компенсирующая команда обязана быть идемпотентной:** `ReleaseStockCommand` может прийти дважды (At-Least-Once!) — склад не должен «вернуть на полку» лишний товар!

## Практическое задание

> [!practice] Задача
> В твоей Саге оплаты заказа используется MassTransit + RabbitMQ. Внешний банк лежит на профилактике 20 минут. Разработчик настроил только `UseMessageRetry(r => r.Interval(5, TimeSpan.FromSeconds(1)))`. Что случится с заказом и почему для сбоев > 1 минуты нужен **Scheduled Redelivery**, а не обычный Retry?

<details>
<summary>Показать разбор и решение</summary>

1. Обычный `UseMessageRetry` держит сообщение **неподтверждённым (Unacked) в оперативной памяти консьюмера** и занимает слот `PrefetchCount`! Через 5 секунд все 5 попыток провалятся, и сообщение улетит в `_error` (DLQ). Если же поставить `Interval(5, TimeSpan.FromMinutes(5))` в обычном Retry — ты намертво забьёшь все слоты консьюмера и заблокируешь очередь!
2. **Scheduled Redelivery (`UseDelayedRedelivery`)** (через RabbitMQ delayed-message plugin или Quartz/Hangfire): сообщение **освобождает консьюмер** и откладывается на 1 мин → 5 мин → 15 мин. Когда банк оживает через 20 минут, платёж проходит автоматически без ручного разбора DLQ!
</details>
