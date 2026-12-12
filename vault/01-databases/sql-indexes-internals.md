---
title: "Индексы в PostgreSQL и MS SQL: B-Tree, Heap vs Clustered, INCLUDE и EXPLAIN"
short_title: "SQL Индексы и EXPLAIN"
section: "01-databases"
order: 4
level: "Senior"
read_time: "8 мин"
logos: ["postgresql", "mssql"]
tags: ["sql", "indexes", "postgresql", "mssql", "explain", "performance"]
summary: "Как B-Tree устроен на диске, в чём фундаментальная разница хранения таблиц в PostgreSQL и MS SQL, и как читать EXPLAIN ANALYZE."
---

> [!problem] Боль в продакшене
> В таблице `orders` 20 миллионов строк. Кто-то повесил отдельный индекс на `customer_id`, отдельный на `status` и отдельный на `created_at` — «чтобы наверняка». Вставки замедлились в 3 раза, диск забит индексами на 40 ГБ, а главный запрос списка заказов клиента всё равно тормозит на 1.5 секунды.

## Как B-Tree работает на диске

B-Tree (сбалансированное дерево поиска) хранит ключи в отсортированном виде в страницах по **8 КБ** (и в PostgreSQL, и в MS SQL). Для таблицы на 100 миллионов строк глубина B-Tree — всего **3–4 уровня** (3–4 чтения страниц вместо сканирования миллионов строк).

![Схема B-Tree индекса, Index Scan vs Index-Only Scan](../diagrams/btree-explain.svg)

## Главное отличие PostgreSQL от MS SQL: Heap vs Clustered Index

| Аспект | PostgreSQL | MS SQL Server |
| :--- | :--- | :--- |
| **Как хранится сама таблица** | Всегда **Heap** (неупорядоченная куча страниц). У каждой версии строки есть физический адрес `ctid` (страница, слот). | По умолчанию **Clustered Index** (листья B-Tree первичного ключа — это и есть сами строки таблицы!). |
| **Что хранится в обычном (Non-Clustered) индексе** | Ключ + физический указатель `ctid` на строку в Heap. | Ключ + значение **Clustered Key** (обычно `Id`). |
| **Цена GUID (случайного `Guid.NewGuid()`) в PK** | Умеренная (фрагментирует сам B-Tree индекс PK, но Heap дописывается в конец). | **КАТАСТРОФА в MS SQL!** Случайный GUID как Clustered Key вызывает массовые **Page Splits** всей таблицы. В .NET 9+ используйте `Guid.CreateVersion7()` (UUIDv7 — монотонно растущий)! |
| **Update неиндексированного поля** | В Postgres (MVCC) `UPDATE` = `INSERT` новой версии строки. Если строка осталась на той же странице, срабатывает **HOT-update** (индексы не трогаются). | Обновляет строку на месте (если влезает в страницу). |

## Типы индексов, которые обязан знать Senior

1. **Составной (Composite) индекс — правило «равенство слева, диапазон справа»:**
   Для запроса `WHERE customer_id = $1 AND status = 'Paid' AND created_at >= $2 ORDER BY created_at DESC` порядок колонок критичен:
   ```sql
   -- ПРАВИЛЬНО: сначала точные совпадения (=), в конце диапазон / сортировка
   CREATE INDEX idx_orders_cust_status_created
       ON orders (customer_id, status, created_at DESC);
   ```
   Индекс `(a, b, c)` работает для поиска по `(a)`, `(a, b)`, `(a, b, c)`, но **НЕ работает** для поиска только по `(b)` или `(c)` (leftmost prefix rule)!

2. **Покрывающий индекс (`INCLUDE`) — убираем Random I/O в таблицу:**
   Если запрос выбирает только `id, total, status`, положите `total` в `INCLUDE`:
   ```sql
   -- Работает и в PostgreSQL 11+, и в MS SQL!
   CREATE INDEX idx_orders_cust_covering
       ON orders (customer_id, created_at DESC)
       INCLUDE (status, total);
   ```
   СУБД получит все данные прямо из листьев индекса (**Index-Only Scan** в Postgres / **Index Seek без Key Lookup** в MS SQL).

