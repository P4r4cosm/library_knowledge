---
title: "Бинарный поиск (включая поиск по ответу), сортировки и интервалы"
short_title: "Бинарный поиск, сортировки, интервалы"
section: "11-algorithms"
order: 4
read_time: "16 мин"
logos: ["csharp", "leetcode", "dotnet"]
tags: ["algorithms", "binary-search", "sorting", "intervals", "quickselect"]
summary: "Безошибочный шаблон бинарного поиска (Lower/Upper Bound), бинарный поиск по ответу, устройство Array.Sort и QuickSelect в .NET, а также задачи на слияние и пересечение интервалов."
---

> [!problem] Бесконечный цикл и off-by-one в бинарном поиске
> На лайвкодинге кандидат пишет бинарный поиск: то ставит `left < right`, то `left <= right`, потом меняет `right = mid` на `right = mid - 1` «методом тыка» — и на массиве из двух элементов `[1, 2]` цикл зависает навечно, потому что `mid == left` и `left = mid` не сужает отрезок. Вторая частая боль: задачу «минимальная скорость поедания бананов за `H` часов» пытаются решить жадно или через DP, хотя она решается за 15 строк **бинарным поиском по ответу**.

Бинарный поиск работает не только на отсортированных массивах. Его настоящая область применимости — **любая монотонная булева функция `Predicate(x)`**, которая сначала возвращает `false`, а начиная с некоторого `x*` всегда возвращает `true` (или наоборот).

---

## 1. Единый безошибочный шаблон бинарного поиска

Чтобы никогда не путаться в `+1 / -1` и `< / <=`, зафиксируйте **один инвариант** — полуинтервал `[left, right)` для поиска **первого `x`, где `Predicate(x) == true`** (аналог `lower_bound` в C++):

```
Индекс:      0     1     2     3     4     5     6
Predicate: [ F  ,  F  ,  F  ,  T  ,  T  ,  T  ]  (n = 6)
                               ^
                               первый true (ответ!)
```

Инвариант цикла `while (left < right)`:
- Все индексы `< left` гарантированно дают `false`.
- Все индексы `>= right` гарантированно дают `true` (при старте `right = n` — «виртуальный» элемент за границей массива).
- `mid = left + (right - left) / 2` — при `left < right` **всегда** строго меньше `right` (`left <= mid < right`).
- Если `Predicate(mid) == true` → ответ находится не правее `mid`, значит `right = mid`.
- Если `Predicate(mid) == false` → ответ строго правее `mid`, значит `left = mid + 1`.
- Цикл **гарантированно сходится** к `left == right` без бесконечных итераций!

```csharp
// Поиск первого индекса i, где nums[i] >= target (LowerBound)
// Возвращает nums.Length, если все элементы < target
public static int LowerBound(int[] nums, int target)
{
    int left = 0;
    int right = nums.Length; // внимание: правая граница НЕ включительно!

    while (left < right)
    {
        int mid = left + (right - left) / 2;
        if (nums[mid] >= target)
            right = mid;     // mid подходит, но слева может быть ещё раньше
        else
            left = mid + 1;  // mid точно не подходит
    }

    return left;
}

// Поиск первого индекса i, где nums[i] > target (UpperBound)
// Диапазон всех вхождений target (LC #34): [LowerBound(target), UpperBound(target) - 1]
public static int UpperBound(int[] nums, int target)
{
    int left = 0;
    int right = nums.Length;

    while (left < right)
    {
        int mid = left + (right - left) / 2;
        if (nums[mid] > target)
            right = mid;
        else
            left = mid + 1;
    }

    return left;
}
```

### Что делать, если нужно найти ПОСЛЕДНИЙ `true` (`[T, T, T, F, F]`)?
Либо ищите первый `false` через `LowerBound` и вычитайте `1`, либо сдвигайте `mid` вправо (`mid = left + (right - left + 1) / 2`) при `left = mid; right = mid - 1;`. Но первый способ (через поиск первого `false` и `-1`) намного проще и исключает ошибки округления!

---

## 2. Бинарный поиск по ответу (Binary Search on Answer)

**Признак в условии:** «найти **минимальную** мощность / скорость / вместимость / максимальный кусок, при которой задача выполнима за `H` часов / `D` дней / `K` частей».

### Механика
1. Определяем границы возможного ответа `[lo, hi]` (например, скорость от `1` до `piles.Max()`).
2. Пишем функцию проверки `bool CanFinish(int candidate)` за линейное время `O(N)`.
3. Проверяем монотонность: если скорость `v` успевает, то и любая скорость `v + 1` успеет (`[F, F, ..., T, T]`).
4. Применяем шаблон `LowerBound` к пространству ответов! Итоговая сложность: **`O(N log(MaxAnswer))`**.

