using System.Net;
using System.Text;
using BlazorMiniApp;
using DotNetInternals;
using EfCoreAndDapper;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TransactionalOutbox;
using Xunit;

namespace TestingXunitAndBunit;

public sealed class DotNetInternalsTests
{
    [Theory]
    [InlineData("/api/v1/orders/42", true, 42)]
    [InlineData("/api/v1/orders/987654321/", true, 987654321)]
    [InlineData("/api/v1/users/42", false, 0)]
    [InlineData("/api/v1/orders/not-a-number", false, 0)]
    public void TryExtractOrderIdSpan_ParsesWithoutAllocations(string path, bool expectedOk, long expectedId)
    {
        // Прогрев
        AllocationShowcase.TryExtractOrderIdSpan(path, out _);

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool ok = AllocationShowcase.TryExtractOrderIdSpan(path, out long id);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(expectedOk, ok);
        Assert.Equal(expectedId, id);
        Assert.Equal(0, allocated);
    }

    [Fact]
    public void CountNewLinesPooled_ReadsUsingArrayPoolCorrectly()
    {
        using var ms = new MemoryStream(Encoding.UTF8.GetBytes("line1\nline2\nline3\n"));
        int count = AllocationShowcase.CountNewLinesPooled(ms, chunkSize: 8);
        Assert.Equal(3, count);
    }

    [Fact]
    public void CalculateFridayDiscount_UsesDeterministicTimeProvider()
    {
        var friday = new FixedTimeProvider(new DateTimeOffset(2026, 12, 11, 10, 0, 0, TimeSpan.Zero)); // Пятница
        var monday = new FixedTimeProvider(new DateTimeOffset(2026, 12, 14, 10, 0, 0, TimeSpan.Zero)); // Понедельник

        Assert.Equal(150m, AllocationShowcase.CalculateFridayDiscount(1000m, friday));
        Assert.Equal(0m, AllocationShowcase.CalculateFridayDiscount(1000m, monday));
    }

    [Fact]
    public void SourceGeneratedJsonAndRegex_WorkWithoutReflection()
    {
        Assert.True(OrderCodeValidator.IsValid("ORD-004219"));
        Assert.False(OrderCodeValidator.IsValid("ORD-42"));

        var json = OrderCodeValidator.SerializeZeroReflection(new AuditRecord(Guid.Empty, "Paid", 750m));
        Assert.Contains("\"action\":\"Paid\"", json);
        Assert.Contains("\"amount\":750", json);
    }

    [Fact]
    public async Task BoundedChannelQueue_DrainsAllBufferedEventsOnGracefulShutdown()
    {
        var queue = new BoundedAuditQueue(capacity: 10);
        var handled = new List<string>();

        var consumerTask = queue.DrainAsync(rec =>
        {
            handled.Add(rec.Action);
            return Task.CompletedTask;
        });

        await queue.EnqueueAsync(new AuditRecord(Guid.CreateVersion7(), "Created", 100));
        await queue.EnqueueAsync(new AuditRecord(Guid.CreateVersion7(), "Paid", 100));
        queue.CompleteForShutdown(); // Имитируем Graceful Shutdown (SIGTERM)

        int count = await consumerTask;
        Assert.Equal(2, count);
        Assert.Equal(["Created", "Paid"], handled);
    }
}

