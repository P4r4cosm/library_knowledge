---
title: "EF Core: Change Tracker, AsNoTracking и массовые операции"
short_title: "EF Core: Change Tracker"
section: "01-databases"
order: 1
level: "Middle+"
read_time: "6 мин"
logos: ["efcore", "dotnet", "postgresql", "mssql"]
tags: ["ef-core", "change-tracker", "performance", "orm"]
summary: "Почему обычный SELECT в EF Core потребляет память и CPU, как работает Change Tracker и как ускорить чтение и массовые обновления."
---

> [!problem] Боль в продакшене
> API-эндпоинт `GET /api/orders` просто отдаёт список заказов в JSON. На 5000 строках под нагрузкой внезапно растёт потребление RAM (утечки в Gen2/LOH, см. [[dotnet-memory-gc|Память и GC в .NET]]), подскакивает CPU, а при массовом обновлении статусов запрос крутится 12 секунд и генерирует тысячи `UPDATE`-ов. Причина в 90% случаев — включённый по умолчанию **Change Tracker**.

## Что делает Change Tracker под капотом

По умолчанию каждый раз, когда EF Core материализует сущность из SQL-результата (см. [[ienumerable-materialization|Материализация запросов]]), он:
1. Создаёт **снимок исходных значений** (*snapshot*) всех свойств объекта в памяти.
2. Регистрирует сущность в `Identity Map` внутри текущего `DbContext` (по первичному ключу), чтобы два запроса в одном скоупе вернули ссылку на один и тот же C#-объект.
3. При вызове `SaveChanges()` (или даже при повторных обращениях к `ChangeTracker.Entries()`) запускает `DetectChanges()` — **побайтово/посвойственно сравнивает** текущие поля всех отслеживаемых объектов со снимками, чтобы понять, какие колонки попадут в `UPDATE`.

Сложность `DetectChanges()` — `O(N × M)`, где `N` — число сущностей в `DbContext`, а `M` — число свойств. Для read-only HTTP-запросов вся эта работа — чистый мусор, забивающий кучу.

## Четыре режима работы с данными

| Режим | Память и CPU | Identity Resolution | Когда использовать |
| :--- | :--- | :--- | :--- |
| **Tracking** (по умолчанию) | Высокие (снимки + словарь) | Да | Когда сущность реально будет изменяться и сохраняться через `SaveChanges()` |
| **`AsNoTracking()`** | Минимальные | Нет (дублируются навигационные объекты) | 95% read-only запросов, особенно при проекции в DTO |
| **`AsNoTrackingWithIdentityResolution()`** | Средние (без снимков, но с картой ключей) | Да | Read-only графы с повторяющимися родителями (`Orders.Include(o => o.Customer)`), где важно не плодить 1000 копий одного `Customer` |
| **Проекция `.Select(x => new Dto(...))`** | Минимальные + меньше трафика от БД | Не нужен | **Золотой стандарт** для GET-эндпоинтов: EF Core вообще не трекает анонимные типы и DTO! |

```csharp
// ПЛОХО: тянем все 25 колонок Order + делаем snapshot в Change Tracker
var orders = await db.Orders
    .Where(o => o.Status == OrderStatus.Paid)
    .ToListAsync(ct);

// ХОРОШО для чтения графа: без снимков, но один экземпляр Customer на ключ
var ordersWithCustomer = await db.Orders
    .AsNoTrackingWithIdentityResolution()
    .Include(o => o.Customer)
    .Where(o => o.Status == OrderStatus.Paid)
    .ToListAsync(ct);

// ИДЕАЛЬНО для API: проекция в DTO (tracking автоматически отключён + узкий SELECT)
var dtos = await db.Orders
    .Where(o => o.Status == OrderStatus.Paid)
    .Select(o => new OrderSummaryDto(o.Id, o.Total, o.Customer.Email))
    .ToListAsync(ct);
```

## Массовые операции без загрузки в память (`ExecuteUpdate` / `ExecuteDelete`)

