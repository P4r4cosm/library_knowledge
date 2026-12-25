---
title: "Прикладной лайвкодинг на C# / .NET: Concurrency, Rate Limiter, TTL Cache и код-ревью"
short_title: "Прикладной лайвкодинг C# / .NET"
section: "11-algorithms"
order: 8
read_time: "18 мин"
logos: ["csharp", "dotnet", "leetcode"]
tags: ["livecoding", "csharp", "concurrency", "rate-limiter", "cache", "interview"]
summary: "Типовые прикладные задачи на .NET-собеседованиях: потокобезопасный Sliding Window Rate Limiter с TimeProvider, Single-Flight TTL-кэш без Cache Stampede, ограничение параллелизма через SemaphoreSlim/Channel и чек-лист багов на код-ревью."
---

> [!problem] Неожиданный формат собеседования для .NET-разработчика
> Разработчик месяц решал задачи на деревья и DP на LeetCode, а на техническом интервью в продуктовую команду на .NET получил совершенно другое задание: «Напишите потокобезопасный Rate Limiter (`Allow(userId)`) и in-memory кэш с TTL и защитой от повторного вызова фабрики при 100 параллельных запросах, а потом проведите ревью 40 строк async-кода». Без знания нюансов `ConcurrentDictionary`, `SemaphoreSlim`, `TimeProvider` и `async/await` даже сильный «алгоритмист» здесь проваливается.

На технических интервью для .NET backend-разработчиков (особенно в РФ и Европе) лайвкодинг делится на две равные части: **классические алгоритмы** (массивы, графы, структуры данных) и **прикладной инженерный лайвкодинг на C#** — многопоточность, кэширование, ограничение нагрузки, async-пайплайны и поиск багов в коде.

---

## 1. Задача #1: Потокобезопасный Rate Limiter (Sliding Window Log)

**Постановка:** реализовать `IRateLimiter` с методом `bool TryAcquire(string clientKey)` — не более `limit` запросов за скользящее окно `window` для каждого `clientKey`. Требования: потокобезопасность, отсутствие глобальной блокировки между разными пользователями, детерминируемые юнит-тесты без `Thread.Sleep`.

### Архитектурные решения, которые ждут на собеседовании
1. **`TimeProvider` (.NET 8–10)** вместо `DateTime.UtcNow` — позволяет тестировать скользящее окно мгновенно через `FakeTimeProvider` (см. [[testing-xunit-testcontainers]]).
2. **`ConcurrentDictionary<string, ClientWindow>`** + **per-key `Lock`** (в `.NET 9/10` — `System.Threading.Lock`, а не `object`) — потоки разных клиентов не блокируют друг друга!
3. **`Queue<long>`** хранит monotonic timestamps (`TimeProvider.GetTimestamp()` — не подвержен скачкам системных часов при NTP-синхронизации!).
4. Амортизированная сложность `TryAcquire`: **`O(1)`** (каждый timestamp добавляется и удаляется из очереди ровно 1 раз).

```csharp
// Потокобезопасный Sliding Window Rate Limiter на .NET 10
public sealed class SlidingWindowRateLimiter
{
    private sealed class ClientBucket
    {
        public readonly Lock Sync = new(); // .NET 9/10 System.Threading.Lock
        public readonly Queue<long> Timestamps = new();
    }

    private readonly int _limit;
    private readonly long _windowTicks;
    private readonly TimeProvider _timeProvider;
    private readonly ConcurrentDictionary<string, ClientBucket> _buckets = new(StringComparer.Ordinal);

    public SlidingWindowRateLimiter(int limit, TimeSpan window, TimeProvider? timeProvider = null)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);

        _limit = limit;
        _timeProvider = timeProvider ?? TimeProvider.System;
        // Переводим окно в тики высокоточного таймера TimeProvider
        _windowTicks = (long)(window.TotalSeconds * _timeProvider.TimestampFrequency);
    }

    public bool TryAcquire(string clientKey)
    {
        ClientBucket bucket = _buckets.GetOrAdd(clientKey, static _ => new ClientBucket());
        long now = _timeProvider.GetTimestamp();
        long cutoff = now - _windowTicks;

        using (bucket.Sync.EnterScope())
        {
            while (bucket.Timestamps.Count > 0 && bucket.Timestamps.Peek() <= cutoff)
                bucket.Timestamps.Dequeue();

            if (bucket.Timestamps.Count >= _limit)
                return false;

            bucket.Timestamps.Enqueue(now);
            return true;
        }
    }
}
```

