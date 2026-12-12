---
title: "Паттерн Transactional Outbox & Inbox: надёжная доставка событий"
short_title: "Transactional Outbox & Inbox"
section: "02-messaging"
order: 2
level: "Senior"
read_time: "7 мин"
logos: ["rabbitmq", "postgresql", "dotnet"]
tags: ["outbox", "inbox", "distributed-systems", "rabbitmq", "ef-core", "idempotency"]
summary: "Почему связка SaveChanges() + Publish() всегда теряет данные, как работает Transactional Outbox с SKIP LOCKED и зачем нужен Inbox."
---

> [!problem] Боль в продакшене
> В обработчике `POST /api/orders` код делает:
> ```csharp
> db.Orders.Add(order);
> await db.SaveChangesAsync(ct);      // 1. Записали заказ в PostgreSQL
> await broker.PublishAsync(evt, ct); // 2. Отправили событие в RabbitMQ
> ```
> Это называется **Dual Write Problem** (двойная запись в две независимые системы без общей транзакции). Если между строками 1 и 2 моргнёт сеть, упадёт RabbitMQ или [[openshift-kubernetes|OpenShift]] убьёт под — заказ в базе **есть**, а склад и биллинг об этом **никогда не узнают**. Поменять строки местами ещё хуже: событие улетит, а `SaveChangesAsync()` откатится с ошибкой!

## Решение: Transactional Outbox

Идея гениально проста: **мы вообще не публикуем в брокер внутри HTTP-запроса**. Вместо этого мы сохраняем и бизнес-сущность (`orders`), и сериализованное событие (`outbox_messages`) **в одной локальной ACID-транзакции БД**.

![Схема Transactional Outbox Pattern](../diagrams/outbox-flow.svg)

Отдельный фоновый процесс (**Relay Worker** или CDC-коннектор вроде **Debezium**) вычитывает необработанные строки из `outbox_messages`, отправляет их в [[rabbitmq-architecture|RabbitMQ]] или [[kafka-fundamentals|Kafka]] и помечает `processed_at = NOW()`.

## Реализация в .NET 10 + PostgreSQL / MS SQL

### Шаг 1. Таблица `outbox_messages` + правильный индекс
Вспоминаем [[sql-indexes-internals|частичные индексы]]:
```sql
CREATE TABLE outbox_messages (
    id           UUID PRIMARY KEY,
    type         TEXT        NOT NULL,
    payload      JSONB       NOT NULL,
    created_at   TIMESTAMPTZ NOT NULL DEFAULT NOW(),
    processed_at TIMESTAMPTZ NULL,
    error        TEXT        NULL
);

-- Крошечный индекс только по ожидающим отправки сообщениям!
CREATE INDEX idx_outbox_unprocessed
    ON outbox_messages (created_at)
    WHERE processed_at IS NULL;
```

### Шаг 2. Атомарная запись в одном `SaveChangesAsync`
```csharp
await using var tx = await db.Database.BeginTransactionAsync(ct);

var order = new Order(Guid.CreateVersion7(), request.CustomerId, request.Total);
db.Orders.Add(order);

db.OutboxMessages.Add(new OutboxMessage
{
    Id = Guid.CreateVersion7(),
    Type = nameof(OrderCreatedEvent),
    Payload = JsonSerializer.Serialize(new OrderCreatedEvent(order.Id, order.Total)),
    CreatedAt = DateTime.UtcNow
});

await db.SaveChangesAsync(ct);
await tx.CommitAsync(ct);
```

### Шаг 3. Конкурентный Outbox Relay Worker (несколько реплик сервиса!)
Если у тебя 3 пода ASP.NET Core в OpenShift, они **одновременно** пойдут в `outbox_messages`. Чтобы они не хватали одни и те же строки, используй `FOR UPDATE SKIP LOCKED` (в PostgreSQL) или `WITH (UPDLOCK, READPAST, ROWLOCK)` (в MS SQL, см. [[sql-views-matviews-triggers|T-SQL шпаргалка]]):

