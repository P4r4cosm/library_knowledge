---
title: "Views, Materialized Views, Триггеры и тонкости T-SQL vs PL/pgSQL"
short_title: "Views, MatViews и Триггеры"
section: "01-databases"
order: 5
level: "Middle+"
read_time: "6 мин"
logos: ["postgresql", "mssql"]
tags: ["sql", "views", "materialized-views", "triggers", "tsql", "postgresql"]
summary: "Когда представления и материализованные представления ускоряют систему, почему триггеры часто становятся ночным кошмаром и чем отличается T-SQL."
---

> [!problem] Боль в продакшене
> Дашборд менеджера считает выручку по регионам за год с 5 `JOIN`-ами и `GROUP BY`. Каждое открытие страницы грузит БД на 100% CPU на 4 секунды. Разработчик спрятал запрос в обычный `VIEW` — стало красивее в коде, но тормозит **точно так же**. А в другом проекте «магическим образом» при `INSERT` в таблицу заказов пропадали деньги со счёта — через 2 дня дебага нашли забытый **триггер** пятилетней давности.

## 1. Обычный `VIEW` — это просто именованный SQL-макрос

Обычное представление **не хранит данные** и **не кэширует результат**. При каждом `SELECT * FROM v_sales` планировщик просто подставляет определение `VIEW` в твой запрос и пересчитывает всё заново.

**Зачем нужен обычный `VIEW`:**
- Ограничение доступа (отдать аналитикам таблицу `users` без колонок `password_hash` и `passport_number`).
- Инкапсуляция стабильного контракта при рефакторинге схемы таблиц.

**Опасность вложенных View (`View поверх View поверх View`):** планировщик может не протолкнуть `WHERE`-условие (predicate pushdown) внутрь, и база просканирует миллионы строк до фильтрации.

## 2. `MATERIALIZED VIEW` (PostgreSQL) и `Indexed View` (MS SQL)

Когда агрегаты считаются дорого, но допускают небольшую задержку (например, актуальность раз в 5 минут), данные **материализуют на диск**:

```sql
-- PostgreSQL: создаём материализованное представление
CREATE MATERIALIZED VIEW mv_daily_sales AS
SELECT
    date_trunc('day', created_at) AS sales_day,
    region_id,
    COUNT(*)                      AS orders_count,
    SUM(total)                    AS revenue
FROM orders
WHERE status = 'Paid'
GROUP BY 1, 2;

-- Обязательно уникальный индекс! Без него нельзя обновлять CONCURRENTLY!
CREATE UNIQUE INDEX ux_mv_daily_sales ON mv_daily_sales (sales_day, region_id);

-- Фоновое обновление БЕЗ блокировки читателей:
REFRESH MATERIALIZED VIEW CONCURRENTLY mv_daily_sales;
```

**Как это устроено в MS SQL:** аналог — **Indexed View** (`CREATE VIEW ... WITH SCHEMABINDING` + `CREATE UNIQUE CLUSTERED INDEX`).
- **Плюс MS SQL:** обновляется **синхронно и автоматически** при каждом изменении базовых таблиц (данные всегда свежие!).
- **Минус MS SQL:** жёсткие ограничения на синтаксис (`COUNT_BIG(*)`, нет `LEFT JOIN`, нет подзапросов) + **замедляет каждый `INSERT`/`UPDATE`** в базовую таблицу.

## 3. Триггеры: где допустимы, а где зло

Триггер — функция БД, срабатывающая автоматически на `INSERT` / `UPDATE` / `DELETE`.

**Почему Senior-разработчики не любят бизнес-логику в триггерах:**
- **Невидимость:** разработчик читает C#-код, видит `db.Orders.Add(order)` и понятия не имеет, что в БД ещё обновились 3 другие таблицы.
- **Ломает [[ef-core-change-tracker|Change Tracker]]:** EF Core не знает об изменениях, сделанных триггером (если не настроить `UseSqlOutputClause(false)` в MS SQL, `OUTPUT` вообще упадёт с ошибкой, если на таблице есть триггер!).
- **Скрытая деградация и дедлоки:** триггер работает внутри той же транзакции, растягивая время удержания блокировок.

**Единственные здоровые кейсы для триггеров:**
- Техническое поле `updated_at = NOW()` (в Postgres).
- Неподделываемый **аудит-лог** изменений критичных таблиц (кто и на что поменял строку, даже если зашли руками через `psql`/SSMS).
- Обновление колонки `tsvector` для полнотекстового поиска (хотя в Postgres 12+ для этого лучше `GENERATED ALWAYS AS (...) STORED`).

## 4. Короткая шпаргалка: T-SQL (MS SQL) vs PL/pgSQL (PostgreSQL)

| Задача | MS SQL (T-SQL) | PostgreSQL |
| :--- | :--- | :--- |
| Вернуть сгенерированный Id / поля при `INSERT`/`UPDATE` | `OUTPUT INSERTED.Id` | `RETURNING id` |
| Пагинация | `OFFSET 20 ROWS FETCH NEXT 10 ROWS ONLY` | `LIMIT 10 OFFSET 20` |
| Чтение из очереди без блокировки других воркеров (для [[transactional-outbox|Outbox]]) | `WITH (UPDLOCK, READPAST, ROWLOCK)` | `FOR UPDATE SKIP LOCKED` |
| Upsert | `MERGE` (осторожно с race conditions без `HOLDLOCK`!) | `INSERT ... ON CONFLICT (key) DO UPDATE` |
| Проверка плана + IO | `SET STATISTICS IO, TIME ON` | `EXPLAIN (ANALYZE, BUFFERS)` |
| Переменные / процедуры | `DECLARE @x INT = 1; EXEC dbo.Proc @x;` | Функции/процедуры `PL/pgSQL`, `DO $$ ... $$` |

```sql
-- T-SQL: безопасный захват пачки задач воркером (аналог SKIP LOCKED в Postgres)
WITH NextBatch AS (
    SELECT TOP (20) Id, Payload, Status
    FROM dbo.OutboxMessages WITH (UPDLOCK, READPAST, ROWLOCK)
    WHERE ProcessedAt IS NULL
    ORDER BY CreatedAt ASC
)
UPDATE NextBatch
SET LockedUntil = DATEADD(SECOND, 30, SYSUTCDATETIME())
OUTPUT INSERTED.Id, INSERTED.Payload;
```

## Практическое задание

> [!practice] Задача (попробуй на стенде `infra/01-databases/`)
> Ты решил сделать `MATERIALIZED VIEW` в PostgreSQL для отчёта, который читают 100 пользователей каждую минуту. Запустил в cron `REFRESH MATERIALIZED VIEW mv_report;` (без `CONCURRENTLY`). Что произойдёт с пользователями, пока идёт обновление (например, 15 секунд), и что нужно сделать, чтобы убрать простой?

<details>
<summary>Показать разбор и решение</summary>

Без `CONCURRENTLY` PostgreSQL вешает на материализованное представление блокировку `ACCESS EXCLUSIVE` — **все `SELECT` от пользователей зависнут** на 15 секунд до завершения пересчёта!

**Решение:**
1. Создать `UNIQUE INDEX` на `mv_report` (по ключу группировки).
2. Вызывать `REFRESH MATERIALIZED VIEW CONCURRENTLY mv_report;` — Postgres вычислит дифф во временной области и обновит строки без блокировки читателей. (Работает чуть дольше, но без даунтайма.)
</details>
