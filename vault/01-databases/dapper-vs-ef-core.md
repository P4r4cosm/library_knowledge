---
title: "Dapper vs EF Core: когда писать голый SQL и как их совмещать"
short_title: "Dapper vs EF Core"
section: "01-databases"
order: 3
level: "Middle+"
read_time: "5 мин"
logos: ["dotnet", "efcore", "postgresql", "mssql"]
tags: ["dapper", "ef-core", "sql", "cqrs", "performance"]
summary: "Что такое Dapper (микро-ORM), чем он быстрее EF Core, на чём ломается и как сочетать EF Core на запись с Dapper на чтение."
---

> [!problem] Боль в продакшене
> В аналитическом отчёте нужно склеить 6 таблиц с оконными функциями (`ROW_NUMBER() OVER`, `CTE`), `LATERAL JOIN` (PostgreSQL) или `MERGE` (T-SQL). Попытка выразить это через LINQ в EF Core превращается в 80 строк нечитаемого кода, генерирующего ужасный SQL с подзапросами, который выполняется 4 секунды вместо 30 мс.

## Что такое Dapper на самом деле

**Dapper** — это микро-ORM от команды Stack Overflow (один пакет ~100 КБ, набор extension-методов над стандартным `IDbConnection` из ADO.NET).

У него **нет**:
- Change Tracker (см. [[ef-core-change-tracker|Change Tracker]]);
- генерации SQL из LINQ;
- миграций схемы БД;
- кэша сущностей (Identity Map).

Он делает ровно одну вещь, но максимально быстро: **выполняет твой SQL и через сгенерированный IL (dynamic emit) мапит `IDataReader` в C#-класс/record почти без аллокаций**.

```csharp
using Dapper;
using Npgsql;

public async Task<IReadOnlyList<CustomerStatsDto>> GetTopCustomersAsync(
    NpgsqlConnection conn, DateTime since, CancellationToken ct)
{
    const string sql = """
        SELECT
            c.id            AS CustomerId,
            c.email         AS Email,
            COUNT(o.id)     AS OrdersCount,
            COALESCE(SUM(o.total), 0) AS TotalSpent
        FROM customers c
        LEFT JOIN orders o ON o.customer_id = c.id AND o.created_at >= @Since
        GROUP BY c.id, c.email
        ORDER BY TotalSpent DESC
        LIMIT 50;
        """;

    var cmd = new CommandDefinition(sql, new { Since = since }, cancellationToken: ct);
    var rows = await conn.QueryAsync<CustomerStatsDto>(cmd);
    return rows.AsList();
}
```

## Сравнение в боевых условиях

| Критерий | EF Core 9/10 | Dapper |
| :--- | :--- | :--- |
| **Сложные отчёты (CTE, Window Functions, `FOR UPDATE SKIP LOCKED`)** | Больно или невозможно без `SqlQueryRaw` | Идеально, 100% контроль над планом запроса |
| **Запись графа агрегата (DDD)** | Отлично: трекинг, каскады, concurrency token | Много ручного SQL и boilerplate |
| **Миграции БД** | Встроены (`ef migrations`) | Нужен отдельный инструмент (FluentMigrator / DbUp / Liquibase) |
| **Типобезопасность при рефакторинге** | Ошибка компиляции при переименовании свойства | Упадёт только в рантайме (нужны [[testing-xunit-testcontainers|интеграционные тесты]]!) |
| **Скорость на простых чтениях** | Почти догнал Dapper при `AsNoTracking` + `CompileAsyncQuery` | Максимально близко к чистому `DbDataReader` |

## Золотой паттерн Senior-разработчика: гибрид (EF Core + Dapper)

Не нужно выбирать «либо/либо»! В архитектуре с разделением чтения и записи (см. [[architecture-vsa-clean-modmonolith|VSA / CQRS]]) идеальная связка:
- **Команды (Write-side):** EF Core — инварианты, Change Tracker, `SaveChanges`, [[transactional-outbox|Transactional Outbox]], миграции.
- **Сложные запросы и горячие чтения (Read-side):** Dapper или `db.Database.SqlQuery<T>($"...")` (появилось в EF Core 8+!).

Более того, Dapper может участвовать **в одной транзакции с EF Core**, используя `db.Database.GetDbConnection()` и `db.Database.CurrentTransaction.GetDbTransaction()`!

> [!warning] Три главные грабли в Dapper
> 1. **SQL Injection при конкатенации строк:** НИКОГДА не делайте `$"WHERE email = '{email}'"` — только параметры `@Email`! (Для динамических имён колонок в `ORDER BY` — только жёсткий `switch` / whitelist.)
> 2. **Несовпадение типов параметров (MS SQL `NVARCHAR` vs `VARCHAR`):** Dapper по умолчанию шлёт `string` как `NVARCHAR(4000)`. Если колонка в MS SQL — `VARCHAR(50)`, СУБД сделает неявное преобразование (`CONVERT_IMPLICIT`) и **убьёт Index Seek**! Лечится через `new DbString { Value = code, IsAnsi = true, Length = 50 }`.
> 3. **Забытый `CancellationToken`:** `conn.QueryAsync<T>(sql, param)` НЕ принимает `CancellationToken` напрямую — передавайте через `new CommandDefinition(sql, param, cancellationToken: ct)`.

## Практическое задание

> [!practice] Задача (реальный пример лежит в `examples/01-EfCoreAndDapper`)
> В таблице MS SQL `dbo.Products` есть колонка `Sku VARCHAR(32) NOT NULL` с B-Tree индексом. Запрос в Dapper:
> ```csharp
> await conn.QuerySingleOrDefaultAsync<Product>("SELECT * FROM dbo.Products WHERE Sku = @sku", new { sku });
> ```
> В плане выполнения видишь **Index Scan** вместо **Index Seek** и предупреждение `CONVERT_IMPLICIT(nvarchar(4000), [Sku])`. Почему это произошло и как исправить?

<details>
<summary>Показать разбор и решение</summary>

Потому что .NET `string` мапится Dapper-ом в `NVARCHAR(4000)`, который имеет более высокий приоритет типов (Data Type Precedence), чем `VARCHAR(32)`. MS SQL вынужден приводить **каждое** значение колонки `Sku` в индексе к `NVARCHAR`, делая индекс бесполезным для поиска (см. [[sql-indexes-internals|Индексы в SQL]]).

**Исправление:**
```csharp
var param = new { sku = new DbString { Value = sku, IsAnsi = true, IsFixedLength = false, Length = 32 } };
await conn.QuerySingleOrDefaultAsync<Product>("SELECT * FROM dbo.Products WHERE Sku = @sku", param);
```
Теперь тип параметра совпадает с колонкой (`VARCHAR(32)`), и MS SQL делает мгновенный **Index Seek**.
</details>
