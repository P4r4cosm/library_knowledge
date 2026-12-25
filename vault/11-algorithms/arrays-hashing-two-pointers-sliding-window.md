---
title: "Массивы, хеш-таблицы, Two Pointers, Sliding Window и Prefix Sum в C#"
short_title: "Массивы, Hash, Two Pointers, Window"
section: "11-algorithms"
order: 2
read_time: "16 мин"
logos: ["csharp", "leetcode", "dotnet"]
tags: ["algorithms", "arrays", "hashing", "two-pointers", "sliding-window", "prefix-sum"]
summary: "Четыре главных линейных паттерна для массивов и строк: внутренности Dictionary<K,V>, Frequency Map, Prefix Sum + HashMap, Two Pointers и Sliding Window с подборкой задач LeetCode."
---

> [!problem] Почему задачи на массивы чаще всего валят по Time Limit Exceeded
> В задаче «найти количество непрерывных подмассивов с суммой `K`» разработчик перебирает все пары границ `(l, r)` — это `O(N^2)` (или `O(N^3)` с пересчётом суммы внутри). При `N = 100 000` такой код делает `5 * 10^9` итераций и умирает по таймауту. А попытка применить Sliding Window к массиву с **отрицательными числами** даёт неверный ответ, потому что нарушается монотонность суммы окна.

Около **35–40% всех задач на лайвкодинге** сводятся к одному из четырёх линейных паттернов на массивах и строках: **Hashing**, **Prefix Sum**, **Two Pointers** и **Sliding Window**. Все они решают одну цель — опустить сложность с `O(N^2)` до `O(N)` (или `O(N log N)` при предварительной сортировке).

---

## 1. Под капотом `Dictionary<TKey, TValue>` в .NET

На интервью часто спрашивают, почему `Dictionary` работает за `O(1)` и когда деградирует до `O(N)`:
1. Внутри `Dictionary<K, V>` лежат **два массива**: `int[] _buckets` и `Entry[] _entries` (цепочки коллизий хранятся не как отдельные объекты в куче, а как индексы `next` внутри плоского массива `_entries` — это уменьшает нагрузку на [[dotnet-memory-gc|GC]] и улучшает CPU cache locality).
2. При поиске вычисляется `hash = comparer.GetHashCode(key) & 0x7FFFFFFF`, затем `bucket = hash % buckets.Length` (быстрое деление через множитель Лемёра в .NET), после чего идёт проход по цепочке `entries[i].next` с проверкой `hashCode` и `Equals`.
3. При коллизиях (плохой `GetHashCode()` или DoS-атака) цепочка вырождается в линейный поиск `O(N)`. Для `string` в .NET используется **рандомизированный Marvin32-хеш** (пересоздаётся при превышении порога коллизий `HashCollisionThreshold = 100`).
4. **Оптимизация в .NET 6–10:** двойной поиск `if (dict.TryGetValue(k, out var c)) dict[k] = c + 1; else dict[k] = 1;` вычисляет хеш и ищет бакет дважды. В горячем коде можно использовать `CollectionsMarshal.GetValueRefOrAddDefault`:

```csharp
using System.Runtime.InteropServices;

// Один lookup вместо двух (полезно знать для high-load кода и C#-интервью)
var freq = new Dictionary<int, int>(capacity: nums.Length);
foreach (int x in nums)
{
    ref int count = ref CollectionsMarshal.GetValueRefOrAddDefault(freq, x, out _);
    count++;
}
```

### Когда `int[26]` или `int[128]` лучше `Dictionary<char, int>`
Если по условию строка содержит только строчные латинские буквы (`'a'..'z'`), массив `Span<int> counts = stackalloc int[26]` даёт 0 аллокаций в куче (см. [[span-memory-allocations]]), детерминированный `O(1)` без вычисления хешей и в 5–10 раз быстрее `Dictionary<char, int>`.

---

## 2. Паттерн 1: Hashing & Frequency Map

