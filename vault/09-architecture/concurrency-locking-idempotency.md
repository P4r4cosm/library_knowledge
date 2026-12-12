---
title: "Конкурентность и консистентность: Optimistic/Pessimistic Locking и Idempotency Key"
short_title: "Блокировки и Идемпотентность"
section: "09-architecture"
order: 2
level: "Senior"
read_time: "7 мин"
logos: ["postgresql", "mssql", "dotnet"]
tags: ["concurrency", "locking", "idempotency", "transactions", "postgresql", "mssql"]
summary: "Как защититься от двойного списания денег и потерянных обновлений (Lost Update): Optimistic Concurrency (xmin/rowversion), Pessimistic Lock и Idempotency Key."
---

> [!problem] Боль в продакшене
> На балансе пользователя **1000 ₽**. В метро плохой интернет: пользователь дважды тапнул «Оплатить 800 ₽» (или сработал Retry в [[httpclient-resilience|HttpClient]]). Два HTTP-запроса пришли на два разных пода в одну миллисекунду: оба прочитали `balance = 1000`, оба проверили `1000 >= 800`, и оба записали `balance = 200` — клиент получил **два товара по цене одного**, либо у него списали деньги дважды!

Эта классическая аномалия называется **Lost Update / Race Condition** (проблема «прочитал → проверил → записал» без защиты). Разберём 3 главных инструмента Senior-разработчика!

## 1. Optimistic Concurrency Control (Оптимистичная блокировка)

**Идея:** мы **не блокируем** строку в БД при чтении (высокий параллелизм!), но запоминаем её **версию** (`ConcurrencyToken`). При `UPDATE` добавляем версию в `WHERE`:
- В **PostgreSQL** можно использовать встроенную системную колонку транзакции **`xmin`** (0 лишних колонок в таблице!) или своё поле `Version int`.
- В **MS SQL** — встроенный тип **`rowversion` (`timestamp`)**, который СУБД сама инкрементирует при любом `UPDATE`!

```csharp
// Конфигурация EF Core:
// Для PostgreSQL (Npgsql):
modelBuilder.Entity<Wallet>()
    .Property(w => w.Version)
    .IsRowVersion(); // в Npgsql 7+ мапится прямо на системную колонку xmin!

// Для MS SQL:
// public byte[] RowVersion { get; set; } = default!; -> .IsRowVersion();
```

Какой SQL сгенерирует EF Core при `SaveChangesAsync()`:
```sql
UPDATE wallets
SET balance = @new_balance
WHERE id = @id AND xmin = @original_xmin;
```
Если параллельный запрос успел обновить строку за ту миллисекунду, `xmin` уже изменился → `UPDATE` затронет **0 строк** → EF Core бросит **`DbUpdateConcurrencyException`**! Мы ловим его и либо делаем retry (перечитываем актуальный баланс), либо возвращаем клиенту `409 Conflict`.

## 2. Pessimistic Locking (Пессимистичная блокировка в БД)

Когда конкуренция за одну и ту же строку **очень высокая** (например, распродажа последнего билета или горячий кошелёк мерчанта), оптимистичные ретраи будут постоянно конфликтовать.

Тогда берём **эксклюзивную блокировку строки** внутри транзакции до конца операции:
- **PostgreSQL:** `SELECT ... FROM wallets WHERE id = @id FOR UPDATE;`
- **MS SQL:** `SELECT ... FROM dbo.Wallets WITH (UPDLOCK, ROWLOCK) WHERE Id = @id;`

Второй параллельный запрос **честно подождёт** `COMMIT` первого, а затем прочитает уже обновлённый баланс `200 ₽` и корректно откажет!

> [!warning] Главное правило против Deadlock (Взаимной блокировки)
> При переводе денег со счёта A на счёт B один поток блокирует `A → B`, а второй в ту же секунду `B → A` → **Deadlock** (БД принудительно убьёт одну из транзакций).
> **Защита:** всегда блокируйте сущности в **строгом детерминированном порядке по `Id`** (`ORDER BY id ASC` — сначала меньший ID, потом больший)!

