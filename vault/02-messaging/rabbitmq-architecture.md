---
title: "RabbitMQ: Exchanges, Bindings, QoS (Prefetch), Ack/Nack и DLX/DLQ"
short_title: "RabbitMQ под капотом"
section: "02-messaging"
order: 1
level: "Middle+"
read_time: "7 мин"
logos: ["rabbitmq", "dotnet"]
tags: ["rabbitmq", "amqp", "messaging", "dlq", "dotnet"]
summary: "Архитектура RabbitMQ (AMQP), зачем нужны Exchange и Binding, почему нельзя оставлять Prefetch=0 и как строить Dead Letter Queues."
---

> [!problem] Боль в продакшене
> В сервисе отправки email подняли 3 реплики воркера. В очередь RabbitMQ прилетело 50 000 сообщений: **первая** реплика мгновенно выгребла в оперативную память все 50 000 сообщений и упала по OOM, а две другие реплики просто простаивали. А когда в очередь попало одно битое JSON-сообщение, воркер делал `Nack(requeue: true)` — и оно крутилось в бесконечном цикле 1000 раз в секунду, сжигая 100% CPU и заваливая логи.

## Как устроен маршрут сообщения в RabbitMQ

Продьюсер в RabbitMQ **никогда не публикует напрямую в очередь** — он всегда шлёт сообщение в **Exchange** (маршрутизатор) с указанием **Routing Key**. Exchange не хранит сообщения: он проверяет правила (**Bindings**) и копирует сообщение в подходящие **Queues**. Если ни один binding не подошёл — сообщение тихо уничтожается!

![Схема RabbitMQ Management UI: Exchange, Bindings, Queues и DLQ](../diagrams/rabbitmq-ui.svg)

### Четыре главных типа Exchange

| Тип | Как маршрутизирует | Типичный кейс |
| :--- | :--- | :--- |
| **Direct** | Точное совпадение `routingKey == bindingKey` | Прямые команды в конкретный сервис (`billing.charge`) |
| **Topic** | По маске через точку: `*` (ровно одно слово), `#` (0+ слов) | Доменные события: `order.paid`, `order.eu.cancelled` |
| **Fanout** | Во **все** привязанные очереди (игнорирует routing key) | Broadcast: «курс валют обновился» всем микросервисам |
| **Headers** | По заголовкам сообщения вместо routing key | Редко, когда нужна сложная фильтрация по метаданным |

## Три настройки, без которых нельзя выходить в прод

### 1. Manual Ack и Dead Letter Exchange (DLX / DLQ)
Никогда не ставьте `autoAck: true` для важных задач — если под убьёт [[openshift-kubernetes|OpenShift]] через 10 мс после получения сообщения, оно потеряется навсегда.

Используйте ручной `BasicAckAsync` только **после** успешной обработки. А при невосстановимой ошибке (битый JSON, 400 Bad Request) делайте `BasicNackAsync(deliveryTag, multiple: false, requeue: false)` — при настроенном аргументе очереди `x-dead-letter-exchange` RabbitMQ перекинет «ядовитое» сообщение (*poison pill*) в отдельную **DLQ** (`q.notifications.dlq`), где его поймает алерт из [[prometheus-grafana|Prometheus/Grafana]].

### 2. `BasicQosAsync(prefetchCount)` — защита от OOM и перекоса нагрузки
По умолчанию `prefetchCount = 0` (безлимит!). RabbitMQ заливает в первого подключившегося консьюмера **всю** очередь сразу.
Ставьте осмысленный префетч (например, `10`–`50` на канал) — брокер не выдаст воркеру новые сообщения, пока тот не подтвердит (`Ack`) предыдущие. Нагрузка равномерно распределится по всем подам!

### 3. Quorum Queues + `Persistent` + Publisher Confirms
- **Quorum Queues** (`x-queue-type: quorum`) — современный стандарт RabbitMQ (вместо устаревших Classic Mirrored Queues) на базе протокола Raft. Дают надёжную репликацию между нодами кластера и встроенный `x-delivery-limit` (автоматическая отправка в DLQ после N падений!).
- Сообщения по умолчанию лежат в RAM. Для сохранности после рестарта брокера ставьте `Persistent = true` (`DeliveryModes.Persistent`) + включайте **Publisher Confirms** на канале публикации.

```csharp
// RabbitMQ.Client v7+ (полностью асинхронный API в .NET 8-10!)
var factory = new ConnectionFactory { HostName = "localhost" };
await using var connection = await factory.CreateConnectionAsync(ct);
await using var channel = await connection.CreateChannelAsync(
    new CreateChannelOptions(publisherConfirmationsEnabled: true, publisherConfirmationTrackingEnabled: true), ct);

// Объявляем DLX + DLQ
await channel.ExchangeDeclareAsync("orders.dlx", ExchangeType.Direct, durable: true, cancellationToken: ct);
await channel.QueueDeclareAsync("q.billing.dlq", durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
await channel.QueueBindAsync("q.billing.dlq", "orders.dlx", "billing.dead", cancellationToken: ct);

// Основная очередь с привязкой к DLX
var args = new Dictionary<string, object?>
{
    ["x-queue-type"] = "quorum",
    ["x-dead-letter-exchange"] = "orders.dlx",
    ["x-dead-letter-routing-key"] = "billing.dead",
    ["x-delivery-limit"] = 5
};
await channel.QueueDeclareAsync("q.billing", durable: true, exclusive: false, autoDelete: false, arguments: args, cancellationToken: ct);

// Ограничиваем число неподтверждённых сообщений в памяти воркера!
await channel.BasicQosAsync(prefetchSize: 0, prefetchCount: 16, global: false, cancellationToken: ct);
```

> [!tip] На практике в .NET
> Понимать чистый `RabbitMQ.Client` и AMQP обязательно, но в боевых микросервисах поверх него часто используют **MassTransit** или **Wolverine** — они из коробки дают retry-политики (exponential backoff), автоматические `_error`-очереди, сериализацию, [[opentelemetry-dotnet|OpenTelemetry]]-трейсинг и [[transactional-outbox|Transactional Outbox]].

## Практическое задание

> [!practice] Задача (подними брокер через `infra/02-messaging/docker-compose.yml` и открой `http://localhost:15672`)
> В `RabbitMQ Management UI` создай:
> 1. Topic Exchange `shop.events`.
> 2. Две очереди: `q.analytics` (binding `order.#`) и `q.payments` (binding `order.created`).
> 3. Опубликуй через UI сообщение с `routing_key = order.created.vip`. В какие из двух очередей оно попадёт и почему?

<details>
<summary>Показать разбор и решение</summary>

Сообщение с ключом `order.created.vip` попадёт **только в `q.analytics`**, но **не в `q.payments`**.
- `order.#` совпадает с `order.created.vip`, потому что `#` заменяет 0 или более слов, разделённых точкой.
- `order.created` требует точного совпадения (нет wildcard). Если бы binding был `order.created.*`, тогда бы подошло ровно три слова.
</details>

**См. также:** [[transactional-outbox|Transactional Outbox]], [[kafka-fundamentals|Apache Kafka vs RabbitMQ]], [[concurrency-locking-idempotency|Идемпотентность]].