**Признак в условии:** «найти пару с суммой `target`», «сгруппировать анаграммы», «найти дубликат», «самая длинная последовательность за `O(N)`».

### Пример: Longest Consecutive Sequence (LC #128) за `O(N)`
Наивное решение сортирует массив за `O(N log N)`. Чтобы получить строго `O(N)`:
1. Кладём все числа в `HashSet<int>`.
2. Запускаем подсчёт длины серии **только из начала серии** — то есть когда `set.Contains(x - 1) == false`!
3. Тогда каждый элемент посещается внутренним `while` **ровно один раз** за всё время работы → `O(N)`.

```csharp
public static int LongestConsecutive(int[] nums)
{
    var set = new HashSet<int>(nums);
    int best = 0;

    foreach (int x in set)
    {
        // Ключевой инвариант: не считаем середину цепочки повторно
        if (set.Contains(x - 1))
            continue;

        int length = 1;
        while (set.Contains(x + length))
            length++;

        if (length > best)
            best = length;
    }

    return best;
}
```

### Bucket Sort для Top-K Frequent Elements (LC #347) за `O(N)`
Частота любого элемента в массиве длины `N` лежит в `[1..N]`. Вместо сортировки (`O(N log N)`) или кучи (`O(N log K)`, см. [[trees-bst-trie-and-heap]]) можно разложить элементы по корзинам `List<int>[] buckets = new List<int>[nums.Length + 1]`, где индекс = частота, и пройти с конца `N -> 1`.

---

## 3. Паттерн 2: Prefix Sum + HashMap

**Признак в условии:** «подмассив (непрерывный!) с суммой `K`», «сумма на отрезке `[L, R]` много раз», «число подмассивов с равным числом `0` и `1`», **при этом в массиве могут быть отрицательные числа и нули**.

### Механика
Пусть `pref[i]` — сумма элементов `nums[0..i-1]` (`pref[0] = 0`). Тогда сумма любого подмассива `[l..r]` вычисляется за `O(1)`:
`sum(l..r) = pref[r + 1] - pref[l]`.

Мы хотим найти все `l <= r`, для которых `pref[r + 1] - pref[l] == k`, то есть:
`pref[l] == currentPrefixSum - k`.

Храним в `Dictionary<long, int> prefixCounts` количество раз, сколько каждая префиксная сумма встречалась *слева от текущей позиции*:

```csharp
// LC #560: Subarray Sum Equals K — работает с отрицательными числами и нулями!
// Time: O(N), Space: O(N)
public static int SubarraySum(int[] nums, int k)
{
    // Базовый случай: пустой префикс имеет сумму 0 ровно 1 раз
    // (нужно для подмассивов, начинающихся с индекса 0)
    var prefixCounts = new Dictionary<long, int> { [0] = 1 };

    long currentSum = 0;
    int total = 0;

    foreach (int x in nums)
    {
        currentSum += x;

        if (prefixCounts.TryGetValue(currentSum - k, out int matches))
            total += matches;

        prefixCounts[currentSum] = prefixCounts.GetValueOrDefault(currentSum) + 1;
    }

    return total;
}
```