```sql
-- Каждый воркер берёт свою пачку строк, пропуская уже заблокированные соседями!
SELECT id, type, payload
FROM outbox_messages
WHERE processed_at IS NULL
ORDER BY created_at
LIMIT 20
FOR UPDATE SKIP LOCKED;
```

## Обратная сторона медали: паттерн Inbox (Idempotent Consumer)

> [!warning] Outbox гарантирует **At-Least-Once**, а НЕ Exactly-Once!
> Представь: воркер успешно опубликовал сообщение в RabbitMQ, получил Publisher Confirm, но в следующую миллисекунду упал до `UPDATE outbox_messages SET processed_at = NOW()`. После рестарта он отправит то же событие **второй раз**!

Поэтому **получатель (Consumer) обязан быть идемпотентным** (см. [[concurrency-locking-idempotency|Идемпотентность]]). Паттерн **Inbox**:
1. Создаём в БД консьюмера таблицу `inbox_messages (message_id UUID PRIMARY KEY, processed_at TIMESTAMPTZ)`.
2. Внутри одной транзакции консьюмер пытается вставить `message_id` (или `INSERT ... ON CONFLICT DO NOTHING RETURNING message_id`) + выполнить бизнес-операцию.
3. Если `message_id` уже был в таблице — это дубль: ничего не делаем и спокойно отправляем `BasicAck` брокеру!

## Polling vs CDC (Debezium)

| Подход | Плюсы | Минусы |
| :--- | :--- | :--- |
| **Polling (`BackgroundService` + `SKIP LOCKED`)** | Простая инфраструктура (только C# + БД), легко отлаживать и тестировать | Лишние `SELECT` раз в 0.5–2 сек (нагрузка на БД), небольшая задержка |
| **CDC (Debezium читает WAL Postgres)** | Почти нулевая задержка (миллисекунды), не грузит таблицу `SELECT`-ами | Отдельный сложный компонент (Kafka Connect + Debezium + replication slot в Postgres, за которым надо следить, чтобы WAL не переполнил диск!) |

Для 80% .NET-проектов polling-воркера (или готового EF Core Outbox в [[masstransit-saga-patterns|MassTransit]]) хватает с головой. Полный рабочий код лежит в `examples/02-TransactionalOutbox`.

## Практическое задание

> [!practice] Задача
> В твоём сервисе Outbox-воркер работает в цикле. Он делает:
> 1. `SELECT ... FOR UPDATE SKIP LOCKED` внутри транзакции БД `T1`.
> 2. Не закрывая транзакцию `T1`, отправляет 20 сообщений по сети в RabbitMQ.
> 3. Делает `UPDATE outbox_messages SET processed_at = NOW()` и `COMMIT T1`.
>
> Вопрос: какие два плюса и один опасный минус есть у удержания транзакции `T1` во время сетевого вызова в RabbitMQ?

<details>
<summary>Показать разбор и решение</summary>

**Плюсы:**
1. Пока `T1` открыта, `SKIP LOCKED` надёжно защищает строки от захвата другими репликами воркера — не нужна отдельная колонка `locked_until`.
2. Если публикация упала, `ROLLBACK` мгновенно снимает блокировку со строк.

**Опасный минус:**
Если RabbitMQ начнёт тормозить (таймаут 15 секунд), **все соединения из Connection Pool БД** окажутся заняты долгими открытыми транзакциями — это может положить основной API и помешать `VACUUM` в PostgreSQL!

**Как лечат в проде:**
- Жёсткий таймаут на публикацию (1–2 сек) + маленький размер батча (10–20 строк).
- Или двухфазный захват (claim): короткая транзакция проставляет `locked_until = NOW() + 30s`, закрывает транзакцию, публикует в брокер, и второй короткой транзакцией ставит `processed_at = NOW()`.
</details>