### Типовые вопросы вдогонку от интервьюера
- *«Что произойдёт с памятью, если придут 10 миллионов одноразовых `clientKey`?»*
  → Утечка памяти в `_buckets`! Решение: фоновая очистка пустых бакетов по `lastAccess` или ограничение числа ключей через [[linked-lists-stacks-queues-monotonic|LRU]] / внешний [[caching-inmemory-vs-redis|Redis]] с TTL.
- *«Что делать, если `limit = 100 000` запросов/сек?»*
  → Хранить `100 000` меток времени в `Queue<long>` слишком дорого по памяти (`800 KB` на клиента). Переходим на **Token Bucket** или **Sliding Window Counter** — **`O(1)` памяти на клиента** (всего 2 числа: `tokens` и `lastRefillTimestamp`!). В продакшене ASP.NET Core — использовать встроенный `System.Threading.RateLimiting` (см. [[ratelimiting-channels-shutdown]]).

---

## 2. Задача #2: Потокобезопасный Async TTL-кэш с защитой от Cache Stampede

**Постановка:** реализовать `Task<TValue> GetOrAddAsync(TKey key, Func<CancellationToken, Task<TValue>> factory, TimeSpan ttl, CancellationToken ct)` так, чтобы при **100 одновременных промахах по одному ключу** дорогая `factory` (запрос в БД/HTTP) вызвалась **ровно 1 раз** (Single-Flight), а если `factory` упала с исключением — ошибка **не кэшировалась навечно**!

### Главная ловушка `ConcurrentDictionary.GetOrAdd`
Многие разработчики уверены, что делегат `valueFactory` внутри `ConcurrentDictionary.GetOrAdd(key, k => ExpensiveCall())` вызывается ровно 1 раз. **Это НЕ так!** `ConcurrentDictionary` намеренно вызывает `valueFactory` *вне блокировки*, поэтому при конкуренции 10 потоков вызовут `ExpensiveCall()` 10 раз, а 9 результатов выбросят!

### Правильное решение: `Lazy<Task<CacheEntry>>` + снятие упавшей задачи
Кладём в `ConcurrentDictionary` лёгкий объект `Lazy<Task<CacheEntry>>` (с `LazyThreadSafetyMode.ExecutionAndPublication`):
- Даже если 10 потоков создадут 10 экземпляров `Lazy`, в словарь попадёт только **один** (`GetOrAdd` вернёт победивший `Lazy`), и `.Value` запустит `factory` строго **1 раз**!
- Если `Task` завершился с исключением (`IsFaulted` / `IsCanceled`), удаляем именно этот экземпляр `KeyValuePair` из словаря через `_cache.TryRemove(new KeyValuePair<TKey, Lazy<...>>(key, lazy))` (перегрузка по паре гарантирует, что мы не удалим чужой свежий элемент, успевший замениться другим потоком!).