public sealed class EfCoreTrackingTests
{
    [Fact]
    public async Task AsNoTrackingAndDtoProjection_LeaveChangeTrackerEmpty()
    {
        var opts = new DbContextOptionsBuilder<ShopDbContext>()
            .UseInMemoryDatabase("test-db-" + Guid.NewGuid())
            .Options;

        await using (var seed = new ShopDbContext(opts))
        {
            seed.Customers.Add(new Customer { Id = 1, Email = "a@b.ru", NormalizedEmail = "A@B.RU" });
            seed.Orders.Add(new Order { Id = Guid.CreateVersion7(), CustomerId = 1, Total = 999m, Status = OrderStatus.Paid, CreatedAt = DateTime.UtcNow });
            await seed.SaveChangesAsync();
        }

        await using var db = new ShopDbContext(opts);
        var queries = new OrderQueries(db);
        var dtos = await queries.GetPaidSummariesAsync();

        Assert.Single(dtos);
        Assert.Equal("a@b.ru", dtos[0].CustomerEmail);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task KeysetPagination_IteratesAllPagesWithoutDuplicatesOrGaps()
    {
        var opts = new DbContextOptionsBuilder<ShopDbContext>()
            .UseInMemoryDatabase("keyset-db-" + Guid.NewGuid())
            .Options;

        var baseTime = new DateTime(2026, 12, 1, 12, 0, 0, DateTimeKind.Utc);
        await using (var seed = new ShopDbContext(opts))
        {
            seed.Customers.Add(new Customer { Id = 1, Email = "k@b.ru", NormalizedEmail = "K@B.RU" });
            for (int i = 0; i < 7; i++)
            {
                // Специально делаем одинаковый CreatedAt у части заказов, чтобы проверить tie-breaker по Id!
                seed.Orders.Add(new Order
                {
                    Id = Guid.CreateVersion7(),
                    CustomerId = 1,
                    Total = 100 + i,
                    Status = OrderStatus.Paid,
                    CreatedAt = baseTime.AddMinutes(i / 2)
                });
            }
            await seed.SaveChangesAsync();
        }

        await using var db = new ShopDbContext(opts);
        var queries = new OrderQueries(db);

        var collected = new List<Guid>();
        KeysetCursor? cursor = null;
        int pages = 0;
        do
        {
            var page = await queries.GetKeysetPageAsync(cursor, pageSize: 3);
            collected.AddRange(page.Items.Select(x => x.Id));
            cursor = page.NextCursor;
            pages++;
        } while (cursor is not null);

        Assert.Equal(3, pages); // 3 + 3 + 1 = 7 записей
        Assert.Equal(7, collected.Count);
        Assert.Equal(7, collected.Distinct().Count()); // 0 дублей!
    }
}

public sealed class OutboxAndInboxTests
{
    [Fact]
    public async Task OutboxRelay_PublishesAndMarksProcessed_AndInboxDeduplicatesRetries()
    {
        var msg = new OutboxMessage
        {
            RoutingKey = "order.paid",
            EventType = "OrderPaid",
            PayloadJson = """{"OrderId":42,"Total":1500}"""
        };
        var store = new InMemoryOutboxStore([msg]);
        var publisher = new FakePublisher();
        var relay = new OutboxRelay(store, publisher, TimeProvider.System);

        int sent = await relay.ProcessOnceAsync();

        Assert.Equal(1, sent);
        Assert.NotNull(msg.ProcessedAtUtc);
        Assert.Single(publisher.Published);

        // Имитируем повторную доставку того же сообщения (At-Least-Once!) в Idempotent Consumer:
        var inbox = new IdempotentInboxConsumer();
        bool first = await inbox.HandleAsync<Dictionary<string, object>>(msg.Id, msg.PayloadJson, _ => { });
        bool duplicate = await inbox.HandleAsync<Dictionary<string, object>>(msg.Id, msg.PayloadJson, _ => { });

        Assert.True(first);
        Assert.False(duplicate);
        Assert.Equal(1, inbox.BusinessExecutions);
    }

    private sealed class InMemoryOutboxStore(List<OutboxMessage> items) : IOutboxStore
    {
        public Task<IReadOnlyList<OutboxMessage>> TakeUnprocessedBatchAsync(int batchSize, CancellationToken ct) =>
            Task.FromResult<IReadOnlyList<OutboxMessage>>(items.Where(x => x.ProcessedAtUtc is null).Take(batchSize).ToList());

        public Task MarkProcessedAsync(Guid messageId, DateTime processedAtUtc, CancellationToken ct)
        {
            items.Single(x => x.Id == messageId).ProcessedAtUtc = processedAtUtc;
            return Task.CompletedTask;
        }

        public Task MarkFailedAsync(Guid messageId, string error, CancellationToken ct)
        {
            items.Single(x => x.Id == messageId).LastError = error;
            return Task.CompletedTask;
        }
    }

    private sealed class FakePublisher : IMessageBusPublisher
    {
        public List<OutboxMessage> Published { get; } = [];
        public Task PublishAsync(OutboxMessage message, CancellationToken ct)
        {
            Published.Add(message);
            return Task.CompletedTask;
        }
    }
}

public sealed class BlazorComponentRenderingTests
{
    /// <summary>
    /// Рендеринг реального Blazor-компонента OrderCounterCard.razor в HTML без браузера
    /// средствами встроенного в .NET 8-10 HtmlRenderer (а для интерактивных кликов в проектах
    /// подключают bUnit: RenderComponent&lt;OrderCounterCard&gt;() + cut.Find(...).Click()).
    /// </summary>
    [Fact]
    public async Task OrderCounterCard_RendersFormattedTotal_AndBulkBadgeWhenCountAtLeast5()
    {
        var services = new ServiceCollection();
        services.AddSingleton<IPriceFormatter, RubPriceFormatter>();
        await using var sp = services.BuildServiceProvider();
        await using var renderer = new HtmlRenderer(sp, NullLoggerFactory.Instance);

        var html = await renderer.Dispatcher.InvokeAsync(async () =>
        {
            var parameters = ParameterView.FromDictionary(new Dictionary<string, object?>
            {
                [nameof(OrderCounterCard.Title)] = "Книга по .NET",
                [nameof(OrderCounterCard.InitialCount)] = 5,
                [nameof(OrderCounterCard.UnitPrice)] = 500m
            });
            var output = await renderer.RenderComponentAsync<OrderCounterCard>(parameters);
            return output.ToHtmlString();
        });

        // HtmlRenderer экранирует не-ASCII символы в HTML entities (&#x41A;...), декодируем для проверки текста
        var decoded = WebUtility.HtmlDecode(html);
        Assert.Contains("Книга по .NET", decoded);
        Assert.Contains("2500 ₽", decoded);
        Assert.Contains("data-testid=\"bulk-badge\"", decoded);
    }
}

file sealed class FixedTimeProvider(DateTimeOffset fixedUtc) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => fixedUtc;
}
