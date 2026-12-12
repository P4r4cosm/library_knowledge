using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace DotNetInternals;

public sealed record AuditRecord(Guid Id, string Action, decimal Amount);

/// <summary>
/// Source-Generated System.Text.Json контекст: 0 Reflection в рантайме и полная совместимость с Native AOT!
/// </summary>
[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(AuditRecord))]
public partial class AuditJsonContext : JsonSerializerContext;

/// <summary>
/// Source-Generated регулярное выражение (.NET 7-10): код генерируется при сборке без runtime-компиляции.
/// </summary>
public static partial class OrderCodeValidator
{
    [GeneratedRegex(@"^ORD-\d{6}$", RegexOptions.CultureInvariant)]
    public static partial Regex Pattern();

    public static bool IsValid(ReadOnlySpan<char> code) => Pattern().IsMatch(code);

    public static string SerializeZeroReflection(AuditRecord record) =>
        JsonSerializer.Serialize(record, AuditJsonContext.Default.AuditRecord);
}

/// <summary>
/// Потокобезопасная ограниченная очередь в памяти на Channel&lt;T&gt; с Backpressure и Graceful Shutdown Drain.
/// Замена опасному "_ = Task.Run(...)" для некритичных фоновых задач внутри процесса.
/// </summary>
public sealed class BoundedAuditQueue
{
    private readonly Channel<AuditRecord> _channel;

    public BoundedAuditQueue(int capacity = 256)
    {
        _channel = Channel.CreateBounded<AuditRecord>(new BoundedChannelOptions(capacity)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleReader = true
        });
    }

    public ValueTask EnqueueAsync(AuditRecord record, CancellationToken ct = default) =>
        _channel.Writer.WriteAsync(record, ct);

    /// <summary>
    /// Вызывается при остановке хоста (SIGTERM / StopAsync): новых записей не принимаем,
    /// но даём потребителю дочитать и сохранить всё уже накопленное в буфере!
    /// </summary>
    public void CompleteForShutdown() => _channel.Writer.TryComplete();

    public async Task<int> DrainAsync(Func<AuditRecord, Task> handler, CancellationToken ct = default)
    {
        int processed = 0;
        await foreach (var item in _channel.Reader.ReadAllAsync(ct))
        {
            await handler(item);
            processed++;
        }
        return processed;
    }
}
