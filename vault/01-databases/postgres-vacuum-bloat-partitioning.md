---
title: "PostgreSQL под нагрузкой: VACUUM / Autovacuum, Bloat и партиционирование таблиц"
short_title: "VACUUM, Bloat и Партиции"
section: "01-databases"
order: 7
level: "Senior"
read_time: "7 мин"
logos: ["postgresql"]
tags: ["postgresql", "vacuum", "bloat", "partitioning", "performance", "dba"]
summary: "Почему таблица в PostgreSQL раздувается в 10 раз на ровном месте, как настроить Autovacuum, чем опасен Transaction ID Wraparound и зачем нужно партиционирование."
---

> [!problem] Боль в продакшене
> В таблице `outbox_messages` реально лежит всего 500 строк, но на диске она занимает **18 ГБ**, а каждый `SELECT` по ней выполняется по 3 секунды! При этом на сервере в логах БД внезапно появляется страшное предупреждение: `WARNING: database must be vacuumed within 10000000 transactions` — и если его проигнорировать, PostgreSQL **принудительно остановит все записи**!

## Почему возникает Bloat (раздувание таблиц и индексов)

Из-за механизма [[sql-isolation-mvcc-rcsi|MVCC]] в PostgreSQL:
- **`DELETE`** НЕ удаляет строку с диска — он лишь помечает её `xmax = current_tx`.
- **`UPDATE`** НЕ перезаписывает строку на месте — он создаёт **новую версию (tuple)**, а старую оставляет в странице как **Dead Tuple** (мёртвую строку)!

![Схема PostgreSQL MVCC, Dead Tuples, Bloat и работы Autovacuum](../diagrams/mvcc-vacuum.svg)

Пока старые версии не убрал **`VACUUM`**, таблица и все её [[sql-indexes-internals|индексы]] пухнут, кэш RAM (`shared_buffers`) забивается мусором, а сканирование читает тысячи полупустых страниц!

## Что делает `Autovacuum` (и почему дефолт плохо работает на больших таблицах)

По умолчанию `Autovacuum` приходит в таблицу, когда накопилось:
`dead_tuples > 50 + 0.2 * live_tuples` (**20% таблицы**!).
- Если в таблице `orders` 100 миллионов строк — Autovacuum будет **ждать 20 миллионов мёртвых строк**, прежде чем вообще запуститься!
- **Решение для горячих таблиц (`outbox_messages`, `orders`, `sessions`):** переопределить порог прямо на таблице (начиная с фиксированного числа строк, а не 20%):

```sql
-- Запускать Autovacuum каждые 1% изменений (или 10 000 строк) + чаще обновлять статистику!
ALTER TABLE outbox_messages SET (
    autovacuum_vacuum_scale_factor = 0.01,
    autovacuum_vacuum_threshold = 1000,
    autovacuum_analyze_scale_factor = 0.01,
    fillfactor = 80 -- оставляем 20% пустого места в странице для HOT-updates!
);
```

### Что такое `fillfactor = 80` и HOT-update?
Если в таблице часто делают `UPDATE` неиндексированных колонок (например, `status`, `retry_count`), а в 8 КБ странице осталось 20% свободного места (`fillfactor = 80`), PostgreSQL кладёт новую версию строки в **ту же страницу** (**Heap-Only Tuple — HOT**). Тогда **ни один индекс не приходится обновлять**, и индексы почти не раздуваются!

### Transaction ID Wraparound (самая страшная авария Postgres)
Идентификаторы транзакций (`xid`) в PostgreSQL — 32-битные (~4 миллиарда, реально 2 млрд вперёд / 2 млрд назад). Чтобы старые строки не «превратились в будущие» при переполнении счётчика, `VACUUM` обязан периодически «замораживать» (*freeze*) старые транзакции. Если надолго отключить Autovacuum или держать открытую транзакцию сутками — база встанет колом ради сохранности данных!

## Диагностика Bloat и зависших транзакций (2 запроса в шпаргалку)