```csharp
// LC #875: Koko Eating Bananas
// Найти минимальную скорость k (бананов/час), чтобы съесть все кучи за <= h часов
// Time: O(N log(MaxPile)), Space: O(1)
public static int MinEatingSpeed(int[] piles, int h)
{
    int left = 1;
    int right = 0;
    foreach (int p in piles)
        if (p > right) right = p;

    while (left < right)
    {
        int mid = left + (right - left) / 2;
        if (CanEatAll(piles, h, mid))
            right = mid;      // скорость mid достаточна, пробуем меньше
        else
            left = mid + 1;   // слишком медленно
    }

    return left;
}

private static bool CanEatAll(int[] piles, int h, int speed)
{
    long hours = 0; // long против переполнения при h ~ 10^9!
    foreach (int pile in piles)
    {
        // Целочисленное деление вверх: ceil(pile / speed) = (pile + speed - 1) / speed
        hours += (pile + speed - 1L) / speed;
        if (hours > h) return false;
    }
    return true;
}
```

---

## 3. Поиск в повёрнутом массиве (Rotated Sorted Array)

Массив `[4, 5, 6, 7, 0, 1, 2]` состоит из двух отсортированных половин.
Главное свойство для любого `mid`: **хотя бы одна из половин `[left..mid]` или `[mid..right]` гарантированно полностью отсортирована!**

