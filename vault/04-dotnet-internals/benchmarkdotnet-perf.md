---
title: "BenchmarkDotNet: как правильно мерить скорость и аллокации в .NET"
short_title: "BenchmarkDotNet"
section: "04-dotnet-internals"
order: 6
level: "Middle+"
read_time: "5 мин"
logos: ["csharp", "dotnet"]
tags: ["benchmarkdotnet", "performance", "jit", "allocations", "csharp"]
summary: "Почему замеры через Stopwatch в цикле for почти всегда врут из-за Tiered JIT и Dead Code Elimination, и как писать честные бенчмарки на BenchmarkDotNet."
---

> [!problem] Боль в продакшене
> Разработчик решил «ускорить» парсер: написал в `Program.cs` `var sw = Stopwatch.StartNew(); for (...) Foo();` в режиме **Debug**, получил ускорение в 5 раз и переписал полсервиса на небезопасный код. В проде в **Release** оказалось, что его вариант медленнее оригинала и ещё аллоцирует в 3 раза больше памяти!

## Почему ручной `Stopwatch` почти всегда врёт

1. **Tiered JIT Compilation (Tier 0 → Tier 1):** первые ~30 вызовов метод выполняется на быстром неоптимизированном коде (Tier 0), и только потом JIT перекомпилирует его в оптимизированный машинный код (Tier 1 / PGO). Без прогрева вы меряете время компиляции, а не работы метода!
2. **Dead Code Elimination (DCE):** если вы вызвали `Foo(x)` в цикле и **никуда не вернули результат**, оптимизирующий JIT в Release имеет право просто **выкинуть весь вызов**! Вы намерите `0.0001 нс` на пустом цикле.
3. **Debug vs Release:** в Debug отключён inlining, оптимизация регистров и устранение проверок границ массивов (`Bounds Check Elimination`) — результаты Debug вообще не имеют отношения к реальности.
4. **Фоновый GC и шум ОС:** одиночный прогон легко искажается случайной сборкой Gen2 от предыдущего теста или скачком CPU.

## Эталонный бенчмарк на `BenchmarkDotNet`

**BenchmarkDotNet** — официальный стандарт команды .NET Runtime: сам прогревает JIT, запускает каждый метод в изолированном процессе, отсекает статистические выбросы и через `[MemoryDiagnoser]` показывает **точные аллокации в байтах и число сборок Gen0/1/2**!

```csharp
using BenchmarkDotNet.Attributes;
using BenchmarkDotNet.Running;

BenchmarkRunner.Run<OrderParserBenchmarks>();

[MemoryDiagnoser] // ОБЯЗАТЕЛЬНО! Без него не видно скрытых аллокаций в куче!
[ShortRunJob]     // Быстрый прогон при локальной разработке (для финала уберите!)
public class OrderParserBenchmarks
{
    private const string Path = "/api/v1/orders/987654321/";

    [Benchmark(Baseline = true)]
    public long NaiveSubstring()
    {
        // ВАЖНО: всегда возвращайте результат (или передавайте в Consumer), чтобы JIT не выкинул код!
        DotNetInternals.AllocationShowcase.TryExtractOrderIdNaive(Path, out var id);
        return id;
    }

    [Benchmark]
    public long ZeroAllocSpan()
    {
        DotNetInternals.AllocationShowcase.TryExtractOrderIdSpan(Path, out var id);
        return id;
    }
}
```

Запуск строго в **Release**:
```powershell
dotnet run -c Release --project MyBenchmarks.csproj
```

Типичная таблица вывода (сразу видна и скорость `Ratio`, и память `Allocated`!):
```text
| Method         | Mean      | Ratio | Gen0   | Allocated |
|--------------- |----------:|------:|-------:|----------:|
| NaiveSubstring | 38.42 ns  |  1.00 | 0.0140 |      88 B |
| ZeroAllocSpan  | 11.15 ns  |  0.29 |      - |       0 B |
```

## Четыре правила честного бенчмаркинга

1. **Всегда вешайте `[MemoryDiagnoser]`:** часто разница в 5 нс не важна, а разница `88 B` vs `0 B` в горячем цикле убирает 30% нагрузки на [[dotnet-memory-gc|GC]]!
2. **Параметризуйте объём данных через `[Params(10, 1000, 100_000)]`:** алгоритм, выигрывающий на 10 элементах, часто с треском проигрывает на 100 000!
3. **Готовьте входные данные в `[GlobalSetup]`**, а не внутри `[Benchmark]`, и следите, чтобы итерации не мутировали общий массив (для мутации есть `[IterationSetup]`, но только на долгих методах > 100 мс).
4. **Не оптимизируйте вслепую:** сначала профилировщик ([[dotnet-production-diagnostics|`dotnet-trace`]] / Rider dotTrace) находит реальное узкое место, и только потом `BenchmarkDotNet` доказывает, что оптимизация реально сработала!

> [!warning] Ловушка Constant Folding (свёртка констант)
> Если передать входную строку как `const string s = "123"` прямо внутрь `int.Parse("123")`, JIT может предвычислить часть выражений на этапе компиляции! Делайте входные данные не-`const` полем (`private string _input = null!;`), инициализируемым в `[GlobalSetup]`, или через `[Params(...)]`.

## Практическое задание

> [!practice] Задача
> Коллега написал такой бенчмарк для проверки [[ienumerable-materialization|LINQ]] и радостно показывает `0.8 ns` и `32 B` аллокаций на списке из 10 000 элементов:
> ```csharp
> [Benchmark]
> public IEnumerable<int> FilterEvens() => _numbers.Where(x => x % 2 == 0);
> ```
> В чём фатальная ошибка этого бенчмарка и как его исправить?

<details>
<summary>Показать разбор и решение</summary>

Метод `FilterEvens()` вернул **нематериализованный `IEnumerable<int>`**! Цикл фильтрации по 10 000 числам вообще **ни разу не выполнился** — коллега замерил лишь создание крошечного объекта-итератора `WhereArrayIterator`!

**Исправление:** реально перечислить результат внутри бенчмарка (например, через встроенный `Consumer` из BenchmarkDotNet: `_numbers.Where(x => x % 2 == 0).Consume(_consumer);` или посчитать `int sum` в `foreach`, вернув `sum`).
</details>
