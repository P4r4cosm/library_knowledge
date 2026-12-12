---
title: "Zero-Allocation C#: Span<T>, ReadOnlySpan<T>, Memory<T>, ArrayPool и stackalloc"
short_title: "Span<T>, Memory<T> и ArrayPool"
section: "04-dotnet-internals"
order: 2
level: "Senior"
read_time: "6 мин"
logos: ["csharp", "dotnet"]
tags: ["span", "memory", "arraypool", "allocations", "csharp", "performance"]
summary: "Как резать строки и буферы без единой аллокации в куче, почему Span<T> нельзя протащить через await и когда нужен ArrayPool<T>."
---

> [!problem] Боль в продакшене
> Воркер парсит 200 000 CSV/логов в секунду: делает `line.Split(',')`, `part.Trim()`, `Substring(...)` и `int.Parse(...)`. Код выглядит просто, но порождает **миллионы временных строк** в секунду: GC тратит 35% CPU только на чистку Gen0, а p99 latency скачет из-за пауз сборки мусора (см. [[dotnet-memory-gc|Память и GC]]).

## Что такое `Span<T>` и `ReadOnlySpan<T>`

`Span<T>` — это **`ref struct`** (16 байт на 64-битной системе), состоящая всего из двух полей:
1. Управляемая ссылка (`ref T`) на начало области памяти.
2. Длина (`int Length`).

Он может одинаково указывать на **любую непрерывную память**: массив в куче (`byte[]`), строку (`string` → `ReadOnlySpan<char>`), память на стеке (`stackalloc`) или даже нативную unmanaged-память!

При вызове `.Slice(start, length)` (или диапазона `[start..end]`) **ничего не копируется и не аллоцируется** — просто создаётся новый `Span` сдвигом указателя на стеке!

```csharp
// БЫЛО: 4+ аллокации строк в куче на каждый вызов!
public static (string Code, int Amount) ParseBad(string line)
{
    var parts = line.Split(':');            // string[] + 2 новых string
    return (parts[0].Trim(), int.Parse(parts[1].Trim()));
}

// СТАЛО: 0 байт аллокаций для int, и минимум для парсинга!
public static bool TryParseFast(ReadOnlySpan<char> line, out ReadOnlySpan<char> code, out int amount)
{
    int sep = line.IndexOf(':');
    if (sep < 0)
    {
        code = default;
        amount = 0;
        return false;
    }

    code = line[..sep].Trim();
    // int.TryParse в современном .NET принимает ReadOnlySpan<char> напрямую!
    return int.TryParse(line[(sep + 1)..].Trim(), out amount);
}
```

> [!tip] Новинка .NET 8 / 9 / 10: `MemoryExtensions.Split` и `SearchValues<T>`
> - В .NET 9+ появился `span.Split(',')` — zero-allocation итератор по `ReadOnlySpan<char>` через `foreach (Range r in span.Split(','))`!
> - `SearchValues<char>.Create("aeiou")` использует SIMD-векторизацию CPU (AVX2/NEON) для сверхбыстрого поиска символов в `Span`!

## Почему `Span<T>` — это `ref struct`, и зачем нужен `Memory<T>`

Поскольку `Span<T>` может указывать на стек и содержит interior pointer, компилятор **запрещает** `Span<T>` попадать в управляемую кучу:
- нельзя хранить в поле обычного `class`;
- нельзя делать boxing (приводить к `object`);
- **нельзя держать локальную переменную `Span<T>` через границу `await`** (потому что `async` компилируется в state machine, которая при приостановке переносится в кучу — см. [[async-await-internals|async/await под капотом]])!

Когда нужно передать «срез» буфера в асинхронный метод (`await stream.ReadAsync(...)`), используй **`Memory<T>`** / **`ReadOnlyMemory<T>`** (обычная `struct`, может жить в куче), а уже внутри синхронного шага бери `memory.Span`.

## `stackalloc` и `ArrayPool<T>` — временные буферы без GC

- **Буфер до ~512–1024 байт (и НЕ внутри цикла!):** бери прямо на стеке через `Span<char> buf = stackalloc char[256];`.
- **Буфер побольше (4 КБ – 1 МБ):** арендуй из общего пула **`ArrayPool<byte>.Shared`** и обязательно возвращай в `finally`:

```csharp
byte[] rented = ArrayPool<byte>.Shared.Rent(minimumLength: 16_384);
try
{
    // ВАЖНО: Rent() может вернуть массив БОЛЬШЕ запрошенного (например, 32768)!
    // Всегда обрезайте Span до нужной длины!
    Span<byte> buffer = rented.AsSpan(0, 16_384);
    int bytesRead = stream.Read(buffer);
    Process(buffer[..bytesRead]);
}
finally
{
    // clearArray: true если в буфере были пароли / PII / токены!
    ArrayPool<byte>.Shared.Return(rented, clearArray: false);
}
```

> [!warning] Три опасные грабли `stackalloc` и `ArrayPool`
> 1. **`stackalloc` внутри цикла `for`:** память на стеке освобождается только при **выходе из метода**, а не на каждой итерации! 10 000 итераций с `stackalloc` → мгновенный `StackOverflowException` (процесс умирает мгновенно, без `catch`!).
> 2. **Использование массива после `ArrayPool.Return` (Use-After-Free):** если сохранить ссылку на арендованный массив, в него уже может писать другой поток (привет, случайные чужие данные в ответах API!).
> 3. **Забыть `.Length` при `Rent(n)`:** `ArrayPool` выдаёт массивы степенями двойки — `rented.Length` почти всегда больше `n`, и хвост массива забит старым мусором от предыдущего владельца!

## Практическое задание

> [!practice] Задача (запусти `examples/03-DotNetInternals`, там сравниваются реальные байты аллокаций через `GC.GetAllocatedBytesForCurrentThread()`)
> Нужно в горячем цикле проверять, начинается ли HTTP-путь `/api/v1/orders/42` с префикса `/api/v1/orders/` и извлекать `long id` без создания новых `string`. Напиши сигнатуру и тело метода на `ReadOnlySpan<char>`.

<details>
<summary>Показать разбор и решение</summary>

```csharp
public static bool TryExtractOrderId(ReadOnlySpan<char> path, out long orderId)
{
    const string prefix = "/api/v1/orders/";
    if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
    {
        orderId = 0;
        return false;
    }

    ReadOnlySpan<char> tail = path[prefix.Length..].TrimEnd('/');
    return long.TryParse(tail, out orderId);
}
```
Выделено в куче: **0 байт**! Ни одного `Substring`, ни одного `Split`, ни одного `Regex`.
</details>
