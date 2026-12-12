using System.Data;
using Dapper;
using Microsoft.EntityFrameworkCore;

namespace EfCoreAndDapper;

public enum OrderStatus { Pending, Paid, Cancelled }

public sealed class Customer
{
    public int Id { get; set; }
    public string Email { get; set; } = "";
    public string NormalizedEmail { get; set; } = "";
    public List<Order> Orders { get; set; } = [];
}

public sealed class Order
{
    public Guid Id { get; set; }
    public int CustomerId { get; set; }
    public Customer Customer { get; set; } = null!;
    public decimal Total { get; set; }
    public OrderStatus Status { get; set; }
    public DateTime CreatedAt { get; set; }
}

public sealed record OrderSummaryDto(Guid Id, decimal Total, string CustomerEmail);

public sealed record KeysetCursor(DateTime CreatedAt, Guid Id);

public sealed record KeysetPage<T>(IReadOnlyList<T> Items, KeysetCursor? NextCursor, bool HasMore);

public sealed class ShopDbContext(DbContextOptions<ShopDbContext> options) : DbContext(options)
{
    public DbSet<Customer> Customers => Set<Customer>();
    public DbSet<Order> Orders => Set<Order>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        // Покрывающий / составной индекс (актуален при подключении PostgreSQL / MS SQL)
        modelBuilder.Entity<Customer>()
            .HasIndex(c => c.NormalizedEmail)
            .IsUnique();

        modelBuilder.Entity<Order>()
            .HasIndex(o => new { o.CustomerId, o.Status, o.CreatedAt });
    }
}

public sealed class OrderQueries(ShopDbContext db)
{
    // Скомпилированный запрос: трансляция Expression Tree выполняется ОДИН раз!
    private static readonly Func<ShopDbContext, Guid, CancellationToken, Task<Order?>>
        CompiledGetOrder = EF.CompileAsyncQuery(
            (ShopDbContext ctx, Guid id, CancellationToken ct) =>
                ctx.Orders.AsNoTracking().FirstOrDefault(o => o.Id == id));

    public Task<Order?> GetByIdFastAsync(Guid id, CancellationToken ct = default) =>
        CompiledGetOrder(db, id, ct);

    /// <summary>
    /// Золотой стандарт для GET API: проекция в DTO автоматически отключает Change Tracker
    /// и запрашивает из БД только нужные колонки.
    /// </summary>
    public Task<List<OrderSummaryDto>> GetPaidSummariesAsync(CancellationToken ct = default) =>
        db.Orders
            .TagWith("OrderQueries.GetPaidSummariesAsync")
            .Where(o => o.Status == OrderStatus.Paid)
            .OrderByDescending(o => o.CreatedAt)
            .Select(o => new OrderSummaryDto(o.Id, o.Total, o.Customer.Email))
            .ToListAsync(ct);

    /// <summary>
    /// Keyset (Cursor) Pagination: O(log N) через B-Tree индекс без OFFSET и без дорогого COUNT(*).
    /// Берём pageSize + 1 строк, чтобы определить HasMore за один запрос!
    /// </summary>
    public async Task<KeysetPage<OrderSummaryDto>> GetKeysetPageAsync(
        KeysetCursor? after,
        int pageSize,
        CancellationToken ct = default)
    {
        var query = db.Orders.AsNoTracking();

        if (after is not null)
        {
            query = query.Where(o =>
                o.CreatedAt < after.CreatedAt ||
                (o.CreatedAt == after.CreatedAt && o.Id.CompareTo(after.Id) < 0));
        }

        var rows = await query
            .OrderByDescending(o => o.CreatedAt)
            .ThenByDescending(o => o.Id)
            .Take(pageSize + 1)
            .Select(o => new { o.Id, o.CreatedAt, o.Total, CustomerEmail = o.Customer.Email })
            .ToListAsync(ct);

        bool hasMore = rows.Count > pageSize;
        if (hasMore) rows.RemoveAt(rows.Count - 1);

        var items = rows.Select(r => new OrderSummaryDto(r.Id, r.Total, r.CustomerEmail)).ToList();
        var nextCursor = hasMore && rows.Count > 0
            ? new KeysetCursor(rows[^1].CreatedAt, rows[^1].Id)
            : null;

        return new KeysetPage<OrderSummaryDto>(items, nextCursor, hasMore);
    }

    /// <summary>
    /// Пример сложного аналитического SQL через Dapper (работает на реальном PostgreSQL / MS SQL).
    /// Обрати внимание на CommandDefinition с CancellationToken и DbString для VARCHAR в MS SQL.
    /// </summary>
    public static async Task<IReadOnlyList<OrderSummaryDto>> GetPaidViaDapperAsync(
        IDbConnection connection,
        string emailPrefix,
        CancellationToken ct = default)
    {
        const string sql = """
            SELECT o.id AS Id, o.total AS Total, c.email AS CustomerEmail
            FROM orders o
            INNER JOIN customers c ON c.id = o.customer_id
            WHERE o.status = 1 AND c.normalized_email LIKE @Prefix
            ORDER BY o.created_at DESC
            LIMIT 50;
            """;

        var param = new
        {
            // Для MS SQL VARCHAR-колонок важно IsAnsi = true, чтобы избежать CONVERT_IMPLICIT!
            Prefix = new DbString { Value = emailPrefix.ToUpperInvariant() + "%", IsAnsi = true, Length = 128 }
        };

        var rows = await connection.QueryAsync<OrderSummaryDto>(
            new CommandDefinition(sql, param, cancellationToken: ct));
        return rows.AsList();
    }
}