```csharp
// LC #33: Search in Rotated Sorted Array (без дубликатов)
// Time: O(log N), Space: O(1)
public static int SearchRotated(int[] nums, int target)
{
    int left = 0, right = nums.Length - 1;

    while (left <= right)
    {
        int mid = left + (right - left) / 2;
        if (nums[mid] == target) return mid;

        if (nums[left] <= nums[mid])
        {
            // Левая половина [left..mid] строго отсортирована
            if (nums[left] <= target && target < nums[mid])
                right = mid - 1;
            else
                left = mid + 1;
        }
        else
        {
            // Правая половина [mid..right] строго отсортирована
            if (nums[mid] < target && target <= nums[right])
                left = mid + 1;
            else
                right = mid - 1;
        }
    }

    return -1;
}
```
*(Если в массиве есть дубликаты — LC #81 — при `nums[left] == nums[mid] == nums[right]` невозможно определить отсортированную половину; приходится делать `left++; right--;`, что в худшем случае даёт `O(N)`.)*

---

## 4. Сортировки в .NET и QuickSelect

### Как сортирует `.NET` под капотом
- **`Array.Sort` / `List<T>.Sort`** используют **IntroSort** (гибрид):
  - для малых подмассивов (`<= 16`) — Insertion Sort (быстрее за счёт кэша CPU);
  - в общем случае — QuickSort;
  - если глубина рекурсии превышает `2 * log2(N)` (защита от худшего `O(N^2)` на «плохих» данных) — переключается на **HeapSort**.
  - Итог: гарантированный worst-case **`O(N log N)`**, `O(log N)` памяти, но сортировка **нестабильна** (равные элементы могут поменяться местами).
- **`Enumerable.Order()` / `OrderBy()`** (LINQ) использует **стабильную** сортировку (но аллоцирует дополнительный массив `O(N)`).

### QuickSelect: поиск K-го по величине элемента за `O(N)` в среднем (LC #215)
Если нужно найти медиану или K-й элемент, сортировать весь массив за `O(N log N)` необязательно:
1. Выбираем **случайный** pivot (обязательно `Random.Shared.Next(left, right + 1)` — без рандомизации на отсортированном массиве получите `O(N^2)`!).
2. Делаем `Partition` (Lomuto или Hoare / 3-way Dutch National Flag при большом числе дубликатов).
3. Спускаемся **только в ту половину**, где лежит целевой индекс `targetIdx`.
4. Геометрическая прогрессия работы: `N + N/2 + N/4 + ... = 2N` → **`O(N)` average time**, `O(1)` памяти (итеративно).

*(На практике при миллионах дубликатов на LeetCode лучше использовать **3-way partition** (`< pivot`, `== pivot`, `> pivot`) либо Min-Heap размера `K` за `O(N log K)` — см. [[trees-bst-trie-and-heap]].)*

### Dutch National Flag (3 указателя, LC #75 Sort Colors)
Сортировка массива из 3 значений (`0, 1, 2`) за один проход `O(N)` и `O(1)` памяти:
- `[0..low-1]` — все `0`;
- `[low..mid-1]` — все `1`;
- `[high+1..n-1]` — все `2`.
Если `nums[mid] == 0` → `swap(low++, mid++)`; если `1` → `mid++`; если `2` → `swap(mid, high--)` (**не увеличивать `mid`**, потому что из `high` мог прийти непроверенный элемент!).

---

## 5. Интервалы и Sweep Line (сканирующая прямая)

**Признак в условии:** «слить пересекающиеся отрезки», «минимум переговорных комнат», «удалить минимум интервалов, чтобы не было пересечений», «максимум одновременных запросов».

### Правило сортировки интервалов (критично не перепутать!)

| Задача | По какому концу сортировать? | Почему |
| :--- | :--- | :--- |
| **Merge Intervals (LC #56)** | По **началу** (`a[0].CompareTo(b[0])`) | Идём слева направо: если `cur.start <= last.end`, расширяем `last.end = max(last.end, cur.end)`. |
| **Max Non-Overlapping / Min Removals (LC #435, #452)** | По **концу** (`a[1].CompareTo(b[1])`) | Жадный выбор: интервал, который заканчивается *раньше*, оставляет максимум места для остальных! |
| **Meeting Rooms II / Max Concurrency** | События `(time, +1/-1)` (Sweep Line) или `Start` + Min-Heap по `End` | Показывает пиковую нагрузку в любой момент времени. |

```csharp
// LC #56: Merge Intervals
// Time: O(N log N), Space: O(N) под результат
public static int[][] MergeIntervals(int[][] intervals)
{
    if (intervals.Length <= 1) return intervals;

    Array.Sort(intervals, (a, b) => a[0].CompareTo(b[0]));

    var merged = new List<int[]> { intervals[0] };
    for (int i = 1; i < intervals.Length; i++)
    {
        int[] last = merged[^1];
        int[] cur = intervals[i];

        if (cur[0] <= last[1])
            last[1] = Math.Max(last[1], cur[1]);
        else
            merged.Add(cur);
    }

    return merged.ToArray();
}

// Sweep Line: минимальное число переговорных комнат (аналог Meeting Rooms II)
// Time: O(N log N), Space: O(N)
public static int MinMeetingRooms(int[][] intervals)
{
    var events = new List<(int Time, int Delta)>(intervals.Length * 2);
    foreach (int[] iv in intervals)
    {
        events.Add((iv[0], +1)); // встреча началась
        events.Add((iv[1], -1)); // встреча закончилась
    }

    // ВАЖНО: если одна встреча закончилась в t, а другая началась в t,
    // сначала обрабатываем освобождение комнаты (-1), потом занятие (+1)!
    events.Sort((a, b) => a.Time != b.Time
        ? a.Time.CompareTo(b.Time)
        : a.Delta.CompareTo(b.Delta));

    int active = 0, maxRooms = 0;
    foreach (var (_, delta) in events)
    {
        active += delta;
        if (active > maxRooms) maxRooms = active;
    }

    return maxRooms;
}
```

---

## 6. Подборка задач LeetCode для практики

| # | Задача на LeetCode | Уровень | Паттерн и ключевая идея |
| :-: | :--- | :---: | :--- |
| 1 | [704. Binary Search](https://leetcode.com/problems/binary-search/) | Easy | Базовый инвариант бинарного поиска |
| 2 | [34. Find First and Last Position of Element in Sorted Array](https://leetcode.com/problems/find-first-and-last-position-of-element-in-sorted-array/) | Medium | `LowerBound` и `UpperBound - 1` |
| 3 | [74. Search a 2D Matrix](https://leetcode.com/problems/search-a-2d-matrix/) | Medium | Развёртка матрицы `m x n` в 1D индекс: `row = mid / n, col = mid % n` |
| 4 | [153. Find Minimum in Rotated Sorted Array](https://leetcode.com/problems/find-minimum-in-rotated-sorted-array/) | Medium | Сравнение `nums[mid]` с `nums[right]` |
| 5 | [33. Search in Rotated Sorted Array](https://leetcode.com/problems/search-in-rotated-sorted-array/) | Medium | Определение отсортированной половины |
| 6 | [981. Time Based Key-Value Store](https://leetcode.com/problems/time-based-key-value-store/) | Medium | `Dictionary<string, List<(int ts, string val)>>` + `UpperBound - 1` |
| 7 | [875. Koko Eating Bananas](https://leetcode.com/problems/koko-eating-bananas/) | Medium | Бинарный поиск по ответу (скорость) |
| 8 | [1011. Capacity To Ship Packages Within D Days](https://leetcode.com/problems/capacity-to-ship-packages-within-d-days/) | Medium | Бинарный поиск по ответу (`[max(w), sum(w)]`) |
| 9 | [410. Split Array Largest Sum](https://leetcode.com/problems/split-array-largest-sum/) | Hard | Тот же шаблон, что и #1011! Минимизация максимума |
| 10 | [4. Median of Two Sorted Arrays](https://leetcode.com/problems/median-of-two-sorted-arrays/) | Hard | Бинарный поиск разреза по меньшему массиву за `O(log(min(m, n)))` |
| 11 | [56. Merge Intervals](https://leetcode.com/problems/merge-intervals/) | Medium | Сортировка по `start` + слияние |
| 12 | [57. Insert Interval](https://leetcode.com/problems/insert-interval/) | Medium | 3 фазы: строго слева, пересекающиеся (расширяем), строго справа за `O(N)` |
| 13 | [435. Non-overlapping Intervals](https://leetcode.com/problems/non-overlapping-intervals/) | Medium | Жадный выбор: сортировка по `end`! |
| 14 | [452. Minimum Number of Arrows to Burst Balloons](https://leetcode.com/problems/minimum-number-of-arrows-to-burst-balloons/) | Medium | Сортировка по `end` (осторожно с `a[1] - b[1]` при отрицательных координатах!) |
| 15 | [75. Sort Colors](https://leetcode.com/problems/sort-colors/) | Medium | Dutch National Flag (3 указателя) |
| 16 | [215. Kth Largest Element in an Array](https://leetcode.com/problems/kth-largest-element-in-an-array/) | Medium | QuickSelect `O(N)` avg или Min-Heap `O(N log K)` |
| 17 | [179. Largest Number](https://leetcode.com/problems/largest-number/) | Medium | Кастомный компаратор строк: `(b + a).CompareTo(a + b)` + краевой случай `"000"` |

---

## 7. Грабли на интервью

> [!warning] Частые ошибки
> 1. **Компаратор `(a, b) => a - b` на экстремальных `int`.** В LC #452 координаты до `[-2^31, 2^31 - 1]` — вычитание переполняется и ломает `Array.Sort`. Всегда пишите `a.CompareTo(b)`.
> 2. **В Sweep Line не задан порядок при одинаковом `Time`.** Если встреча `[1, 5]` закончилась в `5`, а `[5, 8]` началась в `5`, нужна 1 комната, а не 2 — событие `-1` должно идти *раньше* `+1`. Если же границы *включительны* (например, точки касания считаются пересечением), то наоборот: `+1` раньше `-1`.
> 3. **В бинарном поиске по ответу забыли границу `left = max(weights)` в LC #1011.** Если поставить `left = 1`, контейнер меньше одного груза вообще не сможет его погрузить.
> 4. **Переполнение суммы `hours` или `mid * mid`.** Для `Sqrt(x)` и проверок сумм используйте `long` или деление `mid <= x / mid`.

---

## 8. Практическое задание

> [!practice] Задача (LC #410 / #1011): Распределить задачи по `K` воркерам
> Дан массив длительностей `tasks` (выполняются **строго подряд**, переставлять нельзя) и число воркеров `k`. Каждый воркер получает непрерывный сегмент задач. Найдите **минимально возможное время завершения самого загруженного воркера**.
>
> **Пример:** `tasks = [7, 2, 5, 10, 8]`, `k = 2` → оптимальное разбиение `[7, 2, 5]` (14) и `[10, 8]` (18) → ответ `18`.
>
> Реализуйте решение на C# за `O(N log(Sum))` и объясните, почему оно работает при `tasks.Length <= 10^5` и `tasks[i] <= 10^6` (в то время как 2D DP `O(N^2 * K)` упадёт по TLE).

<details>
<summary>Показать разбор и решение</summary>

### Разбор
- **Нижняя граница ответа `left`:** `max(tasks)` — ни один воркер не может работать меньше, чем самая длинная одиночная задача.
- **Верхняя граница ответа `right`:** `sum(tasks)` — если `k = 1`, всё делает один воркер.
- **Монотонность:** если можно уложиться в лимит `limit` на `k` воркерах, то в любой `limit + 1` тем более можно.
- **Жадная проверка `CanSplit(limit)` за `O(N)`:** набираем задачи текущему воркеру, пока `currentLoad + task <= limit`; как только превысили — открываем нового воркера. Если потребовалось `<= k` воркеров, лимит достижим!

```csharp
public static long SplitArrayMinMaxLoad(int[] tasks, int k)
{
    long left = 0, right = 0;
    foreach (int t in tasks)
    {
        if (t > left) left = t;
        right += t;
    }

    while (left < right)
    {
        long mid = left + (right - left) / 2;
        if (CanAssign(tasks, k, mid))
            right = mid;
        else
            left = mid + 1;
    }

    return left;
}

private static bool CanAssign(int[] tasks, int k, long maxLoad)
{
    int workers = 1;
    long current = 0;

    foreach (int t in tasks)
    {
        if (current + t > maxLoad)
        {
            workers++;
            current = t;
            if (workers > k) return false;
        }
        else
        {
            current += t;
        }
    }

    return true;
}
```
При `N = 10^5` и `Sum = 10^{11}` число итераций бинарного поиска всего `log2(10^{11}) ≈ 37`, итого `~3.7 * 10^6` операций (< 5 мс в .NET 10), тогда как 2D DP потребовало бы `10^{10}` операций.

</details>
