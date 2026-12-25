---
title: "Backtracking (перебор с откатом) и динамическое программирование (DP)"
short_title: "Backtracking и динамическое программирование"
section: "11-algorithms"
order: 7
read_time: "18 мин"
logos: ["csharp", "leetcode", "dotnet"]
tags: ["algorithms", "backtracking", "dynamic-programming", "knapsack", "greedy"]
summary: "Универсальный шаблон Backtracking (подмножества, перестановки, дедупликация), 4-шаговый метод составления DP (1D, 2D, Knapsack 0/1 vs Unbounded, State Machine) и критерий отличия Greedy от DP."
---

> [!problem] Страх перед DP и зависание на переборе
> Задача: «есть номиналы монет `[1, 3, 4]` и сумма `6`, найти минимальное число монет». Кандидат пишет жадный цикл (берёт самую крупную монету `4`, потом `1 + 1` → получает 3 монеты вместо верных двух `3 + 3`). А когда интервьюер подсказывает, что нужно динамическое программирование, кандидат пытается угадать готовую формулу `dp[i]` из памяти, вместо того чтобы последовательно вывести состояние и переход.

**Backtracking** и **Dynamic Programming** — две стороны одной медали (дерева решений):
- Нужно **вывести все валидные комбинации** (`N <= 20`) → **Backtracking**.
- Нужно **оптимизировать** (min/max) или **посчитать количество способов** при повторяющихся подзадачах → **Dynamic Programming** (или **Greedy**, если доказано свойство жадного выбора).

---

## 1. Backtracking: единый шаблон «Choose → Explore → Unchoose»

Любой перебор с возвратом устроен одинаково: мы строим частичное решение `path`, на каждом уровне пробуем допустимые ветки, спускаемся вглубь, а при возврате **откатываем** изменение (`path.RemoveAt(path.Count - 1)`).

### Три базовых различия в комбинаторике

| Тип задачи | Как обходим кандидатов | Порядок важен? | Повтор одного индекса? |
| :--- | :--- | :---: | :---: |
| **Subsets (Подмножества)** | `for (int i = start; i < n; i++)` → рекурсия `(i + 1)` | Нет | Нет |
| **Combination Sum (с повтором элемента)** | `for (int i = start; i < n; i++)` → рекурсия `(i)` | Нет | Да |
| **Permutations (Перестановки)** | `for (int i = 0; i < n; i++)` + `bool[] used` | Да | Нет |

### Главный трюк дедупликации (Subsets II / Combination Sum II)
Если во входном массиве есть дубликаты (например `[1, 2, 2]`), а в ответе не должно быть одинаковых комбинаций:
1. **Сортируем массив** (`Array.Sort(nums)`).
2. На одном уровне рекурсии пропускаем повтор: **`if (i > start && nums[i] == nums[i - 1]) continue;`**.
Почему `i > start`, а не `i > 0`? Потому что взять вторую `2` вглубь (`[2, 2]`) — **можно** (`i == start`), а начинать *на том же уровне* ещё одну ветку с `2` — **нельзя** (`i > start`).

```csharp
// LC #39 / #40: Combination Sum II (каждый элемент <= 1 раза, без дубликатов комбинаций)
// Time: O(2^N * N), Space: O(N) auxiliary (стек + path)
public static IList<IList<int>> CombinationSum2(int[] candidates, int target)
{
    Array.Sort(candidates);
    var result = new List<IList<int>>();
    var path = new List<int>();

    void Dfs(int start, int remaining)
    {
        if (remaining == 0)
        {
            result.Add(new List<int>(path)); // ОБЯЗАТЕЛЬНО копия path!
            return;
        }

        for (int i = start; i < candidates.Length; i++)
        {
            // Отсечение (pruning): массив отсортирован, дальше числа только больше
            if (candidates[i] > remaining) break;

            // Дедупликация на текущем уровне дерева решений
            if (i > start && candidates[i] == candidates[i - 1]) continue;

            path.Add(candidates[i]);                // 1. Choose
            Dfs(i + 1, remaining - candidates[i]);  // 2. Explore
            path.RemoveAt(path.Count - 1);          // 3. Unchoose
        }
    }

    Dfs(0, target);
    return result;
}
```

---

## 2. Динамическое программирование: 4-шаговый инженерный рецепт

Никогда не начинайте с таблицы `dp[i, j]` наугад. Идите строго по 4 шагам:
1. **Сформулируйте состояние словами:** что именно означает `dp[i]` или `dp[i, j]`? (Например: *«`dp[a]` = минимальное количество монет для набора ровно суммы `a`»*.)
2. **Выведите переход (Recurrence):** из каких *меньших* состояний можно прийти в текущее? (`dp[a] = 1 + min(dp[a - coin])`.)
3. **Задайте базу и порядок обхода:** `dp[0] = 0`, остальные `int.MaxValue / 2` (или `amount + 1`, чтобы `+ 1` не вызвал переполнение `int`!). Вычисляем состояния от меньших к большим.
4. **Оптимизируйте память (если возможно):** если строка `i` зависит только от строки `i - 1`, храните 1–2 одномерных массива вместо матрицы `O(N * M)`.

