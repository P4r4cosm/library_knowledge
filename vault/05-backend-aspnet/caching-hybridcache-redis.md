---
title: "Кэширование в .NET 9/10: HybridCache, Redis и защита от Cache Stampede"
short_title: "HybridCache и Redis"
section: "05-backend-aspnet"
order: 4
read_time: "6 мин"
logos: ["redis", "dotnet"]
tags: ["caching", "hybridcache", "redis", "performance", "aspnet-core"]
summary: "Почему связки IMemoryCache + IDistributedCache мало, как Cache Stampede кладёт базу за секунду и как HybridCache в .NET 9/10 решает обе проблемы."
---

> [!problem] Боль в продакшене
> Карточка популярного товара закэширована в Redis на 5 минут. В 12:00:00 TTL истекает. В ту же секунду 800 пользователей открывают этот товар: все 800 запросов видят «cache miss» и **одновременно бьют тяжёлым SQL-запросом в PostgreSQL**. База умирает под нагрузкой — это называется **Cache Stampede** (или **Thundering Herd** — «эффект стада»).

## L1 (In-Memory) vs L2 (Redis) кэш

*(Подробное сравнение In-Memory и Redis, паттернов Cache-Aside / Write-Through и политик вытеснения — в статье [[caching-inmemory-vs-redis|Подходы к кэшированию: In-Memory vs Redis]].)*

| Уровень | Где лежит | Задержка | Проблемы в одиночку |
| :--- | :--- | :--- | :--- |
| **L1 (`IMemoryCache`)** | RAM конкретного пода .NET | ~50 наносекунд (мгновенно!) | Не синхронизируется между 5 подами в [[openshift-kubernetes|OpenShift]]; сбрасывается при рестарте |
| **L2 (`Redis` / `IDistributedCache`)** | Выделенный Redis-сервер | ~0.5–2 мс + сериализация JSON | Каждый запрос = сетевой поход + аллокации десериализации; сам `IDistributedCache` неудобен (`byte[]`) и не защищает от Stampede |

## `HybridCache` (.NET 9 / .NET 10) — новый стандарт кэширования!

В .NET 9/10 Microsoft выпустила библиотеку **`Microsoft.Extensions.Caching.Hybrid`**, которая объединяет лучшее из двух миров:
1. **Двухуровневое хранение (L1 + L2):** сначала ищет в RAM (`L1`), потом в Redis (`L2`), и только потом идёт в БД.
2. **Встроенная защита от Cache Stampede:** если 500 потоков на одном поде одновременно запросили один и тот же отсутствующий ключ — **только 1 поток пойдёт в БД**, а остальные 499 асинхронно подождут его результат!
3. **Инвалидация по тегам (`Tags`):** можно сбросить сразу все кэши категории `tag: "catalog:electronics"` одной строчкой `RemoveByTagAsync`!
4. **Оптимизация аллокаций:** в отличие от `IDistributedCache`, использует `IBufferWriter<byte>` и `Span<byte>` (см. [[span-memory-allocations|Zero-Allocation]]).

```csharp
// 1. Регистрация в Program.cs (Redis автоматически подхватится как L2!)
builder.Services.AddStackExchangeRedisCache(opt =>
    opt.Configuration = builder.Configuration.GetConnectionString("Redis"));

builder.Services.AddHybridCache(opt =>
{
    opt.DefaultEntryOptions = new HybridCacheEntryOptions
    {
        LocalCacheExpiration = TimeSpan.FromSeconds(30), // L1 (RAM пода) — короткий!
        Expiration = TimeSpan.FromMinutes(10)            // L2 (Redis) — длиннее!
    };
});

// 2. Использование в сервисе (никакого boilerplate с Serialize/Deserialize и lock!)
public async ValueTask<ProductDto?> GetProductAsync(int id, CancellationToken ct)
{
    return await _cache.GetOrCreateAsync(
        key: $"product:{id}",
        state: id, // передаём state, чтобы избежать замыкания (closure allocation)!
        factory: async (productId, token) => await _db.Products
            .AsNoTracking()
            .Where(p => p.Id == productId)
            .Select(p => new ProductDto(p.Id, p.Name, p.Price))
            .FirstOrDefaultAsync(token),
        tags: ["products", $"product:{id}"],
        cancellationToken: ct);
}

// 3. Сброс после обновления товара:
await _cache.RemoveAsync($"product:{id}", ct);
```

## Главные грабли кэширования в продакшене

> [!warning] О чём забывают 80% разработчиков
> 1. **Рассинхронизация L1 между подами!** Если Под №1 вызвал `RemoveAsync("product:42")`, он очистит свой L1 и общий Redis (L2), но **Под №2 продолжит отдавать старое значение из своего L1**, пока не истечёт `LocalCacheExpiration`! Поэтому держите `LocalCacheExpiration` коротким (10–30 сек) для изменяемых данных, либо рассылайте сигнал инвалидации через Redis Pub/Sub!
> 2. **Cache Penetration (атака несуществующими ID):** злоумышленник шлёт `GET /products/-1`, `-2`, `-3`... В БД их нет, в кэш `null` не кладётся → каждый запрос пробивает кэш насквозь в БД! Лечится кэшированием «пустого» результата (Negative Caching) на короткий TTL (30–60 сек) или валидацией ID.
> 3. **Кэширование мутабельных объектов в L1:** если `L1` вернул ссылку на `List<Item>` и вызывающий код сделал `list.Add(...)`, ты **испортил объект прямо внутри кэша для всех остальных пользователей!** В кэше храните immutable `record` / `IReadOnlyList`.

## Практическое задание

> [!practice] Задача
> У тебя 4 пода API в OpenShift, общий Redis (L2) и `HybridCache` с `LocalCacheExpiration = 10 минут` и `Expiration = 30 минут`. Админ поменял цену товара с 10 000 ₽ на 500 ₽ (или наоборот, поднял с 500 ₽ до 10 000 ₽). Покупатель обновляет страницу — и то видит 500 ₽, то 10 000 ₽ в зависимости от того, на какой под попал! Почему так происходит и какие два варианта решения существуют?

<details>
<summary>Показать разбор и решение</summary>

Потому что админский `PUT /products/1` попал на Под №1 — он обновил БД, удалил ключ из своего L1 и из Redis (L2). Но Поды №2, №3 и №4 всё ещё хранят старую цену в своём локальном RAM (L1) целых 10 минут!

**Решения:**
1. Для критичных к актуальности данных (цены, остатки) **отключить L1** (`HybridCacheEntryFlags.DisableLocalCache`) — ходить только в Redis (L2), задержка 1 мс полностью приемлема, либо поставить `LocalCacheExpiration = 5–10 сек`.
2. Подключить **Backplane (Redis Pub/Sub)** (например, библиотека **FusionCache** или свой подписчик `ISubscriber`), который при `Remove` рассылает команду «выкинь ключ из L1» всем остальным подам за пару миллисекунд.
</details>