```csharp
// Single-Flight Async TTL Cache на .NET 10
public sealed class AsyncTtlCache<TKey, TValue> where TKey : notnull
{
    private sealed record Entry(TValue Value, long ExpiresAt);

    private readonly ConcurrentDictionary<TKey, Lazy<Task<Entry>>> _entries = new();
    private readonly TimeProvider _time;

    public AsyncTtlCache(TimeProvider? time = null) => _time = time ?? TimeProvider.System;

    public async Task<TValue> GetOrAddAsync(
        TKey key,
        Func<CancellationToken, Task<TValue>> factory,
        TimeSpan ttl,
        CancellationToken ct = default)
    {
        long now = _time.GetTimestamp();

        while (true)
        {
            if (_entries.TryGetValue(key, out var existing))
            {
                // Проверяем протухание только если задача уже завершилась успешно
                if (existing.IsValueCreated && existing.Value.IsCompletedSuccessfully)
                {
                    Entry completed = existing.Value.Result;
                    if (completed.ExpiresAt > now)
                        return completed.Value;

                    // Протухло — атомарно снимаем именно этот экземпляр и повторяем цикл
                    _entries.TryRemove(new KeyValuePair<TKey, Lazy<Task<Entry>>>(key, existing));
                    continue;
                }
            }

            var candidate = new Lazy<Task<Entry>>(
                () => LoadAndWrapAsync(key, factory, ttl),
                LazyThreadSafetyMode.ExecutionAndPublication);

            var winner = _entries.GetOrAdd(key, candidate);

            // Если другой поток успел положить протухшую запись — вернёмся на проверку
            if (!ReferenceEquals(winner, candidate)
                && winner.IsValueCreated
                && winner.Value.IsCompletedSuccessfully
                && winner.Value.Result.ExpiresAt <= now)
            {
                _entries.TryRemove(new KeyValuePair<TKey, Lazy<Task<Entry>>>(key, winner));
                continue;
            }

            // Ожидаем задачу с поддержкой CancellationToken вызывающего потока (WaitAsync)
            Entry entry = await winner.Value.WaitAsync(ct).ConfigureAwait(false);
            return entry.Value;
        }
    }

    private async Task<Entry> LoadAndWrapAsync(
        TKey key,
        Func<CancellationToken, Task<TValue>> factory,
        TimeSpan ttl)
    {
        try
        {
            // Важно: не передаём ct одного конкретного запроса внутрь общей фабрики,
            // иначе отмена одного клиента отменит загрузку для всех 99 остальных!
            TValue value = await factory(CancellationToken.None).ConfigureAwait(false);
            long ttlTicks = (long)(ttl.TotalSeconds * _time.TimestampFrequency);
            return new Entry(value, _time.GetTimestamp() + ttlTicks);
        }
        catch
        {
            // Не кэшируем ошибку! Удаляем упавший Lazy, чтобы следующий запрос повторил попытку.
            if (_entries.TryGetValue(key, out var current)
                && current.IsValueCreated
                && (current.Value.IsFaulted || current.Value.IsCanceled))
            {
                _entries.TryRemove(new KeyValuePair<TKey, Lazy<Task<Entry>>>(key, current));
            }
            throw;
        }
    }
}
```

*(В продакшене .NET 9/10 этот паттерн уже встроен из коробки в [[caching-hybridcache-redis|HybridCache]], но на лайвкодинге проверяют именно понимание механики Single-Flight!)*

---

## 3. Задача #3: Параллельная обработка URL / задач с лимитом `maxConcurrency`

**Постановка:** есть `10 000` URL-ов. Нужно опросить их асинхронно, соблюдая **не более `maxDegreeOfParallelism = 16` одновременных HTTP-запросов** (иначе будет [[httpclient-resilience|Sockets Exhaustion]] или бан от внешнего API), и вернуть результаты в исходном порядке (или потоково).

### Два правильных идиоматичных решения в .NET 10
1. **`Parallel.ForEachAsync`** (когда порядок не важен или пишем по индексу в заранее выделенный массив).
2. **`SemaphoreSlim(maxConcurrency)`** (когда нужно строго сохранить порядок или вернуть `Task<TResult[]>`).

```csharp
// Параллельный маппинг с ограничением степени параллелизма и сохранением порядка
public static async Task<TResult[]> MapWithThrottleAsync<TInput, TResult>(
    IReadOnlyList<TInput> items,
    int maxConcurrency,
    Func<TInput, CancellationToken, Task<TResult>> worker,
    CancellationToken ct = default)
{
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maxConcurrency);

    var results = new TResult[items.Count];
    using var semaphore = new SemaphoreSlim(maxConcurrency, maxConcurrency);

    Task[] tasks = new Task[items.Count];
    for (int i = 0; i < items.Count; i++)
    {
        int index = i; // Захват локальной копии (хотя для async-метода ниже можно передать параметром)
        tasks[i] = ProcessOneAsync(index, items[index]);
    }

    await Task.WhenAll(tasks).ConfigureAwait(false);
    return results;

    async Task ProcessOneAsync(int idx, TInput item)
    {
        await semaphore.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            results[idx] = await worker(item, ct).ConfigureAwait(false);
        }
        finally
        {
            semaphore.Release(); // ОБЯЗАТЕЛЬНО в finally!
        }
    }
}
```

**Важное замечание на интервью:** для `10 000 000` элементов создавать массив из `10 000 000` `Task` сразу — плохо (огромная аллокация в [[dotnet-memory-gc|LOH]]). В этом случае используют `Parallel.ForEachAsync` или паттерн **Producer-Consumer через ограниченный `Channel<T>`** (см. [[ratelimiting-channels-shutdown]]).

---

## 4. Чек-лист классических C#-ловушек для секции «Code Review на лайвкодинге»

На собеседованиях часто дают экран кода на 30–50 строк и просят найти все баги. Вот 8 классических дефектов, которые встречаются чаще всего:

