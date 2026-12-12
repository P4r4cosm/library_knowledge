---
title: "EF Core: N+1, Cartesian Explosion, SplitQuery и Compiled Queries"
short_title: "EF Core: Оптимизация запросов"
section: "01-databases"
order: 2
level: "Middle+"
read_time: "7 мин"
logos: ["efcore", "postgresql", "mssql"]
tags: ["ef-core", "n+1", "split-query", "performance", "sql"]
summary: "Главные убийцы производительности EF Core: N+1, декартов взрыв при нескольких Include, клиентская фильтрация и компиляция LINQ."
---

> [!problem] Боль в продакшене
> В коде безобидный LINQ с тремя `.Include(...)`. На тестовой базе из 10 записей всё летает за 5 мс. В продакшене один заказ имеет 50 позиций, 10 платежей и 20 логов аудита: EF Core делает один `JOIN` и тянет по сети `50 × 10 × 20 = 10 000` дублированных строк на **один** заказ. База встаёт колом, а сервис падает по таймауту.

## 1. Декартов взрыв (Cartesian Explosion) и `AsSplitQuery()`

Когда ты делаешь `.Include()` на **две и более коллекции одного уровня** (`Orders -> Items` и `Orders -> Payments`), SQL по умолчанию строит `LEFT JOIN` обеих таблиц. Строки перемножаются, а EF Core потом дедуплицирует их в памяти.

Решение — **`.AsSplitQuery()`**: EF Core выполнит 3 компактных `SELECT`-запроса вместо одного гигантского `JOIN`:

```csharp
var order = await db.Orders
    .AsNoTracking()
    .AsSplitQuery()
    .Include(o => o.Items)
    .Include(o => o.Payments)
    .Include(o => o.AuditLogs)
    .FirstOrDefaultAsync(o => o.Id == orderId, ct);
```

> [!warning] Подводный камень `AsSplitQuery()`
> Разделённый запрос выполняет несколько `SELECT` последовательно. Без явной транзакции (`RepeatableRead` или `Snapshot`) между 1-м и 2-м `SELECT` данные могут успеть измениться! Кроме того, в **MS SQL** для параллельных активных ридеров может потребоваться MARS (`MultipleActiveResultSets=True`), хотя `ToListAsync()` буферизует каждый запрос по очереди. Всегда проверяй, не проще ли сделать узкую проекцию `.Select(...)` вместо `Include`.

## 2. Проблема N+1

Классика: загрузили 100 заказов (1 запрос), а потом в `foreach` (или при сериализации с включённым Lazy Loading!) для каждого заказа подгружаем `order.Items` (+100 запросов). Итого **101 round-trip** до базы.

**Правила гигиены в Senior-коде:**
- **Никогда не включайте Lazy Loading Proxies** в веб-API.
- Проецируйте нужные агрегаты прямо в `Select` — EF Core сам транслирует их в `LEFT JOIN` или `COALESCE(SUM(...), 0)` на стороне СУБД:

```csharp
// 1 SQL-запрос вместо 101:
var report = await db.Orders
    .AsNoTracking()
    .Where(o => o.CreatedAt >= fromDate)
    .Select(o => new
    {
        o.Id,
        o.CustomerId,
        ItemsCount = o.Items.Count,
        TotalAmount = o.Items.Sum(i => i.Price * i.Quantity)
    })
    .ToListAsync(ct);
```

## 3. Незаметные убийцы индексов в LINQ

Даже идеальный индекс (см. [[sql-indexes-internals|Индексы в PostgreSQL и MS SQL]]) перестанет работать, если написать LINQ так, что СУБД вынуждена применять функцию к колонке (**non-SARGable** выражение):