### Бонус: атомарный SQL `UPDATE` вообще без чтения в память!
Самый быстрый и неубиваемый способ списать остаток/баланс:
```sql
UPDATE wallets
SET balance = balance - @amount
WHERE id = @id AND balance >= @amount
RETURNING balance;
```
СУБД сама возьмёт кратчайшую row-level блокировку, проверит условие `balance >= @amount` и вернёт 0 строк, если денег не хватило! Никаких гонок, 1 round-trip!

## 3. Idempotency Key — защита от повторной отправки одного запроса

Блокировки защищают от *разных* параллельных операций, но не спасут, если **одна и та же** операция оплаты прилетела дважды (пользователь кликнул два раза, [[httpclient-resilience|Polly сделал Retry]], или [[transactional-outbox|Outbox]] доставил событие повторно).

**Как работает Idempotency Key (как в Stripe / ЮKassa):**
1. Клиент генерирует уникальный `Idempotency-Key: <UUID>` на конкретное намерение («оплатить заказ #42») и передаёт его в HTTP-заголовке.
2. Сервер в **одной транзакции** с бизнес-операцией вставляет этот ключ в таблицу `idempotency_keys (key TEXT PRIMARY KEY, status_code INT, response_body JSONB)` (если ключ уже есть — `UNIQUE` constraint или `ON CONFLICT` срабатывает атомарно!).
3. При повторном запросе с тем же `Idempotency-Key` сервер **не списывает деньги повторно**, а возвращает сохранённый ответ первого запроса!

## Когда что выбирать

| Ситуация | Инструмент |
| :--- | :--- |
| Редактирование карточки товара двумя менеджерами (редкие конфликты) | **Optimistic Concurrency** (`xmin` / `rowversion` + `409 Conflict`) |
| Горячий баланс / резерв последнего билета | **Атомарный `UPDATE ... WHERE qty >= @n`** или **Pessimistic `FOR UPDATE`** |
| Защита `POST /payments` от ретраев и дабл-кликов | **`Idempotency-Key`** + `UNIQUE` ключ в БД |
| Защита консьюмера RabbitMQ/Kafka от дублей | **[[transactional-outbox|Паттерн Inbox]]** (`UNIQUE(message_id)`) |

## Практическое задание

> [!practice] Задача
> В сервисе бронирования билетов 200 человек одновременно пытаются выкупить последний билет (`available_seats = 1`). Код делает:
> ```csharp
> var ev = await db.Events.FindAsync(eventId);
> if (ev.AvailableSeats > 0) { ev.AvailableSeats--; await db.SaveChangesAsync(); }
> ```
> Что пойдёт не так и напиши 1 строчку на EF Core (`ExecuteUpdateAsync`), которая решит проблему атомарно и без `DbUpdateConcurrencyException`!

<details>
<summary>Показать разбор и решение</summary>

Без concurrency token и блокировки 50 параллельных запросов увидят `AvailableSeats == 1`, все уменьшат его до `0` и продадут **50 билетов на 1 место** (овербукинг)!

**Атомарное решение через `ExecuteUpdateAsync` (см. [[ef-core-change-tracker|EF Core]]):**
```csharp
var booked = await db.Events
    .Where(e => e.Id == eventId && e.AvailableSeats > 0)
    .ExecuteUpdateAsync(s => s.SetProperty(e => e.AvailableSeats, e => e.AvailableSeats - 1), ct);

if (booked == 0)
    return Results.Conflict("Билеты закончились!");
```
PostgreSQL и MS SQL выполняют `UPDATE ... SET available_seats = available_seats - 1 WHERE id = @id AND available_seats > 0` атомарно на уровне строки — ровно **один** запрос получит `booked == 1`, а остальные 199 получат `0`!
</details>
