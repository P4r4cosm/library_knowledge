using System.Text;
using System.Text.Json;
using RabbitMQ.Client;

namespace TransactionalOutbox;

/// <summary>
/// Строка таблицы outbox_messages (сохраняется в одной ACID-транзакции с бизнес-сущностью).
/// </summary>
public sealed class OutboxMessage
{
    public Guid Id { get; init; } = Guid.CreateVersion7();
    public required string RoutingKey { get; init; }
    public required string EventType { get; init; }
    public required string PayloadJson { get; init; }
    public DateTime CreatedAtUtc { get; init; } = DateTime.UtcNow;
    public DateTime? ProcessedAtUtc { get; set; }
    public string? LastError { get; set; }
}

public interface IOutboxStore
{
    Task<IReadOnlyList<OutboxMessage>> TakeUnprocessedBatchAsync(int batchSize, CancellationToken ct);
    Task MarkProcessedAsync(Guid messageId, DateTime processedAtUtc, CancellationToken ct);
    Task MarkFailedAsync(Guid messageId, string error, CancellationToken ct);
}

public interface IMessageBusPublisher
{
    Task PublishAsync(OutboxMessage message, CancellationToken ct);
}

/// <summary>
/// Реальный асинхронный паблишер на RabbitMQ.Client v7+ с Publisher Confirms и Quorum + DLX топологией.
/// Требует поднятого стенда: docker compose -f infra/02-messaging/docker-compose.yml up -d
/// </summary>
public sealed class RabbitMqBusPublisher : IMessageBusPublisher, IAsyncDisposable
{
    private readonly IConnection _connection;
    private readonly IChannel _channel;
    private const string MainExchange = "orders.events";
    private const string DlxExchange = "orders.dlx";

    private RabbitMqBusPublisher(IConnection connection, IChannel channel)
    {
        _connection = connection;
        _channel = channel;
    }

    public static async Task<RabbitMqBusPublisher> CreateAsync(string hostName, CancellationToken ct = default)
    {
        var factory = new ConnectionFactory { HostName = hostName };
        var conn = await factory.CreateConnectionAsync(ct);

        // Включаем Publisher Confirms — гарантия, что брокер реально записал сообщение!
        var chOpts = new CreateChannelOptions(
            publisherConfirmationsEnabled: true,
            publisherConfirmationTrackingEnabled: true);
        var channel = await conn.CreateChannelAsync(chOpts, ct);

        await channel.ExchangeDeclareAsync(MainExchange, ExchangeType.Topic, durable: true, cancellationToken: ct);
        await channel.ExchangeDeclareAsync(DlxExchange, ExchangeType.Direct, durable: true, cancellationToken: ct);

        // DLQ (очередь "ядовитых" сообщений)
        await channel.QueueDeclareAsync("q.billing.dlq", durable: true, exclusive: false, autoDelete: false, cancellationToken: ct);
        await channel.QueueBindAsync("q.billing.dlq", DlxExchange, "billing.dead", cancellationToken: ct);

        // Основная Quorum Queue с привязкой к DLX
        var args = new Dictionary<string, object?>
        {
            ["x-queue-type"] = "quorum",
            ["x-dead-letter-exchange"] = DlxExchange,
            ["x-dead-letter-routing-key"] = "billing.dead",
            ["x-delivery-limit"] = 5
        };
        await channel.QueueDeclareAsync("q.billing", durable: true, exclusive: false, autoDelete: false, arguments: args, cancellationToken: ct);
        await channel.QueueBindAsync("q.billing", MainExchange, "order.*", cancellationToken: ct);

        return new RabbitMqBusPublisher(conn, channel);
    }

    public async Task PublishAsync(OutboxMessage message, CancellationToken ct)
    {
        var props = new BasicProperties
        {
            MessageId = message.Id.ToString(),
            Type = message.EventType,
            ContentType = "application/json",
            DeliveryMode = DeliveryModes.Persistent // переживает рестарт RabbitMQ
        };

        var body = Encoding.UTF8.GetBytes(message.PayloadJson);
        await _channel.BasicPublishAsync(
            exchange: MainExchange,
            routingKey: message.RoutingKey,
            mandatory: false,
            basicProperties: props,
            body: body,
            cancellationToken: ct);
    }

    public async ValueTask DisposeAsync()
    {
        await _channel.DisposeAsync();
        await _connection.DisposeAsync();
    }
}

/// <summary>
/// Outbox Relay: забирает пачку необработанных событий, публикует в брокер и фиксирует ProcessedAtUtc.
/// В реальном ASP.NET Core запускается из BackgroundService с PeriodicTimer и IServiceScopeFactory.
/// </summary>
public sealed class OutboxRelay(IOutboxStore store, IMessageBusPublisher publisher, TimeProvider time)
{
    public async Task<int> ProcessOnceAsync(int batchSize = 20, CancellationToken ct = default)
    {
        var batch = await store.TakeUnprocessedBatchAsync(batchSize, ct);
        int sent = 0;

        foreach (var msg in batch)
        {
            try
            {
                await publisher.PublishAsync(msg, ct);
                await store.MarkProcessedAsync(msg.Id, time.GetUtcNow().UtcDateTime, ct);
                sent++;
            }
            catch (Exception ex)
            {
                await store.MarkFailedAsync(msg.Id, ex.Message, ct);
            }
        }
        return sent;
    }
}

/// <summary>
/// Паттерн Inbox (Idempotent Consumer): защищает от дублей At-Least-Once доставки!
/// В реальной БД роль HashSet выполняет таблица inbox_messages с PRIMARY KEY (message_id).
/// </summary>
public sealed class IdempotentInboxConsumer
{
    private readonly HashSet<Guid> _processedIds = [];
    public int BusinessExecutions { get; private set; }

    public Task<bool> HandleAsync<TPayload>(Guid messageId, string json, Action<TPayload> businessAction)
    {
        // Атомарная проверка уникальности message_id (в БД: INSERT ... ON CONFLICT DO NOTHING)
        if (!_processedIds.Add(messageId))
            return Task.FromResult(false); // Дубль! Игнорируем и шлём BasicAck брокеру.

        var payload = JsonSerializer.Deserialize<TPayload>(json)!;
        businessAction(payload);
        BusinessExecutions++;
        return Task.FromResult(true);
    }
}