> **Совет для лайвкодинга:** если переход на Bottom-Up таблице неочевиден — напишите сначала **Top-Down рекурсию с мемоизацией** (`int[] memo` или `Dictionary<State, int>`). Это абсолютно эквивалентная сложность по времени, её легче объяснить интервьюеру, а переписать в итеративный Bottom-Up можно за 5 минут в конце.

---

## 3. Пять основных семейств DP

### 3.1. Линейное 1D DP (House Robber, Coin Change, LIS)
```csharp
// LC #322: Coin Change — минимальное число монет для суммы amount
// Time: O(amount * coins.Length), Space: O(amount)
public static int CoinChange(int[] coins, int amount)
{
    int inf = amount + 1; // безопасная бесконечность (без overflow на +1)
    int[] dp = new int[amount + 1];
    Array.Fill(dp, inf);
    dp[0] = 0;

    for (int a = 1; a <= amount; a++)
    {
        foreach (int coin in coins)
        {
            if (coin <= a && dp[a - coin] + 1 < dp[a])
                dp[a] = dp[a - coin] + 1;
        }
    }

    return dp[amount] > amount ? -1 : dp[amount];
}
```

**Бонус для LC #300 (Longest Increasing Subsequence — LIS):**
- Классическое DP: `dp[i] = 1 + max(dp[j] для j < i и nums[j] < nums[i])` → `O(N^2)`.
- Оптимизация до **`O(N log N)`** (Patience Sorting): держим массив `tails`, где `tails[len]` — *минимально возможный последний элемент* возрастающей подпоследовательности длины `len + 1`. Для каждого `x` ищем `LowerBound(tails, x)` (см. [[binary-search-and-sorting-intervals]]) и заменяем (или дописываем в конец).

### 3.2. Рюкзак: 0/1 Knapsack vs Unbounded Knapsack (ловушка порядка циклов!)

Это **главная тонкость** всех задач на рюкзак и подсчёт способов:

