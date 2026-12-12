---
title: "Уровни изоляции транзакций: MVCC в PostgreSQL vs блокировки и RCSI в MS SQL"
short_title: "Изоляция, MVCC и RCSI"
section: "01-databases"
order: 6
level: "Senior"
read_time: "7 мин"
logos: ["postgresql", "mssql"]
tags: ["transactions", "mvcc", "rcsi", "isolation", "postgresql", "mssql", "deadlocks"]
summary: "Почему обычный SELECT в MS SQL блокирует UPDATE, как MVCC работает в PostgreSQL, чем опасен Read Committed и что такое RCSI."
---

> [!problem] Боль в продакшене
> В MS SQL Server запустили тяжёлый аналитический `SELECT` по таблице заказов на 10 секунд — и в этот момент **зависли все `UPDATE` статусов от клиентов**, а потом посыпались ошибки `Transaction was deadlocked on lock resources`! После переезда на PostgreSQL дедлоки на чтениях пропали, зато в финансовой сверке внезапно всплыли **неконсистентные суммы** из-за `Read Committed`.

## Главное архитектурное различие: MVCC (Postgres) vs Lock-based (MS SQL по умолчанию)

### PostgreSQL: всегда MVCC (Multi-Version Concurrency Control)
Каждая строка хранит системные номера транзакций `xmin` (кто создал) и `xmax` (кто удалил/обновил).
- **Читатели НИКОГДА не блокируют писателей, а писатели НИКОГДА не блокируют читателей!**
- Пока транзакция Т2 обновляет строку, транзакция Т1 спокойно читает её старую зафиксированную версию (подробнее о цене этого механизма — в [[postgres-vacuum-bloat-partitioning|VACUUM и Bloat]]).

### MS SQL Server: пессимистичные блокировки по умолчанию + спасение через RCSI!
В MS SQL по умолчанию на уровне `Read Committed` каждый `SELECT` вешает разделяемую блокировку (**Shared Lock `S`**), а `UPDATE` — эксклюзивную (**Exclusive Lock `X`**). Они несовместимы → **читатель блокирует писателя, а писатель блокирует читателя!**

> [!tip] Обязательная настройка для современного MS SQL Server — RCSI!
> Включите **Read Committed Snapshot Isolation (`RCSI`)** на уровне базы данных (в Azure SQL это уже включено по умолчанию!):
> ```sql
> ALTER DATABASE ShopDb SET READ_COMMITTED_SNAPSHOT ON;
> ```
> С RCSI MS SQL начинает хранить старые версии строк в `tempdb` (аналог MVCC!), и `SELECT`-ы **перестают блокировать `UPDATE`-ы** и вызывать глупые дедлоки! (Не путайте с ужасным `WITH (NOLOCK)`, который читает незакоммиченный мусор — Dirty Read!)

## Уровни изоляции на практике (и чем Postgres отличается от стандарта SQL)

| Уровень | Грязное чтение | Неповторяемое чтение | Фантомы | Что реально происходит |
| :--- | :--- | :--- | :--- | :--- |
| **Read Uncommitted** | Да (в MS SQL) | Да | Да | В **PostgreSQL** вообще не существует — Postgres тихо повышает его до `Read Committed`! |
| **Read Committed** *(дефолт)* | Нет | Да | Да | Каждый отдельный `SELECT` внутри транзакции видит свежий снимок всех уже закоммиченных данных. |
| **Repeatable Read** | Нет | Нет | В Postgres **НЕТ!** | В **PostgreSQL** это полноценный **Snapshot Isolation**: вся транзакция видит один снимок на момент первого запроса. При конфликте записи → ошибка `40001` (`could not serialize access`)! |
| **Serializable** | Нет | Нет | Нет | Полная эквивалентность последовательному выполнению (в Postgres — SSI без глобальных локов, но требует **retry-цикла** в C# на ошибку `40001`!). |

## Тихая аномалия: Write Skew (Перекос записи)

Даже на уровне `Repeatable Read` (Snapshot Isolation) возможна тонкая ошибка.
**Пример:** дежурство врачей (в смене обязан остаться минимум 1 дежурный). Сейчас дежурят Алиса и Боб. Оба одновременно жмут «Уйти со смены»:
1. Транзакция Алисы проверяет `COUNT(*) >= 2` (видит 2) → снимает Алису → `COMMIT`.
2. Транзакция Боба в том же снимке тоже видит `COUNT(*) >= 2` → снимает Боба → `COMMIT`.
3. В смене **0 врачей**! Ни один не менял строку другого, поэтому `Repeatable Read` пропустил обе транзакции!

**Лечение Write Skew:** либо уровень `Serializable` (с повтором на `40001`), либо пессимистичная блокировка родительской строки `SELECT ... FOR UPDATE` (см. [[concurrency-locking-idempotency|Блокировки и Идемпотентность]]).

## Как выставлять изоляцию и ловить `40001` в EF Core (.NET 10)

```csharp
using System.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

// Важно: при RepeatableRead / Serializable в Postgres обязательно делайте Retry на SqlState 40001!
for (int attempt = 1; attempt <= 3; attempt++)
{
    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
    try
    {
        // Ваша бизнес-логика + SaveChangesAsync(ct)
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);
        break;
    }
    catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: "40001" } && attempt < 3)
    {
        await tx.RollbackAsync(ct);
        db.ChangeTracker.Clear(); // Обязательно чистим Change Tracker перед повтором!
    }
}
```

> [!warning] Три главные грабли транзакций в проде
> 1. **`WITH (NOLOCK)` в MS SQL:** ускоряет чтение ценой чтения откаченных транзакций, пропущенных строк и дублей при Page Split! Включайте `RCSI` вместо `NOLOCK`.
> 2. **Сетевой вызов (`HttpClient` / RabbitMQ) внутри открытой транзакции БД:** держит коннект, блокировки и снимок MVCC секунды (см. [[transactional-outbox|Transactional Outbox]]).
> 3. **Забыть `db.ChangeTracker.Clear()` при retry транзакции:** повторная попытка уйдёт с устаревшими сущностями в памяти (см. [[ef-core-change-tracker|Change Tracker]]).

## Практическое задание

> [!practice] Задача
> В PostgreSQL (уровень по умолчанию `Read Committed`) в одной транзакции выполняется отчёт из двух `SELECT`:
> 1. `SELECT SUM(total) FROM orders WHERE day = '2026-12-12';` → вернул `100 000 ₽`
> 2. `SELECT id, total FROM orders WHERE day = '2026-12-12';` → сумма строк в списке вышла `105 000 ₽`!
>
> Почему сумма не сошлась внутри **одной** транзакции, и как починить это без блокировок записи?

<details>
<summary>Показать разбор и решение</summary>

На уровне `Read Committed` PostgreSQL берёт **новый снимок (snapshot) на каждый отдельный SQL-оператор** внутри транзакции. Между 1-м и 2-м `SELECT` параллельный клиент закоммитил новый заказ на 5 000 ₽ — 2-й запрос его уже увидел (Non-Repeatable / Phantom Read).

**Решение:** обернуть чтение отчёта в `BEGIN TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY;` — оба `SELECT` увидят единый консистентный снимок на момент начала транзакции и при этом не заблокируют ни одной записи! *(Тот же фокус нужен и для [[ef-core-query-optimization|AsSplitQuery()]] при чтении консистентного графа!)*
</details>