3. **Частичный / фильтрованный индекс (`WHERE`):**
   Идеален для [[transactional-outbox|Outbox-таблиц]], где 99.9% строк уже обработаны (`processed_at IS NOT NULL`), а воркер ищет только необработанные!
   ```sql
   -- Размер такого индекса — килобайты вместо гигабайт!
   CREATE INDEX idx_outbox_unprocessed
       ON outbox_messages (occurred_at)
       WHERE processed_at IS NULL;
   ```
   *(В MS SQL аналогично поддерживается Filtered Index: `WHERE ProcessedAt IS NULL`.)*

4. **Специализированные индексы PostgreSQL:**
   - **GIN** — полнотекстовый поиск, массивы и `JSONB` (`WHERE payload @> '{"type":"vip"}'`).
   - **BRIN** — крошечный индекс для гигантских append-only логов/событий, физически отсортированных по `created_at` (хранит только min/max на блок страниц).

## Как читать `EXPLAIN (ANALYZE, BUFFERS)` в PostgreSQL

Всегда запускайте именно с `BUFFERS` (в MS SQL — `SET STATISTICS IO, TIME ON` + Actual Execution Plan):
```sql
EXPLAIN (ANALYZE, BUFFERS)
SELECT id, status, total
FROM orders
WHERE customer_id = 42 AND status = 'Paid'
ORDER BY created_at DESC
LIMIT 20;
```

На что смотреть в первую очередь:
- **`Seq Scan`** на большой таблице — индекс не использовался (проверь SARGability из [[ef-core-query-optimization|Оптимизации EF Core]] или селективность).
- **`Rows Removed by Filter: 500000`** — индекс сузил выборку плохо, БД прочитала полмиллиона строк и выкинула их.
- **`Buffers: shared hit=... read=...`** — главное мерило стоимости! `hit` = из RAM (`shared_buffers`), `read` = с диска. Чем меньше суммарно страниц, тем быстрее запрос.
- **`actual rows` vs `estimated rows`** — если расходятся на порядок, устарела статистика (`ANALYZE orders;`).

> [!warning] Никогда не создавайте индекс на живой таблице без `CONCURRENTLY` (Postgres) / `ONLINE = ON` (MS SQL Enterprise)
> Обычный `CREATE INDEX` в PostgreSQL вешает `SHARE`-блокировку на таблицу и **останавливает все `INSERT`/`UPDATE`/`DELETE`** до окончания постройки индекса! В проде всегда: `CREATE INDEX CONCURRENTLY ...`.

## Практическое задание

> [!practice] Задача (стенд с таблицами в `infra/01-databases/init-postgres.sql`)
> В таблице `outbox_messages` 5 миллионов записей. 4 999 800 имеют `processed_at IS NOT NULL`, и 200 ждут отправки (`processed_at IS NULL`). Воркер каждые 500 мс делает:
> ```sql
> SELECT id, type, payload FROM outbox_messages
> WHERE processed_at IS NULL
> ORDER BY created_at ASC
> LIMIT 50;
> ```
> Какой индекс здесь оптимален и почему обычный индекс `ON outbox_messages (processed_at)` будет плохим выбором?

<details>
<summary>Показать разбор и решение</summary>

Обычный индекс по `processed_at` будет хранить все 5 миллионов строк (сотни мегабайт), постоянно раздуваться при обновлении и не поможет с сортировкой `ORDER BY created_at`.

**Оптимальное решение — Partial Index:**
```sql
CREATE INDEX CONCURRENTLY idx_outbox_pending
    ON outbox_messages (created_at ASC)
    WHERE processed_at IS NULL;
```
Он содержит только 200 актуальных строк, мгновенно отдаёт их уже отсортированными по `created_at` без `Sort` узла, и практически не тормозит вставки.
</details>

**См. также:** [[sql-keyset-pagination|Keyset-пагинация по B-Tree]], [[postgres-vacuum-bloat-partitioning|VACUUM, Bloat и партиционирование]], [[sql-isolation-mvcc-rcsi|MVCC и уровни изоляции]].