| Вариант | Сколько раз можно взять предмет? | Порядок циклов в 1D `dp[s]` |
| :--- | :--- | :--- |
| **0/1 Knapsack** (LC #416 Partition Equal Subset Sum) | Не более **1 раза** | Внешний: по предметам `x`; внутренний: `s` **справа налево** (`target -> x`)! |
| **Unbounded Knapsack — Комбинации** (LC #518 Coin Change II: `1+2` и `2+1` — один способ) | Бесконечно | Внешний: по монетам `coin`; внутренний: `s` **слева направо** (`coin -> amount`)! |
| **Unbounded — Перестановки** (LC #377 Combination Sum IV: `1+2` и `2+1` — разные) | Бесконечно | Внешний: по сумме `s` (`1 -> target`); внутренний: по монетам `coin`! |

**Почему в 0/1 Knapsack внутренний цикл обязан идти справа налево (`for (int s = target; s >= x; s--)`)?**
Если идти слева направо, то `dp[s - x]` уже обновится на **этой же** итерации предмета `x` — и мы случайно возьмём один и тот же предмет второй раз! Проход справа налево гарантирует, что `dp[s - x]` содержит значение строго с *предыдущего* предмета.

```csharp
// LC #416: Partition Equal Subset Sum (0/1 Knapsack за O(N * Sum/2) и O(Sum/2) памяти)
public static bool CanPartition(int[] nums)
{
    int sum = 0;
    foreach (int x in nums) sum += x;
    if ((sum & 1) == 1) return false;

    int target = sum / 2;
    bool[] dp = new bool[target + 1];
    dp[0] = true;

    foreach (int x in nums)
    {
        for (int s = target; s >= x; s--) // СТРОГО справа налево!
        {
            if (dp[s - x]) dp[s] = true;
        }
        if (dp[target]) return true;
    }

    return dp[target];
}
```

### 3.3. 2D DP на двух строках (LCS, Edit Distance)
`dp[i, j]` — ответ для префикса `s1[0..i-1]` и префикса `s2[0..j-1]`:
- **LCS (LC #1143):**
  - если `s1[i - 1] == s2[j - 1]`: `dp[i, j] = dp[i - 1, j - 1] + 1`;
  - иначе: `dp[i, j] = Math.Max(dp[i - 1, j], dp[i, j - 1])`.
- **Edit Distance (LC #72, расстояние Левенштейна):**
  - если символы равны: `dp[i, j] = dp[i - 1, j - 1]`;
  - иначе: `1 + min(dp[i - 1, j] /* delete */, dp[i, j - 1] /* insert */, dp[i - 1, j - 1] /* replace */)`.

### 3.4. State Machine DP (акции с комиссией / cooldown, LC #309)
Когда действие в день `i` зависит от того, в каком режиме мы находимся (держим акцию `hold`, продали сегодня `sold`, отдыхаем `rest`), не пытайтесь втиснуть всё в одно число — заведите по переменной на каждое состояние и обновляйте их синхронно за `O(N)` времени и `O(1)` памяти:
```csharp
// LC #309: Best Time to Buy and Sell Stock with Cooldown
public static int MaxProfitWithCooldown(int[] prices)
{
    int hold = int.MinValue / 2; // на руках есть акция
    int sold = 0;                // продали сегодня (завтра cooldown)
    int rest = 0;                // без акции, готовы покупать

    foreach (int price in prices)
    {
        int prevHold = hold, prevSold = sold, prevRest = rest;
        hold = Math.Max(prevHold, prevRest - price); // держим или покупаем из rest
        sold = prevHold + price;                     // продаём
        rest = Math.Max(prevRest, prevSold);         // отдыхаем после rest или sold
    }

    return Math.Max(sold, rest);
}
```

### 3.5. Greedy vs DP: как не ошибиться
**Greedy (жадный алгоритм)** работает только тогда, когда локально лучший выбор **никогда не ухудшает** остаток задачи (можно доказать через *Exchange Argument* — замену шага оптимального решения на жадный без потери качества).
- Работает: `Jump Game` (LC #55 — максимум достижимого индекса `farthest`), `Maximum Subarray` (LC #53 — алгоритм Кадане), [[binary-search-and-sorting-intervals|Non-overlapping Intervals]] (сортировка по `end`), Хаффман, Дейкстра (веса `>= 0`).
- **Не работает:** `Coin Change` с произвольными номиналами (`[1, 3, 4]`, сумма `6`), `0/1 Knapsack` (предметы нельзя дробить). Всегда пробуйте придумать **маленький контрпример** из 3 чисел, прежде чем утверждать, что жадность верна!

---

## 4. Подборка задач LeetCode для практики

| # | Задача на LeetCode | Уровень | Паттерн и ключевая идея |
| :-: | :--- | :---: | :--- |
| 1 | [78. Subsets](https://leetcode.com/problems/subsets/) | Medium | Базовый Backtracking (`start`, `i + 1`) |
| 2 | [90. Subsets II](https://leetcode.com/problems/subsets-ii/) | Medium | Сортировка + пропуск `i > start && nums[i] == nums[i-1]` |
| 3 | [46. Permutations](https://leetcode.com/problems/permutations/) | Medium | Backtracking с `bool[] used` |
| 4 | [39. Combination Sum](https://leetcode.com/problems/combination-sum/) | Medium | Повторное использование элемента (`Dfs(i, rem - nums[i])`) |
| 5 | [79. Word Search](https://leetcode.com/problems/word-search/) | Medium | Backtracking по матрице с временной пометкой клетки |
| 6 | [131. Palindrome Partitioning](https://leetcode.com/problems/palindrome-partitioning/) | Medium | Backtracking разрезов строки + проверка палиндрома |
| 7 | [51. N-Queens](https://leetcode.com/problems/n-queens/) | Hard | Backtracking по строкам + 3 битовые маски / `bool[]` (`col`, `r-c`, `r+c`) |
| 8 | [70. Climbing Stairs](https://leetcode.com/problems/climbing-stairs/) | Easy | Базовое 1D DP (`O(1)` памяти) |
| 9 | [198. House Robber](https://leetcode.com/problems/house-robber/) | Medium | `dp[i] = max(dp[i-1], dp[i-2] + nums[i])` |
| 10 | [213. House Robber II](https://leetcode.com/problems/house-robber-ii/) | Medium | Круг → `max(Rob(0..n-2), Rob(1..n-1))` |
| 11 | [322. Coin Change](https://leetcode.com/problems/coin-change/) | Medium | Unbounded Knapsack (минимум монет) |
| 12 | [518. Coin Change II](https://leetcode.com/problems/coin-change-ii/) | Medium | Unbounded Knapsack (число комбинаций: внешний цикл по монетам!) |
| 13 | [300. Longest Increasing Subsequence](https://leetcode.com/problems/longest-increasing-subsequence/) | Medium | `O(N^2)` DP + оптимизация `O(N log N)` через Binary Search |
| 14 | [139. Word Break](https://leetcode.com/problems/word-break/) | Medium | 1D DP по длине префикса + `HashSet<string>` |
| 15 | [416. Partition Equal Subset Sum](https://leetcode.com/problems/partition-equal-subset-sum/) | Medium | 0/1 Knapsack (внутренний цикл справа налево!) |
| 16 | [62. Unique Paths](https://leetcode.com/problems/unique-paths/) | Medium | 2D Grid DP, сжатие до 1 строки `O(N)` |
| 17 | [1143. Longest Common Subsequence](https://leetcode.com/problems/longest-common-subsequence/) | Medium | Базовое 2D DP на двух строках |
| 18 | [72. Edit Distance](https://leetcode.com/problems/edit-distance/) | Medium | Классическое 2D DP (insert / delete / replace) |
| 19 | [309. Best Time to Buy and Sell Stock with Cooldown](https://leetcode.com/problems/best-time-to-buy-and-sell-stock-with-cooldown/) | Medium | State Machine DP (`hold / sold / rest`) |
| 20 | [53. Maximum Subarray](https://leetcode.com/problems/maximum-subarray/) | Medium | Алгоритм Кадане (1D DP с `O(1)` памяти) |
| 21 | [55. Jump Game](https://leetcode.com/problems/jump-game/) | Medium | Greedy (`farthest = max(farthest, i + nums[i])`) за `O(N)` |

---

## 5. Грабли на интервью

> [!warning] Частые ошибки
> 1. **В Backtracking добавили в `result` саму ссылку `path` вместо копии `new List<int>(path)`.** В конце рекурсии `path` станет пустым, и `result` будет состоять из пустых списков `[[], [], []]`!
> 2. **Инициализировали `dp` значением `int.MaxValue`, а потом сделали `dp[i - c] + 1`.** В C# без `checked` это бесшумно превращается в `int.MinValue` (`-2147483648`) и выигрывает любой `Math.Min`! Используйте `amount + 1` или `int.MaxValue / 2`.
> 3. **Перепутали порядок циклов в `Coin Change II` (LC #518).** Внешний цикл по сумме считает `1+2` и `2+1` как два разных способа (перестановки), а внешний по монетам — как один (комбинации).
> 4. **В `Edit Distance` забыли инициализировать нулевую строку и нулевой столбец** (`dp[i, 0] = i` и `dp[0, j] = j` — стоимость превращения пустой строки в префикс).

---

## 6. Практическое задание

> [!practice] Задача: Word Break (LC #139) + восстановление одного разбиения
> Дана строка `s` и словарь слов `wordDict`. Определите, можно ли разбить `s` на последовательность слов из словаря (слова можно переиспользовать), и **если можно — верните само разбиение в виде списка слов**.
>
> **Пример:** `s = "dotnetcore"`, `wordDict = ["dot", "net", "core", "dotnet"]` → `["dotnet", "core"]` (или `["dot", "net", "core"]`).
>
> Реализуйте решение на C# без лишних аллокаций подстрок на каждом шаге (используйте `ReadOnlySpan<char>` или ограничение по максимальной длине слова `maxWordLen`).

<details>
<summary>Показать разбор и решение</summary>

### Идея
- Состояние: `parent[i]` — индекс начала последнего слова, которым можно покрыть префикс `s[0..i]` (`-1`, если недостижимо; `parent[0] = 0`).
- Чтобы не проверять все `j` от `0` до `i`, проверяем только слова из `wordDict` (или `j` в окне `[i - maxWordLen .. i - 1]`).
- Использование `s.AsSpan(i - word.Length, word.Length).SequenceEqual(word.AsSpan())` полностью исключает аллокацию `Substring`!
- В конце идём назад от `i = s.Length` по `parent[i]` и разворачиваем список слов.

```csharp
public static List<string>? BreakWord(string s, IReadOnlyList<string> wordDict)
{
    int n = s.Length;
    int[] parent = new int[n + 1];
    Array.Fill(parent, -1);
    parent[0] = 0;

    ReadOnlySpan<char> span = s.AsSpan();

    for (int i = 1; i <= n; i++)
    {
        foreach (string word in wordDict)
        {
            int len = word.Length;
            if (len == 0 || len > i || parent[i - len] == -1)
                continue;

            if (span.Slice(i - len, len).SequenceEqual(word.AsSpan()))
            {
                parent[i] = i - len;
                break; // нашли валидное разбиение для префикса i
            }
        }
    }

    if (parent[n] == -1) return null;

    var words = new List<string>();
    for (int cur = n; cur > 0; cur = parent[cur])
        words.Add(s[parent[cur]..cur]);

    words.Reverse();
    return words;
}
```
- **Time:** `O(N * |wordDict| * L_avg)` (или `O(N * L_max^2)` при поиске через `HashSet` / `Trie` если словарь огромный).
- **Space:** `O(N)` на массив `parent` + 0 промежуточных аллокаций строк при DP-проходе.

</details>
