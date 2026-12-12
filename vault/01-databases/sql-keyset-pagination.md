---
title: "Keyset (Cursor) Pagination vs OFFSET/LIMIT на миллионах строк"
short_title: "Keyset vs Offset Пагинация"
section: "01-databases"
order: 8
level: "Middle+"
read_time: "5 мин"
logos: ["postgresql", "mssql", "efcore"]
tags: ["pagination", "keyset", "sql", "ef-core", "performance", "api-design"]
summary: "Почему Skip(100000).Take(20) кладёт БД и дублирует строки при прокрутке ленты, и как реализовать O(log N) Keyset-пагинацию в SQL и EF Core."
---

> [!problem] Боль в продакшене
> В каталоге 2 миллиона товаров. Пользователь (или бот-парсер) открывает 1-ю страницу — ответ за **3 мс**. Открывает 5000-ю страницу (`?page=5000&size=20`, т.е. `OFFSET 100000`) — запрос выполняется **1.8 секунды** и жжёт CPU базы! А в ленте уведомлений при прокрутке вниз пользователь постоянно видит **дублирующиеся карточки**, потому что сверху в этот момент добавились новые записи.

## Почему `OFFSET` деградирует линейно (`O(N)`)

Когда ты пишешь в EF Core `.OrderByDescending(o => o.CreatedAt).Skip(100_000).Take(20)`:
```sql
SELECT id, created_at, total
FROM orders
ORDER BY created_at DESC, id DESC
LIMIT 20 OFFSET 100000;
```
СУБД (и PostgreSQL, и MS SQL!) **вынуждена прочитать и отбросить все 100 000 предыдущих строк**, прежде чем отдать тебе 20 нужных! Чем глубже страница — тем хуже!

Плюс **проблема дрейфа данных:** пока пользователь читал страницу 1, в начало ленты вставили 2 новых заказа → на странице 2 (`OFFSET 20`) 2 последних заказа с 1-й страницы сдвинулись вниз и показались **повторно**!

## Решение: Keyset (Seek / Cursor) Pagination — стабильные `O(log N)`

Вместо номера страницы передаём в запрос **значения ключей сортировки последней увиденной строки** (обычно кодируют в opaque Base64-строку `cursor`, чтобы не светить внутреннюю структуру клиенту):

### 1. Правильный индекс в БД (см. [[sql-indexes-internals|Индексы в SQL]])
```sql
-- Сортировка строго по (created_at DESC, id DESC) — id нужен как tie-breaker для уникальности!
CREATE INDEX idx_orders_keyset ON orders (created_at DESC, id DESC);
```

### 2. SQL с кортежным сравнением (Row Value Comparison)
```sql
-- PostgreSQL поддерживает кортежи (a, b) < (x, y) напрямую и идеально использует B-Tree Index Scan!
SELECT id, created_at, total
FROM orders
WHERE (created_at, id) < (@lastCreatedAt, @lastId)
ORDER BY created_at DESC, id DESC
LIMIT 21; -- Берём +1 строку (PageSize + 1), чтобы без COUNT(*) узнать, есть ли следующая страница!
```

*(В MS SQL кортежное сравнение `<` не поддерживается синтаксисом — пишется эквивалентное условие: `WHERE CreatedAt < @lastCreatedAt OR (CreatedAt = @lastCreatedAt AND Id < @lastId)`.)*

### 3. Реализация в EF Core (.NET 10)
```csharp
public sealed record PagedResult<T>(IReadOnlyList<T> Items, string? NextCursor, bool HasMore);

public async Task<PagedResult<OrderItemDto>> GetPageAsync(
    DateTime? cursorCreatedAt,
    Guid? cursorId,
    int pageSize,
    CancellationToken ct)
{
    var query = db.Orders.AsNoTracking();

    if (cursorCreatedAt is not null && cursorId is not null)
    {
        // EF Core переводит это в Index Seek без OFFSET!
        query = query.Where(o =>
            o.CreatedAt < cursorCreatedAt.Value ||
            (o.CreatedAt == cursorCreatedAt.Value && o.Id.CompareTo(cursorId.Value) < 0));
    }

    // Берём pageSize + 1, чтобы не делать дорогой SELECT COUNT(*) по всей таблице!
    var rows = await query
        .OrderByDescending(o => o.CreatedAt)
        .ThenByDescending(o => o.Id)
        .Take(pageSize + 1)
        .Select(o => new OrderItemDto(o.Id, o.CreatedAt, o.Total))
        .ToListAsync(ct);

    bool hasMore = rows.Count > pageSize;
    if (hasMore) rows.RemoveAt(rows.Count - 1);

    string? nextCursor = hasMore
        ? EncodeCursor(rows[^1].CreatedAt, rows[^1].Id)
        : null;

    return new PagedResult<OrderItemDto>(rows, nextCursor, hasMore);
}
```

## Сравнение: когда нужен Keyset, а когда всё-таки Offset

| Критерий | Offset (`Skip/Take`) | Keyset (`Cursor`) |
| :--- | :--- | :--- |
| **Скорость на 10 000-й странице** | Секунды (`O(N)`) | **1–3 мс (`O(log N)`)** |
| **Дубли/пропуски при вставках** | Да | **Нет!** |
| **Прыжок сразу на «Страницу 47»** | Да | **Нет** (только «Вперёд / Назад» / бесконечный скролл) |
| **Нужен точный `TotalCount`** | Обычно делают дорогой `COUNT(*)` | Не нужен (`pageSize + 1` для `HasMore`) |
| **Где применять** | Маленькие админки (< 5000 строк), отчёты | Публичные ленты, каталоги, API синхронизации, экспорт, аудит |

> [!warning] Две частые ошибки при внедрении Keyset Pagination
> 1. **Сортировка по неуникальной колонке (только `CreatedAt`):** если 2 заказа созданы в одну микросекунду, условие `WHERE CreatedAt < @last` **молча пропустит второй заказ!** Всегда добавляйте уникальный **tie-breaker** (`Id` / `UUIDv7`) в `ORDER BY` и в курсор!
> 2. **`COUNT(*)` в PostgreSQL на большой таблице:** `SELECT COUNT(*)` без индекса или с фильтрами сканирует всю таблицу (из-за MVCC у Postgres нет «счётчика строк в метаданных»). Либо уберите `TotalCount` (замените на `HasMore`), либо берите приблизительное число из `pg_class.reltuples`!

## Практическое задание

> [!practice] Задача (реальный тест Keyset-пагинации лежит в `examples/01-EfCoreAndDapper` и `examples/04-TestingXunitAndBunit`)
> В PostgreSQL таблица `orders` использует в качестве `Id` современный **`Guid.CreateVersion7()` (UUIDv7)** (появился в .NET 9/10!), который монотонно растёт со временем. Можно ли в этом случае упростить Keyset-пагинацию до **одного** поля курсора `WHERE id < @lastId ORDER BY id DESC`? Какие плюсы и ограничения?

<details>
<summary>Показать разбор и решение</summary>

**Да!** UUIDv7 содержит 48-битный Unix timestamp в старших битах и случайную часть в младших — он **и хронологически упорядочен, и глобально уникален**!
- **Плюсы:** вместо составного индекса `(created_at, id)` достаточно уже существующего **Primary Key индекса** по `id`, условие `WHERE id < @lastId` тривиально, нет проблем с одинаковым `created_at` и никаких Page Splits в MS SQL!
- **Ограничение:** работает, только если порядок сортировки = время создания записи (если пользователю нужна сортировка по цене `price`, всё равно нужен составной ключ `(price, id)`).
</details>
