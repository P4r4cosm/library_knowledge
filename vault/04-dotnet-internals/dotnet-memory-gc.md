---
title: "Память в .NET: Stack vs Heap, Boxing, Поколения GC, LOH и утечки"
short_title: "Память и GC в .NET"
section: "04-dotnet-internals"
order: 1
level: "Senior"
read_time: "7 мин"
logos: ["csharp", "dotnet"]
tags: ["gc", "memory", "loh", "boxing", "dotnet-internals", "performance"]
summary: "Как устроены Stack и Managed Heap, почему Boxing и LOH убивают latency, как работает DATAS GC в .NET 9/10 и откуда берутся утечки памяти."
---

> [!problem] Боль в продакшене
> Под в OpenShift потребляет 1.8 ГБ из 2 ГБ лимита и раз в 20 минут «подвисает» на 400 мс (а потом падает с `OOMKilled`, код 137). В [[prometheus-grafana|Grafana]] видна пила на графике `Gen2` и `LOH` — микросервис на каждом запросе собирает гигантский JSON в `byte[]` размером 200 КБ и тут же его выбрасывает.

## Stack vs Managed Heap (и миф «struct всегда на стеке»)

- **Stack:** память конкретного потока (по умолчанию ~1 МБ). Аллокация = просто сдвиг указателя стека (`O(1)`), сборка мусора вообще не нужна.
- **Managed Heap:** общая куча процесса, управляемая Garbage Collector (GC).
- **Важный нюанс на Senior-собесе:** `struct` (Value Type) лежит там, **где он объявлен**! Локальная переменная `int` — на стеке. Но если `int` или `DateTime` — это **поле класса**, элемент массива `int[]`, захвачена лямбдой (closure) или попала в `async`-машину состояний (см. [[async-await-internals|async/await]]) — она живёт **в куче**!

### Boxing (Упаковка) — скрытая аллокация
Когда value type (`int`, `enum`, `struct`) приводится к `object` или к **интерфейсу** (если не использован generic с constraint!), CLR выделяет коробку в куче и копирует туда значение:

```csharp
int x = 42;
object boxed = x; // ALOC: +24 байта в куче (Header + MethodTable + payload)

// Скрытый boxing в коде:
// 1. params object[] в ILogger (см. OpenTelemetry / LoggerMessage)
// 2. Non-generic коллекции (ArrayList) или сравнение struct через Enum.HasFlag в старых версиях
// 3. Вызов метода интерфейса у struct без generic-ограничения:
void PrintBad(IFormattable val) { ... }               // Boxing!
void PrintGood<T>(T val) where T : IFormattable { }   // Zero-boxing! JIT специализирует под struct
```

## Поколения GC: Gen0, Gen1, Gen2, LOH и POH

GC в .NET — **поколенческий** (гипотеза: молодые объекты умирают быстро):
- **Gen 0:** все новые мелкие объекты. Чистится за микросекунды, почти бесплатно.
- **Gen 1:** буфер между краткоживущими и долгоживущими объектами.
- **Gen 2:** долгоживущие объекты (кэши, синглтоны). **Полная сборка Gen2 = дорогая Stop-the-World пауза!**
- **LOH (Large Object Heap):** объекты размером **>= 85 000 байт** (~83 КБ: крупные массивы `byte[]`, огромные строки, большие `List<T>`).
  - Сразу попадают в LOH (логически собирается только вместе с **Gen2**!).
  - По умолчанию **НЕ дефрагментируется** (компактируется редко) → фрагментация памяти и `OOM`!
  - Решение: не аллоцируйте крупные буферы на каждый запрос — используйте `ArrayPool<byte>.Shared` (см. [[span-memory-allocations|Span и ArrayPool]]) и `RecyclableMemoryStream`!
- **POH (Pinned Object Heap):** отдельная куча (.NET 5+) для закреплённых объектов (I/O буферы Kestrel/сокетов), чтобы они не мешали дефрагментации Gen0–2.

### Server GC vs Workstation GC и революция DATAS (.NET 9 / .NET 10)
- **Workstation GC:** для десктопа (меньше RAM, короткие паузы).
- **Server GC:** по умолчанию в ASP.NET Core — отдельная куча на каждое ядро CPU (максимальный throughput, но исторически ел много RAM в контейнерах).
- **DATAS (Dynamic Adaptation To Application Sizes)** — **включён по умолчанию с .NET 9 и в .NET 10!** Автоматически подстраивает число куч Server GC под реальную нагрузку и лимит контейнера, радикально снижая потребление RAM в [[openshift-kubernetes|Kubernetes/OpenShift]] без потери производительности.

## 5 классических источников утечек памяти в .NET

GC не защищает от **логических утечек** (когда объект больше не нужен, но до него всё ещё есть цепочка ссылок от GC Root):
1. **Забытая отписка от C#-событий (`event`)** долгоживущего издателя (например, `Singleton`-сервиса, на который подписался Blazor-компонент, не реализовавший `IDisposable` — см. [[blazor-render-modes|Blazor]]!).
2. **Неограниченный `static Dictionary` / `MemoryCache` без `SizeLimit` и TTL** (см. [[caching-hybridcache-redis|Кэширование]]).
3. **Captive Dependency:** `DbContext` или `Scoped`-сервис попал в `Singleton` (см. [[di-lifetimes-captive-dependency|DI Lifetimes]]).
4. **Незакрытые `IDisposable` с нативными ресурсами** (`HttpResponseMessage`, `Timer`, `CancellationTokenSource` с `CancelAfter`, `FileStream`).
5. **Динамически сгенерированные `Assembly` / `XmlSerializer` / `Regex` (без кэша)** в старом коде.

> [!tip] Как искать утечку в контейнере OpenShift
> Не гадай! Внутри пода запускай официальные утилиты (подробный разбор команд — в [[dotnet-production-diagnostics|Диагностике продакшена .NET]]):
> - `dotnet-counters monitor -p 1` — живые графики GC Heap Size, Gen0/1/2, Allocation Rate.
> - `dotnet-gcdump collect -p 1` — лёгкий дамп графа управляемых объектов (открывается в Visual Studio / PerfView / Rider и сразу показывает `Retained Size` и `Path to GC Root`!).

## Практическое задание

> [!practice] Задача (запусти бенчмарк аллокаций в `examples/03-DotNetInternals`)
> Эндпоинт принимает загрузку файла 5 МБ, читает его в `MemoryStream`, вызывает `ms.ToArray()` (чтобы получить `byte[]`), кодирует в `Convert.ToBase64String(bytes)` и отправляет дальше. Сколько раз здесь произойдёт аллокация в **LOH** на один запрос и как от неё избавиться?

<details>
<summary>Показать разбор и решение</summary>

Как минимум **3–4 огромные аллокации в LOH (>= 85 КБ)** на **каждый** запрос:
1. Внутренний массив `MemoryStream` при расширении (`64KB -> 128KB -> ... -> 8MB`) — каждая переаллокация уходит в LOH!
2. `ms.ToArray()` создаёт ещё одну копию на 5 МБ в LOH.
3. `Convert.ToBase64String()` создаёт строку размером `~6.7 МБ × 2 байта (UTF-16) = 13.3 МБ` в LOH!

**Решение:**
- Потоковая обработка (`Stream` → `PipeReader` / `StreamContent`) без буферизации всего файла в RAM.
- Если буфер всё же нужен — использовать `Microsoft.IO.RecyclableMemoryStream` или `ArrayPool<byte>.Shared` + `Base64.EncodeToUtf8(...)` чанками по 16 КБ (см. [[span-memory-allocations|Zero-Allocation C#]]).
</details>