```sql
-- 1. Топ таблиц с мёртвыми строками (кандидаты на Bloat и тюнинг Autovacuum)
SELECT relname, n_live_tup, n_dead_tup, last_autovacuum
FROM pg_stat_user_tables
ORDER BY n_dead_tup DESC
LIMIT 10;

-- 2. Поиск "зависших" транзакций, которые МЕШАЮТ VACUUM чистить таблицу!
SELECT pid, state, now() - xact_start AS duration, query
FROM pg_stat_activity
WHERE state <> 'idle' AND xact_start IS NOT NULL
ORDER BY duration DESC;
```

> [!warning] Никогда не запускайте `VACUUM FULL` в продакшене без окна простоя!
> Обычный `VACUUM` не блокирует запросы, но не возвращает место файловой системе ОС. А **`VACUUM FULL`** переписывает всю таблицу в новый файл и вешает блокировку **`ACCESS EXCLUSIVE`** — вся работа с таблицей **полностью останавливается** на минуты или часы! В проде для сжатия раздутых таблиц без простоя используют расширение **`pg_repack`**.

## Декларативное партиционирование: когда таблица переросла 50–100 ГБ

Если у тебя таблица логов, событий аудита или [[transactional-outbox|Outbox]] растёт на миллионы строк в месяц, удалять старые данные через `DELETE FROM audit_logs WHERE created_at < ...` — катастрофа (миллионы dead tuples, тормоза, bloat!).

**Партиционирование по дате (`PARTITION BY RANGE`)** физически режет одну логическую таблицу на отдельные дочерние таблицы-партиции (по месяцам/дням):

```sql
CREATE TABLE audit_events (
    id         BIGINT GENERATED ALWAYS AS IDENTITY,
    created_at TIMESTAMPTZ NOT NULL,
    action     TEXT NOT NULL,
    payload    JSONB,
    PRIMARY KEY (id, created_at) -- ключ партиционирования ОБЯЗАН входить в PK/UNIQUE!
) PARTITION BY RANGE (created_at);

CREATE TABLE audit_events_2026_11 PARTITION OF audit_events
    FOR VALUES FROM ('2026-11-01') TO ('2026-12-01');
CREATE TABLE audit_events_2026_12 PARTITION OF audit_events
    FOR VALUES FROM ('2026-12-01') TO ('2027-01-01');
```

**Два главных плюса партиций:**
1. **Мгновенное удаление старых данных без `DELETE` и без Bloat:** `DROP TABLE audit_events_2025_01;` освобождает 50 ГБ диска за **10 миллисекунд**!
2. **Partition Pruning:** при запросе `WHERE created_at >= '2026-12-01'` планировщик вообще не трогает старые партиции, а горячий индекс свежего месяца целиком влезает в RAM!

*(Для автоматического создания и удаления партиций в проде ставят расширение `pg_partman`.)*

## Практическое задание

> [!practice] Задача
> В PostgreSQL таблица `orders` раздулась из-за того, что сервис отчётов оставил открытую транзакцию (`idle in transaction`) на 6 часов. Почему в это время `Autovacuum` запускался, но **не смог удалить ни одной мёртвой строки**, и какая настройка Postgres защищает от таких «забытых» транзакций?

<details>
<summary>Показать разбор и решение</summary>

Потому что открытая транзакция держит старый **MVCC-снимок (xmin horizon)** — PostgreSQL не имеет права физически затереть ни одну мёртвую строку, удалённую *после* старта этой транзакции, вдруг она ещё захочет её прочитать!

**Защита в `postgresql.conf` (или на уровне роли БД):**
```sql
ALTER ROLE app_user SET idle_in_transaction_session_timeout = '60s';
ALTER ROLE app_user SET statement_timeout = '30s';
```
Postgres автоматически принудительно оборвёт «зависшую» транзакцию через 60 секунд бездействия и разблокирует `Autovacuum`!
</details>