```csharp
// ПЛОХО: WHERE LOWER("Email") = 'ivan@mail.ru' → Index Scan НЕ работает (если нет functional index)!
var u1 = await db.Users.FirstOrDefaultAsync(u => u.Email.ToLower() == email.ToLower());

// ПЛОХО: WHERE EXTRACT(YEAR FROM "CreatedAt") = 2026 → Seq Scan по всей таблице!
var o1 = await db.Orders.Where(o => o.CreatedAt.Year == 2026).ToListAsync();

// ХОРОШО: диапазон позволяет использовать обычный B-Tree индекс!
var start = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
var end = start.AddYears(1);
var o2 = await db.Orders
    .Where(o => o.CreatedAt >= start && o.CreatedAt < end)
    .ToListAsync();
```

Для `Email` в PostgreSQL используйте `citext` или нормализованную колонку `NormalizedEmail` + индекс, а в MS SQL — case-insensitive collation (`CI`).

## 4. `EF.CompileAsyncQuery` — убираем оверхед трансляции LINQ

Каждый вызов LINQ в EF Core парсит Expression Tree и ищет план в кэше. На горячих эндпоинтах (тысячи RPS) это съедает ощутимую долю CPU и аллокаций (см. [[dotnet-memory-gc|Память и GC]]). Скомпилированный запрос переводит выражение в делегат **один раз**:

```csharp
private static readonly Func<AppDbContext, Guid, CancellationToken, Task<Order?>>
    GetOrderByIdQuery = EF.CompileAsyncQuery(
        (AppDbContext db, Guid id, CancellationToken ct) =>
            db.Orders.AsNoTracking().FirstOrDefault(o => o.Id == id));

// Вызов в сервисе — почти скорость Dapper!
var order = await GetOrderByIdQuery(db, id, ct);
```

## 5. Как видеть реальный SQL (и не гадать)

1. В коде / тестах: `optionsBuilder.LogTo(Console.WriteLine, LogLevel.Information)` или `.ToQueryString()` прямо в отладчике!
2. В проде: **`.TagWith("OrdersController.GetById")`** добавляет SQL-комментарий `-- OrdersController.GetById` прямо в текст запроса — бесценно при разборе `pg_stat_statements` или MS SQL Query Store!
3. Подключайте `DbCommandInterceptor` или [[opentelemetry-dotnet|OpenTelemetry]] (`AddEntityFrameworkCoreInstrumentation`) — сразу увидите каждый медленный SQL в трейсе.

## Практическое задание

> [!practice] Задача
> Найди 3 проблемы производительности в этом фрагменте и перепиши его корректно:
> ```csharp
> var users = db.Users
>     .Include(u => u.Orders)
>     .Include(u => u.Sessions)
>     .ToList()
>     .Where(u => u.Email.ToLower() == email.ToLower() && u.Orders.Count > 0)
>     .Select(u => new UserDto(u.Id, u.Email, u.Orders.Count))
>     .ToList();
> ```

<details>
<summary>Показать разбор и решение</summary>

1. **Материализация всей таблицы в RAM до фильтрации:** `.ToList()` вызван *до* `.Where(...)` — вся таблица `Users` + все `Orders` + все `Sessions` выгружаются в память приложения (см. [[ienumerable-materialization|IEnumerable vs IQueryable]])!
2. **Лишние `Include` и Cartesian Explosion:** `Sessions` вообще не используются в `UserDto`, а `Include(Orders)` тащит все поля заказов ради одного `.Count`, да ещё и умножает строки с `Sessions`.
3. **Non-SARGable `.ToLower()` + Tracking + синхронный `.ToList()`:** ломает индекс по `Email`, тратит память на [[ef-core-change-tracker|Change Tracker]] и блокирует поток [[async-await-internals|ThreadPool]].

**Правильный вариант:**
```csharp
var normalized = email.Trim().ToUpperInvariant();
var users = await db.Users
    .TagWith("GetActiveUserSummary")
    .Where(u => u.NormalizedEmail == normalized && u.Orders.Any())
    .Select(u => new UserDto(u.Id, u.Email, u.Orders.Count))
    .ToListAsync(ct);
```
</details>
