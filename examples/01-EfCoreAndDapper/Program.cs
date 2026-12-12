using EfCoreAndDapper;
using Microsoft.EntityFrameworkCore;

// Быстрый локальный демо-прогон разницы Change Tracker (Tracking vs AsNoTracking vs Projection).
// Для проверки на живом PostgreSQL поднимите infra/01-databases/docker-compose.yml и замените UseInMemoryDatabase на UseNpgsql(...).
var options = new DbContextOptionsBuilder<ShopDbContext>()
    .UseInMemoryDatabase("ef-demo-" + Guid.NewGuid())
    .Options;

await using (var seedDb = new ShopDbContext(options))
{
    var customer = new Customer { Id = 1, Email = "dev@example.com", NormalizedEmail = "DEV@EXAMPLE.COM" };
    seedDb.Customers.Add(customer);
    for (int i = 0; i < 100; i++)
    {
        seedDb.Orders.Add(new Order
        {
            Id = Guid.CreateVersion7(),
            CustomerId = 1,
            Total = 100 + i * 10,
            Status = i % 2 == 0 ? OrderStatus.Paid : OrderStatus.Pending,
            CreatedAt = DateTime.UtcNow.AddMinutes(-i)
        });
    }
    await seedDb.SaveChangesAsync();
}

// 1. Обычный Tracking запрос: все 100 сущностей попадают в Change Tracker
await using (var db1 = new ShopDbContext(options))
{
    var tracked = await db1.Orders.ToListAsync();
    Console.WriteLine($"[Tracking]      Loaded: {tracked.Count}, Tracked entries in RAM: {db1.ChangeTracker.Entries().Count()}");
}

// 2. AsNoTracking: Change Tracker пуст (0 снимков в куче!)
await using (var db2 = new ShopDbContext(options))
{
    var untracked = await db2.Orders.AsNoTracking().ToListAsync();
    Console.WriteLine($"[AsNoTracking]  Loaded: {untracked.Count}, Tracked entries in RAM: {db2.ChangeTracker.Entries().Count()}");
}

// 3. Проекция в DTO: Change Tracker пуст + в реальной БД выбираются только 3 колонки
await using (var db3 = new ShopDbContext(options))
{
    var queries = new OrderQueries(db3);
    var dtos = await queries.GetPaidSummariesAsync();
    Console.WriteLine($"[DTO Select]    Loaded: {dtos.Count}, Tracked entries in RAM: {db3.ChangeTracker.Entries().Count()}");
}
