---
title: "Материализация и отложенное выполнение: IEnumerable vs IQueryable и IAsyncEnumerable"
short_title: "Материализация и IEnumerable"
section: "04-dotnet-internals"
order: 3
level: "Middle+"
read_time: "6 мин"
logos: ["csharp", "dotnet", "efcore"]
tags: ["linq", "ienumerable", "iqueryable", "materialization", "csharp"]
summary: "Разница между отложенным выполнением и материализацией, почему двойная итерация IEnumerable стреляет в ногу, и как стримить данные через IAsyncEnumerable."
---

> [!problem] Боль в продакшене
> Метод возвращает `IEnumerable<OrderDto>` с `.Select(x => CallExpensiveMapper(x))`. Вызывающий код сначала проверяет `if (!items.Any()) return;`, потом пишет в лог `items.Count()`, а потом передаёт `items` в `foreach`. В итоге тяжёлая проекция (или даже запрос/генерация GUID!) **выполнилась три раза подряд**, и объекты в цикле оказались с разными `Id`!

## Отложенное выполнение (Deferred Execution) vs Материализация

`IEnumerable<T>` — это **НЕ коллекция данных в памяти**. Это **рецепт (конечный автомат)**, как получать элементы по одному через `MoveNext()` / `Current`.

Пока ты строишь цепочку `.Where(...).Select(...).Skip(...)` — **ничего не выполняется**. Выполнение запускается только в момент **материализации** (перечисления):
- `foreach`
- `.ToList()`, `.ToArray()`, `.ToDictionary()`
- `.Count()`, `.Any()`, `.First()`, `.Sum()`

```csharp
// ОПАСНО: при каждом обращении к items фабрика запускается ЗАНОВО!
IEnumerable<Order> items = ids.Select(id => new Order { Id = Guid.NewGuid(), RefId = id });

if (items.Any())               // 1-й проход (создан 1-й Order с Guid #1)
{
    var count = items.Count(); // 2-й проход (созданы новые Order с Guid #2..N)
    foreach (var o in items)   // 3-й проход (опять НОВЫЕ объекты!)
        Save(o);
}

// ПРАВИЛЬНО: материализуй ОДИН раз в конкретную коллекцию!
List<Order> materialized = ids.Select(id => new Order { Id = Guid.NewGuid(), RefId = id }).ToList();
if (materialized.Count == 0) return;
```

## Фундаментальная разница: `IEnumerable<T>` vs `IQueryable<T>`

| Свойство | `IEnumerable<T>` | `IQueryable<T>` |
| :--- | :--- | :--- |
| **Что принимает `.Where(...)`** | Скомпилированный делегат `Func<T, bool>` | **Дерево выражений** `Expression<Func<T, bool>>` |
| **Где выполняется фильтр** | **В памяти процесса .NET** (LINQ to Objects) | **В источнике данных** (провайдер EF Core переводит дерево в SQL `WHERE`) |
| **Главная катастрофа** | Привести `DbSet<Order>` к `IEnumerable<Order>` до `.Where()` → выгрузить **всю таблицу** в RAM! | Передать `IQueryable<T>` наружу из репозитория после `Dispose()` у `DbContext` → `ObjectDisposedException`! |

```csharp
// КАТАСТРОФА: метод принимает IEnumerable<Order> вместо IQueryable<Order>!
public static IEnumerable<Order> OnlyPaid(IEnumerable<Order> source)
    => source.Where(o => o.Status == OrderStatus.Paid);

// Вызываем с EF Core:
var paid = OnlyPaid(db.Orders).Take(10).ToList();
// EF Core выполнит SELECT * FROM "Orders" (10 МИЛЛИОНОВ СТРОК!),
// а фильтрация Status == Paid и Take(10) произойдут в RAM сервера!
```

См. также [[ef-core-query-optimization|Оптимизация запросов в EF Core]].

## `yield return` — ленивый генератор без лишней памяти

Когда нужно обработать файл на 2 ГБ построчно, `File.ReadAllLines()` положит процесс по OOM (см. [[dotnet-memory-gc|LOH]]). А `File.ReadLines()` использует `yield return` и держит в памяти ровно **1 строку** за раз:

```csharp
public static IEnumerable<string> ReadErrorLines(string path)
{
    using var reader = new StreamReader(path);
    while (reader.ReadLine() is { } line)
    {
        if (line.Contains("[ERR]", StringComparison.Ordinal))
            yield return line;
    }
}
```
> [!warning] Ловушка `yield return` с `try/catch` и валидацией аргументов
> Проверка `ArgumentNullException.ThrowIfNull(path)` внутри метода с `yield return` **НЕ сработает при вызове метода** — она отложится до первого `MoveNext()`! В Senior-коде валидацию делают в синхронном методе-обёртке, а итератор выносят в локальную функцию `IEnumerable<string> Core()`.

## `IAsyncEnumerable<T>` — потоковая отдача из БД и HTTP без буферизации

Нужно выгрузить 500 000 записей из PostgreSQL в JSON-экспорт?
- `ToListAsync()` выделит 500 МБ RAM, прежде чем отдать клиенту первый байт.
- `AsAsyncEnumerable()` в EF Core + ASP.NET Core Minimal API / Controller **начинает стримить JSON клиенту мгновенно**, потребляя O(1) памяти!

```csharp
app.MapGet("/api/orders/export", (AppDbContext db, CancellationToken ct) =>
{
    // ASP.NET Core сам сериализует IAsyncEnumerable чанками в HTTP response stream!
    return db.Orders
        .AsNoTracking()
        .Select(o => new OrderExportDto(o.Id, o.Total, o.CreatedAt))
        .AsAsyncEnumerable();
});
```

## Практическое задание

> [!practice] Задача (посмотри живую демонстрацию в `examples/03-DotNetInternals`)
> В коде есть метод:
> ```csharp
> public IEnumerable<User> GetActiveUsers()
> {
>     using var db = _factory.CreateDbContext();
>     return db.Users.Where(u => u.IsActive);
> }
> ```
> Что произойдёт при вызове `foreach (var u in service.GetActiveUsers())` и почему? Назови 2 способа починить это.

<details>
<summary>Показать разбор и решение</summary>

Бросит **`ObjectDisposedException`**! Потому что `db.Users.Where(...)` **не выполняет SQL-запрос** — он возвращает отложенный `IQueryable<User>`, привязанный к `db`. При `return` блок `using` немедленно закрывает и диспозит `DbContext`. Когда внешний код начинает `foreach`, контекст уже мёртв.

**Два правильных решения:**
1. Сделать метод `async Task<List<User>>` и материализовать внутри: `return await db.Users.AsNoTracking().Where(u => u.IsActive).ToListAsync(ct);`.
2. Если нужен стриминг больших данных — сделать `async IAsyncEnumerable<User>` с `await foreach (var u in db.Users.AsNoTracking().Where(...).AsAsyncEnumerable().WithCancellation(ct)) yield return u;` (тогда `using var db` закроется только когда итерация завершится!).
</details>