| # | Дефект в коде | Что ломается в продакшене | Как исправить |
| :-: | :--- | :--- | :--- |
| 1 | `async void Handle()` | Исключение роняет весь процесс (`UnhandledException`), вызывающий не может дождаться завершения. | Всегда `async Task` (кроме UI event handlers). |
| 2 | `Task.Result` / `.Wait()` внутри sync-метода | ThreadPool Starvation или Deadlock (в Blazor/WPF/старом ASP.NET с `SynchronizationContext`, см. [[async-await-internals]]). | Async all the way (`await`). |
| 3 | `new HttpClient()` в цикле / `using` на каждый запрос | Исчерпание портов `TIME_WAIT` ([[httpclient-resilience|Sockets Exhaustion]]). | `IHttpClientFactory` / `SocketsHttpHandler` с `PooledConnectionLifetime`. |
| 4 | `IEnumerable<T>` без материализации, переданный в 2 цикла (`Count()` + `foreach`) | Повторное выполнение тяжёлого LINQ / SQL-запроса ([[ienumerable-materialization]]). | Принимать `IReadOnlyCollection<T>` / `IReadOnlyList<T>` или делать `ToList()` один раз. |
| 5 | Захват переменной цикла `for` в лямбде (`tasks.Add(() => Do(i))`) | Все делегаты увидят финальное значение `i == n`! (В `foreach` с C# 5 исправлено, а в `for` баг до сих пор актуален!) | `int localI = i;` внутри тела цикла. |
| 6 | `Task.WhenAll(t1, t2)` + `catch (Exception ex)` | `await Task.WhenAll` пробрасывает только **первое** исключение, скрывая остальные! | Смотреть `whenAllTask.Exception?.InnerExceptions`. |
| 7 | `lock (_obj) { await FooAsync(); }` | Не компилируется в C#, а попытка обойти через `Monitor.Enter` + `await` + `Monitor.Exit` сломается (`SynchronizationLockException`), т.к. продолжение выполнится на другом потоке! | Для асинхронной синхронизации использовать `SemaphoreSlim(1, 1)`. |
| 8 | Использование `Singleton` сервиса, принимающего `DbContext` (`Scoped`) | [[di-lifetimes-captive-dependency|Captive Dependency]]: потоконебезопасный `DbContext` живёт вечно и падает при параллельных запросах. | Внедрять `IServiceScopeFactory` или `IDbContextFactory<T>`. |

---

## 5. Подборка задач LeetCode: Design & Concurrency

| # | Задача на LeetCode | Уровень | Что тренирует |
| :-: | :--- | :---: | :--- |
| 1 | [146. LRU Cache](https://leetcode.com/problems/lru-cache/) | Medium | Проектирование кэша `O(1)` (`Dictionary` + DList) |
| 2 | [460. LFU Cache](https://leetcode.com/problems/lfu-cache/) | Hard | Вытеснение по частоте + LRU при равенстве частот за `O(1)` |
| 3 | [380. Insert Delete GetRandom O(1)](https://leetcode.com/problems/insert-delete-getrandom-o1/) | Medium | `List<int>` + `Dictionary<int, int>` + трюк swap-with-last при удалении! |
| 4 | [933. Number of Recent Calls](https://leetcode.com/problems/number-of-recent-calls/) | Easy | Базовый Sliding Window Rate Limiter на `Queue<int>` |
| 5 | [981. Time Based Key-Value Store](https://leetcode.com/problems/time-based-key-value-store/) | Medium | Версионированный KV-store + бинарный поиск по timestamp |
| 6 | [355. Design Twitter](https://leetcode.com/problems/design-twitter/) | Medium | Подписки (`HashSet`) + Merge K ленты новостей через `PriorityQueue` |
| 7 | [1114. Print in Order](https://leetcode.com/problems/print-in-order/) | Easy | Базовая синхронизация потоков (`SemaphoreSlim` / `ManualResetEventSlim`) |
| 8 | [1115. Print FooBar Alternately](https://leetcode.com/problems/print-foobar-alternately/) | Medium | Два `SemaphoreSlim(1,1)` и `SemaphoreSlim(0,1)` для строгого чередования |
| 9 | [1116. Print Zero Even Odd](https://leetcode.com/problems/print-zero-even-odd/) | Medium | Координация 3 потоков без busy-waiting |
| 10 | [1195. Fizz Buzz Multithreaded](https://leetcode.com/problems/fizz-buzz-multithreaded/) | Medium | Синхронизация 4 потоков через `Monitor.Wait / PulseAll` или `SemaphoreSlim` |
| 11 | [1226. The Dining Philosophers](https://leetcode.com/problems/the-dining-philosophers/) | Medium | Предотвращение deadlock (упорядочивание ресурсов / ограничение N-1) |

---

## 6. Грабли на интервью

> [!warning] Частые ошибки на прикладном C#-лайвкодинге
> 1. **Busy-waiting (`while (!ready) { }`) вместо примитивов синхронизации.** Сжигает 100% CPU и может бесконечно крутиться из-за кэширования переменной в регистре (без `volatile` / `Volatile.Read`). Используйте `SemaphoreSlim`, `TaskCompletionSource`, `Channel<T>`.
> 2. **Ожидание `CancellationToken` одного пользователя внутри общей `factory` Single-Flight кэша.** Если клиент #1 оборвал HTTP-соединение, остальные 50 клиентов, ждущих ту же загрузку, не должны получить `OperationCanceledException`! Отменяйте только `.WaitAsync(ct)` конкретного ожидающего.
> 3. **Удаление из `ConcurrentDictionary` по одному ключу `_dict.TryRemove(key, out _)` в гонке.** За время между проверкой и удалением другой поток мог уже положить туда **новое** значение. Используйте `TryRemove(new KeyValuePair<TKey, TValue>(key, expectedValue))`.
> 4. **Передача `int` индекса в `Random` без потокобезопасности.** В старом .NET `new Random()` не потокобезопасен; в `.NET 6–10` всегда используйте `Random.Shared`.

---

## 7. Практическое задание

> [!practice] Задача (LC #380): `RandomizedSet` с `Insert`, `Remove` и `GetRandom` за строго `O(1)`
> Спроектируйте структуру `RandomizedSet`, которая поддерживает:
> - `bool Insert(int val)` — вставляет элемент, если его нет; возвращает `true` при успехе.
> - `bool Remove(int val)` — удаляет элемент, если он есть; возвращает `true` при успехе.
> - `int GetRandom()` — возвращает равновероятный случайный элемент из текущего набора.
>
> Все три операции должны работать за **строго `O(1)` в среднем**.
> *Подсказка:* удаление из середины `List<int>` стоит `O(N)`. Как сделать его за `O(1)`?

<details>
<summary>Показать разбор и решение</summary>

### Трюк Swap-With-Last
- `List<int> _items` даёт `GetRandom()` за `O(1)` по случайному индексу `Random.Shared.Next(_items.Count)`.
- `Dictionary<int, int> _indexByValue` хранит `значение -> индекс в _items` для `O(1)` поиска.
- **При `Remove(val)`:**
  1. Находим `idx = _indexByValue[val]`.
  2. Берём **последний** элемент массива `lastVal = _items[^1]`.
  3. Перезаписываем `_items[idx] = lastVal` и обновляем `_indexByValue[lastVal] = idx`.
  4. Удаляем хвост `_items.RemoveAt(_items.Count - 1)` (`O(1)`!) и удаляем `val` из словаря (`_indexByValue.Remove(val)`).
  *(Порядок шагов 3 и 4 критичен: если `val` и был последним элементом, шаг 3 запишет его индекс, а шаг 4 корректно удалит его из словаря!)*

```csharp
public sealed class RandomizedSet
{
    private readonly List<int> _items = new();
    private readonly Dictionary<int, int> _indexByValue = new();

    public bool Insert(int val)
    {
        if (_indexByValue.ContainsKey(val))
            return false;

        _indexByValue[val] = _items.Count;
        _items.Add(val);
        return true;
    }

    public bool Remove(int val)
    {
        if (!_indexByValue.TryGetValue(val, out int idx))
            return false;

        int lastVal = _items[^1];
        _items[idx] = lastVal;
        _indexByValue[lastVal] = idx;

        _items.RemoveAt(_items.Count - 1);
        _indexByValue.Remove(val);
        return true;
    }

    public int GetRandom()
    {
        if (_items.Count == 0)
            throw new InvalidOperationException("Set is empty.");

        return _items[Random.Shared.Next(_items.Count)];
    }
}
```
- **Time:** `Insert`, `Remove`, `GetRandom` — все **`O(1)`** амортизированно.
- **Space:** `O(N)`.

</details>