До EF Core 7 чтобы пометить 10 000 просроченных заказов как `Cancelled`, приходилось сначала вытащить их в память (`ToListAsync`), изменить свойство в цикле и вызвать `SaveChangesAsync()` — это порождало сотни батчей `UPDATE` и жгло RAM.

В современном EF Core (7/8/9/10) есть `ExecuteUpdateAsync` и `ExecuteDeleteAsync` — они компилируются в **один** SQL-запрос напрямую в БД, полностью в обход Change Tracker:

```csharp
// Выполнит один SQL:
// UPDATE "Orders" SET "Status" = 'Cancelled', "UpdatedAt" = @p0
// WHERE "Status" = 'Pending' AND "CreatedAt" < @p1
var affected = await db.Orders
    .Where(o => o.Status == OrderStatus.Pending && o.CreatedAt < cutoff)
    .ExecuteUpdateAsync(setters => setters
        .SetProperty(o => o.Status, OrderStatus.Cancelled)
        .SetProperty(o => o.UpdatedAt, DateTime.UtcNow), ct);
```

## Грабли в продакшене

> [!warning] На чём чаще всего ловят баги
> 1. **`ExecuteUpdate` не синхронизирует Change Tracker и не вызывает `SaveChangesInterceptor`!** Если ты раньше в том же `DbContext` загрузил `Order`, а потом обновил его через `ExecuteUpdateAsync`, в памяти останутся **старые** значения. Более того, аудит-поля или [[transactional-outbox|Outbox-события]], вешающиеся на `SaveChanges`, НЕ сработают!
> 2. **Долгоживущий `DbContext` (Captive Dependency / фоновый воркер):** если держать один `DbContext` в `Singleton` или в бесконечном цикле `BackgroundService` без `ChangeTracker.Clear()` (см. [[di-lifetimes-captive-dependency|DI Lifetimes]]), он накопит миллионы сущностей и уронит под по OOM.
> 3. **Глобальный `UseQueryTrackingBehavior(NoTracking)`:** удобен, но легко забыть написать `.AsTracking()` в команде на обновление — тогда `SaveChangesAsync()` тихо вернёт `0`, и данные не сохранятся.

## Практическое задание

> [!practice] Задача (код стенда в `examples/01-EfCoreAndDapper`)
> В сервисе биллинга есть фоновый воркер, который раз в минуту находит 5000 подписок с истёкшим сроком, меняет им `Status = Expired` и сохраняет. Сейчас воркер работает через `ToListAsync()` → `foreach` → `SaveChangesAsync()` и съедает 600 MB RAM.
> 1. Как переписать это за 1 SQL-запрос?
> 2. Что делать, если при истечении подписки нужно также записать доменное событие `SubscriptionExpired` в таблицу `outbox_messages` в той же транзакции?

<details>
<summary>Показать разбор и решение</summary>

1. Для чистого обновления статуса достаточно заменить выборку на `ExecuteUpdateAsync(...)` — потребление RAM упадёт до нуля, время выполнения — с секунд до десятков миллисекунд.
2. Если нужно писать в [[transactional-outbox|Transactional Outbox]], есть два чистых пути:
   - **Батчинг по 200–500 штук** с явным `ChangeTracker.Clear()` после каждого батча (внутри транзакции `BeginTransactionAsync`).
   - **Один SQL через Dapper / `ExecuteSqlRaw` с `RETURNING id` (PostgreSQL) или `OUTPUT INSERTED.Id` (MS SQL)**, вставляющий сразу в `outbox_messages` через `INSERT INTO outbox_messages ... SELECT ...` в рамках одной транзакции (подробнее см. [[dapper-vs-ef-core|Dapper vs EF Core]]).

</details>

**См. также:** [[ef-core-query-optimization|Оптимизация SQL-запросов в EF Core]], [[dapper-vs-ef-core|Dapper vs EF Core]], [[concurrency-locking-idempotency|Optimistic/Pessimistic Locking]].