**Полезная трансформация:** задача «найти максимальный подмассив с равным числом 0 и 1» (LC #525) мгновенно сводится к Prefix Sum: замените каждый `0` на `-1` и ищите два индекса с **одинаковой** префиксной суммой (`k = 0`), сохраняя в словаре *самый первый* индекс каждой суммы!

### Difference Array (разностный массив) для массовых обновлений отрезков
Если нужно сделать `Q` операций «прибавить `+val` ко всем элементам на `[l..r]`», наивно это `O(Q * N)`. Через разностный массив: `diff[l] += val; diff[r + 1] -= val;` (`O(1)` на запрос!), а в конце один проход префиксной суммой восстанавливает итоговый массив за `O(N + Q)`.

---

## 4. Паттерн 3: Two Pointers (два указателя)

Существует два главных варианта:

### Вариант А: Встречные указатели (`left = 0`, `right = n - 1`)
Применяется на **отсортированном массиве** (или при симметричной структуре вроде палиндрома / `Container With Most Water`).
На каждом шаге мы **гарантированно отбрасываем один край**, потому что доказано, что он не может дать лучшего ответа.

```csharp
// LC #15: 3Sum — найти все уникальные тройки a + b + c == 0
// Time: O(N^2), Space: O(1) auxiliary (без учёта вывода и стека Array.Sort)
public static IList<IList<int>> ThreeSum(int[] nums)
{
    Array.Sort(nums);
    var result = new List<IList<int>>();

    for (int i = 0; i < nums.Length - 2; i++)
    {
        // Если минимальный элемент > 0, сумма трёх уже не может быть 0
        if (nums[i] > 0) break;

        // Пропуск дубликатов для первого элемента
        if (i > 0 && nums[i] == nums[i - 1]) continue;

        int left = i + 1;
        int right = nums.Length - 1;

        while (left < right)
        {
            long sum = (long)nums[i] + nums[left] + nums[right];
            if (sum < 0)
            {
                left++;
            }
            else if (sum > 0)
            {
                right--;
            }
            else
            {
                result.Add(new List<int> { nums[i], nums[left], nums[right] });
                left++;
                right--;
                // Пропуск дубликатов для второго и третьего элемента
                while (left < right && nums[left] == nums[left - 1]) left++;
                while (left < right && nums[right] == nums[right + 1]) right--;
            }
        }
    }

    return result;
}
```

### Вариант Б: Однонаправленные указатели (`read` и `write`)
Применяется для **in-place фильтрации / сжатия массива** за `O(N)` и `O(1)` памяти (`Remove Duplicates`, `Move Zeroes`, `Partition`). Указатель `read` читает каждый элемент, а `write` отмечает границу «чистого префикса».

---

## 5. Паттерн 4: Sliding Window (скользящее окно)

**Признак в условии:** «самая длинная / самая короткая **подстрока** или **непрерывный подмассив**», удовлетворяющая условию (не более `K` разных символов, сумма `>= target`, содержит все символы строки `t`).

### Критическое условие применимости Sliding Window
Окно `[left..right]` обязано быть **монотонным**:
- Расширение `right++` делает окно «тяжелее» (увеличивает сумму / число нарушений / покрывает больше нужных символов).
- Сжатие `left++` делает окно «легче».

**Если в массиве есть отрицательные числа, монотонность суммы нарушается** — сдвиг `left++` может *увеличить* сумму, и Sliding Window пропустит правильный ответ! В этом случае переходите к **Prefix Sum + HashMap** (или Monotonic Deque для LC #862).

### Универсальный шаблон переменного окна (`O(N)` амортизированно)

```csharp
/*
 * Шаблон 1 (найти МАКСИМАЛЬНОЕ валидное окно):
 * - расширяем right
 * - пока окно НЕВАЛИДНО -> сдвигаем left
 * - обновляем maxLen = Math.Max(maxLen, right - left + 1)
 *
 * Шаблон 2 (найти МИНИМАЛЬНОЕ валидное окно, напр. LC #76 Minimum Window Substring):
 * - расширяем right
 * - пока окно ВАЛИДНО -> обновляем minLen и сдвигаем left (пытаемся сжать!)
 */

// Пример: LC #3 — Longest Substring Without Repeating Characters
// Time: O(N), Space: O(min(N, Alphabet))
public static int LengthOfLongestSubstring(string s)
{
    var lastSeen = new Dictionary<char, int>();
    int left = 0;
    int maxLen = 0;

    for (int right = 0; right < s.Length; right++)
    {
        char c = s[right];
        // Если символ уже встречался ВНУТРИ текущего окна [left..right-1],
        // прыгаем left сразу за его предыдущую позицию (не забыть Math.Max!)
        if (lastSeen.TryGetValue(c, out int prevIdx) && prevIdx >= left)
        {
            left = prevIdx + 1;
        }

        lastSeen[c] = right;
        int windowLen = right - left + 1;
        if (windowLen > maxLen)
            maxLen = windowLen;
    }

    return maxLen;
}
```

### Сложный классический пример: Minimum Window Substring (LC #76)
Чтобы не сравнивать два словаря частот за `O(|Alphabet|)` на каждом шаге, поддерживают **два скалярных счётчика**:
- `required` — сколько *уникальных* символов из `t` нужно покрыть;
- `formed` — сколько из них уже набрали нужную частоту в текущем окне (`window[c] == need[c]`).
Тогда проверка валидности окна занимает ровно **`O(1)`** (`formed == required`).

---

## 6. Подборка задач LeetCode для практики

| # | Задача на LeetCode | Уровень | Паттерн и ключевая идея |
| :-: | :--- | :---: | :--- |
| 1 | [1. Two Sum](https://leetcode.com/problems/two-sum/) | Easy | HashMap: хранить `value -> index` за один проход |
| 2 | [217. Contains Duplicate](https://leetcode.com/problems/contains-duplicate/) | Easy | `HashSet.Add` возвращает `false` на дубликате |
| 3 | [242. Valid Anagram](https://leetcode.com/problems/valid-anagram/) | Easy | `int[26]` частот, проверка нулей |
| 4 | [49. Group Anagrams](https://leetcode.com/problems/group-anagrams/) | Medium | Ключ группировки: отсортированная строка или сигнатура `int[26]` |
| 5 | [347. Top K Frequent Elements](https://leetcode.com/problems/top-k-frequent-elements/) | Medium | Bucket Sort по частотам за `O(N)` (или Min-Heap) |
| 6 | [238. Product of Array Except Self](https://leetcode.com/problems/product-of-array-except-self/) | Medium | Префиксные + суффиксные произведения без деления, `O(1)` extra space |
| 7 | [128. Longest Consecutive Sequence](https://leetcode.com/problems/longest-consecutive-sequence/) | Medium | `HashSet`, старт только если `!set.Contains(x - 1)` |
| 8 | [560. Subarray Sum Equals K](https://leetcode.com/problems/subarray-sum-equals-k/) | Medium | Prefix Sum + `Dictionary<long, int>` (работает с минусами!) |
| 9 | [525. Contiguous Array](https://leetcode.com/problems/contiguous-array/) | Medium | Замена `0 -> -1`, поиск первого вхождения той же суммы |
| 10 | [125. Valid Palindrome](https://leetcode.com/problems/valid-palindrome/) | Easy | Two Pointers с пропуском не-alphanumeric (`char.IsLetterOrDigit`) |
| 11 | [167. Two Sum II - Input Array Is Sorted](https://leetcode.com/problems/two-sum-ii-input-array-is-sorted/) | Medium | Two Pointers на отсортированном массиве, `O(1)` памяти |
| 12 | [15. 3Sum](https://leetcode.com/problems/3sum/) | Medium | Сортировка + цикл + Two Pointers + аккуратный пропуск дубликатов |
| 13 | [11. Container With Most Water](https://leetcode.com/problems/container-with-most-water/) | Medium | Two Pointers: двигать всегда меньшую стенку (доказательство обменом) |
| 14 | [42. Trapping Rain Water](https://leetcode.com/problems/trapping-rain-water/) | Hard | Two Pointers с `leftMax` / `rightMax` за `O(1)` памяти (или Monotonic Stack) |
| 15 | [121. Best Time to Buy and Sell Stock](https://leetcode.com/problems/best-time-to-buy-and-sell-stock/) | Easy | Поддержание `minPrice` слева |
| 16 | [3. Longest Substring Without Repeating Characters](https://leetcode.com/problems/longest-substring-without-repeating-characters/) | Medium | Sliding Window + таблица последних позиций |
| 17 | [424. Longest Repeating Character Replacement](https://leetcode.com/problems/longest-repeating-character-replacement/) | Medium | Sliding Window: `windowLen - maxFreq <= k` |
| 18 | [567. Permutation in String](https://leetcode.com/problems/permutation-in-string/) | Medium | Фиксированное окно размера `s1.Length` + `int[26]` |
| 19 | [76. Minimum Window Substring](https://leetcode.com/problems/minimum-window-substring/) | Hard | Переменное минимальное окно с `formed == required` |

---

## 7. Грабли на интервью

> [!warning] На чём ошибаются чаще всего
> 1. **Sliding Window при отрицательных числах.** Всегда спрашивайте интервьюера: *«Могут ли числа в массиве быть отрицательными или равными нулю?»*
> 2. **Забыли `prefixCounts[0] = 1` в Prefix Sum.** Тогда ни один подмассив, начинающийся с индекса `0`, не будет учтён.
> 3. **Откат `left` назад в LC #3.** Если написать `left = prevIdx + 1` без проверки `prevIdx >= left`, указатель `left` может прыгнуть *назад* на старый символ (пример: `"abba"` на последней `'a'`).
> 4. **Ложное сравнение словарей в окне.** Сравнивать два `Dictionary` на каждом шаге — дорого; используйте счётчик `matches` / `formed`.

---

## 8. Практическое задание

> [!practice] Задача (вариация Trapping Rain Water, LC #42)
> Дан массив неотрицательных целых чисел `height`, задающий рельеф шириной 1 на каждый столбец. Вычислите, сколько единиц воды накопится после дождя между столбцами.
>
> **Пример:** `height = [0, 1, 0, 2, 1, 0, 1, 3, 2, 1, 2, 1]` → ответ `6`.
>
> 1. Запишите формулу количества воды над столбцом `i` через префиксный и суффиксный максимумы (`O(N)` времени, `O(N)` памяти).
> 2. Сократите память до **`O(1)`** с помощью Two Pointers и объясните, *почему* можно не знать точный максимум с противоположной стороны.

<details>
<summary>Показать разбор и решение</summary>

### 1. Формула через префикс и суффикс
Вода над позицией `i` удерживается более **низкой** из двух максимальных стен слева и справа:
`water[i] = max(0, min(prefixMax[i], suffixMax[i]) - height[i])`.

### 2. Инвариант Two Pointers за `O(N)` времени и `O(1)` памяти
Держим указатели `left = 0`, `right = n - 1` и переменные `leftMax`, `rightMax`.
Если `leftMax <= rightMax`, то для столбца `left` **мы уже гарантированно знаем ограничивающую стенку**: справа есть стенка высоты как минимум `rightMax >= leftMax` (а может и выше — это неважно, потому что `min(leftMax, trueRightMax)` всё равно равен `leftMax`!).
Значит, воду над `left` можно посчитать немедленно и сдвинуть `left++`. Симметрично, если `rightMax < leftMax` — считаем `right` и сдвигаем `right--`.

```csharp
public static int Trap(int[] height)
{
    if (height.Length < 3) return 0;

    int left = 0, right = height.Length - 1;
    int leftMax = 0, rightMax = 0;
    int water = 0;

    while (left < right)
    {
        if (height[left] <= height[right])
        {
            if (height[left] >= leftMax)
                leftMax = height[left];
            else
                water += leftMax - height[left];

            left++;
        }
        else
        {
            if (height[right] >= rightMax)
                rightMax = height[right];
            else
                water += rightMax - height[right];

            right--;
        }
    }

    return water;
}
```
Сложность: **Time `O(N)`**, **Auxiliary Space `O(1)`**. Альтернативный подход к этой же задаче — [[linked-lists-stacks-queues-monotonic|Monotonic Stack]] (считает воду горизонтальными слоями).

</details>
